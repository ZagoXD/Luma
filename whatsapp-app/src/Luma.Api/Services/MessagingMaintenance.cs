using Luma.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Luma.Api.Services;

public sealed class MessagingMaintenance(LumaDbContext db, TimeProvider clock)
{
    public async Task RunAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var cutoff = now.AddDays(-7);
        await db.DurableWork.Where(x => x.CreatedAt < cutoff && x.State != "running").ExecuteDeleteAsync(ct);
        var historyCutoff = now.AddDays(-30);
        await db.AssistantToolExecutions.Where(x => x.CreatedAt < historyCutoff).ExecuteDeleteAsync(ct);
        await db.AssistantTurns.Where(x => x.CreatedAt < historyCutoff).ExecuteDeleteAsync(ct);
        await db.ConversationCheckpoints.Where(x => x.PendingExpiresAt < now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.PendingJson, "")
                .SetProperty(x => x.PendingExpiresAt, (DateTimeOffset?)null).SetProperty(x => x.Version, x => x.Version + 1), ct);
    }
}
