using Luma.Api.Data;
using Luma.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Luma.Tests;

public sealed class UsageBoundaryScenarios
{
    [PostgresFact]
    public async Task Postgres_concurrent_daily_and_monthly_admissions_remain_atomic_across_users_days_and_upgrade()
    {
        await DurableWorkTests.WithPostgres(async options =>
        {
            var clock = new Clock(new(2026, 11, 28, 15, 0, 0, TimeSpan.Zero));
            var policy = new UsageOptions { BasicDailyMessages = 5, BasicMonthlyMessages = 7, EssentialDailyMessages = 10, EssentialMonthlyMessages = 12 };
            var ledger = new UsageLedger(options, Options.Create(policy), clock);
            var accounts = new[] { Guid.NewGuid(), Guid.NewGuid() };
            await Task.WhenAll(accounts.SelectMany(id => Enumerable.Range(0, 20).Select(i => ledger.ReserveAsync(id, "basico", "day1-" + i, "ai", 1))));
            foreach (var id in accounts)
            {
                var snapshot = await ledger.SnapshotAsync(id, "basico", default);
                Assert.Equal(5, snapshot.DailyUsed); Assert.Equal(5, snapshot.MonthlyUsed);
            }
            clock.Now = clock.Now.AddDays(1);
            await Task.WhenAll(Enumerable.Range(0, 20).Select(i => ledger.ReserveAsync(accounts[0], "basico", "day2-" + i, "ai", 1)));
            var final = await ledger.SnapshotAsync(accounts[0], "basico", default);
            Assert.Equal(2, final.DailyUsed); Assert.Equal(7, final.MonthlyUsed);
            Assert.True((await ledger.ReserveAsync(accounts[0], "essencial", "upgraded", "ai", 1)).Allowed);
            Assert.False((await ledger.ReserveAsync(accounts[0], "basico", "downgraded", "ai", 1)).Allowed);
            Assert.Equal(5, (await ledger.SnapshotAsync(accounts[1], "basico", default)).MonthlyUsed);
        });
    }

    [Theory]
    [InlineData("2026-12-01T00:00:00Z", false)]
    [InlineData("2026-12-01T02:59:59Z", false)]
    [InlineData("2026-12-01T03:00:00Z", true)]
    [InlineData("2026-12-01T03:00:01Z", true)]
    public async Task Monthly_reset_respects_the_exact_Sao_Paulo_boundary(string after, bool allowed)
    {
        var clock = new Clock(DateTimeOffset.Parse("2026-11-30T15:00:00Z"));
        var ledger = Create(clock, new() { BasicMonthlyMessages = 1 });
        var account = Guid.NewGuid();
        await ledger.ReserveAsync(account, "basico", "before", "ai", 1);
        clock.Now = DateTimeOffset.Parse(after);
        Assert.Equal(allowed, (await ledger.ReserveAsync(account, "basico", "after", "ai", 1)).Allowed);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(61)]
    [InlineData(1000)]
    public async Task Invalid_audio_duration_never_spends_partial_daily_or_monthly_budget(int seconds)
    {
        var ledger = Create(TimeProvider.System, new());
        var account = Guid.NewGuid();
        Assert.False((await ledger.ReserveAudioAsync(account, "essencial", "bad-audio", seconds)).Allowed);
        var snapshot = await ledger.SnapshotAsync(account, "essencial", default);
        Assert.Equal(0, snapshot.DailyUsed); Assert.Equal(0, snapshot.MonthlyUsed); Assert.Equal(0, snapshot.AudioSecondsUsed);
    }

    [Fact]
    public async Task Last_audio_seconds_are_exact_and_exhaustion_does_not_block_text()
    {
        var ledger = Create(TimeProvider.System, new() { MonthlyAudioSeconds = 90 });
        var account = Guid.NewGuid();
        Assert.True((await ledger.ReserveAudioAsync(account, "essencial", "first", 60)).Allowed);
        Assert.False((await ledger.ReserveAudioAsync(account, "essencial", "too-large", 31)).Allowed);
        Assert.True((await ledger.ReserveAudioAsync(account, "essencial", "last", 30)).Allowed);
        Assert.False((await ledger.ReserveAudioAsync(account, "essencial", "exhausted", 1)).Allowed);
        Assert.True((await ledger.ReserveAsync(account, "essencial", "still-text", "ai", 1)).Allowed);
        var snapshot = await ledger.SnapshotAsync(account, "essencial", default);
        Assert.Equal(90, snapshot.AudioSecondsUsed); Assert.Equal(3, snapshot.DailyUsed);
    }

    private static UsageLedger Create(TimeProvider clock, UsageOptions policy) => new(
        new DbContextOptionsBuilder<LumaDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, Options.Create(policy), clock);
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    { public DateTimeOffset Now = now; public override DateTimeOffset GetUtcNow() => Now; }
}
