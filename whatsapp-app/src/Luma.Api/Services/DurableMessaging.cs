using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Luma.Api.Data;
using Luma.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Primitives;

namespace Luma.Api.Services;

public sealed record IncomingWork(Dictionary<string, string> Fields, string? Transcript = null, Guid? AccountId = null);
public sealed record OutgoingWork(string Phone, string Body, string? MediaUrl = null, Guid? AccountId = null);

public static class MessagingTelemetry
{
    public static readonly ActivitySource Source = new("Luma.Messaging");
    private static readonly Meter Meter = new("Luma.Messaging");
    public static readonly Counter<long> Completed = Meter.CreateCounter<long>("luma.work.completed");
    public static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("luma.work.duration", "ms");
    public static readonly Histogram<double> QueueAge = Meter.CreateHistogram<double>("luma.work.queue_age", "s");
}

public sealed class DurableMessagingProcessor(LumaDbContext db, ConversationService conversations,
    IWhatsAppAudioTranscriptionService audio, UsageContext usageContext, IConfiguration configuration,
    IWhatsAppTextSender texts, IWhatsAppMediaSender media, IWhatsAppTypingIndicatorSender? typing = null)
{
    public async Task ProcessIncomingAsync(DurableWork work, CancellationToken ct)
    {
        usageContext.OperationId = work.Id;
        if (work.CreatedAt < DateTimeOffset.UtcNow.AddHours(-23)) return;
        var payload = JsonSerializer.Deserialize<IncomingWork>(work.Payload)!;
        var form = new FormCollection(payload.Fields.ToDictionary(x => x.Key, x => new StringValues(x.Value)));
        var phone = PhoneNumber.Normalize(form["From"].ToString());
        var hash = PrivacyRuntime.LookupHash(phone, "account.phone");
        var account = await db.AccountUsers.AsNoTracking().SingleOrDefaultAsync(x => x.PhoneHash == hash, ct);
        if (payload.AccountId is Guid owner && account?.Id != owner) return;
        if (account?.DeletionRequestedAt is not null) return;
        if (typing is not null) await typing.TrySendAsync(work.Receipt, ct);
        var body = payload.Transcript ?? form["Body"].ToString();
        ConversationResult result;
        if (WhatsAppAudioTranscriptionService.HasAudioMedia(form) && string.IsNullOrWhiteSpace(body))
        {
            var now = DateTimeOffset.UtcNow;
            var access = await db.AccountSubscriptions.AsNoTracking().AnyAsync(x => x.PhoneHash == hash
                && x.CurrentPeriodEndsAt > now && x.PlanCode == "essencial"
                && (x.Status == SubscriptionStatuses.Active || x.Status == SubscriptionStatuses.Canceled), ct);
            if (account is null || !access)
            {
                result = new("Seu plano atual não oferece mensagens por áudio. Consulte os planos no seu painel: "
                    + (configuration["Luma:WebBaseUrl"] ?? "").TrimEnd('/') + "/perfil");
                await QueueReplyAsync(work, phone, result, ct);
                return;
            }
            usageContext.AccountId = account.Id;
            usageContext.Plan = "essencial";
            usageContext.MessageId = work.Receipt;
            // Persist the phase before paying for transcription: a crash is not a license to pay twice.
            if (work.ErrorCode == "transcription_started")
            {
                await QueueReplyAsync(work, phone, new("Não consegui concluir aquele áudio com segurança. Pode enviar sua mensagem por escrito?"), ct);
                return;
            }
            work.ErrorCode = "transcription_started";
            await db.SaveChangesAsync(ct);
            var transcription = await audio.TryTranscribeAsync(form, ct);
            if (!transcription.Success || string.IsNullOrWhiteSpace(transcription.Text))
            {
                result = new(transcription.ErrorMessage is "monthly_limit" or "audio_limit" or "daily_limit"
                    ? "Este áudio excede sua cota de uso. Envie *meu uso* para consultar ou *registrar* para continuar sem IA."
                    : "Não consegui entender esse áudio com segurança. Pode escrever sua mensagem?");
                await QueueReplyAsync(work, phone, result, ct);
                return;
            }
            body = transcription.Text;
            work.Payload = JsonSerializer.Serialize(payload with { Transcript = body });
            work.ErrorCode = null;
            await db.SaveChangesAsync(ct);
        }
        result = await conversations.HandleIncomingMessageRichAsync(new("twilio", phone, body, work.Receipt));
        await QueueReplyAsync(work, phone, result, ct);
    }

    private async Task QueueReplyAsync(DurableWork input, string phone, ConversationResult reply, CancellationToken ct)
    {
        if (!await db.DurableWork.AnyAsync(x => x.Kind == "outbound" && x.Receipt == input.Receipt, ct))
        {
            var hash = PrivacyRuntime.LookupHash(phone, "account.phone");
            var accountId = await db.AccountUsers.Where(x => x.PhoneHash == hash && x.DeletionRequestedAt == null)
                .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
            db.DurableWork.Add(new() { Kind = "outbound", Receipt = input.Receipt, ConversationKey = input.ConversationKey,
                Payload = JsonSerializer.Serialize(new OutgoingWork(phone, reply.Body, reply.MediaUrl, accountId)) });
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task SendAsync(DurableWork work, CancellationToken ct)
    {
        var message = JsonSerializer.Deserialize<OutgoingWork>(work.Payload)!;
        // Free-form replies must not be retried outside the WhatsApp service window.
        if (work.CreatedAt < DateTimeOffset.UtcNow.AddHours(-23)) { work.State = "failed"; work.ErrorCode = "service_window"; return; }
        var hash = PrivacyRuntime.LookupHash(message.Phone, "account.phone");
        if (message.AccountId is Guid id && !await db.AccountUsers.AnyAsync(x => x.Id == id && x.PhoneHash == hash && x.DeletionRequestedAt == null, ct))
        { work.State = "failed"; work.ErrorCode = "identity_changed"; return; }
        if (await db.AccountUsers.AnyAsync(x => x.PhoneHash == hash && x.DeletionRequestedAt != null, ct))
        { work.State = "failed"; work.ErrorCode = "account_deleted"; return; }
        try
        {
            var result = message.MediaUrl is null ? await texts.SendTextAsync(message.Phone, message.Body, ct)
                : await media.SendMediaAsync(message.Phone, message.Body, message.MediaUrl, ct);
            work.ProviderSid = result.ProviderMessageId;
            work.State = result.Success ? "completed" : result.DeliveryUnknown ? "unknown" : "failed";
            work.ErrorCode = result.Success ? null : "provider_rejected";
            if (!result.Success && !result.DeliveryUnknown && result.Retryable)
            {
                work.State = work.Attempts >= 5 ? "failed" : "pending";
                work.AvailableAt = DateTimeOffset.UtcNow.AddSeconds(Math.Min(300, Math.Pow(2, work.Attempts) * 5));
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        { work.State = "unknown"; work.ErrorCode = "delivery_uncertain"; }
    }
}

public sealed class DurableMessagingWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<DurableMessagingWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Messaging:WorkerEnabled", true)) return Task.CompletedTask;
        return Task.WhenAll(Enumerable.Range(0, Math.Clamp(config.GetValue("Messaging:Concurrency", 2), 1, 8))
            .Select(_ => RunAsync("inbound", stoppingToken)).Append(RunAsync("outbound", stoppingToken)).Append(MaintainAsync(stoppingToken)));
    }

    private async Task MaintainAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<LumaDbContext>();
                var now = DateTimeOffset.UtcNow;
                var cutoff = now.AddDays(-7);
                await db.DurableWork.Where(x => x.CreatedAt < cutoff && x.State != "running").ExecuteDeleteAsync(ct);
                var historyCutoff = now.AddDays(-30);
                await db.AssistantToolExecutions.Where(x => x.CreatedAt < historyCutoff).ExecuteDeleteAsync(ct);
                await db.AssistantTurns.Where(x => x.CreatedAt < historyCutoff).ExecuteDeleteAsync(ct);
                await db.ConversationCheckpoints.Where(x => x.PendingExpiresAt < now)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.PendingJson, "")
                        .SetProperty(x => x.PendingExpiresAt, (DateTimeOffset?)null).SetProperty(x => x.Version, x => x.Version + 1), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning("Messaging maintenance unavailable ({ErrorType})", ex.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromMinutes(15), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }
    }

    private async Task RunAsync(string kind, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<LumaDbContext>();
                var queue = scope.ServiceProvider.GetRequiredService<DurableWorkStore>();
                var work = await queue.ClaimAsync(kind, ct);
                if (work is null) { await Task.Delay(500, ct); continue; }
                var token = work.LeaseToken!.Value;
                using var activity = MessagingTelemetry.Source.StartActivity("messaging." + kind);
                activity?.SetTag("work.id", work.Id.ToString());
                using var log = logger.BeginScope(new Dictionary<string, object> { ["WorkId"] = work.Id, ["Kind"] = kind });
                var timer = Stopwatch.StartNew();
                MessagingTelemetry.QueueAge.Record((DateTimeOffset.UtcNow - work.CreatedAt).TotalSeconds,
                    new KeyValuePair<string, object?>("kind", kind));
                try
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    deadline.CancelAfter(TimeSpan.FromMinutes(2));
                    var processor = scope.ServiceProvider.GetRequiredService<DurableMessagingProcessor>();
                    if (kind == "inbound") await processor.ProcessIncomingAsync(work, deadline.Token);
                    else await processor.SendAsync(work, deadline.Token);
                    if (kind == "inbound") work.State = "completed";
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    logger.LogWarning("Work failed with {ErrorType}", ex.GetType().Name);
                    // Discard uncommitted health changes before retaining the retry receipt.
                    db.ChangeTracker.Clear();
                    work = await db.DurableWork.SingleOrDefaultAsync(x => x.Id == work.Id, ct);
                    if (work is null || !DurableWorkStore.Owns(work, token)) continue;
                    queue.Retry(work, "processing_failed");
                }
                if (work is not null)
                {
                    var owns = await db.DurableWork.AsNoTracking().AnyAsync(x => x.Id == work.Id && x.LeaseToken == token, ct);
                    if (owns)
                    {
                        if (work.State == "completed") work.Payload = "";
                        work.LeaseUntil = null; work.LeaseToken = null; await db.SaveChangesAsync(ct);
                    }
                    MessagingTelemetry.Completed.Add(1, new KeyValuePair<string, object?>("kind", kind), new("state", work.State));
                    MessagingTelemetry.Duration.Record(timer.Elapsed.TotalMilliseconds, new KeyValuePair<string, object?>("kind", kind));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogWarning("Messaging worker unavailable ({ErrorType})", ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }
}
