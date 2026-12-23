using System.ComponentModel.DataAnnotations;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Recruitment;

namespace MedhaPlus.Api.Contracts;

public record LoginRequest([Required, EmailAddress] string Email, [Required] string Password);
public record LoginResponse(string Token, DateTime ExpiresAt, UserDto User);
public record UserDto(Guid Id, string Email, string DisplayName, string Role, bool IsActive, DateTime CreatedAt)
{
    public static UserDto From(AppUser u) => new(u.Id, u.Email, u.DisplayName, u.Role, u.IsActive, u.CreatedAt);
}
public record CreateUserRequest([Required, EmailAddress] string Email, [Required] string DisplayName, [Required, MinLength(8)] string Password, [Required] string Role);
public record UpdateUserRequest(string? DisplayName, string? Role, bool? IsActive, [MinLength(8)] string? Password);

public record ContactDto(Guid Id, string Name, string Phone, string? Email, string? City, string? State, string? Pincode, string? Address,
    string? SchoolClass, string? DegreeClass, string? Subject, string? FatherName, string? DateOfBirth, string? Gender,
    ContactStatus Status, DateTime? VerifiedAt, string? VerifiedBy, string? PhoneIssue, string? EmailIssue, string? EmailSuggestion, DateTime? CheckedAt,
    Dictionary<string, string> Attributes, List<string> Tags,
    bool ConsentGiven, string? ConsentSource, DateTime? ConsentAt, DateTime? OptedOutAt, DateTime CreatedAt, DateTime UpdatedAt, List<Guid> GroupIds)
{
    public static ContactDto From(Contact c) => new(c.Id, c.Name, c.Phone, c.Email, c.City, c.State, c.Pincode, c.Address, c.SchoolClass, c.DegreeClass,
        c.Subject, c.FatherName, c.DateOfBirth, c.Gender, c.Status, c.VerifiedAt, c.VerifiedBy, c.PhoneIssue, c.EmailIssue,
        c.EmailIssue is null ? null : RecruitmentValidator.CheckEmail(c.Email).Suggestion, c.CheckedAt, c.Attributes, c.Tags, c.ConsentGiven, c.ConsentSource,
        c.ConsentAt, c.OptedOutAt, c.CreatedAt, c.UpdatedAt, c.Memberships.Select(m => m.GroupId).ToList());
}
public record UpsertContactRequest(
    [Required, MaxLength(200)] string Name,
    [Required] string Phone,
    [EmailAddress] string? Email,
    string? City,
    Dictionary<string, string>? Attributes,
    List<string>? Tags,
    bool ConsentGiven,
    string? ConsentSource,
    List<Guid>? GroupIds,
    [MaxLength(120)] string? State = null,
    [MaxLength(16)] string? Pincode = null,
    [MaxLength(500)] string? Address = null,
    [MaxLength(40)] string? SchoolClass = null,
    [MaxLength(120)] string? DegreeClass = null,
    [MaxLength(120)] string? Subject = null,
    [MaxLength(200)] string? FatherName = null,
    string? DateOfBirth = null,
    [MaxLength(32)] string? Gender = null);
/// <summary>Values used in the contact filters, and the names of all custom fields.</summary>
public record ContactFieldsDto(List<string> Cities, List<string> States, List<string> Subjects, List<string> Classes, List<string> CustomFields, int InReview, int WithIssues);
public record ContactImportResponse(int Created, int Updated, int Unchanged, int Skipped, List<string> Errors, List<string> Warnings, MedhaPlus.Core.Contacts.AutoGroupResult? Groups);
public record OptOutRequest(string? Reason);
public record BulkIdsRequest([Required] List<Guid> Ids);

public record GroupDto(Guid Id, string Name, string? Description, GroupType Type, string? ExternalGroupId, string? InviteLink, bool JoinApprovalRequired, int MemberCount, DateTime CreatedAt, bool IsAutomatic = false,
    MedhaPlus.Core.Contacts.GroupChannel? Channel = null, MedhaPlus.Core.Contacts.GroupCategory? Category = null);
public record GroupMemberDto(Guid ContactId, string Name, string Phone, string? City, bool ConsentGiven, DateTime? OptedOutAt, InviteStatus InviteStatus, DateTime AddedAt, string? Email = null, bool HasValidEmail = false);
public record EmailStatusDto(bool IsConfigured, string? From, int MaxPerEmail);
public record CreateGroupRequest([Required, MaxLength(200)] string Name, string? Description, GroupType Type = GroupType.AppManaged, bool JoinApprovalRequired = false, List<Guid>? ContactIds = null);
public record UpdateGroupRequest([Required, MaxLength(200)] string Name, string? Description);
public record GroupSendRequest(string? Name, string? Body, Guid? TemplateId, string? MediaUrl, string? MediaType, string? Provider, int? BatchSize, int? BatchDelaySeconds, bool AutoApprove = false);
public record GroupInviteRequest(string? Message, string? Provider, bool AutoApprove = false);

public record TemplateDto(Guid Id, string Name, string Body, string? Category, string? MediaUrl, string? MediaType, string? ProviderTemplateName, string Language,
    List<string> ProviderTemplateParams, List<string> Variables, DateTime CreatedAt, DateTime UpdatedAt, RecruitmentChannel Channel, string? Subject);
public record UpsertTemplateRequest([Required, MaxLength(200)] string Name, [Required] string Body, string? Category, string? MediaUrl, string? MediaType,
    string? ProviderTemplateName, string? Language, List<string>? ProviderTemplateParams,
    RecruitmentChannel Channel = RecruitmentChannel.WhatsApp, [MaxLength(300)] string? Subject = null);
