using System.Text.Json;
using Luma.Api.Data;
using Luma.Api.Models;
using Luma.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Http;

namespace Luma.Tests;

public sealed class DurableFailureScenarios
{
    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, false, 0)]
    [InlineData(true, true, 0)]
    public async Task Queued_personal_replies_recheck_consent_and_age_immediately_before_sending(bool consent, bool underage, int sends)
    {
        await using var db = Db();
        var user = new LumaUser { PhoneNumber = Phone, ConsentAcceptedAt = consent ? DateTimeOffset.UtcNow : null,
            OnboardingStep = underage ? OnboardingSteps.UnderageBlocked : OnboardingSteps.Completed, IsAdultConfirmed = !underage };
        var account = new AccountUser { PhoneNumber = Phone, Email = "delivery@example.invalid", Cpf = "52998224725" };
        db.AddRange(user, account); await db.SaveChangesAsync();
        var sender = new ResultSender(new(true, "SMsent", null));
        var work = new DurableWork { Payload = JsonSerializer.Serialize(new OutgoingWork(Phone, "Private response", AccountId: account.Id, RequiresConsent: true)) };
        await new DurableMessagingProcessor(db, null!, null!, new(), Config, sender, null!).SendAsync(work, default);
        Assert.Equal(sends, sender.Calls);
        Assert.Equal(sends == 1 ? "completed" : "failed", work.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Audio_started_before_a_failure_is_never_transcribed_again_after_retry_or_expired_lease(bool expired)
    {
        var options = new DbContextOptionsBuilder<LumaDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var clock = new ManualClock();
        Guid id;
        var audio = new ThrowingAudio();
        await using (var db = new LumaDbContext(options))
        {
            var account = new AccountUser { PhoneNumber = Phone, Email = "audio@example.invalid", Cpf = "52998224725" };
            db.Add(account);
            db.AccountSubscriptions.Add(new() { AccountUserId = account.Id, PhoneNumber = Phone, PlanCode = "essencial",
                Status = SubscriptionStatuses.Active, CurrentPeriodEndsAt = DateTimeOffset.UtcNow.AddDays(30) });
            await db.SaveChangesAsync();
            var store = new DurableWorkStore(db, clock);
            await store.AcceptAsync("inbound", "SMaudio", "owner", JsonSerializer.Serialize(new IncomingWork(AudioFields(), AccountId: account.Id)));
            var work = (await store.ClaimAsync("inbound"))!;
            id = work.Id;
            await Assert.ThrowsAsync<HttpRequestException>(() => Processor(db, audio).ProcessIncomingAsync(work, default));
            if (expired) clock.Now = clock.Now.AddMinutes(6);
            else { store.Retry(work, "processing_failed"); await db.SaveChangesAsync(); clock.Now = clock.Now.AddMinutes(1); }
        }
        await using (var recovered = new LumaDbContext(options))
        {
            var store = new DurableWorkStore(recovered, clock);
            var work = (await store.ClaimAsync("inbound"))!;
            Assert.Equal(id, work.Id);
            await Processor(recovered, audio).ProcessIncomingAsync(work, default);
            var output = await recovered.DurableWork.SingleAsync(x => x.Kind == "outbound");
            Assert.Contains("por escrito", JsonSerializer.Deserialize<OutgoingWork>(output.Payload)!.Body);
            Assert.Equal(1, audio.Calls);
        }
    }

    [Theory]
    [InlineData("outbound")]
    [InlineData("image")]
    public async Task A_crash_during_external_side_effects_moves_to_unknown_without_reexecution(string kind)
    {
        await using var db = Db();
        var clock = new ManualClock();
        var store = new DurableWorkStore(db, clock);
        await store.AcceptAsync(kind, "once", "owner", "sensitive");
        var work = (await store.ClaimAsync(kind))!;
        var previousLease = work.LeaseToken!.Value;
        clock.Now = clock.Now.AddMinutes(6);
        Assert.Null(await store.ClaimAsync(kind));
        Assert.Equal("unknown", work.State);
        Assert.False(DurableWorkStore.Owns(work, previousLease));
        Assert.Equal(1, work.Attempts);
    }

    [PostgresFact]
    public async Task Backoff_does_not_allow_a_later_message_from_the_same_user_to_overtake()
    {
        await DurableWorkTests.WithPostgres(async options =>
        {
            await using var db = new LumaDbContext(options);
            var clock = new ManualClock();
            var store = new DurableWorkStore(db, clock);
            await store.AcceptAsync("inbound", "first", "a", "{}");
            await store.AcceptAsync("inbound", "second", "a", "{}");
            await store.AcceptAsync("inbound", "other", "b", "{}");
            var first = (await store.ClaimAsync("inbound"))!;
            store.Retry(first, "temporary"); await db.SaveChangesAsync();
            Assert.Equal("other", (await store.ClaimAsync("inbound"))!.Receipt);
            Assert.Null(await store.ClaimAsync("inbound"));
            clock.Now = clock.Now.AddMinutes(1);
            Assert.Equal("first", (await store.ClaimAsync("inbound"))!.Receipt);
        });
    }

    [Fact]
    public async Task Retry_budget_is_finite_and_a_poison_message_does_not_block_a_user_forever()
    {
        await using var db = Db();
        var clock = new ManualClock();
        var store = new DurableWorkStore(db, clock);
        await store.AcceptAsync("inbound", "poison", "a", "{}");
        await store.AcceptAsync("inbound", "next", "a", "{}");
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var work = (await store.ClaimAsync("inbound"))!;
            Assert.Equal("poison", work.Receipt);
            Assert.Equal(attempt, work.Attempts);
            store.Retry(work, "synthetic"); await db.SaveChangesAsync();
            clock.Now = clock.Now.AddMinutes(10);
        }
        Assert.Equal("failed", (await db.DurableWork.SingleAsync(x => x.Receipt == "poison")).State);
        Assert.Equal("next", (await store.ClaimAsync("inbound"))!.Receipt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Old_inbound_and_outbound_work_do_not_contact_providers(bool inbound)
    {
        await using var db = Db();
        var work = new DurableWork { CreatedAt = DateTimeOffset.UtcNow.AddHours(-24),
            Payload = inbound ? "not even valid JSON" : JsonSerializer.Serialize(new OutgoingWork(Phone, "old")) };
        if (inbound) await Processor(db, null!).ProcessIncomingAsync(work, default);
        else { await Processor(db, null!).SendAsync(work, default); Assert.Equal("service_window", work.ErrorCode); }
    }

    [Theory]
    [InlineData(1, true, false, false, "pending")]
    [InlineData(5, true, false, false, "failed")]
    [InlineData(1, true, true, false, "unknown")]
    [InlineData(1, false, false, false, "failed")]
    [InlineData(1, false, false, true, "completed")]
    public async Task Provider_results_obey_bounded_retry_and_uncertain_delivery_rules(int attempts, bool retry, bool unknown, bool success, string state)
    {
        await using var db = Db();
        var sender = new ResultSender(new(success, success ? "SMsent" : null, "synthetic", retry, unknown));
        var work = new DurableWork { Attempts = attempts, Payload = JsonSerializer.Serialize(new OutgoingWork(Phone, "synthetic")) };
        await new DurableMessagingProcessor(db, null!, null!, new(), Config, sender, null!).SendAsync(work, default);
        Assert.Equal(state, work.State);
        Assert.Equal(1, sender.Calls);
        if (state == "pending") Assert.True(work.AvailableAt > DateTimeOffset.UtcNow);
    }

    private const string Phone = "+5511999991111";
    private static IConfiguration Config => new ConfigurationBuilder().Build();
    private static LumaDbContext Db() => new(new DbContextOptionsBuilder<LumaDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private static DurableMessagingProcessor Processor(LumaDbContext db, IWhatsAppAudioTranscriptionService audio)
        => new(db, null!, audio, new(), Config, null!, null!);
    private static Dictionary<string, string> AudioFields() => new() { ["From"] = Phone, ["Body"] = "", ["NumMedia"] = "1",
        ["MediaContentType0"] = "audio/ogg", ["MediaUrl0"] = "https://api.twilio.com/synthetic", ["MessageSid"] = "SMaudio" };
    private sealed class ThrowingAudio : IWhatsAppAudioTranscriptionService
    {
        public int Calls { get; private set; }
        public Task<AudioTranscriptionResult> TryTranscribeAsync(IFormCollection form, CancellationToken ct = default)
        { Calls++; throw new HttpRequestException("Synthetic lost transcription result"); }
    }
    private sealed class ResultSender(NotificationSendResult result) : IWhatsAppTextSender
    {
        public int Calls { get; private set; }
        public Task<NotificationSendResult> SendTextAsync(string to, string body, CancellationToken cancellationToken = default)
        { Calls++; return Task.FromResult(result); }
    }
    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
