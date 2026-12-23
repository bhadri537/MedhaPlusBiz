using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MedhaPlus.Core.Common;
using MedhaPlus.Core.Domain;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Providers;

/// <summary>
/// Official WhatsApp Business Platform (Meta Cloud API). Requires a Meta app, a WhatsApp Business Account,
/// a registered business phone number and an access token. Business-initiated messages outside the 24-hour
/// customer service window must use an approved template.
/// </summary>
public class MetaCloudApiProvider(HttpClient http, IOptions<MetaOptions> options) : IWhatsAppProvider, IWhatsAppGroupProvider
{
    public const string ProviderName = "meta";
    private readonly MetaOptions _opt = options.Value;

    public string Name => ProviderName;
    public string DisplayName => "WhatsApp Cloud API (Meta, official)";
    public bool IsConfigured => _opt.IsConfigured;
    public ProviderCapabilities Capabilities { get; } = new(true, true, true, true, true, true);

    public async Task<SendResult> SendAsync(OutgoingMessage m, CancellationToken ct)
    {
        EnsureConfigured();
        var payload = BuildPayload(m);
        using var req = new HttpRequestMessage(HttpMethod.Post, Url($"{_opt.PhoneNumberId}/messages"))
        {
            Content = JsonContent.Create(payload)
        };
        req.Headers.Authorization = new("Bearer", _opt.AccessToken);
        try
        {
            using var res = await http.SendAsync(req, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (res.IsSuccessStatusCode)
            {
                var id = JsonNode.Parse(body)?["messages"]?[0]?["id"]?.GetValue<string>();
                return id is null ? SendResult.Fail("Cloud API returned no message id", true) : SendResult.Ok(id);
            }
            var (code, message) = ParseError(body);
            var transient = res.StatusCode == HttpStatusCode.TooManyRequests || (int)res.StatusCode >= 500
                            || code is 130429 or 131016 or 131000 or 133004;
            return SendResult.Fail(Explain(code) ?? $"Cloud API {(int)res.StatusCode} ({code}): {message}", transient);
        }
        catch (HttpRequestException ex)
        {
            return SendResult.Fail("Cloud API unreachable: " + ex.Message, true);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return SendResult.Fail("Cloud API request timed out", true);
        }
    }

    public static JsonObject BuildPayload(OutgoingMessage m)
    {
        var payload = new JsonObject
        {
            ["messaging_product"] = "whatsapp",
            ["recipient_type"] = m.ToGroup ? "group" : "individual",
            ["to"] = m.ToGroup ? m.To : m.To.TrimStart('+'),
        };

        if (!string.IsNullOrWhiteSpace(m.TemplateName))
        {
            var components = new JsonArray();
            if (m.TemplateParameters.Count > 0)
            {
                var parameters = new JsonArray();
                foreach (var p in m.TemplateParameters) parameters.Add(new JsonObject { ["type"] = "text", ["text"] = p });
                components.Add(new JsonObject { ["type"] = "body", ["parameters"] = parameters });
            }
            payload["type"] = "template";
            payload["template"] = new JsonObject
            {
                ["name"] = m.TemplateName,
                ["language"] = new JsonObject { ["code"] = m.TemplateLanguage ?? "en" },
                ["components"] = components,
            };
            return payload;
        }

        var mediaKind = MediaKind(m.MediaType, m.MediaUrl);
        if (mediaKind is not null && !string.IsNullOrWhiteSpace(m.MediaUrl))
        {
            var media = new JsonObject { ["link"] = m.MediaUrl };
            if (!string.IsNullOrWhiteSpace(m.Body)) media["caption"] = m.Body;
            if (mediaKind == "document") media["filename"] = Path.GetFileName(new Uri(m.MediaUrl).LocalPath);
            payload["type"] = mediaKind;
            payload[mediaKind] = media;
            return payload;
        }

        payload["type"] = "text";
        payload["text"] = new JsonObject { ["preview_url"] = true, ["body"] = m.Body };
        return payload;
    }

    /// <summary>Maps a MIME type (or file extension) to the Cloud API media message type.</summary>
    public static string? MediaKind(string? mimeType, string? url)
    {
        var t = mimeType?.ToLowerInvariant() ?? "";
        if (t.StartsWith("image/")) return "image";
        if (t.StartsWith("video/")) return "video";
        if (t.StartsWith("audio/")) return "audio";
        if (t.Length > 0) return "document";
        if (string.IsNullOrWhiteSpace(url)) return null;
        var ext = Path.GetExtension(url).ToLowerInvariant();
        return ext switch
        {
            ".jpg" or ".jpeg" or ".png" or ".webp" => "image",
            ".mp4" or ".3gp" => "video",
            ".mp3" or ".ogg" or ".aac" or ".m4a" => "audio",
            _ => "document"
        };
    }

    public async Task<CreatedGroup> CreateGroupAsync(string subject, string? description, bool approvalRequired, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["messaging_product"] = "whatsapp",
            ["subject"] = subject,
            ["join_approval_mode"] = approvalRequired ? "approval_required" : "auto_approve",
        };
        if (!string.IsNullOrWhiteSpace(description)) body["description"] = description;
        var res = await SendGraphAsync(HttpMethod.Post, $"{_opt.PhoneNumberId}/groups", body, ct);
        var id = res?["id"]?.GetValue<string>() ?? throw new InvalidOperationException("Groups API returned no group id.");
        // The invite link normally arrives in the group_lifecycle_update webhook; try to fetch it right away too.
        string? link = null;
        try { link = await GetInviteLinkAsync(id, ct); } catch (InvalidOperationException) { }
        return new CreatedGroup(id, link);
    }

