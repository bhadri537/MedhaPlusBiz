using MedhaPlus.Core.Common;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Messaging;
using MedhaPlus.Core.Providers;
using MedhaPlus.Core.Webhooks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Background;

/// <summary>
/// Queue worker. The database table is the queue: due messages are claimed with
/// FOR UPDATE SKIP LOCKED, so several API instances can run workers safely without a message broker.
/// Handles throttling, retries with exponential backoff and campaign completion. Emails are sent by EmailCampaignService.
/// </summary>
public class MessageDispatcher(
    IServiceScopeFactory scopes,
    IOptions<MessagingOptions> options,
    SimulatorProvider simulator,
    TimeProvider clock,
    ILogger<MessageDispatcher> logger) : BackgroundService
{
    private readonly MessagingOptions _opt = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Message dispatcher iteration failed");
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _opt.WorkerPollSeconds)), stoppingToken);
        }
    }

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var messaging = scope.ServiceProvider.GetRequiredService<MessagingService>();
        var registry = scope.ServiceProvider.GetRequiredService<ProviderRegistry>();
        var webhooks = scope.ServiceProvider.GetRequiredService<WebhookService>();

        await messaging.ApplyStatusUpdatesAsync(simulator.DrainDue(), ct);
        await RecoverStuckAsync(db, ct);

        var perMinute = Math.Max(1, _opt.MaxMessagesPerMinute);
        var take = Math.Max(1, perMinute * Math.Max(1, _opt.WorkerPollSeconds) / 60);
        var gap = TimeSpan.FromMilliseconds(60_000.0 / perMinute);
        var claimed = await ClaimAsync(db, take, ct);

        foreach (var m in claimed)
        {
            ct.ThrowIfCancellationRequested();
            m.Attempts++;
            SendResult result;
            try
            {
                var provider = registry.Get(m.Provider);
                result = await provider.SendAsync(new OutgoingMessage(m.Id, m.Recipient, m.Body, AbsoluteMediaUrl(m.MediaUrl), m.MediaType,
                    m.ProviderTemplateName, m.TemplateLanguage, m.TemplateParameters, m.GroupId != null && m.ContactId == null), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result = SendResult.Fail(ex.Message, transient: ex is not ValidationException);
            }
            Apply(m, result);
            await webhooks.EnqueueAsync(WebhookEvents.MessageStatus, MessagingService.StatusPayload(m), ct);
            await db.SaveChangesAsync(ct);
            if (claimed.Count > 1) await Task.Delay(gap, ct);
        }

        await messaging.CompleteFinishedCampaignsAsync(ct);
        return claimed.Count;
    }

    private void Apply(OutboundMessage m, SendResult r)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (r.Success && r.RequiresManualAction)
        {
            m.Status = MessageStatus.AwaitingManualSend;
            m.DeepLink = r.DeepLink;
            m.StatusReason = "Open the WhatsApp link to send, then confirm";
        }
        else if (r.Success)
        {
            m.Status = MessageStatus.Sent;
            m.ProviderMessageId = r.ProviderMessageId;
            m.SentAt = now;
            m.StatusReason = null;
        }
        else if (r.IsTransient && m.Attempts < _opt.MaxAttempts)
        {
            m.Status = MessageStatus.Queued;
            m.NextAttemptAt = now.AddSeconds(_opt.RetryBaseSeconds * Math.Pow(2, m.Attempts - 1));
            m.StatusReason = $"Retry {m.Attempts}/{_opt.MaxAttempts - 1} scheduled: {r.Error}";
        }
        else
        {
            m.Status = MessageStatus.Failed;
            m.FailedAt = now;
            m.StatusReason = r.Error;
        }
    }

    private async Task<List<OutboundMessage>> ClaimAsync(AppDbContext db, int take, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (db.Database.IsNpgsql())
        {
            return await db.OutboundMessages.FromSqlRaw("""
                UPDATE "OutboundMessages" SET "Status" = 'Sending', "LockedAt" = {0}
                WHERE "Id" IN (
                    SELECT "Id" FROM "OutboundMessages"
                    WHERE "Status" = 'Queued' AND "NextAttemptAt" <= {0} AND "Provider" <> 'email'
                    ORDER BY "NextAttemptAt"
                    LIMIT {1}
                    FOR UPDATE SKIP LOCKED)
                RETURNING *
                """, now, take).ToListAsync(ct);
        }
        // Non-PostgreSQL providers (unit tests): single-worker claim.
        var due = await db.OutboundMessages.Where(m => m.Status == MessageStatus.Queued && m.NextAttemptAt <= now && m.Provider != EmailCampaignService.ProviderName)
            .OrderBy(m => m.NextAttemptAt).Take(take).ToListAsync(ct);
        foreach (var m in due) { m.Status = MessageStatus.Sending; m.LockedAt = now; }
        await db.SaveChangesAsync(ct);
        return due;
    }

    /// <summary>Messages left in Sending by a crashed worker are re-queued.</summary>
    private async Task RecoverStuckAsync(AppDbContext db, CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime.AddMinutes(-5);
        var stuck = await db.OutboundMessages.Where(m => m.Status == MessageStatus.Sending && m.LockedAt < cutoff && m.Provider != EmailCampaignService.ProviderName).ToListAsync(ct);
        foreach (var m in stuck) m.Status = MessageStatus.Queued;
        if (stuck.Count > 0) await db.SaveChangesAsync(ct);
    }

    private string? AbsoluteMediaUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || Uri.IsWellFormedUriString(url, UriKind.Absolute)) return url;
        return _opt.PublicBaseUrl.TrimEnd('/') + "/" + url.TrimStart('/');
    }
}

/// <summary>Sends outgoing webhook deliveries.</summary>
public class WebhookDispatcher(IServiceScopeFactory scopes, ILogger<WebhookDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<WebhookService>();
                while (await svc.DispatchDueAsync(50, stoppingToken) == 50) { }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Webhook dispatcher iteration failed");
            }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }
}
