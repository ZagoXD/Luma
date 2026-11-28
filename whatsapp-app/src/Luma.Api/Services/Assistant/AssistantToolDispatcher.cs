using System.Text.Json;

namespace Luma.Api.Services.Assistant;

public sealed class AssistantTool
{
    public required string Name { get; init; }
    public string? Description { get; init; }
    public JsonElement InputSchema { get; init; }
}

public sealed class AssistantToolDispatcher(Func<string, JsonElement, CancellationToken, Task<ToolOutcome>> execute)
{
    public IReadOnlyList<AssistantTool> Tools => LumaToolCatalog.Tools;

    public Task<ToolOutcome> CallAsync(string name, JsonElement arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var error = LumaToolCatalog.Validate(name, arguments);
        return error is null ? execute(name, arguments, ct) : Task.FromResult(new ToolOutcome(false, error));
    }

    public static bool IsWrite(string name) => name.StartsWith("record_", StringComparison.Ordinal)
        || name.StartsWith("update_", StringComparison.Ordinal) || name.StartsWith("complete_", StringComparison.Ordinal)
        || name.StartsWith("disable_", StringComparison.Ordinal)
        || name is "start_pregnancy_mode" or "confirm_pending_intent" or "generate_baby_size_image" or "ask_clarification";
}
