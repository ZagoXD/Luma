using Luma.Api.Data;
using Luma.Api.Models;
using Luma.Api.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Luma.Tests;

public sealed class DurableWorkTests
{
    [Theory]
    [InlineData(false, "unknown")]
    [InlineData(true, "pending")]
    public async Task Sending_distinguishes_uncertain_delivery_from_explicit_retryable_rejection(bool retryable, string expected)
    {
        await using var db = CreateDb();
        var item = new DurableWork { Kind = "outbound", Attempts = 1,
            Payload = JsonSerializer.Serialize(new OutgoingWork("+5511999991111", "Resposta sintética")) };
        var processor = new DurableMessagingProcessor(db, null!, null!, new(), new ConfigurationBuilder().Build(), new Sender(retryable), null!);
        await processor.SendAsync(item, default);
        Assert.Equal(expected, item.State);
    }

    [Fact]
    public async Task Changing_account_phone_prevents_old_queued_replies_from_reaching_the_previous_number()
    {
        await using var db = CreateDb();
        var account = new AccountUser { PhoneNumber = "+5511999992222", Email = "synthetic@example.invalid", Cpf = "52998224725" };
        db.AccountUsers.Add(account); await db.SaveChangesAsync();
        var item = new DurableWork { Kind = "outbound", Payload = JsonSerializer.Serialize(new OutgoingWork("+5511999991111", "Conteúdo privado", AccountId: account.Id)) };
        await new DurableMessagingProcessor(db, null!, null!, new(), new ConfigurationBuilder().Build(), null!, null!).SendAsync(item, default);
        Assert.Equal("failed", item.State);
        Assert.Equal("identity_changed", item.ErrorCode);
        var input = new DurableWork { Kind = "inbound", Payload = JsonSerializer.Serialize(new IncomingWork(
            new() { ["From"] = "+5511999991111", ["Body"] = "menstruei hoje" }, AccountId: account.Id)) };
        // A null conversation service proves the stale incoming message was discarded before interpreting it.
        await new DurableMessagingProcessor(db, null!, null!, new(), new ConfigurationBuilder().Build(), null!, null!).ProcessIncomingAsync(input, default);
        Assert.Empty(await db.AssistantTurns.ToListAsync());
    }

    private sealed class Sender(bool retryable) : IWhatsAppTextSender
    {
        public Task<NotificationSendResult> SendTextAsync(string to, string body, CancellationToken cancellationToken = default)
            => retryable ? Task.FromResult(new NotificationSendResult(false, null, "rate_limited", Retryable: true))
                : throw new HttpRequestException("Synthetic connection lost after possible acceptance");
    }

