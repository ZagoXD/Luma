using Luma.Api.Data;
using Luma.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Luma.Api.Services.Assistant;

public sealed class ConversationCommit(LumaDbContext db, LumaUser user, long expectedVersion) : IAsyncDisposable
{
    private IDbContextTransaction? _transaction;
    public bool Started { get; private set; }
    public bool Stale { get; private set; }

    public async Task<bool> BeginAsync(CancellationToken ct = default)
    {
        if (Started) return !Stale;
        Started = true;
        if (db.Database.IsRelational())
        {
            _transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({user.PhoneHash}))", ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE \"Id\" = {user.Id} FOR UPDATE", ct);
        }
        var current = await db.ConversationCheckpoints.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == user.Id, ct);
        var activeUser = await db.Users.AsNoTracking().AnyAsync(x => x.Id == user.Id && x.PhoneHash == user.PhoneHash, ct);
        var accountHash = PrivacyRuntime.LookupHash(user.PhoneNumber, "account.phone");
        var deleted = await db.AccountUsers.AsNoTracking().AnyAsync(x => x.PhoneHash == accountHash && x.DeletionRequestedAt != null, ct);
        Stale = !activeUser || deleted || (current?.Version ?? 0) != expectedVersion;
        return !Stale;
    }

    public async Task CommitAsync(CancellationToken ct = default)
    {
        if (!Started || Stale) throw new InvalidOperationException("Conversation commit was not authorized.");
        var checkpoint = await db.ConversationCheckpoints.SingleOrDefaultAsync(x => x.UserId == user.Id, ct);
        if (checkpoint is null) { checkpoint = new() { UserId = user.Id }; db.ConversationCheckpoints.Add(checkpoint); }
        checkpoint.Version = expectedVersion + 1;
        await db.SaveChangesAsync(ct);
        if (_transaction is not null) await _transaction.CommitAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null) await _transaction.DisposeAsync();
    }
}
