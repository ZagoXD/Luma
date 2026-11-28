using Luma.Api.Data;
using Luma.Api.Models;
using Luma.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Luma.Tests;

public sealed class PostgresMessagingResilienceTests
{
    [PostgresFact]
    public async Task Underage_transition_is_committed_and_cannot_be_lost_to_the_post_tool_authorization_check()
    {
        await DurableWorkTests.WithPostgres(async options =>
        {
            var s = new ConversationScenario(options); await s.SeedAsync(OnboardingSteps.AwaitingAgeConfirmation);
            s.Model.Tool("complete_onboarding_step", new { is_adult_confirmed = false });
            var reply = await s.SendAsync("tenho 16 anos");
            Assert.Contains("menores", reply.Body);
            await using var db = new LumaDbContext(options);
            Assert.Equal(OnboardingSteps.UnderageBlocked, (await db.Users.SingleAsync()).OnboardingStep);
            Assert.Contains("menores", (await s.SendAsync("menstruei hoje")).Body);
            Assert.Equal(1, s.Model.Calls);
            Assert.All(await db.AssistantTurns.AsNoTracking().ToListAsync(), x => Assert.Equal("", x.Request));
        });
    }

    [PostgresFact]
    public async Task A_worker_with_an_obsolete_lease_cannot_overwrite_the_new_owners_state()
    {
        await DurableWorkTests.WithPostgres(async options =>
        {
            var clock = new Clock();
            await using var first = new LumaDbContext(options);
            var store = new DurableWorkStore(first, clock);
            await store.AcceptAsync("inbound", "SMstale", "owner", "{}");
            var original = (await store.ClaimAsync("inbound"))!;
            var token = original.LeaseToken;
            clock.Now = clock.Now.AddMinutes(6);
            await using var second = new LumaDbContext(options);
            var reclaimed = (await new DurableWorkStore(second, clock).ClaimAsync("inbound"))!;
            Assert.NotEqual(token, reclaimed.LeaseToken);
            original.State = "completed";
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => first.SaveChangesAsync());
            await using var check = new LumaDbContext(options);
            Assert.Equal(reclaimed.LeaseToken, (await check.DurableWork.SingleAsync()).LeaseToken);
        });
    }

    [PostgresFact]
    public async Task Many_workers_claim_distinct_conversations_without_claiming_two_messages_for_one_user()
    {
        await DurableWorkTests.WithPostgres(async options =>
        {
            await using (var seed = new LumaDbContext(options))
            {
                var store = new DurableWorkStore(seed, TimeProvider.System);
                for (var i = 0; i < 24; i++) await store.AcceptAsync("inbound", "SM" + i, "user-" + i % 4, "{}");
            }
            var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ =>
            {
                await using var db = new LumaDbContext(options);
                return await new DurableWorkStore(db, TimeProvider.System).ClaimAsync("inbound");
            }));
            var claims = results.OfType<DurableWork>().ToArray();
            Assert.Equal(4, claims.Length);
            Assert.Equal(4, claims.Select(x => x.ConversationKey).Distinct().Count());
            Assert.Equal(4, claims.Select(x => x.Id).Distinct().Count());
        });
    }

    [PostgresFact]
    public async Task Batches_are_atomic_including_tool_audit_outbox_and_turns_but_not_consumption()
    {
        await DurableWorkTests.WithPostgres(async options =>
        {
            var s = new ConversationScenario(options); await s.SeedAsync();
            s.Model.Tool("record_actions", new { actions = new[] {
                new { tool = "record_period_start", arguments = new { date = "2026-11-28" } },
                new { tool = "record_period_end", arguments = new { date = "2026-11-27" } } } });
            var reply = await s.SendAsync("minha menstruação começou hoje e acabou ontem", provider: "twilio");
            Assert.Contains("Não concluí", reply.Body);
            await using var db = new LumaDbContext(options);
            Assert.Empty(await db.Cycles.ToListAsync());
            Assert.Empty(await db.CycleEvents.ToListAsync());
            Assert.Empty(await db.AssistantToolExecutions.ToListAsync());
            Assert.Empty(await db.AssistantTurns.ToListAsync());
            Assert.Empty(await db.DurableWork.ToListAsync());
            Assert.Equal(1, (await db.UsageBuckets.SingleAsync(x => x.Kind == "ai")).Units);
        });
    }

    [PostgresFact]
    public async Task A_successful_compound_registration_and_its_replay_commit_exactly_one_outbox()
    {
        await DurableWorkTests.WithPostgres(async options =>
        {
            var s = new ConversationScenario(options); await s.SeedAsync();
            s.Model.Tool("record_actions", new { actions = new object[] {
                new { tool = "record_period_start", arguments = new { date = "2026-11-28" } },
                new { tool = "record_sexual_activity", arguments = new { date = "2026-11-26", @protected = "yes" } } } });
            var reply = await s.SendAsync("menstruei hoje e tive relação anteontem", "compound", "twilio");
            Assert.Equal(reply, await s.SendAsync("menstruei hoje e tive relação anteontem", "compound", "twilio"));
            await using var db = new LumaDbContext(options);
            Assert.Equal(2, await db.CycleEvents.CountAsync());
            Assert.Equal(2, await db.AssistantToolExecutions.CountAsync());
            Assert.Single(await db.AssistantTurns.ToListAsync());
            Assert.Single(await db.DurableWork.Where(x => x.Kind == "outbound").ToListAsync());
            Assert.Equal(1, s.Model.Calls);
        });
    }

    [PostgresFact]
    public async Task Generated_receipt_sequences_keep_order_and_never_process_duplicate_messages()
    {
        await DurableWorkTests.WithPostgres(async options =>
        {
            await using var db = new LumaDbContext(options);
            var store = new DurableWorkStore(db, TimeProvider.System);
            var random = new Random(8191);
            var expected = new List<string>();
            for (var i = 0; i < 50; i++)
            {
                var receipt = "SM" + random.Next(0, 15);
                if (await store.AcceptAsync("inbound", receipt, "same-user", "{}")) expected.Add(receipt);
            }
            var actual = new List<string>();
            while (await store.ClaimAsync("inbound") is { } work)
            { actual.Add(work.Receipt); work.State = "completed"; work.LeaseToken = null; await db.SaveChangesAsync(); }
            Assert.Equal(expected, actual);
            Assert.Equal(actual.Count, actual.Distinct().Count());
        });
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