    public async Task<string?> GetInviteLinkAsync(string externalGroupId, CancellationToken ct) =>
        (await SendGraphAsync(HttpMethod.Get, $"{externalGroupId}/invite_link", null, ct))?["invite_link"]?.GetValue<string>();

    public async Task<string?> ResetInviteLinkAsync(string externalGroupId, CancellationToken ct) =>
        (await SendGraphAsync(HttpMethod.Post, $"{externalGroupId}/invite_link", new JsonObject { ["messaging_product"] = "whatsapp" }, ct))?["invite_link"]?.GetValue<string>();

    /// <summary>Validates the X-Hub-Signature-256 header Meta adds to webhook calls.</summary>
    public static bool VerifySignature(string? appSecret, string rawBody, string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(appSecret)) return true; // verification disabled (local development)
        if (string.IsNullOrWhiteSpace(signatureHeader) || !signatureHeader.StartsWith("sha256=")) return false;
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), Encoding.UTF8.GetBytes(rawBody));
        byte[] actual;
        try { actual = Convert.FromHexString(signatureHeader["sha256=".Length..]); }
        catch (FormatException) { return false; }
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private async Task<JsonNode?> SendGraphAsync(HttpMethod method, string path, JsonObject? body, CancellationToken ct)
    {
        EnsureConfigured();
        using var req = new HttpRequestMessage(method, Url(path));
        if (body is not null) req.Content = JsonContent.Create(body);
        req.Headers.Authorization = new("Bearer", _opt.AccessToken);
        using var res = await http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            var (code, message) = ParseError(text);
            throw new InvalidOperationException($"Meta Graph API {(int)res.StatusCode} ({code}): {message}");
        }
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    private string Url(string path) => $"{_opt.BaseUrl.TrimEnd('/')}/{_opt.ApiVersion}/{path}";

    private void EnsureConfigured()
    {
        if (!IsConfigured) throw new ValidationException("Meta Cloud API is not configured (WhatsApp:Meta:AccessToken and PhoneNumberId).");
    }

    /// <summary>Plain wording for the errors people meet most. Null for the others, which keep Meta's text.</summary>
    public static string? Explain(int code) => code switch
    {
        190 => "The WhatsApp access token has expired or is not valid. Create a new one in Meta and update META_ACCESS_TOKEN (190)",
        131026 => "This number is not on WhatsApp, or it can't receive business messages (131026)",
        131030 => "You are sending from Meta's test number, which only reaches numbers on its allowed list. Connect your own business number in Meta (131030)",
        131047 => "This person has not written to you in the last 24 hours, so WhatsApp only accepts a template approved by Meta (131047)",
        131049 => "WhatsApp limited marketing messages to this person. Try again after a day or more (131049)",
        _ => null,
    };

    private static (int code, string message) ParseError(string body)
    {
        try
        {
            var err = JsonNode.Parse(body)?["error"];
            return (err?["code"]?.GetValue<int>() ?? 0, err?["message"]?.GetValue<string>() ?? body);
        }
        catch (JsonException)
        {
            return (0, body.Length > 300 ? body[..300] : body);
        }
    }
}