    [PostgresFact]
    public async Task Postgres_parallel_receipts_and_claims_are_atomic_across_scopes()
    {
        await WithPostgres(async options =>
        {
            var received = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
            {
                await using var db = new LumaDbContext(options);
                return await new DurableWorkStore(db, TimeProvider.System).AcceptAsync("inbound", "same", "a", "{}");
            }));
            Assert.Equal(1, received.Count(x => x));
            var claimed = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
            {
                await using var db = new LumaDbContext(options);
                return await new DurableWorkStore(db, TimeProvider.System).ClaimAsync("inbound");
            }));
            Assert.Single(claimed, x => x is not null);
        });
    }

    [PostgresFact]
    public async Task Postgres_claims_preserve_order_and_expired_sender_is_not_replayed()
    {
        await WithPostgres(async options =>
        {
            await using var db = new LumaDbContext(options);
            var queue = new DurableWorkStore(db, TimeProvider.System);
            await queue.AcceptAsync("inbound", "first", "a", "{}");
            await queue.AcceptAsync("inbound", "second", "a", "{}");
            await queue.AcceptAsync("inbound", "other", "b", "{}");
            Assert.Equal("first", (await queue.ClaimAsync("inbound"))!.Receipt);
            Assert.Equal("other", (await queue.ClaimAsync("inbound"))!.Receipt);
            Assert.Null(await queue.ClaimAsync("inbound"));
            await queue.AcceptAsync("outbound", "reply", "a", "{}");
            var send = await queue.ClaimAsync("outbound");
            send!.LeaseUntil = DateTimeOffset.UtcNow.AddMinutes(-1); await db.SaveChangesAsync();
            Assert.Null(await queue.ClaimAsync("outbound"));
            Assert.Equal("unknown", (await db.DurableWork.SingleAsync(x => x.Id == send.Id)).State);
        });
    }

    [Fact]
    public async Task Image_request_is_part_of_callers_unit_of_work_not_an_in_memory_queue()
    {
        await using var db = CreateDb();
        var usage = new UsageContext { MessageId = "image-receipt" };
        new BabyImageJobQueue(db, usage).Enqueue(new(Guid.NewGuid(), "+5511999991111", 8, DateTimeOffset.UtcNow));
        Assert.Single(db.ChangeTracker.Entries<DurableWork>(), x => x.State == EntityState.Added);
        Assert.Empty(await db.DurableWork.ToListAsync());
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Equal("image-receipt", (await db.DurableWork.SingleAsync()).Receipt);
    }

    internal static async Task WithPostgres(Func<DbContextOptions<LumaDbContext>, Task> run)
    {
        var schema = "durable_" + Guid.NewGuid().ToString("N");
        await using var connection = new NpgsqlConnection(Environment.GetEnvironmentVariable("LUMA_INTEGRATION_DATABASE"));
        await connection.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", connection)) await create.ExecuteNonQueryAsync();
        var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("LUMA_INTEGRATION_DATABASE")) { SearchPath = schema };
        try
        {
            var options = new DbContextOptionsBuilder<LumaDbContext>().UseNpgsql(builder.ConnectionString).Options;
            await using (var setup = new LumaDbContext(options)) await setup.Database.ExecuteSqlRawAsync(setup.Database.GenerateCreateScript());
            await run(options);
        }
        finally
        {
            // Each schema creates a different connection pool; release it before the next isolated scenario.
            await using (var pool = new NpgsqlConnection(builder.ConnectionString))
            {
                await pool.OpenAsync();
                NpgsqlConnection.ClearPool(pool);
            }
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Inbox_is_deduplicated_and_rejects_same_receipt_from_another_identity()
    {
        await using var db = CreateDb();
        var queue = new DurableWorkStore(db, TimeProvider.System);
        Assert.True(await queue.AcceptAsync("inbound", "SM1", "owner", "{}"));
        Assert.False(await queue.AcceptAsync("inbound", "SM1", "owner", "{}"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.AcceptAsync("inbound", "SM1", "other", "{}"));
        Assert.Equal(1, await db.DurableWork.CountAsync());
    }

    [Fact]
    public async Task Conversation_order_does_not_block_other_users_and_reclaims_expired_work()
    {
        await using var db = CreateDb();
        var queue = new DurableWorkStore(db, TimeProvider.System);
        await queue.AcceptAsync("inbound", "SM1", "a", "{}");
        await queue.AcceptAsync("inbound", "SM2", "a", "{}");
        await queue.AcceptAsync("inbound", "SM3", "b", "{}");
        var first = await queue.ClaimAsync("inbound");
        var second = await queue.ClaimAsync("inbound");
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first.ConversationKey, second.ConversationKey);
        Assert.Null(await queue.ClaimAsync("inbound"));
        first.LeaseUntil = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        var reclaimed = await queue.ClaimAsync("inbound");
        Assert.Equal(first.Id, reclaimed!.Id);
    }

    [Fact]
    public async Task Expired_sending_lease_becomes_unknown_instead_of_sending_twice()
    {
        await using var db = CreateDb();
        var queue = new DurableWorkStore(db, TimeProvider.System);
        await queue.AcceptAsync("outbound", "reply1", "a", "{}");
        var send = await queue.ClaimAsync("outbound");
        send!.LeaseUntil = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        Assert.Null(await queue.ClaimAsync("outbound"));
        Assert.Equal("unknown", (await db.DurableWork.SingleAsync()).State);
    }

    private static LumaDbContext CreateDb() => new(new DbContextOptionsBuilder<LumaDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
