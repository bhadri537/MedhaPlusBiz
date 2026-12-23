using System.Text.Json;

namespace MedhaPlus.Core.Recruitment;

/// <summary>Reads bounce reports from Brevo (one object per call) and SendGrid (an array). Other events are ignored.</summary>
public static class EmailEventParser
{
    public static List<EmailEvent> Parse(JsonElement body)
    {
        var items = body.ValueKind switch
        {
            JsonValueKind.Array => body.EnumerateArray().ToList(),
            JsonValueKind.Object => [body],
            _ => [],
        };
        var result = new List<EmailEvent>();
        foreach (var item in items.Where(i => i.ValueKind == JsonValueKind.Object))
        {
            var reason = Text(item, "reason") ?? Text(item, "response");
            var kind = Text(item, "event")?.ToLowerInvariant() switch
            {
                "hard_bounce" or "invalid_email" => "hard",
                // SendGrid reports temporary refusals as a bounce of type "blocked".
                "bounce" => Text(item, "type") == "blocked" ? "soft" : "hard",
                "dropped" => reason is not null && (reason.Contains("invalid", StringComparison.OrdinalIgnoreCase) || reason.Contains("bounced", StringComparison.OrdinalIgnoreCase)) ? "hard" : "soft",
                "soft_bounce" or "blocked" or "error" => "soft",
                "spam" or "complaint" or "spamreport" => "complaint",
                "unsubscribed" or "unsubscribe" or "group_unsubscribe" => "optout",
                _ => null,
            };
            if (kind is not null) result.Add(new EmailEvent(kind, Text(item, "email"), (Text(item, "message-id") ?? Text(item, "smtp-id"))?.Trim('<', '>', ' '), reason));
        }
        return result;
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
