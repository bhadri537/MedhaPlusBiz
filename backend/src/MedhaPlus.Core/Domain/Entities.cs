namespace MedhaPlus.Core.Domain;

public static class Roles
{
    public const string Admin = "Admin";
    public const string Operator = "Operator";
    public const string Viewer = "Viewer";
    public static readonly string[] All = [Admin, Operator, Viewer];
}

public enum MessageStatus
{
    /// <summary>Created as part of a campaign draft, waiting for approval.</summary>
    Pending,
    Queued,
    Sending,
    Sent,
    Delivered,
    Read,
    Failed,
    /// <summary>Not sent because of opt-out, missing consent, duplicate or invalid data.</summary>
    Skipped,
    /// <summary>User-controlled deep-link workflow: waiting for the user to send it from WhatsApp.</summary>
    AwaitingManualSend,
    Cancelled
}

public enum CampaignStatus { Draft, Approved, Running, Completed, Cancelled }

public enum GroupType
{
    /// <summary>Group managed by this application: a message is delivered individually to each member.</summary>
    AppManaged,
    /// <summary>A real WhatsApp group created through the official Meta Groups API (invite-link based).</summary>
    WhatsAppGroup
}

public enum ContactStatus
{
    /// <summary>Uploaded or changed, and not yet checked by an admin.</summary>
    InReview,
    Verified
}

public enum InviteStatus { None, Invited, Joined, Declined }

public enum DeliveryStatus { Pending, Delivered, Failed }

public class AppUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = Roles.Operator;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class ApiKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    /// <summary>Public, non-secret part of the key used for lookup.</summary>
    public string Prefix { get; set; } = "";
    public string KeyHash { get; set; } = "";
    public string Role { get; set; } = Roles.Operator;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public long UsageCount { get; set; }
}

public class ApiUsage
{
    public long Id { get; set; }
    public DateOnly Day { get; set; }
    /// <summary>Caller identity: "key:{id}" or "user:{id}".</summary>
    public string Caller { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public long Count { get; set; }
}

public class Contact
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    /// <summary>E.164 phone number. Encrypted at rest.</summary>
    public string Phone { get; set; } = "";
    /// <summary>Keyed hash of the phone number, used for uniqueness and opt-out lookups.</summary>
    public string PhoneHash { get; set; } = "";
    /// <summary>Encrypted at rest.</summary>
    public string? Email { get; set; }
    /// <summary>Keyed hash of the email address, so that two contacts cannot share one.</summary>
    public string? EmailHash { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? Pincode { get; set; }
    /// <summary>Encrypted at rest.</summary>
    public string? Address { get; set; }
    /// <summary>"Class 1" to "Class 12".</summary>
    public string? SchoolClass { get; set; }
    /// <summary>Degree or course, e.g. B.Com.</summary>
    public string? DegreeClass { get; set; }
    public string? Subject { get; set; }
    /// <summary>Encrypted at rest.</summary>
    public string? FatherName { get; set; }
    /// <summary>yyyy-MM-dd. Encrypted at rest.</summary>
    public string? DateOfBirth { get; set; }
    public string? Gender { get; set; }
    public ContactStatus Status { get; set; } = ContactStatus.InReview;
    public DateTime? VerifiedAt { get; set; }
    public string? VerifiedBy { get; set; }
    /// <summary>Null when the phone number passed the last check.</summary>
    public string? PhoneIssue { get; set; }
    public string? EmailIssue { get; set; }
    /// <summary>When the phone number and email were last checked.</summary>
    public DateTime? CheckedAt { get; set; }
    public Dictionary<string, string> Attributes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Tags { get; set; } = [];
    public bool ConsentGiven { get; set; }
    public string? ConsentSource { get; set; }
    public DateTime? ConsentAt { get; set; }
    public DateTime? OptedOutAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public List<GroupMember> Memberships { get; set; } = [];
}

public class ContactGroup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public GroupType Type { get; set; } = GroupType.AppManaged;
    /// <summary>Group id returned by the Meta Groups API (WhatsAppGroup type only).</summary>
    public string? ExternalGroupId { get; set; }
    public string? InviteLink { get; set; }
    public bool JoinApprovalRequired { get; set; }
    /// <summary>Set on groups that the app creates from city, school class and degree, e.g. "mail:city:guntur". Null for groups that people create.</summary>
    public string? AutoRule { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<GroupMember> Members { get; set; } = [];
}

public class GroupMember
{
    public Guid GroupId { get; set; }
    public ContactGroup? Group { get; set; }
    public Guid ContactId { get; set; }
    public Contact? Contact { get; set; }
    public InviteStatus InviteStatus { get; set; } = InviteStatus.None;
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}

public class MessageTemplate
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Body { get; set; } = "";
    /// <summary>Email templates are used for tutor recruitment and for email campaigns.</summary>
    public RecruitmentChannel Channel { get; set; } = RecruitmentChannel.WhatsApp;
    /// <summary>Email templates only.</summary>
    public string? Subject { get; set; }
    public string? Category { get; set; }
    public string? MediaUrl { get; set; }
    public string? MediaType { get; set; }
    /// <summary>Name of a Meta-approved template (Cloud API only). When set, the Cloud API sends this template.</summary>
    public string? ProviderTemplateName { get; set; }
    public string Language { get; set; } = "en";
    /// <summary>Placeholder names mapped in order to the approved template's {{1}}, {{2}}... parameters.</summary>
    public List<string> ProviderTemplateParams { get; set; } = [];
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Where a person is listed in an email. People in To and Cc see each other's addresses; people in Bcc are hidden.</summary>
public enum MailField { To, Cc, Bcc }

public class Campaign
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Body { get; set; } = "";
    /// <summary>Email campaigns only.</summary>
    public string? Subject { get; set; }
    /// <summary>Formatted text of an email campaign, already cleaned. Body holds the same text without formatting.</summary>
    public string? BodyHtml { get; set; }
    public Guid? TemplateId { get; set; }
    public string? MediaUrl { get; set; }
    public string? MediaType { get; set; }
    public string Provider { get; set; } = "";
    public CampaignStatus Status { get; set; } = CampaignStatus.Draft;
    public int BatchSize { get; set; } = 50;
    public int BatchDelaySeconds { get; set; } = 60;
    public DateTime? ScheduledAt { get; set; }
    public List<Guid> GroupIds { get; set; } = [];
    public string? CreatedBy { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ApprovedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public List<OutboundMessage> Messages { get; set; } = [];
}

public class OutboundMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? CampaignId { get; set; }
    public Campaign? Campaign { get; set; }
    /// <summary>Null for WhatsApp groups and for email addresses that were typed in.</summary>
    public Guid? ContactId { get; set; }
    public Guid? GroupId { get; set; }
    public string RecipientName { get; set; } = "";
    /// <summary>E.164 phone, email address, or Meta group id for WhatsApp groups. Encrypted at rest.</summary>
    public string Recipient { get; set; } = "";
    /// <summary>Email only.</summary>
    public MailField? MailField { get; set; }
    /// <summary>Email only. Messages of a campaign with the same number go out together as one email.</summary>
    public int? MailBatch { get; set; }
    public string Body { get; set; } = "";
    public string? MediaUrl { get; set; }
    public string? MediaType { get; set; }
    public string? ProviderTemplateName { get; set; }
    public string? TemplateLanguage { get; set; }
    public List<string> TemplateParameters { get; set; } = [];
    public string Provider { get; set; } = "";
    public MessageStatus Status { get; set; } = MessageStatus.Pending;
    public string? StatusReason { get; set; }
    public string? ProviderMessageId { get; set; }
    public string? DeepLink { get; set; }
    public string DedupeHash { get; set; } = "";
    public int Attempts { get; set; }
    public DateTime? NextAttemptAt { get; set; }
    /// <summary>When a worker claimed the message (Sending state).</summary>
    public DateTime? LockedAt { get; set; }
    public string Source { get; set; } = "ui";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SentAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public DateTime? ReadAt { get; set; }
    public DateTime? FailedAt { get; set; }
}

