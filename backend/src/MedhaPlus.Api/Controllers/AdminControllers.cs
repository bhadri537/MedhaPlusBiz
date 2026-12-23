using System.Security.Cryptography;
using System.Text;
using MedhaPlus.Api.Auth;
using MedhaPlus.Api.Contracts;
using MedhaPlus.Core;
using MedhaPlus.Core.Common;
using MedhaPlus.Core.Contacts;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Exports;
using MedhaPlus.Core.Messaging;
using MedhaPlus.Core.Providers;
using MedhaPlus.Core.Security;
using MedhaPlus.Core.Webhooks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Api.Controllers;

[ApiController]
[Route("api/dashboard")]
[Authorize(Policy = Policies.Read)]
public class DashboardController(DashboardService dashboard) : ControllerBase
{
    /// <summary>Totals, message status breakdown, daily activity, recent campaigns, channel statistics and API usage.</summary>
    [HttpGet]
    public Task<DashboardSummary> Get([FromQuery] int days = 14, CancellationToken ct = default) => dashboard.GetAsync(days, ct);

    /// <summary>Download the dashboard summary as JSON, or daily activity as CSV.</summary>
    [HttpGet("report")]
    public async Task<FileContentResult> Report([FromQuery] string format = "csv", [FromQuery] int days = 30, CancellationToken ct = default)
    {
        var d = await dashboard.GetAsync(days, ct);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd");
        if (format == "json")
            return File(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(d, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true }),
                "application/json", $"dashboard-{stamp}.json");
        return File(ExportService.ToCsv(d.Daily.Cast<object>().ToList()), "text/csv", $"daily-activity-{stamp}.csv");
    }
}

[ApiController]
[Route("api/api-keys")]
[Authorize(Policy = Policies.Admin)]
public class ApiKeysController(AppDbContext db, ApiKeyService keys) : ControllerBase
{
    [HttpGet]
    public async Task<List<ApiKeyDto>> List(CancellationToken ct) =>
        (await db.ApiKeys.AsNoTracking().OrderByDescending(k => k.CreatedAt).ToListAsync(ct)).Select(ApiKeyDto.From).ToList();

    /// <summary>Create an API key for an external application. The key is shown only once.</summary>
    [HttpPost]
    public async Task<CreatedApiKeyResponse> Create(CreateApiKeyRequest req, CancellationToken ct)
    {
        var created = await keys.CreateAsync(req.Name, req.Role, ct);
        return new CreatedApiKeyResponse(ApiKeyDto.From(created.Key), created.PlainTextKey);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
    {
        var k = await db.ApiKeys.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (k is null) return NotFound();
        k.RevokedAt ??= DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/webhooks")]
[Authorize(Policy = Policies.Admin)]
public class WebhooksController(AppDbContext db) : ControllerBase
{
    private static WebhookDto ToDto(WebhookSubscription s) => new(s.Id, s.Url, s.Events, s.Active, s.CreatedAt);

    [HttpGet]
    public async Task<List<WebhookDto>> List(CancellationToken ct) =>
        (await db.WebhookSubscriptions.AsNoTracking().OrderBy(s => s.CreatedAt).ToListAsync(ct)).Select(ToDto).ToList();

    [HttpGet("events")]
    public string[] Events() => WebhookEvents.All;

    /// <summary>
    /// Subscribe a URL to events (message.status, message.received, campaign.completed, contact.opted_out or *).
    /// Each POST carries X-MedhaPlus-Signature: sha256=HMAC(secret, body).
    /// </summary>
    [HttpPost]
    public async Task<CreatedWebhookResponse> Create(CreateWebhookRequest req, CancellationToken ct)
    {
        var events = req.Events is { Count: > 0 } ? req.Events : ["*"];
        var invalid = events.Where(e => e != "*" && !WebhookEvents.All.Contains(e)).ToList();
        if (invalid.Count > 0) throw new ValidationException($"Unknown events: {string.Join(", ", invalid)}");
        var secret = string.IsNullOrWhiteSpace(req.Secret) ? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24)) : req.Secret;
        var s = new WebhookSubscription { Url = req.Url, Events = events, Secret = secret };
        db.WebhookSubscriptions.Add(s);
        await db.SaveChangesAsync(ct);
        return new CreatedWebhookResponse(ToDto(s), secret);
    }

    [HttpPut("{id:guid}/active")]
    public async Task<IActionResult> SetActive(Guid id, [FromQuery] bool active, CancellationToken ct)
    {
        var s = await db.WebhookSubscriptions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound();
        s.Active = active;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        await db.WebhookSubscriptions.Where(s => s.Id == id).ExecuteDeleteAsync(ct) == 0 ? NotFound() : NoContent();

    [HttpPost("{id:guid}/test")]
    public async Task<IActionResult> Test(Guid id, [FromServices] WebhookService webhooks, CancellationToken ct)
    {
        var s = await db.WebhookSubscriptions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Webhook not found.");
        db.WebhookDeliveries.Add(new WebhookDelivery
        {
            SubscriptionId = s.Id, Event = "webhook.test",
            Payload = System.Text.Json.JsonSerializer.Serialize(new { id = Guid.NewGuid(), @event = "webhook.test", createdAt = DateTime.UtcNow, data = new { message = "Test delivery" } })
        });
        await db.SaveChangesAsync(ct);
        return Accepted();
    }

    [HttpGet("deliveries")]
    public async Task<List<WebhookDeliveryDto>> Deliveries([FromQuery] Guid? subscriptionId, CancellationToken ct) =>
        await db.WebhookDeliveries.AsNoTracking().Where(d => subscriptionId == null || d.SubscriptionId == subscriptionId)
            .OrderByDescending(d => d.CreatedAt).Take(200)
            .Select(d => new WebhookDeliveryDto(d.Id, d.SubscriptionId, d.Event, d.Status.ToString(), d.Attempts, d.LastStatusCode, d.LastError, d.CreatedAt, d.DeliveredAt))
            .ToListAsync(ct);
}

/// <summary>Inbound webhook for the official WhatsApp Cloud API (configure this URL in the Meta app dashboard).</summary>
[ApiController]
[Route("api/whatsapp/webhook")]
[AllowAnonymous]
[ApiExplorerSettings(GroupName = null)]
public class WhatsAppWebhookController(IOptions<MetaOptions> meta, MessagingService messaging, GroupService groups, ILogger<WhatsAppWebhookController> logger) : ControllerBase
{
    /// <summary>Meta verification handshake.</summary>
    [HttpGet]
    public IActionResult Verify([FromQuery(Name = "hub.mode")] string? mode, [FromQuery(Name = "hub.verify_token")] string? token, [FromQuery(Name = "hub.challenge")] string? challenge)
    {
        var expected = meta.Value.VerifyToken;
        if (mode == "subscribe" && !string.IsNullOrEmpty(expected) &&
            CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token ?? ""), Encoding.UTF8.GetBytes(expected)))
            return Content(challenge ?? "", "text/plain");
        return Forbid();
    }

