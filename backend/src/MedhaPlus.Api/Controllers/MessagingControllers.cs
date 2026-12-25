using MedhaPlus.Api.Auth;
using MedhaPlus.Api.Contracts;
using MedhaPlus.Core;
using MedhaPlus.Core.Common;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Exports;
using MedhaPlus.Core.Messaging;
using MedhaPlus.Core.Providers;
using MedhaPlus.Core.Recruitment;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Api.Controllers;

/// <summary>Bulk and group messaging. A campaign is created as a draft, previewed, then approved before anything is sent.</summary>
[ApiController]
[Route("api/campaigns")]
[Authorize(Policy = Policies.Read)]
public class CampaignsController(AppDbContext db, MessagingService messaging) : ControllerBase
{
    public static CampaignDto ToDto(Campaign c, CampaignStats? stats) => new(c.Id, c.Name, c.Body, c.TemplateId, c.MediaUrl, c.MediaType, c.Provider, c.Status,
        c.BatchSize, c.BatchDelaySeconds, c.ScheduledAt, c.GroupIds, c.CreatedBy, c.ApprovedBy, c.CreatedAt, c.ApprovedAt, c.CompletedAt, stats, c.Subject, c.BodyHtml);

    [HttpGet]
    public async Task<PagedResult<CampaignDto>> List([FromQuery] CampaignStatus? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var q = db.Campaigns.AsNoTracking().AsQueryable();
        if (status is { } s) q = q.Where(c => c.Status == s);
        pageSize = Math.Clamp(pageSize, 1, 200);
        page = Math.Max(1, page);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(c => c.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var result = new List<CampaignDto>();
        foreach (var c in items) result.Add(ToDto(c, await messaging.GetStatsAsync(c.Id, ct)));
        return new PagedResult<CampaignDto>(result, total, page, pageSize);
    }

    [HttpGet("{id:guid}")]
    public async Task<CampaignDto> Get(Guid id, CancellationToken ct)
    {
        var c = await db.Campaigns.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Campaign not found.");
        return ToDto(c, await messaging.GetStatsAsync(id, ct));
    }

    /// <summary>Create a draft bulk campaign for selected contacts and/or groups. Every message is personalised and compliance-checked.</summary>
    [HttpPost]
    [Authorize(Policy = Policies.Write)]
    [EnableRateLimiting("send")]
    public async Task<ActionResult<CampaignDto>> Create(CampaignRequest req, [FromQuery] bool autoApprove = false, CancellationToken ct = default)
    {
        var c = await messaging.CreateCampaignAsync(req, User.Actor(), User.Source(), ct);
        if (autoApprove) c = await messaging.ApproveCampaignAsync(c.Id, User.Actor(), ct);
        return CreatedAtAction(nameof(Get), new { id = c.Id }, ToDto(c, await messaging.GetStatsAsync(c.Id, ct)));
    }

    /// <summary>Messages of a campaign (rendered text per recipient). Use before approval to preview.</summary>
    [HttpGet("{id:guid}/messages")]
    public async Task<PagedResult<MessageDto>> Messages(Guid id, [FromQuery] MessageStatus? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var q = db.OutboundMessages.AsNoTracking().Where(m => m.CampaignId == id);
        if (status is { } s) q = q.Where(m => m.Status == s);
        pageSize = Math.Clamp(pageSize, 1, 500);
        page = Math.Max(1, page);
        var total = await q.CountAsync(ct);
        var items = await q.OrderBy(m => m.RecipientName).ThenBy(m => m.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<MessageDto>(items.Select(MessageDto.From).ToList(), total, page, pageSize);
    }

    [HttpPost("{id:guid}/approve")]
    [Authorize(Policy = Policies.Write)]
    public async Task<CampaignDto> Approve(Guid id, CancellationToken ct)
    {
        var c = await messaging.ApproveCampaignAsync(id, User.Actor(), ct);
        return ToDto(c, await messaging.GetStatsAsync(id, ct));
    }

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = Policies.Write)]
    public async Task<CampaignDto> Cancel(Guid id, CancellationToken ct)
    {
        var c = await messaging.CancelCampaignAsync(id, ct);
        return ToDto(c, await messaging.GetStatsAsync(id, ct));
    }

    [HttpPost("{id:guid}/retry-failed")]
    [Authorize(Policy = Policies.Write)]
    public async Task<object> RetryFailed(Guid id, CancellationToken ct) => new { requeued = await messaging.RetryFailedAsync(id, ct) };

    /// <summary>Delivery report for a campaign as CSV or JSON.</summary>
    [HttpGet("{id:guid}/report")]
    public async Task<FileContentResult> Report(Guid id, [FromQuery] string format = "csv", [FromServices] ExportService exports = null!, CancellationToken ct = default)
    {
        var file = await exports.ExportAsync(new ExportRequest("outbound-messages", format, CampaignId: id), ct);
        return File(file.Content, file.ContentType, $"campaign-{id:N}-{file.FileName}");
    }
}

[ApiController]
[Route("api/messages")]
[Authorize(Policy = Policies.Read)]
public class MessagesController(AppDbContext db, MessagingService messaging) : ControllerBase
{
    /// <summary>Send one personalised message to a contact (contactId) or a phone number. Queued immediately.</summary>
    [HttpPost("send")]
    [Authorize(Policy = Policies.Write)]
    [EnableRateLimiting("send")]
    public async Task<ActionResult<MessageDto>> Send(SendMessageRequest req, CancellationToken ct)
    {
        var m = await messaging.SendAsync(req, User.Source(), ct);
        return AcceptedAtAction(nameof(Get), new { id = m.Id }, MessageDto.From(m));
    }

