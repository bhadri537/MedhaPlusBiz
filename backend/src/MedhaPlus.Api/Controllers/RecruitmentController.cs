using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MedhaPlus.Api.Auth;
using MedhaPlus.Core;
using MedhaPlus.Core.Contacts;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Recruitment;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ValidationException = MedhaPlus.Core.ValidationException;

namespace MedhaPlus.Api.Controllers;

public record RecruitmentContactDto(Guid Id, string Name, string? Email, string CountryCode, string? Mobile, string? City, RecruitmentStatus Status, bool IsActive,
    EmailContactStatus? EmailStatus, WhatsAppContactStatus? WhatsAppStatus, string? EmailIssue, string? EmailSuggestion, string? PhoneIssue, string? PhoneSuggestion,
    DateTime? LastEmailSentAt, DateTime? LastWhatsAppSentAt, bool ConsentGiven, string? ConsentSource, DateTime? ConsentAt, DateTime? OptedOutAt, DateTime UpdatedAt)
{
    public static RecruitmentContactDto From(RecruitmentContact c) => new(c.Id, c.Name, c.Email, c.CountryCode, c.Mobile, c.City, c.Status, c.IsActive,
        c.EmailStatus, c.WhatsAppStatus, c.EmailIssue, c.EmailIssue is null ? null : RecruitmentValidator.CheckEmail(c.Email).Suggestion,
        c.PhoneIssue, c.PhoneIssue is null ? null : RecruitmentValidator.CheckPhone(c.CountryCode, c.Mobile).Suggestion,
        c.LastEmailSentAt, c.LastWhatsAppSentAt, c.ConsentGiven, c.ConsentSource, c.ConsentAt, c.OptedOutAt, c.UpdatedAt);
}

public record RecruitmentMessageDto(Guid Id, Guid RunId, Guid? ContactId, string ContactName, RecruitmentChannel Channel, string Recipient, string? Subject, string Body,
    RecruitmentMessageStatus Status, string? Error, int? BatchNumber, int Attempts, DateTime CreatedAt, DateTime? LinkOpenedAt, DateTime? SentAt, DateTime? FailedAt)
{
    public static RecruitmentMessageDto From(RecruitmentMessage m) => new(m.Id, m.RunId, m.ContactId, m.ContactName, m.Channel, m.Recipient, m.Subject, m.Body,
        m.Status, m.Error, m.BatchNumber, m.Attempts, m.CreatedAt, m.LinkOpenedAt, m.SentAt, m.FailedAt);
}

public record WhatsAppQueueDto(Guid RunId, DateTime CreatedAt, string CreatedBy, int BatchSize, int BatchDelayMinutes, RunCounts Counts, int? CurrentBatch, int BatchCount,
    DateTime? AvailableAt, List<RecruitmentMessageDto> Current, List<RecruitmentMessageDto> AwaitingConfirmation);

public record RecruitmentBulkRequest([Required] List<Guid> Ids, RecruitmentBulkAction Action, string? ConsentSource);
public record RecruitmentImportExistingRequest(Guid? GroupId);
public record RecruitmentRetryRequest(List<Guid>? MessageIds, RecruitmentChannel? Channel);
public record RecruitmentResultRequest(WhatsAppResult Result, [MaxLength(400)] string? Error);
public record RecruitmentSettingsDto(int BatchSize, int BatchDelayMinutes, int DailyMessageLimit, int DuplicateWindowDays)
{
    public static RecruitmentSettingsDto From(RecruitmentSettings s) => new(s.BatchSize, s.BatchDelayMinutes, s.DailyMessageLimit, s.DuplicateWindowDays);
}

/// <summary>Tutor recruitment: contacts, email and WhatsApp click-to-chat advertisements, tracking and audit log. Changes need the Admin role.</summary>
[ApiController]
[Route("api/recruitment")]
[Authorize(Policy = Policies.Read)]
public class RecruitmentController(AppDbContext db, RecruitmentContactService contacts, RecruitmentMessagingService messaging) : ControllerBase
{
    /// <summary>Dashboard totals for both channels.</summary>
    [HttpGet("summary")]
    public Task<RecruitmentSummary> Summary(CancellationToken ct) => messaging.GetSummaryAsync(ct);

