using System.Text.Json;
using Tool = Luma.Api.Services.Assistant.AssistantTool;

namespace Luma.Api.Services.Assistant;

public static class AssistantToolSelection
{
    public static IReadOnlyList<Tool> ForMessage(string message, IReadOnlyList<Tool> tools)
    {
        var text = MessageText.Normalize(message).Trim();
        var informational = System.Text.RegularExpressions.Regex.IsMatch(text,
            @"^(como funciona|como sao|o que e\b|o que significa|me explique|explique\b|qual e a diferenca)");
        var asksForAction = ExplicitRecordIntents.Detect(message).Count > 0
            || System.Text.RegularExpressions.Regex.IsMatch(text,
                @"\b(registre|registrar|marque|marcar|anote|anotar|salve|salvar|ative|ativar|desative|desativar|altere|alterar|atualize|atualizar|corrija|corrigir|cancele|cancelar)\b");
        return informational && !asksForAction
            ? tools.Where(x => !AssistantToolDispatcher.IsWrite(x.Name) || x.Name == "ask_clarification").ToArray()
            : tools;
    }

    public static IReadOnlyList<Tool> ForContext(string context, IReadOnlyList<Tool> tools)
    {
        try
        {
            using var json = JsonDocument.Parse(context);
            if (!json.RootElement.TryGetProperty("stage", out var stage)) return tools;
            if (stage.GetString() == "completed")
                return tools.Where(x => x.Name is not ("get_onboarding_state" or "complete_onboarding_step")).ToArray();
            // Keep out-of-order registration available; omit unrelated personal queries during onboarding.
            return tools.Where(x => x.Name.StartsWith("record_", StringComparison.Ordinal)
                || x.Name is "complete_onboarding_step" or "get_onboarding_state" or "get_user_profile"
                or "get_plan_catalog" or "get_usage_summary" or "start_pregnancy_mode" or "search_luma_knowledge_base" or "medical_guardrail"
                or "ask_clarification" or "out_of_scope").ToArray();
        }
        catch (JsonException) { return tools; }
    }
}