public class InboundMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Sender phone. Encrypted at rest.</summary>
    public string From { get; set; } = "";
    public string? FromName { get; set; }
    public Guid? ContactId { get; set; }
    public string? Body { get; set; }
    public string MessageType { get; set; } = "text";
    public string? MediaId { get; set; }
    public string Provider { get; set; } = "";
    public string? ProviderMessageId { get; set; }
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
}

public class WhatsAppChannel
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? Url { get; set; }
    public bool IsMonitored { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastImportedAt { get; set; }
}

public class ChannelMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ChannelId { get; set; }
    public WhatsAppChannel? Channel { get; set; }
    public DateTime PostedAt { get; set; }
    public string? Author { get; set; }
    public string Text { get; set; } = "";
    public List<string> Links { get; set; } = [];
    public List<string> Images { get; set; } = [];
    public List<string> Attachments { get; set; } = [];
    public string Category { get; set; } = "General";
    public string ContentHash { get; set; } = "";
    public string Source { get; set; } = "import";
    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;
}

public class ExportSchedule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    /// <summary>channel-messages | outbound-messages | inbound-messages | contacts</summary>
    public string Dataset { get; set; } = "channel-messages";
    public string Format { get; set; } = "csv";
    public Guid? ChannelId { get; set; }
    public string? Keyword { get; set; }
    public string? Category { get; set; }
    public int IntervalHours { get; set; } = 24;
    public bool Enabled { get; set; } = true;
    public DateTime? LastRunAt { get; set; }
    public DateTime NextRunAt { get; set; } = DateTime.UtcNow;
    public string? LastFile { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class WebhookSubscription
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Url { get; set; } = "";
    /// <summary>Signing secret. Encrypted at rest.</summary>
    public string Secret { get; set; } = "";
    public List<string> Events { get; set; } = [];
    public bool Active { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class WebhookDelivery
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SubscriptionId { get; set; }
    public string Event { get; set; } = "";
    public string Payload { get; set; } = "";
    public DeliveryStatus Status { get; set; } = DeliveryStatus.Pending;
    public int Attempts { get; set; }
    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;
    public string? LastError { get; set; }
    public int? LastStatusCode { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DeliveredAt { get; set; }
}

/// <summary>Suppression list. Survives contact deletion so opted-out numbers and email addresses are never re-messaged.</summary>
public class OptOut
{
    public const string PhoneKind = "phone", EmailKind = "email";
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Kind { get; set; } = PhoneKind;
    /// <summary>Keyed hash of the phone number, or of the email address when Kind is "email".</summary>
    public string PhoneHash { get; set; } = "";
    public string? Reason { get; set; }
    public string Source { get; set; } = "manual";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
