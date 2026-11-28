using Luma.Api.Data;
using Luma.Api.Models;
using Luma.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Luma.Tests;

public sealed class MessagingPrivacyScenarios
{
    [PostgresFact]
    public async Task Retention_removes_old_operational_data_but_preserves_health_records_and_active_work()
    {
        await DurableWorkTests.WithPostgres(async options =>
        {
            await using var db = new LumaDbContext(options);
            var now = DateTimeOffset.UtcNow;
            var user = new LumaUser { PhoneNumber = "+5511999991111" }; db.Users.Add(user); await db.SaveChangesAsync();
            db.AssistantTurns.AddRange(
                new() { UserId = user.Id, Provider = "test", MessageId = "old", Request = "old", Reply = "old", CreatedAt = now.AddDays(-31) },
                new() { UserId = user.Id, Provider = "test", MessageId = "recent", Request = "recent", Reply = "recent", CreatedAt = now.AddDays(-29) });
            db.AssistantToolExecutions.Add(new() { UserId = user.Id, Receipt = "old", Name = "record_symptom", CreatedAt = now.AddDays(-31) });
            db.CycleEvents.Add(new() { UserId = user.Id, Type = CycleEventTypes.Symptom, Date = DateOnly.FromDateTime(now.AddDays(-100).DateTime), MetadataJson = "{}" });
            db.DurableWork.AddRange(
                new() { Kind = "inbound", Receipt = "old", CreatedAt = now.AddDays(-8), State = "completed" },
                new() { Kind = "outbound", Receipt = "recent", CreatedAt = now.AddDays(-6), State = "unknown" },
                new() { Kind = "inbound", Receipt = "running", CreatedAt = now.AddDays(-8), State = "running", LeaseUntil = now.AddMinutes(1) });
            db.ConversationCheckpoints.Add(new() { UserId = user.Id, Version = 5, PendingJson = "temporary-health-text", PendingExpiresAt = now.AddMinutes(-1) });
            await db.SaveChangesAsync();
            await new MessagingMaintenance(db, TimeProvider.System).RunAsync();
            db.ChangeTracker.Clear();
            Assert.Equal("recent", (await db.AssistantTurns.SingleAsync()).MessageId);
            Assert.Empty(await db.AssistantToolExecutions.ToListAsync());
            Assert.Single(await db.CycleEvents.ToListAsync());
            Assert.Equal(2, await db.DurableWork.CountAsync());
            var checkpoint = await db.ConversationCheckpoints.SingleAsync();
            Assert.Equal("", checkpoint.PendingJson); Assert.Null(checkpoint.PendingExpiresAt); Assert.Equal(6, checkpoint.Version);
        });
    }

    [PostgresFact]
    public async Task Work_checkpoints_and_tool_results_are_encrypted_in_the_actual_database_and_roundtrip_in_EF()
    {
        PrivacyRuntime.Configure(new() { EncryptionEnabled = true, ActiveKeyId = "test-only",
            EncryptionKey = Convert.ToBase64String(Enumerable.Range(0, 32).Select(x => (byte)x).ToArray()),
            LookupPepper = Convert.ToBase64String(Enumerable.Range(32, 32).Select(x => (byte)x).ToArray()) });
        try
        {
            await DurableWorkTests.WithPostgres(async options =>
            {
                await using var db = new LumaDbContext(options);
                var user = new LumaUser { PhoneNumber = "+5511999991111" }; db.Users.Add(user); await db.SaveChangesAsync();
                db.DurableWork.Add(new() { Kind = "inbound", Receipt = "SMprivate", Payload = "private-work-body" });
                db.ConversationCheckpoints.Add(new() { UserId = user.Id, PendingJson = "private-pending-body" });
                db.AssistantToolExecutions.Add(new() { UserId = user.Id, Receipt = "SMprivate", Name = "record_symptom", OutcomeJson = "private-result-body" });
                await db.SaveChangesAsync();
                var connection = db.Database.GetDbConnection(); await connection.OpenAsync();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT (SELECT \"Payload\" FROM durable_work) || (SELECT \"PendingJson\" FROM conversation_checkpoints) || (SELECT \"OutcomeJson\" FROM assistant_tool_executions)";
                var raw = (string)(await command.ExecuteScalarAsync())!;
                Assert.DoesNotContain("private-", raw); Assert.Contains("A256GCM", raw);
                db.ChangeTracker.Clear();
                Assert.Equal("private-work-body", (await db.DurableWork.SingleAsync()).Payload);
                Assert.Equal("private-pending-body", (await db.ConversationCheckpoints.SingleAsync()).PendingJson);
                Assert.Equal("private-result-body", (await db.AssistantToolExecutions.SingleAsync()).OutcomeJson);
            });
        }
        finally { PrivacyRuntime.Reset(); }
    }
}
