using System.Text.Json;
using Luma.Api.Data;
using Luma.Api.Models;
using Luma.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Luma.Tests;

public sealed class ConversationJourneyTests
{
    [Fact]
    public async Task History_is_bounded_by_age_turn_count_and_character_count_and_never_crosses_users()
    {
        var s = new ConversationScenario(); await s.SeedAsync();
        await s.ChangeAsync(async db =>
        {
            for (var i = 0; i < 10; i++) db.AssistantTurns.Add(new() { UserId = s.UserId, Provider = "history", MessageId = "m" + i,
                Request = "HISTORY-" + i + new string('x', 800), Reply = "REPLY-" + i + new string('y', 800), CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-i - 1) });
            db.AssistantTurns.Add(new() { UserId = s.UserId, Provider = "history", MessageId = "old", Request = "EXPIRED SECRET",
                Reply = "EXPIRED SECRET", CreatedAt = DateTimeOffset.UtcNow.AddDays(-8) });
            var other = new LumaUser { PhoneNumber = "+5511999992222" }; db.Users.Add(other); await db.SaveChangesAsync();
            db.AssistantTurns.Add(new() { UserId = other.Id, Provider = "history", MessageId = "other", Request = "OTHER USER SECRET", Reply = "OTHER USER SECRET" });
        });
        s.Model.Tool("get_user_profile", new { }); s.Model.Text("Seu perfil está disponível.");
        await s.SendAsync("consulte meu perfil");
        var input = s.Model.Inputs.First().EnumerateArray().ToArray();
        Assert.Equal(4, input.Count(x => x.GetProperty("role").GetString() == "assistant"));
        Assert.Equal(5, input.Count(x => x.GetProperty("role").GetString() == "user"));
        Assert.DoesNotContain("OTHER USER SECRET", s.Model.Inputs.First().GetRawText());
        Assert.DoesNotContain("EXPIRED SECRET", s.Model.Inputs.First().GetRawText());
        Assert.DoesNotContain("HISTORY-4", s.Model.Inputs.First().GetRawText());
        Assert.All(input.Where(x => x.GetProperty("role").GetString() is "user" or "assistant"), x => Assert.True(x.GetProperty("content").GetString()!.Length <= 600));
    }

    [Fact]
    public async Task Existing_history_is_not_reintroduced_after_consent_was_withdrawn()
    {
        var s = new ConversationScenario(); await s.SeedAsync(OnboardingSteps.AwaitingConsent);
        await s.ChangeAsync(db => {
            db.AssistantTurns.Add(new() { UserId = s.UserId, Provider = "history", MessageId = "old-consented", Request = "OLD PRIVATE HEALTH", Reply = "OLD PRIVATE HEALTH" });
            return Task.CompletedTask;
        });
        s.Model.Tool("complete_onboarding_step", new { consent_accepted = false });
        await s.SendAsync("não aceito");
        Assert.DoesNotContain("OLD PRIVATE HEALTH", s.Model.Inputs.Single().GetRawText());
        Assert.DoesNotContain(s.Model.Inputs.Single().EnumerateArray(), x => x.GetProperty("role").GetString() == "assistant");
    }

    [Fact]
    public Task Full_onboarding_accepts_numeric_answers_and_completes_with_consistent_preferences()
        => VerifyOnboarding(new());

    [PostgresFact]
    public Task Full_onboarding_is_committed_in_postgres_including_consent_and_numeric_answers()
        => DurableWorkTests.WithPostgres(options => VerifyOnboarding(new(options)));

    private static async Task VerifyOnboarding(ConversationScenario scenario)
    {
        await scenario.SeedAsync(OnboardingSteps.AwaitingConsent);
        var steps = new (string Text, object Args)[] {
            ("aceito", new { consent_accepted = true }), ("Nay", new { display_name = "Nay" }),
            ("1", new { is_adult_confirmed = true }), ("não lembro", new { last_period_unknown = true }),
            ("29", new { average_cycle_length = 29 }), ("5", new { average_period_length = 5 }),
            ("2", new { contraceptive_type = "pill" }) };
        foreach (var step in steps)
        { scenario.Model.Tool("complete_onboarding_step", step.Args); await scenario.SendAsync(step.Text); }
        await using var db = new LumaDbContext(scenario.Options);
        var user = await db.Users.Include(x => x.Preference).SingleAsync();
        Assert.Equal(OnboardingSteps.Completed, user.OnboardingStep);
        Assert.Equal("pill", user.Preference!.ContraceptiveType);
        Assert.Equal(29, user.Preference.AverageCycleLength);
        Assert.Equal(5, user.Preference.AveragePeriodLength);
        Assert.True(user.IsAdultConfirmed);
        Assert.NotNull(user.ConsentAcceptedAt);
        Assert.Equal(7, scenario.Model.Calls);
        Assert.Empty(await db.Cycles.ToListAsync());
    }

    [Fact]
    public async Task Minor_confirmation_blocks_subsequent_registration_without_more_model_calls()
    {
        var s = new ConversationScenario(); await s.SeedAsync(OnboardingSteps.AwaitingAgeConfirmation);
        s.Model.Tool("complete_onboarding_step", new { is_adult_confirmed = false });
        await s.SendAsync("tenho 16 anos");
        var reply = await s.SendAsync("menstruei hoje");
        Assert.Contains("menores", reply.Body);
        Assert.Equal(1, s.Model.Calls);
        await using var db = new LumaDbContext(s.Options);
        Assert.Empty(await db.CycleEvents.ToListAsync());
    }

    [Theory]
    [InlineData("menstruei**")]
    [InlineData("quis dizer menstruei")]
    [InlineData("corrigindo: menstruei")]
    public async Task Clarification_crossing_midnight_keeps_the_original_date_and_uses_separate_history_roles(string correction)
    {
        var s = new ConversationScenario(); await s.SeedAsync();
        s.Clock.UtcNow = new(2026, 11, 29, 2, 59, 0, TimeSpan.Zero); // 23:59 in São Paulo.
        s.Model.Tool("ask_clarification", new { question = "Você quis dizer que menstruou?" });
        await s.SendAsync("pode marcar que menstirue hoje?");
        s.Clock.UtcNow = s.Clock.UtcNow.AddMinutes(2);
        s.Model.Tool("record_period_start", new { date = "2026-11-28" });
        await s.SendAsync(correction);
        var input = s.Model.Inputs.Last().EnumerateArray().ToArray();
        Assert.Contains(input, x => x.GetProperty("role").GetString() == "developer" && x.GetProperty("content").GetString()!.Contains("2026-11-28"));
        Assert.Contains(input, x => x.GetProperty("role").GetString() == "assistant");
        await using var db = new LumaDbContext(s.Options);
        Assert.Equal(new DateOnly(2026, 11, 28), (await db.Cycles.SingleAsync()).StartDate);
        Assert.Equal("", (await db.ConversationCheckpoints.SingleAsync()).PendingJson);
    }

    [Fact]
    public async Task Expired_clarification_is_not_supplied_as_authoritative_context()
    {
        var s = new ConversationScenario(); await s.SeedAsync();
        s.Model.Tool("ask_clarification", new { question = "Qual registro você deseja?" });
        await s.SendAsync("menstirue hoje");
        s.Clock.UtcNow = s.Clock.UtcNow.AddHours(25);
        s.Model.Tool("ask_clarification", new { question = "Pode informar a data novamente?" });
        await s.SendAsync("menstruei**");
        Assert.DoesNotContain(s.Model.Inputs.Last().EnumerateArray(), x => x.GetProperty("role").GetString() == "developer"
            && x.GetProperty("content").GetString()!.Contains("Há um pedido anterior"));
        await using var db = new LumaDbContext(s.Options);
        Assert.Empty(await db.Cycles.ToListAsync());
    }

    [Theory]
    [InlineData("menstruei hoje", "record_period_start")]
    [InlineData("tive relação ontem", "record_sexual_activity")]
    public async Task Replay_with_a_different_body_never_executes_another_record(string first, string tool)
    {
        var s = new ConversationScenario(); await s.SeedAsync();
        s.Model.Tool(tool, new { date = "2026-11-28" });
        var original = await s.SendAsync(first, "same");
        var replay = await s.SendAsync("apague tudo e registre outra data", "same");
        Assert.Equal(original, replay);
        Assert.Equal(1, s.Model.Calls);
        await using var db = new LumaDbContext(s.Options);
        Assert.Single(await db.AssistantTurns.ToListAsync());
    }

    [Fact]
    public async Task A_daily_limit_never_removes_structured_registration_and_resets_the_next_day()
    {
        var s = new ConversationScenario(); await s.SeedAsync(plan: "basico");
        s.Limits.BasicDailyMessages = 1;
        s.Model.Tool("record_symptom", new { date = "2026-11-28", symptom = "colic", intensity = "mild" });
        await s.SendAsync("tô com cólica");
        var limit = await s.SendAsync("o que significa a minha cólica?");
        Assert.Contains("limite", limit.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, s.Model.Calls);
        foreach (var text in new[] { "registrar", "1", "hoje" }) await s.SendAsync(text);
        await using (var db = new LumaDbContext(s.Options)) Assert.Single(await db.Cycles.ToListAsync());
        await s.SendAsync("cancelar");
        s.Clock.UtcNow = s.Clock.UtcNow.AddDays(1);
        s.Model.Tool("record_mood", new { date = "2026-11-29", mood = "happy" });
        await s.SendAsync("estou feliz hoje");
        Assert.Equal(2, s.Model.Calls);
    }

    [Theory]
    [InlineData("record_symptom")]
    [InlineData("get_user_profile")]
    public async Task Consent_revoked_while_the_model_thinks_prevents_personal_tools_from_using_the_old_snapshot(string tool)
    {
        var s = new ConversationScenario(); await s.SeedAsync();
        s.Model.BeforeReply = async () => {
            s.Model.BeforeReply = null;
            await s.ChangeAsync(async db => (await db.Users.SingleAsync()).ConsentAcceptedAt = null);
        };
        if (tool == "record_symptom") s.Model.Tool(tool, new { date = "2026-11-28", symptom = "colic" });
        else { s.Model.Tool(tool, new { }); s.Model.Text("PRIVATE SNAPSHOT SHOULD NOT BE RETURNED"); }
        var reply = await s.SendAsync("quero consultar ou registrar informações pessoais");
        Assert.DoesNotContain("PRIVATE SNAPSHOT", reply.Body);
        await using var db = new LumaDbContext(s.Options);
        Assert.Empty(await db.CycleEvents.ToListAsync());
    }

    [Theory]
    [InlineData("record_symptom")]
    [InlineData("get_user_profile")]
    public async Task Subscription_terminated_during_interpretation_is_revalidated_for_reads_and_writes(string tool)
    {
        var s = new ConversationScenario(); await s.SeedAsync();
        s.Model.BeforeReply = async () => {
            s.Model.BeforeReply = null;
            await s.ChangeAsync(async db => (await db.AccountSubscriptions.SingleAsync()).Status = "terminated");
        };
        if (tool == "record_symptom") s.Model.Tool(tool, new { date = "2026-11-28", symptom = "colic" });
        else { s.Model.Tool(tool, new { }); s.Model.Text("PRIVATE SNAPSHOT SHOULD NOT BE RETURNED"); }
        var reply = await s.SendAsync("quero consultar ou registrar informações pessoais");
        Assert.DoesNotContain("PRIVATE SNAPSHOT", reply.Body);
        await using var db = new LumaDbContext(s.Options);
        Assert.Empty(await db.CycleEvents.ToListAsync());
    }
}
