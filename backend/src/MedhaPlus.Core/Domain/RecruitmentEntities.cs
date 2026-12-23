namespace MedhaPlus.Core.Domain;

public enum RecruitmentStatus { New, Contacted, Interested, Interviewing, Onboarded, NotInterested }

public enum RecruitmentChannel { Email, WhatsApp }

/// <summary>Latest email advertisement state of a contact. Null on the contact when it has no email address.</summary>
public enum EmailContactStatus { Pending, Sent, Failed, Invalid }

/// <summary>Latest WhatsApp advertisement state of a contact. "Sent" is only ever set when a person confirms it.</summary>
public enum WhatsAppContactStatus { Pending, LinkOpened, Sent, Failed, Invalid }

public enum RecruitmentMessageStatus
{
    /// <summary>Waiting for the email worker, or for the admin to open the WhatsApp link.</summary>
    Pending,
    /// <summary>Claimed by the email worker.</summary>
    Sending,
    /// <summary>WhatsApp only: the chat was opened with the text filled in. Not proof that it was sent.</summary>
    LinkOpened,
    /// <summary>Email accepted by the mail server, or WhatsApp message confirmed sent by the admin.</summary>
    Sent,
    Failed,
    /// <summary>Email only: returned by the recipient's mail server after it was accepted.</summary>
    Bounced,
    /// <summary>The address or number does not exist (or is not on WhatsApp).</summary>
    Invalid,
    Cancelled
}

/// <summary>A tutor to recruit. Unlike <see cref="Contact"/>, invalid addresses are kept so they can be corrected.</summary>
public class RecruitmentContact
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    /// <summary>Encrypted at rest.</summary>
    public string? Email { get; set; }
    /// <summary>Keyed hash of the address; null when it is missing or malformed.</summary>
    public string? EmailHash { get; set; }
    public string CountryCode { get; set; } = "+91";
    /// <summary>National number without country code. Encrypted at rest.</summary>
    public string? Mobile { get; set; }
    /// <summary>Keyed hash of the E.164 number (same as <see cref="Contact.PhoneHash"/>); null when missing or malformed.</summary>
    public string? PhoneHash { get; set; }
    public string? City { get; set; }
    public RecruitmentStatus Status { get; set; } = RecruitmentStatus.New;
    public bool IsActive { get; set; } = true;

    public EmailContactStatus? EmailStatus { get; set; }
    public WhatsAppContactStatus? WhatsAppStatus { get; set; }
    /// <summary>Why the email address cannot be used, when EmailStatus is Invalid.</summary>
    public string? EmailIssue { get; set; }
    public string? PhoneIssue { get; set; }
    public DateTime? LastEmailSentAt { get; set; }
    public DateTime? LastWhatsAppSentAt { get; set; }

    public bool ConsentGiven { get; set; }
    public string? ConsentSource { get; set; }
    public DateTime? ConsentAt { get; set; }
    public DateTime? OptedOutAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public string? E164 => string.IsNullOrEmpty(Mobile) ? null : CountryCode + Mobile;
}

/// <summary>One send of an advertisement to a selection of contacts, through email, WhatsApp or both.</summary>
public class RecruitmentRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string? EmailSubject { get; set; }
    public string? EmailBody { get; set; }
    public string? WhatsAppBody { get; set; }
    public int BatchSize { get; set; }
    public int BatchDelayMinutes { get; set; }
    /// <summary>The last time a WhatsApp link was opened, and in which batch. The delay before the next batch counts from here.</summary>
    public DateTime? LastOpenedAt { get; set; }
    public int? LastOpenedBatch { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CancelledAt { get; set; }
    public List<RecruitmentMessage> Messages { get; set; } = [];
}

/// <summary>Communication history, and the work queue for both channels. Survives deletion of the contact.</summary>
public class RecruitmentMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public RecruitmentRun? Run { get; set; }
    public Guid? ContactId { get; set; }
    public RecruitmentContact? Contact { get; set; }
    public string ContactName { get; set; } = "";
    public RecruitmentChannel Channel { get; set; }
    /// <summary>Email address or E.164 number at the time of sending. Encrypted at rest.</summary>
    public string Recipient { get; set; } = "";
    public string RecipientHash { get; set; } = "";
    public string? Subject { get; set; }
    public string Body { get; set; } = "";
    public RecruitmentMessageStatus Status { get; set; } = RecruitmentMessageStatus.Pending;
    public string? Error { get; set; }
    /// <summary>WhatsApp only, starting at 1.</summary>
    public int? BatchNumber { get; set; }
    public int Attempts { get; set; }
    /// <summary>When it was queued, or queued again by a retry. Counts towards the daily WhatsApp limit.</summary>
    public DateTime QueuedAt { get; set; } = DateTime.UtcNow;
    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;
    public DateTime? LockedAt { get; set; }
    public DateTime? LinkOpenedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime? FailedAt { get; set; }
    public string? ProviderMessageId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Append-only record of who did what.</summary>
public class RecruitmentAudit
{
    public long Id { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public Guid? ContactId { get; set; }
    public string? ContactName { get; set; }
    public Guid? RunId { get; set; }
    public string? Details { get; set; }
}

/// <summary>Single row (Id = 1) edited on the recruitment settings tab.</summary>
public class RecruitmentSettings
{
    public const int MaxBatchSize = 10, MinMessageLimit = 100, MaxMessageLimit = 500;
    public int Id { get; set; } = 1;
    public int BatchSize { get; set; } = MaxBatchSize;
    public int BatchDelayMinutes { get; set; } = 5;
    /// <summary>Most WhatsApp messages that can be queued in any 24 hours.</summary>
    public int DailyMessageLimit { get; set; } = MinMessageLimit;
    /// <summary>A contact is not sent another advertisement on the same channel within this many days. 0 turns the check off.</summary>
    public int DuplicateWindowDays { get; set; } = 7;
}
