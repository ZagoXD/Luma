using System.Text.Json;
using Luma.Api.Services.Assistant;

namespace Luma.Tests;

public sealed class ToolDispatchTests
{
    [Theory]
    [InlineData("yes")]
    [InlineData("no")]
    [InlineData("unknown")]
    [InlineData("prefer_not_say")]
    public void Explicit_protection_preserves_the_schema_enum_including_unknown_and_non_disclosure(string protection)
    {
        Assert.Null(LumaToolCatalog.Validate("record_sexual_activity", JsonSerializer.SerializeToElement(new { date = "2026-11-28", @protected = protection })));
        Assert.NotNull(LumaToolCatalog.Validate("record_sexual_activity", JsonSerializer.SerializeToElement(new { date = "2026-11-28", @protected = true })));
    }

    [Fact]
    public async Task Dispatcher_rejects_unknown_tools_and_identity_injection_before_execution()
    {
        var calls = 0;
        var dispatcher = new AssistantToolDispatcher((_, _, _) =>
        {
            calls++;
            return Task.FromResult(new ToolOutcome(true, "ok"));
        });
        Assert.False((await dispatcher.CallAsync("delete_everything", JsonSerializer.SerializeToElement(new { }), default)).Success);
        Assert.False((await dispatcher.CallAsync("record_period_start", JsonSerializer.SerializeToElement(new { date = "2026-11-28", user_id = Guid.NewGuid() }), default)).Success);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Dispatcher_exposes_catalog_and_calls_bound_service()
    {
        var dispatcher = new AssistantToolDispatcher((name, _, _) => Task.FromResult(new ToolOutcome(true, name)));
        Assert.Contains(dispatcher.Tools, x => x.Name == "get_usage_summary");
        Assert.Equal("get_usage_summary", (await dispatcher.CallAsync("get_usage_summary", JsonSerializer.SerializeToElement(new { }), default)).Message);
    }

    [Fact]
    public void Continuation_is_bounded_and_preserves_original_reference_date()
    {
        var original = new DateTimeOffset(2026, 11, 28, 23, 59, 0, TimeSpan.Zero);
        var pending = new ConversationContinuation("msg-1", "marque que menstirue hoje", "Pode esclarecer?", new(2026, 11, 28), original.AddHours(24));
        Assert.Equal(new DateOnly(2026, 11, 28), pending.ReferenceDate);
        Assert.True(pending.CanContinue("menstruei**", original.AddMinutes(2)));
        Assert.False(pending.CanContinue("menstruei**", original.AddDays(2)));
        Assert.False(pending.CanContinue("quando vem minha próxima menstruação?", original));
    }
}