    /// <summary>Delivery statuses, incoming messages and group lifecycle notifications.</summary>
    [HttpPost]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(ct);
        if (!MetaCloudApiProvider.VerifySignature(meta.Value.AppSecret, body, Request.Headers["X-Hub-Signature-256"]))
        {
            logger.LogWarning("Rejected WhatsApp webhook with invalid signature");
            return Unauthorized();
        }
        MetaWebhookBatch batch;
        try { batch = MetaWebhookParser.Parse(body); }
        catch (System.Text.Json.JsonException) { return BadRequest(); }

        await messaging.ApplyStatusUpdatesAsync(batch.Statuses, ct);
        foreach (var m in batch.Messages) await messaging.RecordInboundAsync(m, MetaCloudApiProvider.ProviderName, ct);
        if (batch.GroupLinks.Count > 0) await groups.ApplyInviteLinksAsync(batch.GroupLinks, ct);
        return Ok();
    }
}

[ApiController]
[Route("api/media")]
[Authorize(Policy = Policies.Write)]
public class MediaController(IOptions<StorageOptions> storage, IOptions<MessagingOptions> messaging) : ControllerBase
{
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".png"] = "image/png", [".webp"] = "image/webp",
        [".mp4"] = "video/mp4", [".3gp"] = "video/3gpp", [".pdf"] = "application/pdf", [".doc"] = "application/msword",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel", [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ppt"] = "application/vnd.ms-powerpoint", [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".txt"] = "text/plain", [".mp3"] = "audio/mpeg", [".ogg"] = "audio/ogg",
    };

    /// <summary>Upload an image, video or document to attach to messages. Returns a URL to use as mediaUrl.</summary>
    [HttpPost]
    [RequestSizeLimit(100 * 1024 * 1024)]
    public async Task<MediaUploadResponse> Upload(IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) throw new ValidationException("Upload a non-empty file.");
        if (file.Length > storage.Value.MaxUploadBytes) throw new ValidationException($"File exceeds {storage.Value.MaxUploadBytes / 1024 / 1024} MB.");
        var ext = Path.GetExtension(file.FileName);
        if (!Allowed.TryGetValue(ext, out var contentType)) throw new ValidationException($"File type '{ext}' is not supported by WhatsApp.");
        var dir = Path.GetFullPath(storage.Value.MediaPath);
        Directory.CreateDirectory(dir);
        var name = $"{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}{ext.ToLowerInvariant()}";
        await using (var fs = System.IO.File.Create(Path.Combine(dir, name)))
            await file.CopyToAsync(fs, ct);
        var url = $"/media/{name}";
        return new MediaUploadResponse(url, messaging.Value.PublicBaseUrl.TrimEnd('/') + url, file.FileName, contentType, file.Length);
    }
}

[ApiController]
[Route("api/compliance")]
[Authorize(Policy = Policies.Read)]
public class ComplianceController(AppDbContext db, MessagingService messaging, IPhoneNormalizer phones, IOptions<MessagingOptions> options) : ControllerBase
{
    /// <summary>Compliance settings in force and opt-out list size.</summary>
    [HttpGet]
    public async Task<object> Get(CancellationToken ct) => new
    {
        options.Value.RequireConsent,
        options.Value.DuplicateWindowHours,
        options.Value.OptOutKeywords,
        optOutCount = await db.OptOuts.CountAsync(o => o.Kind == OptOut.PhoneKind, ct),
        contactsWithoutConsent = await db.Contacts.CountAsync(c => !c.ConsentGiven, ct),
    };

    [HttpGet("opt-outs")]
    public async Task<List<object>> OptOuts(CancellationToken ct) =>
        (await db.OptOuts.AsNoTracking().OrderByDescending(o => o.CreatedAt).Take(500).ToListAsync(ct))
        .Select(o => (object)new { o.Id, o.Reason, o.Source, o.CreatedAt }).ToList();

    /// <summary>Add any number to the suppression list (it never receives messages, even if not a contact).</summary>
    [HttpPost("opt-outs")]
    [Authorize(Policy = Policies.Write)]
    public async Task<IActionResult> AddOptOut([FromQuery] string phone, [FromQuery] string? reason, CancellationToken ct)
    {
        var normalized = phones.Normalize(phone) ?? throw new ValidationException("Invalid phone number.");
        await messaging.OptOutAsync(normalized, reason ?? "Added manually", "manual", ct);
        return NoContent();
    }
}
