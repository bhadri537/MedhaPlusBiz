using System.Text.Json.Nodes;
using MedhaPlus.Core.Domain;

namespace MedhaPlus.Core.Providers;

public record IncomingMessage(string From, string? FromName, string ProviderMessageId, DateTime Timestamp, string Type, string? Body, string? MediaId);

public record GroupLinkUpdate(string ExternalGroupId, string InviteLink);

public record MetaWebhookBatch(
    IReadOnlyList<StatusUpdate> Statuses,
    IReadOnlyList<IncomingMessage> Messages,
    IReadOnlyList<GroupLinkUpdate> GroupLinks);

/// <summary>Parses Cloud API webhook notifications (messages, statuses and group lifecycle updates).</summary>
public static class MetaWebhookParser
{
    public static MetaWebhookBatch Parse(string json)
    {
        var statuses = new List<StatusUpdate>();
        var messages = new List<IncomingMessage>();
        var links = new List<GroupLinkUpdate>();
        var root = JsonNode.Parse(json);

        foreach (var entry in root?["entry"]?.AsArray() ?? [])
        foreach (var change in entry?["changes"]?.AsArray() ?? [])
        {
            var value = change?["value"];
            if (value is null) continue;

            var names = new Dictionary<string, string>();
            foreach (var c in value["contacts"]?.AsArray() ?? [])
            {
                var waId = c?["wa_id"]?.GetValue<string>();
                var name = c?["profile"]?["name"]?.GetValue<string>();
                if (waId is not null && name is not null) names[waId] = name;
            }

            foreach (var s in value["statuses"]?.AsArray() ?? [])
            {
                var id = s?["id"]?.GetValue<string>();
                var status = s?["status"]?.GetValue<string>() switch
                {
                    "sent" => MessageStatus.Sent,
                    "delivered" => MessageStatus.Delivered,
                    "read" => MessageStatus.Read,
                    "failed" => MessageStatus.Failed,
                    _ => (MessageStatus?)null
                };
                if (id is null || status is null) continue;
                var error = s?["errors"]?[0];
                var errorText = error is null ? null : MetaCloudApiProvider.Explain(int.TryParse(error["code"]?.ToString(), out var code) ? code : 0) ?? $"{error["code"]}: {error["title"] ?? error["message"]}";
                statuses.Add(new StatusUpdate(id, status.Value, FromUnix(s?["timestamp"]), errorText));
            }

            foreach (var m in value["messages"]?.AsArray() ?? [])
            {
                var from = m?["from"]?.GetValue<string>();
                var id = m?["id"]?.GetValue<string>();
                if (from is null || id is null) continue;
                var type = m?["type"]?.GetValue<string>() ?? "text";
                var body = type switch
                {
                    "text" => m?["text"]?["body"]?.GetValue<string>(),
                    "button" => m?["button"]?["text"]?.GetValue<string>(),
                    "interactive" => m?["interactive"]?["button_reply"]?["title"]?.GetValue<string>()
                                     ?? m?["interactive"]?["list_reply"]?["title"]?.GetValue<string>(),
                    _ => m?[type]?["caption"]?.GetValue<string>()
                };
                var mediaId = m?[type]?["id"]?.GetValue<string>();
                messages.Add(new IncomingMessage("+" + from, names.GetValueOrDefault(from), id, FromUnix(m?["timestamp"]), type, body, mediaId));
            }

            // Groups API: group_lifecycle_update carries the invite link after a group is created.
            foreach (var g in value["groups"]?.AsArray() ?? [])
            {
                var gid = g?["group_id"]?.GetValue<string>();
                var link = g?["invite_link"]?.GetValue<string>();
                if (gid is not null && link is not null) links.Add(new GroupLinkUpdate(gid, link));
            }
        }

        return new MetaWebhookBatch(statuses, messages, links);
    }

    private static DateTime FromUnix(JsonNode? node)
    {
        var raw = node?.ToString();
        return long.TryParse(raw, out var secs) ? DateTimeOffset.FromUnixTimeSeconds(secs).UtcDateTime : DateTime.UtcNow;
    }
}
