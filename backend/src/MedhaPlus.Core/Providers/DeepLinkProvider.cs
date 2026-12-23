namespace MedhaPlus.Core.Providers;

/// <summary>
/// User-controlled "click to chat" workflow. Nothing is sent automatically: the app prepares a personalised
/// https://wa.me link per recipient, the user opens it in WhatsApp, presses send, and marks it as sent.
/// Works with any personal WhatsApp account and needs no Meta API access.
/// </summary>
public class DeepLinkProvider : IWhatsAppProvider
{
    public const string ProviderName = "deeplink";
    public string Name => ProviderName;
    public string DisplayName => "WhatsApp click-to-chat (manual, any account)";
    public bool IsConfigured => true;
    public ProviderCapabilities Capabilities { get; } = new(false, false, false, false, false, false);

    public Task<SendResult> SendAsync(OutgoingMessage message, CancellationToken ct) =>
        Task.FromResult(SendResult.Manual(BuildLink(message.To, message.Body, message.MediaUrl)));

    public static string BuildLink(string phoneE164, string text, string? mediaUrl = null)
    {
        var digits = new string(phoneE164.Where(char.IsDigit).ToArray());
        // wa.me cannot carry attachments; include the media link in the text so the recipient can open it.
        // A picture on this computer's own address can't be opened by anyone else. The user pastes it into WhatsApp instead.
        var localPicture = Uri.TryCreate(mediaUrl, UriKind.Absolute, out var uri) && uri.IsLoopback && MetaCloudApiProvider.MediaKind(null, mediaUrl) == "image";
        var body = string.IsNullOrWhiteSpace(mediaUrl) || localPicture ? text : $"{text}\n{mediaUrl}".TrimStart();
        return $"https://wa.me/{digits}?text={Uri.EscapeDataString(body)}";
    }
}
