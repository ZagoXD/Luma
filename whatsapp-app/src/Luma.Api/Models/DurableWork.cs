namespace Luma.Api.Models;

public sealed class DurableWork
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public long Position { get; set; }
    public string Kind { get; set; } = "";
    public string Receipt { get; set; } = "";
    public string ConversationKey { get; set; } = "";
    public string Payload { get; set; } = "";
    public string State { get; set; } = "pending";
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset AvailableAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LeaseUntil { get; set; }
    public Guid? LeaseToken { get; set; }
    public string? ProviderSid { get; set; }
    public string? ErrorCode { get; set; }
}

public sealed class ConversationCheckpoint
{
    public Guid UserId { get; set; }
    public long Version { get; set; }
    public string PendingJson { get; set; } = "";
    public DateTimeOffset? PendingExpiresAt { get; set; }
}

public sealed class AssistantToolExecution
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Receipt { get; set; } = "";
    public int Sequence { get; set; }
    public string Name { get; set; } = "";
    public string OutcomeJson { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