    // ---------------------------------------------------------------- contacts

    /// <summary>List contacts. Search matches name or city, or an exact email address or mobile number.</summary>
    [HttpGet("contacts")]
    public async Task<PagedResult<RecruitmentContactDto>> Contacts([FromQuery] RecruitmentContactFilter filter, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
    {
        pageSize = Math.Clamp(pageSize, 1, 200);
        page = Math.Max(1, page);
        var q = contacts.Query(filter);
        var total = await q.CountAsync(ct);
        var items = await q.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<RecruitmentContactDto>(items.Select(RecruitmentContactDto.From).ToList(), total, page, pageSize);
    }

    /// <summary>Ids of every contact that matches the filter, for "select all".</summary>
    [HttpGet("contacts/ids")]
    public Task<List<Guid>> ContactIds([FromQuery] RecruitmentContactFilter filter, CancellationToken ct) => contacts.Query(filter).Select(c => c.Id).Take(5000).ToListAsync(ct);

    [HttpPost("contacts")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<RecruitmentContactDto> Create(RecruitmentContactInput input, CancellationToken ct) =>
        RecruitmentContactDto.From(await contacts.SaveAsync(null, input, User.Actor(), ct));

    [HttpPut("contacts/{id:guid}")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<RecruitmentContactDto> Update(Guid id, RecruitmentContactInput input, CancellationToken ct) =>
        RecruitmentContactDto.From(await contacts.SaveAsync(id, input, User.Actor(), ct));

    /// <summary>Activate, deactivate, delete, record consent or opt out the given contacts.</summary>
    [HttpPost("contacts/bulk")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<object> Bulk(RecruitmentBulkRequest req, CancellationToken ct) =>
        new { affected = await contacts.BulkAsync(req.Ids, req.Action, req.ConsentSource, User.Actor(), ct) };

    /// <summary>Records consent again and lifts an opt-out. Only when the person asked for it.</summary>
    [HttpPost("contacts/{id:guid}/opt-in")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<RecruitmentContactDto> OptIn(Guid id, CancellationToken ct) => RecruitmentContactDto.From(await contacts.OptInAsync(id, User.Actor(), ct));

    /// <summary>Import CSV, Excel (.xlsx) or vCard. Columns: Name, Email, Mobile, Country Code, City, Status, Consent.</summary>
    [HttpPost("contacts/import")]
    [Authorize(Policy = Policies.Admin)]
    [RequestSizeLimit(20 * 1024 * 1024)]
    public async Task<ImportResult> Import(IFormFile file, [FromForm] bool consentGiven, CancellationToken ct)
    {
        if (file is null || file.Length == 0) throw new ValidationException("Upload a non-empty file.");
        await using var stream = file.OpenReadStream();
        return await contacts.ImportAsync(stream, file.FileName, consentGiven, User.Actor(), ct);
    }

    /// <summary>Copy people from the main contact list, or from one of its groups.</summary>
    [HttpPost("contacts/import-existing")]
    [Authorize(Policy = Policies.Admin)]
    public Task<ImportResult> ImportExisting(RecruitmentImportExistingRequest req, CancellationToken ct) => contacts.ImportFromContactsAsync(req.GroupId, User.Actor(), ct);

    [HttpGet("contacts/import/sample")]
    [AllowAnonymous]
    public FileContentResult Sample() => File(Encoding.UTF8.GetBytes(
        "Name,Email,Country Code,Mobile,City,Status,Consent\nAsha Raman,asha@example.com,+91,9840000001,Chennai,New,yes\n"), "text/csv", "tutor-contacts-sample.csv");

    // ---------------------------------------------------------------- sending

    /// <summary>Shows who would be messaged, who is left out and why, with sample messages. Sends nothing.</summary>
    [HttpPost("send/preview")]
    [Authorize(Policy = Policies.Admin)]
    public Task<SendPlan> Preview(RecruitmentSendRequest req, CancellationToken ct) => messaging.PreviewAsync(req, ct);

    /// <summary>Queues emails for sending, and prepares WhatsApp batches for the admin to open one by one.</summary>
    [HttpPost("send")]
    [Authorize(Policy = Policies.Admin)]
    [EnableRateLimiting("send")]
    public async Task<object> Send(RecruitmentSendRequest req, CancellationToken ct)
    {
        var run = await messaging.StartAsync(req, User.Actor(), ct);
        return new { run.Id, emails = run.Messages.Count(m => m.Channel == RecruitmentChannel.Email), whatsApp = run.Messages.Count(m => m.Channel == RecruitmentChannel.WhatsApp) };
    }

    [HttpPost("send/{id:guid}/cancel")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<object> Cancel(Guid id, CancellationToken ct) => new { cancelled = await messaging.CancelAsync(id, User.Actor(), ct) };

    /// <summary>The WhatsApp batches in progress. Empty (204) when there is nothing to open or confirm.</summary>
    [HttpGet("whatsapp-queue")]
    public async Task<ActionResult<WhatsAppQueueDto>> Queue(CancellationToken ct) => await messaging.GetQueueAsync(ct) is { } q
        ? new WhatsAppQueueDto(q.RunId, q.CreatedAt, q.CreatedBy, q.BatchSize, q.BatchDelayMinutes, q.Counts, q.CurrentBatch, q.BatchCount, q.AvailableAt,
            q.Current.Select(RecruitmentMessageDto.From).ToList(), q.AwaitingConfirmation.Select(RecruitmentMessageDto.From).ToList())
        : NoContent();

    /// <summary>Returns the https://wa.me link with the message filled in, and records that it was opened (not that it was sent).</summary>
    [HttpPost("messages/{id:guid}/open-link")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<object> OpenLink(Guid id, CancellationToken ct) => new { url = await messaging.OpenLinkAsync(id, User.Actor(), ct) };

    /// <summary>Records what happened in WhatsApp: Sent, Failed, Invalid (not on WhatsApp) or Skipped.</summary>
    [HttpPost("messages/{id:guid}/result")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<RecruitmentMessageDto> Result(Guid id, RecruitmentResultRequest req, CancellationToken ct) =>
        RecruitmentMessageDto.From(await messaging.SetResultAsync(id, req.Result, req.Error, User.Actor(), ct));

    /// <summary>Queues failed messages again: the given ones, or all of them (optionally on one channel).</summary>
    [HttpPost("messages/retry")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<object> Retry(RecruitmentRetryRequest req, CancellationToken ct)
    {
        var (requeued, skipped) = await messaging.RetryAsync(req.MessageIds, req.Channel, User.Actor(), ct);
        return new { requeued, skipped };
    }

    // ---------------------------------------------------------------- history, audit, settings

    /// <summary>Communication history, newest first.</summary>
    [HttpGet("messages")]
    public async Task<PagedResult<RecruitmentMessageDto>> Messages([FromQuery] Guid? contactId, [FromQuery] RecruitmentChannel? channel, [FromQuery] RecruitmentMessageStatus? status,
        [FromQuery] bool failedOnly = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
    {
        var q = db.RecruitmentMessages.AsNoTracking();
        if (contactId is { } cid) q = q.Where(m => m.ContactId == cid);
        if (channel is { } ch) q = q.Where(m => m.Channel == ch);
        if (status is { } s) q = q.Where(m => m.Status == s);
        if (failedOnly) q = q.Where(m => m.Status == RecruitmentMessageStatus.Failed || m.Status == RecruitmentMessageStatus.Bounced || m.Status == RecruitmentMessageStatus.Invalid);
        pageSize = Math.Clamp(pageSize, 1, 200);
        page = Math.Max(1, page);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(m => m.CreatedAt).ThenBy(m => m.ContactName).ThenBy(m => m.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<RecruitmentMessageDto>(items.Select(RecruitmentMessageDto.From).ToList(), total, page, pageSize);
    }

    [HttpGet("audit")]
    public async Task<PagedResult<RecruitmentAudit>> AuditLog([FromQuery] Guid? contactId, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var q = db.RecruitmentAudit.AsNoTracking().Where(a => contactId == null || a.ContactId == contactId);
        pageSize = Math.Clamp(pageSize, 1, 200);
        page = Math.Max(1, page);
        return new PagedResult<RecruitmentAudit>(await q.OrderByDescending(a => a.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct), await q.CountAsync(ct), page, pageSize);
    }

    [HttpGet("settings")]
    public async Task<RecruitmentSettingsDto> Settings(CancellationToken ct) => RecruitmentSettingsDto.From(await messaging.GetSettingsAsync(ct));

    /// <summary>Batch size (1-10), delay in minutes, WhatsApp limit per 24 hours (100-500) and duplicate period in days.</summary>
    [HttpPut("settings")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<RecruitmentSettingsDto> SaveSettings(RecruitmentSettingsDto s, CancellationToken ct) => RecruitmentSettingsDto.From(await messaging.SaveSettingsAsync(
        new RecruitmentSettings { BatchSize = s.BatchSize, BatchDelayMinutes = s.BatchDelayMinutes, DailyMessageLimit = s.DailyMessageLimit, DuplicateWindowDays = s.DuplicateWindowDays }, User.Actor(), ct));
}

/// <summary>Endpoints called from outside: the unsubscribe link in emails and bounce reports from the email service.</summary>
[ApiController]
[Route("api/recruitment")]
[AllowAnonymous]
public class RecruitmentPublicController(RecruitmentContactService contacts, RecruitmentMessagingService messaging, RecruitmentLinks links) : ControllerBase
{
    /// <summary>Asks for a click, because mail scanners open every link in an email.</summary>
    [HttpGet("unsubscribe")]
    public ContentResult Unsubscribe([FromQuery] string? t) => links.ReadUnsubscribeToken(t) is null
        ? Page("This link is not valid", "Please use the unsubscribe link from the email itself.", 400)
        : Page("Stop messages about tutoring?", $"""
            You will not get any more tutor recruitment emails or WhatsApp messages from MedhaPlus.
            <form method="post" action="?t={WebUtility.UrlEncode(t)}"><button>Unsubscribe</button></form>
            """);

    /// <summary>Also handles the one-click unsubscribe button that Gmail and other mail apps show (RFC 8058).</summary>
    [HttpPost("unsubscribe")]
    [Consumes("application/x-www-form-urlencoded", "multipart/form-data")]
    public async Task<ContentResult> UnsubscribeConfirmed([FromQuery] string? t, CancellationToken ct)
    {
        if (links.ReadUnsubscribeToken(t) is not { } hash) return Page("This link is not valid", "Please use the unsubscribe link from the email itself.", 400);
        await contacts.OptOutByEmailHashAsync(hash, "Unsubscribed from an email", "unsubscribe-link", ct);
        return Page("You are unsubscribed", "We will not send you any more messages about tutoring.");
    }

    /// <summary>
    /// Bounce and complaint webhook. Understands the Brevo and SendGrid formats. Authenticate with
    /// "Authorization: Bearer &lt;Email:EventsToken&gt;" or ?token=.
    /// </summary>
    [HttpPost("email-events")]
    public async Task<IActionResult> EmailEvents([FromBody] JsonElement body, [FromQuery] string? token, [FromServices] IOptions<EmailOptions> options, CancellationToken ct)
    {
        var expected = options.Value.EventsToken;
        if (string.IsNullOrWhiteSpace(expected)) return NotFound();
        var header = Request.Headers.Authorization.ToString();
        var given = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : token ?? "";
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(given))) return Unauthorized();
        return Ok(new { applied = await messaging.ApplyEmailEventsAsync(EmailEventParser.Parse(body), ct) });
    }

    private ContentResult Page(string title, string body, int status = 200) => new()
    {
        StatusCode = status, ContentType = "text/html; charset=utf-8",
        Content = $$"""
            <!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="robots" content="noindex">
            <title>{{title}}</title><style>body{font:16px/1.5 system-ui,sans-serif;max-width:32rem;margin:15vh auto;padding:0 1.5rem;color:#191919}
            h1{font-size:1.4rem}button{margin-top:1.25rem;font:inherit;padding:.6rem 1.2rem;border:0;border-radius:8px;background:#0f766e;color:#fff;cursor:pointer}</style></head>
            <body><h1>{{title}}</h1><div>{{body}}</div></body></html>
            """,
    };
}
