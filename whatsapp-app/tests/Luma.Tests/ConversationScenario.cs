using System.Text.Json;
using Luma.Api.Data;
using Luma.Api.Models;
using Luma.Api.Services;
using Luma.Api.Services.Assistant;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Luma.Tests;

internal sealed class ConversationScenario
{
    public DbContextOptions<LumaDbContext> Options { get; }
    public ScenarioClock Clock { get; } = new();
    public ScenarioModel Model { get; } = new();
    public UsageOptions Limits { get; } = new();
    public Guid UserId { get; private set; }
    public Guid AccountId { get; private set; }
    public string Phone { get; } = "+5511999991111";
    public bool RequireSubscription { get; set; } = true;
    private int _sequence;

    public ConversationScenario(DbContextOptions<LumaDbContext>? options = null)
        => Options = options ?? new DbContextOptionsBuilder<LumaDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    public async Task SeedAsync(string step = OnboardingSteps.Completed, string plan = "essencial")
    {
        await using var db = new LumaDbContext(Options);
        var user = new LumaUser { PhoneNumber = Phone, DisplayName = "Nay", OnboardingStep = step,
            ConsentAcceptedAt = step == OnboardingSteps.AwaitingConsent ? null : Clock.UtcNow, IsAdultConfirmed = true, Preference = new() };
        var account = new AccountUser { PhoneNumber = Phone, Email = "scenario@example.invalid", FullName = "Synthetic User", Cpf = "52998224725" };
        UserId = user.Id; AccountId = account.Id;
        db.AddRange(user, account);
        db.AccountSubscriptions.Add(new() { AccountUserId = account.Id, PhoneNumber = Phone, PlanCode = plan,
            Status = SubscriptionStatuses.Active, CurrentPeriodEndsAt = DateTimeOffset.UtcNow.AddYears(1) });
        await db.SaveChangesAsync();
    }

    public async Task<ConversationResult> SendAsync(string message, string? receipt = null, string provider = "scenario")
    {
        await using var db = new LumaDbContext(Options);
        var usage = new UsageLedger(Options, Microsoft.Extensions.Options.Options.Create(Limits), Clock);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Luma:RequireActiveSubscription"] = RequireSubscription.ToString(), ["Luma:WebBaseUrl"] = "https://synthetic.example.invalid" }).Build();
        var service = new ConversationService(db, config, null!, null!, new NullLumaToolAgent(), new PassthroughLumaResponseGenerator(), Clock,
            NullLogger<ConversationService>.Instance,
            assistant: new AssistantOrchestrator(Model, Microsoft.Extensions.Options.Options.Create(new AssistantOptions { Enabled = true }), NullLogger<AssistantOrchestrator>.Instance),
            usage: usage, usageContext: new());
        return await service.HandleIncomingMessageRichAsync(new(provider, Phone, message, receipt ?? "message-" + ++_sequence));
    }

    public async Task ChangeAsync(Func<LumaDbContext, Task> action)
    { await using var db = new LumaDbContext(Options); await action(db); await db.SaveChangesAsync(); }

    public sealed class ScenarioClock : TimeProvider, IDateProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 28, 15, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    public sealed class ScenarioModel : IAssistantModel
    {
        private readonly Queue<AssistantModelTurn> _script = new();
        public List<JsonElement> Inputs { get; } = [];
        public Func<Task>? BeforeReply { get; set; }
        public int Calls => Inputs.Count;
        public void Tool(string name, object args) => _script.Enqueue(new(null, [JsonSerializer.SerializeToElement(new {
            type = "function_call", name, call_id = Guid.NewGuid().ToString(), arguments = JsonSerializer.Serialize(args) })]));
        public void Text(string text) => _script.Enqueue(new(text, []));
        public async Task<AssistantModelTurn> CompleteAsync(IReadOnlyList<object> input, IReadOnlyList<AssistantTool> tools, bool requireTool, CancellationToken ct)
        {
            Inputs.Add(JsonSerializer.SerializeToElement(input));
            if (BeforeReply is not null) await BeforeReply();
            if (_script.Count == 0) throw new InvalidOperationException("Scenario unexpectedly requested another model turn.");
            return _script.Dequeue();
        }
    }
}
