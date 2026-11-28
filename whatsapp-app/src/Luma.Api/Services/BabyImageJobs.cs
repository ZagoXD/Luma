using System.Text.Json;
using Luma.Api.Data;
using Luma.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Luma.Api.Services;

public sealed record BabyImageJob(Guid UserId, string PhoneNumber, int Week, DateTimeOffset RequestedAt);
public interface IBabyImageJobQueue { void Enqueue(BabyImageJob job); }

public sealed class BabyImageJobQueue(LumaDbContext db, UsageContext usage) : IBabyImageJobQueue
{
    public void Enqueue(BabyImageJob job)
    {
        var receipt = string.IsNullOrEmpty(usage.MessageId) ? Guid.NewGuid().ToString() : usage.MessageId;
        if (db.DurableWork.Local.Any(x => x.Kind == "image" && x.Receipt == receipt)) return;
        db.DurableWork.Add(new() { Kind = "image", Receipt = receipt,
            ConversationKey = PrivacyRuntime.LookupHash(job.PhoneNumber, "user.phone"), Payload = JsonSerializer.Serialize(job) });
        // Saved by the caller's transaction together with the acknowledgement.
    }
}

public sealed class BabyImageWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<BabyImageWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Messaging:WorkerEnabled", true)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<LumaDbContext>();
                var queue = scope.ServiceProvider.GetRequiredService<DurableWorkStore>();
                var work = await queue.ClaimAsync("image", stoppingToken);
                if (work is null) { await Task.Delay(1000, stoppingToken); continue; }
                var token = work.LeaseToken;
                using var activity = MessagingTelemetry.Source.StartActivity("messaging.image");
                activity?.SetTag("work.id", work.Id.ToString());
                using var log = logger.BeginScope(new Dictionary<string, object> { ["WorkId"] = work.Id, ["Kind"] = "image" });
                var timer = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    timeout.CancelAfter(TimeSpan.FromMinutes(2));
                    await ProcessAsync(scope.ServiceProvider, db, work, timeout.Token);
                    work.State = "completed";
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Image work failed ({ErrorType})", ex.GetType().Name);
                    db.ChangeTracker.Clear();
                    work = await db.DurableWork.SingleOrDefaultAsync(x => x.Id == work.Id, stoppingToken);
                    if (work is null || work.LeaseToken != token) continue;
                    // Generation can already have incurred cost. Do not regenerate automatically.
                    work.State = "unknown";
                    work.ErrorCode = "generation_uncertain";
                }
                if (await db.DurableWork.AsNoTracking().AnyAsync(x => x.Id == work.Id && x.LeaseToken == token, stoppingToken))
                {
                    if (work.State == "completed") work.Payload = "";
                    work.LeaseUntil = null; work.LeaseToken = null;
                    await db.SaveChangesAsync(stoppingToken);
                    MessagingTelemetry.Completed.Add(1, new KeyValuePair<string, object?>("kind", "image"), new("state", work.State));
                    MessagingTelemetry.Duration.Record(timer.Elapsed.TotalMilliseconds, new KeyValuePair<string, object?>("kind", "image"));
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogWarning("Image worker unavailable ({ErrorType})", ex.GetType().Name);
                await Task.Delay(5000, stoppingToken);
            }
        }
    }

    public static async Task ProcessAsync(IServiceProvider services, LumaDbContext db, DurableWork work, CancellationToken ct)
    {
        var job = JsonSerializer.Deserialize<BabyImageJob>(work.Payload)!;
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == job.UserId, ct);
        var info = BabyDevelopmentKnowledgeBase.GetByWeek(job.Week);
        if (user is null || info is null || user.PhoneHash != work.ConversationKey) return;
        var hash = PrivacyRuntime.LookupHash(job.PhoneNumber, "account.phone");
        async Task<bool> HasAccess() => await db.AccountSubscriptions.AsNoTracking().AnyAsync(x => x.PhoneHash == hash
            && x.PlanCode == "essencial" && x.CurrentPeriodEndsAt > DateTimeOffset.UtcNow
            && (x.Status == SubscriptionStatuses.Active || x.Status == SubscriptionStatuses.Canceled), ct)
            && await db.AccountUsers.AsNoTracking().AnyAsync(x => x.PhoneHash == hash && x.DeletionRequestedAt == null, ct)
            && await db.Users.AsNoTracking().AnyAsync(x => x.Id == job.UserId && x.PhoneHash == work.ConversationKey
                && x.ConsentAcceptedAt != null && x.OnboardingStep == OnboardingSteps.Completed && x.IsAdultConfirmed != false, ct);
        if (!await HasAccess()) return;
        var account = await db.AccountUsers.AsNoTracking().SingleAsync(x => x.PhoneHash == hash, ct);
        var usage = services.GetRequiredService<UsageContext>();
        usage.OperationId = work.Id;
        usage.AccountId = account.Id; usage.Plan = "essencial"; usage.MessageId = work.Receipt;
        var result = await services.GetRequiredService<IBabyImageService>().GenerateAsync(info, job.UserId, ct);
        if (!await HasAccess() || !await db.Users.AsNoTracking().AnyAsync(x => x.Id == job.UserId, ct))
        {
            await services.GetRequiredService<IUserImageDeletion>().DeleteAsync(job.UserId, ct);
            return;
        }
        var body = result.PublicUrl is null
            ? "Não consegui concluir a imagem agora. Não vou repetir a geração automaticamente. Seus registros continuam disponíveis; você pode consultar a estimativa de desenvolvimento por texto."
            : $"Preparei sua imagem educativa de {info.Week} semanas. É uma comparação aproximada e não substitui ultrassom, pré-natal ou orientação médica.";
        if (result.PublicUrl is null) work.ErrorCode = "generation_not_completed";
        var receipt = "image:" + work.Receipt;
        if (!await db.DurableWork.AnyAsync(x => x.Kind == "outbound" && x.Receipt == receipt, ct))
            db.DurableWork.Add(new() { Kind = "outbound", Receipt = receipt, ConversationKey = work.ConversationKey,
                Payload = JsonSerializer.Serialize(new OutgoingWork(job.PhoneNumber, body, result.PublicUrl, account.Id, RequiresConsent: true)) });
        await db.SaveChangesAsync(ct);
    }
}
