namespace Luma.Api.Services.Assistant;

public sealed record ConversationContinuation(string MessageId, string Request, string Question, DateOnly ReferenceDate, DateTimeOffset ExpiresAt)
{
    public bool CanContinue(string message, DateTimeOffset now)
    {
        if (now >= ExpiresAt || message.Length > 160) return false;
        var value = message.Trim();
        return value.EndsWith('*') || value.StartsWith("quis dizer", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("corrigindo", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("na verdade", StringComparison.OrdinalIgnoreCase)
            || System.Text.RegularExpressions.Regex.IsMatch(value,
                @"^(?:sim|não|nao|hoje|ontem|anteontem|antes de ontem|\d{1,2}(?:[/:-]\d{1,2})?(?:/\d{4})?)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }
}
