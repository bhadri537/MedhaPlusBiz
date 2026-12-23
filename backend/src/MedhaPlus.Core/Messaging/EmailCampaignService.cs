using MedhaPlus.Core.Common;
using MedhaPlus.Core.Contacts;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Recruitment;
using MedhaPlus.Core.Webhooks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Messaging;

/// <summary>Sends approved email campaigns. All people of one batch are in the same email, listed under To, Cc or Bcc.</summary>
public class EmailCampaignService(
    AppDbContext db,
    MessagingService messaging,
    IEmailSender sender,
    RecruitmentLinks links,
    WebhookService webhooks,
    IOptions<EmailOptions> emailOptions,
    IOptions<MessagingOptions> messagingOptions,
    IOptions<StorageOptions> storage,
    TimeProvider clock)
{
    public const string ProviderName = "email";
    /// <summary>Many email services refuse a message with more recipients than this.</summary>
    public const int MaxPerEmail = 100;
    /// <summary>Attachment and pictures together. Encoding adds a third, and many mail services stop at 25 MB.</summary>
    public const long MaxFileBytes = 18 * 1024 * 1024;
    private readonly MessagingOptions _opt = messagingOptions.Value;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Sends the next due email. Returns the number of people it was for, or 0 when nothing is due.</summary>
    public async Task<int> SendNextAsync(CancellationToken ct)
    {
        if (!emailOptions.Value.IsConfigured) return 0;
        var claimed = await db.OutboundMessages.FromSqlRaw("""
            UPDATE "OutboundMessages" SET "Status" = 'Sending', "LockedAt" = {0}
            WHERE "Id" IN (
                SELECT m."Id" FROM "OutboundMessages" m
                JOIN (SELECT "CampaignId", "MailBatch" FROM "OutboundMessages"
                      WHERE "Provider" = 'email' AND "Status" = 'Queued' AND "NextAttemptAt" <= {0}
                      ORDER BY "NextAttemptAt", "CampaignId", "MailBatch" LIMIT 1) n
                  ON m."CampaignId" = n."CampaignId" AND m."MailBatch" = n."MailBatch"
                WHERE m."Provider" = 'email' AND m."Status" = 'Queued' AND m."NextAttemptAt" <= {0}
                FOR UPDATE OF m SKIP LOCKED)
            RETURNING *
            """, Now).ToListAsync(ct);
        if (claimed.Count == 0) return 0;

        var campaignId = claimed[0].CampaignId;
        var campaign = await db.Campaigns.FirstAsync(c => c.Id == campaignId, ct);
        var ready = await StillAllowedAsync(claimed, ct);
        if (ready.Count > 0)
        {
            foreach (var m in ready) m.Attempts++;
            var (text, html, images, attachment, problem) = Content(ready[0].Body, campaign);
            var result = problem is not null
                ? new SharedEmailResult(new EmailResult(EmailOutcome.PermanentFailure, null, problem), new Dictionary<string, EmailResult>())
                : await sender.SendSharedAsync(new SharedEmail(
                    ready.OrderBy(m => m.MailField).ThenBy(m => m.RecipientName).Select(m => new EmailRecipient(m.Recipient, m.RecipientName, m.MailField ?? MailField.Bcc)).ToList(),
                    campaign.Subject ?? "", text, ready.Count == 1 ? links.UnsubscribeUrl(links.EmailHash(ready[0].Recipient)) : null, attachment, html, images), ct);
            foreach (var m in ready) Apply(m, result.Refused.GetValueOrDefault(m.Recipient) ?? result.Result);
        }
        // The email is out by now, so its result is saved even when the server is shutting down.
        foreach (var m in claimed) await webhooks.EnqueueAsync(WebhookEvents.MessageStatus, MessagingService.StatusPayload(m), CancellationToken.None);
        await db.SaveChangesAsync(CancellationToken.None);
        await messaging.CompleteFinishedCampaignsAsync(CancellationToken.None);
        return Math.Max(1, ready.Count);
    }

    /// <summary>People may have opted out, or changed their address, after the campaign was prepared.</summary>
    private async Task<List<OutboundMessage>> StillAllowedAsync(List<OutboundMessage> messages, CancellationToken ct)
    {
        var ids = messages.Select(m => m.ContactId).ToList();
        var contacts = await db.Contacts.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        // Typed-in addresses have no contact, but the opt-out list still applies to them.
        var hashes = contacts.Values.SelectMany(c => new[] { c.PhoneHash, c.EmailHash })
            .Concat(messages.Where(m => m.ContactId is null).Select(m => (string?)links.EmailHash(m.Recipient))).ToList();
        var optedOut = (await db.OptOuts.Where(o => hashes.Contains(o.PhoneHash)).Select(o => o.PhoneHash).ToListAsync(ct)).ToHashSet();
        var ready = new List<OutboundMessage>();
        foreach (var m in messages)
        {
            if (m.ContactId is null)
            {
                if (optedOut.Contains(links.EmailHash(m.Recipient))) (m.Status, m.StatusReason) = (MessageStatus.Skipped, "Recipient opted out");
                else ready.Add(m);
                continue;
            }
            var c = contacts.GetValueOrDefault(m.ContactId.Value);
            var reason = c is null ? "Contact deleted"
                : c.OptedOutAt is not null || optedOut.Contains(c.PhoneHash) || (c.EmailHash is not null && optedOut.Contains(c.EmailHash)) ? "Recipient opted out"
                : _opt.RequireConsent && !c.ConsentGiven ? "No consent recorded for this contact"
                : !AutoGroupService.HasValidMail(c) || !string.Equals(c.Email, m.Recipient, StringComparison.OrdinalIgnoreCase) ? "The email address was changed after this message was prepared"
                : null;
            if (reason is null) ready.Add(m);
            else (m.Status, m.StatusReason) = (MessageStatus.Skipped, reason);
        }
        return ready;
    }

    private void Apply(OutboundMessage m, EmailResult r)
    {
        if (r.Outcome == EmailOutcome.Accepted)
        {
            m.Status = MessageStatus.Sent;
            m.SentAt = Now;
            m.ProviderMessageId = r.MessageId;
            m.StatusReason = null;
        }
        else if (r.Outcome == EmailOutcome.TemporaryFailure && m.Attempts < _opt.MaxAttempts)
        {
            m.Status = MessageStatus.Queued;
            m.NextAttemptAt = Now.AddSeconds(_opt.RetryBaseSeconds * Math.Pow(4, m.Attempts - 1));
            m.StatusReason = $"Retry {m.Attempts}/{_opt.MaxAttempts - 1} scheduled: {r.Error}";
        }
        else
        {
            m.Status = MessageStatus.Failed;
            m.FailedAt = Now;
            m.StatusReason = r.Outcome == EmailOutcome.InvalidAddress ? "The mail server rejected this address: " + r.Error : r.Error;
        }
    }

    /// <summary>Uploaded files are attached and pictures embedded. A link to a file elsewhere is added to the text.</summary>
    private (string Text, string? Html, List<InlineImage> Images, string? Attachment, string? Problem) Content(string text, Campaign campaign)
    {
        var folder = Path.GetFullPath(storage.Value.MediaPath);
        var (html, images) = campaign.BodyHtml is { } h ? EmailHtml.ForEmail(h, folder) : (null, []);
        string? attachment = null;
        if (!string.IsNullOrWhiteSpace(campaign.MediaUrl))
        {
            if (campaign.MediaUrl.StartsWith(EmailHtml.MediaPrefix, StringComparison.OrdinalIgnoreCase)) attachment = Path.Combine(folder, Path.GetFileName(campaign.MediaUrl));
            else
            {
                text = $"{text}\n\n{campaign.MediaUrl}".Trim();
                if (html is not null) html += $"<p>{System.Net.WebUtility.HtmlEncode(campaign.MediaUrl)}</p>";
            }
        }
        var missing = images.Select(i => i.Path).Append(attachment).Any(p => p is not null && !File.Exists(p));
        return (text, html, images, attachment, missing ? "An attached file or picture is no longer on the server." : null);
    }

    /// <summary>Finds missing and too large files while the campaign is still a draft.</summary>
    public static void CheckFiles(string? html, string? mediaUrl, StorageOptions storage)
    {
        var names = html is null ? [] : EmailHtml.MediaFiles(html);
        if (mediaUrl?.StartsWith(EmailHtml.MediaPrefix, StringComparison.OrdinalIgnoreCase) == true) names.Add(Path.GetFileName(mediaUrl));
        var files = names.Select(n => new FileInfo(Path.Combine(Path.GetFullPath(storage.MediaPath), n))).ToList();
        if (files.Any(f => !f.Exists)) throw new ValidationException("An attached file or picture is no longer on the server. Add it again.");
        if (files.Sum(f => f.Length) > MaxFileBytes) throw new ValidationException($"The attachment and pictures are larger than {MaxFileBytes / 1024 / 1024} MB together. Most mail services refuse such emails.");
    }

    /// <summary>
    /// A worker that stopped mid-send may or may not have delivered the email. It is reported as failed rather than
    /// sent again automatically, so nobody gets it twice.
    /// </summary>
    public async Task RecoverInterruptedAsync(CancellationToken ct)
    {
        var cutoff = Now.AddMinutes(-10);
        var stuck = await db.OutboundMessages.Where(m => m.Provider == ProviderName && m.Status == MessageStatus.Sending && m.LockedAt < cutoff).ToListAsync(ct);
        foreach (var m in stuck)
        {
            m.Status = MessageStatus.Failed;
            m.FailedAt = Now;
            m.StatusReason = "The server stopped while sending. This email may already have been delivered.";
        }
        if (stuck.Count > 0) await db.SaveChangesAsync(ct);
    }
}
