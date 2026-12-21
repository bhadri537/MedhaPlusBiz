using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MedhaPlus.Core.Webhooks;

public static class WebhookEvents
{
    public const string MessageStatus = "message.status";
    public const string MessageReceived = "message.received";
    public const string CampaignCompleted = "campaign.completed";
    public const string ContactOptedOut = "contact.opted_out";
    public static readonly string[] All = [MessageStatus, MessageReceived, CampaignCompleted, ContactOptedOut];
}

/// <summary>
/// Outgoing webhooks for external applications. Events are stored as deliveries (outbox pattern) and sent by
/// <see cref="Background.WebhookDispatcher"/> with retries and an HMAC-SHA256 signature header.
/// </summary>
public class WebhookService(AppDbContext db, IHttpClientFactory httpFactory, ILogger<WebhookService> logger)
{
    public const string SignatureHeader = "X-MedhaPlus-Signature";
    public const int MaxAttempts = 6;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Adds deliveries to the change tracker; they are persisted with the caller's SaveChanges.</summary>
    public async Task EnqueueAsync(string evt, object data, CancellationToken ct = default)
    {
        var subs = await db.WebhookSubscriptions.AsNoTracking()
            .Where(s => s.Active && (s.Events.Contains(evt) || s.Events.Contains("*")))
            .Select(s => s.Id).ToListAsync(ct);
        if (subs.Count == 0) return;
        var payload = JsonSerializer.Serialize(new { id = Guid.NewGuid(), @event = evt, createdAt = DateTime.UtcNow, data }, Json);
        foreach (var id in subs)
            db.WebhookDeliveries.Add(new WebhookDelivery { SubscriptionId = id, Event = evt, Payload = payload });
    }

    public static string Sign(string secret, string payload) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload)));

    /// <summary>Sends due deliveries. Returns how many were attempted.</summary>
    public async Task<int> DispatchDueAsync(int max, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var due = await db.WebhookDeliveries
            .Where(d => d.Status == DeliveryStatus.Pending && d.NextAttemptAt <= now)
            .OrderBy(d => d.NextAttemptAt).Take(max).ToListAsync(ct);
        if (due.Count == 0) return 0;

        var subIds = due.Select(d => d.SubscriptionId).Distinct().ToList();
        var subs = await db.WebhookSubscriptions.Where(s => subIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var client = httpFactory.CreateClient("webhooks");

        foreach (var d in due)
        {
            d.Attempts++;
            if (!subs.TryGetValue(d.SubscriptionId, out var sub) || !sub.Active)
            {
                d.Status = DeliveryStatus.Failed;
                d.LastError = "Subscription removed or inactive";
                continue;
            }
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, sub.Url) { Content = new StringContent(d.Payload, Encoding.UTF8, "application/json") };
                req.Headers.Add(SignatureHeader, Sign(sub.Secret, d.Payload));
                req.Headers.Add("X-MedhaPlus-Event", d.Event);
                req.Headers.Add("X-MedhaPlus-Delivery", d.Id.ToString());
                using var res = await client.SendAsync(req, ct);
                d.LastStatusCode = (int)res.StatusCode;
                if (res.IsSuccessStatusCode)
                {
                    d.Status = DeliveryStatus.Delivered;
                    d.DeliveredAt = DateTime.UtcNow;
                    d.LastError = null;
                    continue;
                }
                d.LastError = $"HTTP {(int)res.StatusCode}";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                d.LastError = ex.Message;
            }
            if (d.Attempts >= MaxAttempts)
            {
                d.Status = DeliveryStatus.Failed;
                logger.LogWarning("Webhook delivery {Id} to {Url} failed permanently: {Error}", d.Id, sub.Url, d.LastError);
            }
            else
            {
                d.NextAttemptAt = DateTime.UtcNow.AddSeconds(Math.Pow(2, d.Attempts) * 15);
            }
        }
        await db.SaveChangesAsync(ct);
        return due.Count;
    }
}
