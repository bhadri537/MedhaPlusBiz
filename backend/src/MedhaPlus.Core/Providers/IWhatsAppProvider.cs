using MedhaPlus.Core.Domain;

namespace MedhaPlus.Core.Providers;

public record ProviderCapabilities(
    bool AutomatedSending,
    bool Media,
    bool DeliveryReceipts,
    bool IncomingMessages,
    bool OfficialGroups,
    bool RequiresMetaAccess);

public record OutgoingMessage(
    Guid MessageId,
    string To,
    string Body,
    string? MediaUrl,
    string? MediaType,
    string? TemplateName,
    string? TemplateLanguage,
    IReadOnlyList<string> TemplateParameters,
    bool ToGroup = false);

public record SendResult(
    bool Success,
    string? ProviderMessageId = null,
    string? Error = null,
    bool IsTransient = false,
    bool RequiresManualAction = false,
    string? DeepLink = null)
{
    public static SendResult Ok(string id) => new(true, id);
    public static SendResult Manual(string link) => new(true, RequiresManualAction: true, DeepLink: link);
    public static SendResult Fail(string error, bool transient) => new(false, Error: error, IsTransient: transient);
}

/// <summary>Status change reported by a provider (webhook or simulator).</summary>
public record StatusUpdate(string ProviderMessageId, MessageStatus Status, DateTime Timestamp, string? Error = null);

/// <summary>
/// A WhatsApp delivery channel. Add a new officially supported provider (e.g. a BSP such as Twilio or 360dialog)
/// by implementing this interface and registering it in DI.
/// </summary>
public interface IWhatsAppProvider
{
    string Name { get; }
    string DisplayName { get; }
    bool IsConfigured { get; }
    ProviderCapabilities Capabilities { get; }
    Task<SendResult> SendAsync(OutgoingMessage message, CancellationToken ct);
}

public record CreatedGroup(string ExternalGroupId, string? InviteLink);

/// <summary>Official WhatsApp Groups API (Meta Cloud API, Official Business Accounts only).</summary>
public interface IWhatsAppGroupProvider
{
    bool IsConfigured { get; }
    Task<CreatedGroup> CreateGroupAsync(string subject, string? description, bool approvalRequired, CancellationToken ct);
    Task<string?> GetInviteLinkAsync(string externalGroupId, CancellationToken ct);
    Task<string?> ResetInviteLinkAsync(string externalGroupId, CancellationToken ct);
}

public class ProviderRegistry(IEnumerable<IWhatsAppProvider> providers)
{
    private readonly Dictionary<string, IWhatsAppProvider> _byName =
        providers.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<IWhatsAppProvider> All => _byName.Values;

    public IWhatsAppProvider Get(string name) =>
        _byName.TryGetValue(name, out var p) ? p : throw new ValidationException($"Unknown WhatsApp provider '{name}'. Available: {string.Join(", ", _byName.Keys)}.");

    public IWhatsAppProvider Resolve(string? requested, string fallback)
    {
        var provider = Get(string.IsNullOrWhiteSpace(requested) ? fallback : requested);
        if (!provider.IsConfigured) throw new ValidationException($"Provider '{provider.Name}' is not configured.");
        return provider;
    }
}