    /// <summary>Sent message history with delivery status. Filter by status, campaign, contact, date range.</summary>
    [HttpGet]
    public async Task<PagedResult<MessageDto>> List([FromQuery] MessageStatus? status, [FromQuery] Guid? campaignId, [FromQuery] Guid? contactId,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var q = db.OutboundMessages.AsNoTracking().AsQueryable();
        if (status is { } s) q = q.Where(m => m.Status == s);
        if (campaignId is { } cid) q = q.Where(m => m.CampaignId == cid);
        if (contactId is { } ctid) q = q.Where(m => m.ContactId == ctid);
        if (from is { } f) q = q.Where(m => m.CreatedAt >= f.ToUniversalTime());
        if (to is { } t) q = q.Where(m => m.CreatedAt <= t.ToUniversalTime());
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(m => EF.Functions.ILike(m.RecipientName, $"%{search}%") || EF.Functions.ILike(m.Body, $"%{search}%"));
        pageSize = Math.Clamp(pageSize, 1, 500);
        page = Math.Max(1, page);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(m => m.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<MessageDto>(items.Select(MessageDto.From).ToList(), total, page, pageSize);
    }

    [HttpGet("{id:guid}")]
    public async Task<MessageDto> Get(Guid id, CancellationToken ct) =>
        MessageDto.From(await db.OutboundMessages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct) ?? throw new NotFoundException("Message not found."));

    /// <summary>Messages waiting for the user to send them through a WhatsApp click-to-chat link.</summary>
    [HttpGet("manual-queue")]
    public async Task<List<MessageDto>> ManualQueue([FromQuery] Guid? campaignId, CancellationToken ct) =>
        (await db.OutboundMessages.AsNoTracking()
            .Where(m => m.Status == MessageStatus.AwaitingManualSend && (campaignId == null || m.CampaignId == campaignId))
            .OrderBy(m => m.CreatedAt).Take(500).ToListAsync(ct)).Select(MessageDto.From).ToList();

    /// <summary>Confirm (sent=true), fail (failed=true) or skip (sent=false) a click-to-chat message after handling it in WhatsApp.</summary>
    [HttpPost("{id:guid}/manual-confirm")]
    [Authorize(Policy = Policies.Write)]
    public async Task<MessageDto> ManualConfirm(Guid id, ManualConfirmRequest req, CancellationToken ct) =>
        MessageDto.From(await messaging.MarkManualAsync(id, req.Failed ? MessageStatus.Failed : req.Sent ? MessageStatus.Sent : MessageStatus.Skipped, ct));

    [HttpPost("retry-failed")]
    [Authorize(Policy = Policies.Write)]
    public async Task<object> RetryFailed(CancellationToken ct) => new { requeued = await messaging.RetryFailedAsync(null, ct) };

    /// <summary>Incoming messages received through the WhatsApp Cloud API webhook.</summary>
    [HttpGet("incoming")]
    public async Task<PagedResult<InboundDto>> Incoming([FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var q = db.InboundMessages.AsNoTracking().AsQueryable();
        if (from is { } f) q = q.Where(m => m.ReceivedAt >= f.ToUniversalTime());
        if (to is { } t) q = q.Where(m => m.ReceivedAt <= t.ToUniversalTime());
        pageSize = Math.Clamp(pageSize, 1, 500);
        page = Math.Max(1, page);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(m => m.ReceivedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<InboundDto>(items.Select(InboundDto.Map).ToList(), total, page, pageSize);
    }

    /// <summary>Earlier WhatsApp messages to forward: sent, received, or from an imported channel. Send the chosen text and file with POST /api/campaigns.</summary>
    [HttpGet("forwardable")]
    public Task<PagedResult<ForwardableMessage>> Forwardable([FromServices] ForwardService forward, [FromQuery] ForwardSource source = ForwardSource.Sent,
        [FromQuery] string? search = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        forward.SearchAsync(source, search, page, pageSize, ct);

    /// <summary>Export sent or incoming messages as JSON or CSV.</summary>
    [HttpGet("export")]
    public async Task<FileContentResult> Export([FromQuery] string direction = "outbound", [FromQuery] string format = "csv", [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null, [FromQuery] string? status = null, [FromQuery] Guid? campaignId = null, [FromQuery] string? keyword = null,
        [FromServices] ExportService exports = null!, CancellationToken ct = default)
    {
        var dataset = direction == "inbound" ? "inbound-messages" : "outbound-messages";
        var file = await exports.ExportAsync(new ExportRequest(dataset, format, null, campaignId, from, to, keyword, null, status), ct);
        return File(file.Content, file.ContentType, file.FileName);
    }
}

[ApiController]
[Route("api/providers")]
[Authorize(Policy = Policies.Read)]
public class ProvidersController(ProviderRegistry registry, IOptions<MessagingOptions> options) : ControllerBase
{
    /// <summary>Available WhatsApp providers, whether they are configured, and what they support.</summary>
    [HttpGet]
    public List<ProviderDto> List() => registry.All
        .Select(p => new ProviderDto(p.Name, p.DisplayName, p.IsConfigured, p.Name.Equals(options.Value.DefaultProvider, StringComparison.OrdinalIgnoreCase), p.Capabilities))
        .OrderByDescending(p => p.IsDefault).ToList();

    /// <summary>Whether campaigns can be sent by email (provider "email"), and from which address.</summary>
    [HttpGet("email")]
    public EmailStatusDto Email([FromServices] IOptions<EmailOptions> email) => new(email.Value.IsConfigured, email.Value.FromAddress, EmailCampaignService.MaxPerEmail);
}