public record RenderPreviewRequest(Guid? TemplateId, string? Body, Guid? ContactId, Dictionary<string, string>? Variables);
public record RenderPreviewResponse(string Text, IReadOnlyList<string> MissingVariables, IReadOnlyList<string> Variables);

public record CampaignDto(Guid Id, string Name, string Body, Guid? TemplateId, string? MediaUrl, string? MediaType, string Provider, CampaignStatus Status,
    int BatchSize, int BatchDelaySeconds, DateTime? ScheduledAt, List<Guid> GroupIds, string? CreatedBy, string? ApprovedBy, DateTime CreatedAt,
    DateTime? ApprovedAt, DateTime? CompletedAt, MedhaPlus.Core.Messaging.CampaignStats? Stats, string? Subject = null, string? BodyHtml = null);

public record MessageDto(Guid Id, Guid? CampaignId, Guid? ContactId, Guid? GroupId, string RecipientName, string Recipient, string Body, string? MediaUrl,
    string? MediaType, string Provider, MessageStatus Status, string? StatusReason, string? ProviderMessageId, string? DeepLink, int Attempts,
    DateTime? NextAttemptAt, string Source, DateTime CreatedAt, DateTime? SentAt, DateTime? DeliveredAt, DateTime? ReadAt, DateTime? FailedAt, MailField? MailField, int? MailBatch)
{
    public static MessageDto From(OutboundMessage m) => new(m.Id, m.CampaignId, m.ContactId, m.GroupId, m.RecipientName, m.Recipient, m.Body, m.MediaUrl,
        m.MediaType, m.Provider, m.Status, m.StatusReason, m.ProviderMessageId, m.DeepLink, m.Attempts, m.NextAttemptAt, m.Source, m.CreatedAt,
        m.SentAt, m.DeliveredAt, m.ReadAt, m.FailedAt, m.MailField, m.MailBatch);
}
public record InboundDto(Guid Id, string From, string? FromName, Guid? ContactId, string? Body, string MessageType, string? MediaId, string Provider, DateTime ReceivedAt)
{
    public static InboundDto Map(InboundMessage m) => new(m.Id, m.From, m.FromName, m.ContactId, m.Body, m.MessageType, m.MediaId, m.Provider, m.ReceivedAt);
}
/// <summary>Failed takes priority over Sent. With both false the message is skipped.</summary>
public record ManualConfirmRequest(bool Sent = true, bool Failed = false);

public record ChannelDto(Guid Id, string Name, string? Description, string? Url, bool IsMonitored, DateTime CreatedAt, DateTime? LastImportedAt, int MessageCount);
public record UpsertChannelRequest([Required, MaxLength(200)] string Name, string? Description, string? Url, bool IsMonitored = true);
public record ChannelMessageDto(Guid Id, Guid ChannelId, string Channel, DateTime PostedAt, string? Author, string Text, List<string> Links,
    List<string> Images, List<string> Attachments, string Category, string Source)
{
    public static ChannelMessageDto From(ChannelMessage m) => new(m.Id, m.ChannelId, m.Channel?.Name ?? "", m.PostedAt, m.Author, m.Text, m.Links,
        m.Images, m.Attachments, m.Category, m.Source);
}
public record UpdateCategoryRequest([Required] string Category);

public record ExportScheduleDto(Guid Id, string Name, string Dataset, string Format, Guid? ChannelId, string? Keyword, string? Category, int IntervalHours,
    bool Enabled, DateTime? LastRunAt, DateTime NextRunAt, string? LastFile, DateTime CreatedAt)
{
    public static ExportScheduleDto From(ExportSchedule s) => new(s.Id, s.Name, s.Dataset, s.Format, s.ChannelId, s.Keyword, s.Category, s.IntervalHours,
        s.Enabled, s.LastRunAt, s.NextRunAt, s.LastFile, s.CreatedAt);
}
public record UpsertExportScheduleRequest([Required] string Name, [Required] string Dataset, [Required] string Format, Guid? ChannelId, string? Keyword,
    string? Category, [Range(1, 24 * 31)] int IntervalHours = 24, bool Enabled = true);
public record ExportFileDto(string Name, long Size, DateTime CreatedAt);

public record WebhookDto(Guid Id, string Url, List<string> Events, bool Active, DateTime CreatedAt);
public record CreateWebhookRequest([Required, Url] string Url, List<string>? Events, string? Secret);
public record CreatedWebhookResponse(WebhookDto Webhook, string Secret);
public record WebhookDeliveryDto(Guid Id, Guid SubscriptionId, string Event, string Status, int Attempts, int? LastStatusCode, string? LastError, DateTime CreatedAt, DateTime? DeliveredAt);

public record ApiKeyDto(Guid Id, string Name, string Prefix, string Role, DateTime CreatedAt, DateTime? LastUsedAt, DateTime? RevokedAt, long UsageCount)
{
    public static ApiKeyDto From(ApiKey k) => new(k.Id, k.Name, k.Prefix, k.Role, k.CreatedAt, k.LastUsedAt, k.RevokedAt, k.UsageCount);
}
public record CreateApiKeyRequest([Required, MaxLength(128)] string Name, string Role = Roles.Operator);
public record CreatedApiKeyResponse(ApiKeyDto Key, string ApiKey);

public record ProviderDto(string Name, string DisplayName, bool IsConfigured, bool IsDefault, MedhaPlus.Core.Providers.ProviderCapabilities Capabilities);
public record MediaUploadResponse(string Url, string AbsoluteUrl, string FileName, string ContentType, long Size);
