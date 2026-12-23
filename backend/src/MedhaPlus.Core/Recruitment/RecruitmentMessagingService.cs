using MedhaPlus.Core.Common;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Messaging;
using MedhaPlus.Core.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Recruitment;

public record RecruitmentSendRequest(List<Guid> ContactIds, bool Email, bool WhatsApp, string? EmailSubject, string? EmailBody, string? WhatsAppBody);

public record SkippedRecipient(Guid ContactId, string Name, string Reason);

public record RenderedMessage(Guid ContactId, string Name, string? Subject, string Body);

public record ChannelPlan(int Ready, List<SkippedRecipient> Skipped, List<string> MissingVariables, List<RenderedMessage> Samples);

public record SendPlan(ChannelPlan? Email, ChannelPlan? WhatsApp, string? Blocker);

public record RunCounts(int Total, int Pending, int LinkOpened, int Sent, int Failed, int Invalid, int Cancelled);

/// <param name="AvailableAt">When the current batch unlocks; null when it is open now or nothing is pending.</param>
public record WhatsAppQueue(Guid RunId, DateTime CreatedAt, string CreatedBy, int BatchSize, int BatchDelayMinutes, RunCounts Counts,
    int? CurrentBatch, int BatchCount, DateTime? AvailableAt, List<RecruitmentMessage> Current, List<RecruitmentMessage> AwaitingConfirmation);

public enum WhatsAppResult { Sent, Failed, Invalid, Skipped }

public record RecruitmentSummary(int Contacts, int ActiveContacts, int OptedOut, int WithoutConsent, int EmailsSent, int EmailsFailed, int EmailsWaiting,
    int WhatsAppInitiated, int WhatsAppConfirmed, int WhatsAppFailed, int InvalidEmails, int InvalidMobiles, int PendingEmail, int PendingWhatsApp,
    DateTime? LastEmailSentAt, DateTime? LastWhatsAppSentAt, DateTime? LastWhatsAppOpenedAt, bool EmailConfigured, bool BounceWebhookConfigured,
    int WhatsAppUsedToday, int WhatsAppDailyLimit);

public record EmailEvent(string Kind, string? Email, string? MessageId, string? Reason);

/// <summary>Plans, sends and tracks tutor recruitment advertisements on both channels.</summary>
public class RecruitmentMessagingService(
    AppDbContext db,
    RecruitmentLinks links,
    RecruitmentContactService contactService,
    IEmailSender emailSender,
    IOptions<EmailOptions> emailOptions,
    IOptions<MessagingOptions> messagingOptions,
    TimeProvider clock)
{
    public const string SystemActor = "system";
    private const string NotOnWhatsApp = "Reported as not on WhatsApp";
    private const int MaxEmailAttempts = 3;
    private const int MaxSelection = 5000;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<RecruitmentSettings> GetSettingsAsync(CancellationToken ct) =>
        await db.RecruitmentSettings.FirstOrDefaultAsync(ct) ?? new RecruitmentSettings();

    public async Task<RecruitmentSettings> SaveSettingsAsync(RecruitmentSettings s, string actor, CancellationToken ct)
    {
        if (s.BatchSize is < 1 or > RecruitmentSettings.MaxBatchSize) throw new ValidationException($"Batch size must be between 1 and {RecruitmentSettings.MaxBatchSize}.");
        if (s.BatchDelayMinutes is < 1 or > 1440) throw new ValidationException("The delay between batches must be between 1 and 1440 minutes.");
        if (s.DailyMessageLimit is < RecruitmentSettings.MinMessageLimit or > RecruitmentSettings.MaxMessageLimit)
            throw new ValidationException($"The message limit must be between {RecruitmentSettings.MinMessageLimit} and {RecruitmentSettings.MaxMessageLimit}.");
        if (s.DuplicateWindowDays is < 0 or > 365) throw new ValidationException("The duplicate period must be between 0 and 365 days.");
        var row = await db.RecruitmentSettings.FirstOrDefaultAsync(ct);
        if (row is null) db.RecruitmentSettings.Add(row = new RecruitmentSettings());
        row.BatchSize = s.BatchSize;
        row.BatchDelayMinutes = s.BatchDelayMinutes;
        row.DailyMessageLimit = s.DailyMessageLimit;
        row.DuplicateWindowDays = s.DuplicateWindowDays;
        Audit(actor, "SettingsUpdated", details: $"batch size {s.BatchSize}, delay {s.BatchDelayMinutes} min, limit {s.DailyMessageLimit} per 24 h, duplicate period {s.DuplicateWindowDays} days");
        await db.SaveChangesAsync(ct);
        return row;
    }

    // ---------------------------------------------------------------- planning

    /// <summary>Shows exactly who would be messaged, who is left out and why. Changes nothing.</summary>
    public async Task<SendPlan> PreviewAsync(RecruitmentSendRequest req, CancellationToken ct)
    {
        var settings = await GetSettingsAsync(ct);
        var (email, whatsApp) = await PlanAsync(req, settings, ct);
        string? blocker = null;
        if (req.Email && !emailOptions.Value.IsConfigured) blocker = "Email is not set up on the server yet. Add the SMTP settings, or send through WhatsApp only.";
        else if (whatsApp?.Ready.Count > 0 && await HasPendingWhatsAppAsync(ct)) blocker = "Finish or cancel the WhatsApp batches already in progress before starting new ones.";
        return new SendPlan(email?.ToPlan(), whatsApp?.ToPlan(), blocker);
    }

    public async Task<RecruitmentRun> StartAsync(RecruitmentSendRequest req, string actor, CancellationToken ct)
    {
        if (req.Email && !emailOptions.Value.IsConfigured) throw new ValidationException("Email is not set up on the server yet.");
        return await LockedAsync(async () =>
        {
            var settings = await GetSettingsAsync(ct);
            var (email, whatsApp) = await PlanAsync(req, settings, ct);
            if ((email?.Ready.Count ?? 0) + (whatsApp?.Ready.Count ?? 0) == 0) throw new ValidationException("None of the selected contacts can be messaged. Open the preview to see why.");
            if (whatsApp?.Ready.Count > 0 && await HasPendingWhatsAppAsync(ct))
                throw new ConflictException("Finish or cancel the WhatsApp batches already in progress before starting new ones.");

            var run = NewRun(settings, actor);
            run.EmailSubject = req.Email ? req.EmailSubject : null;
            run.EmailBody = req.Email ? req.EmailBody : null;
            run.WhatsAppBody = req.WhatsApp ? req.WhatsAppBody : null;
            db.RecruitmentRuns.Add(run);
            foreach (var (c, subject, body) in email?.Ready ?? [])
            {
                run.Messages.Add(NewMessage(run, c, RecruitmentChannel.Email, c.Email!, c.EmailHash!, subject, body));
                c.EmailStatus = EmailContactStatus.Pending;
            }
            var i = 0;
            foreach (var (c, _, body) in whatsApp?.Ready ?? [])
            {
                var m = NewMessage(run, c, RecruitmentChannel.WhatsApp, c.E164!, c.PhoneHash!, null, body);
                m.BatchNumber = i++ / run.BatchSize + 1;
                run.Messages.Add(m);
                c.WhatsAppStatus = WhatsAppContactStatus.Pending;
            }
            Audit(actor, "SendStarted", run: run, details: string.Join("; ", new[] { Describe("Email", email), Describe("WhatsApp", whatsApp) }.Where(s => s is not null)));
            await db.SaveChangesAsync(ct);
            return run;
        }, ct);

        static string? Describe(string name, Plan? p) => p is null ? null
            : $"{name}: {p.Ready.Count} queued" + (p.Skipped.Count == 0 ? "" : $", {p.Skipped.Count} left out ({string.Join(", ", p.Skipped.GroupBy(s => s.Reason).Select(g => $"{g.Key}: {g.Count()}"))})");
    }

    private sealed class Plan
    {
        public List<(RecruitmentContact Contact, string? Subject, string Body)> Ready { get; } = [];
        public List<SkippedRecipient> Skipped { get; } = [];
        public HashSet<string> Missing { get; } = new(StringComparer.OrdinalIgnoreCase);
        public ChannelPlan ToPlan() => new(Ready.Count, Skipped, Missing.ToList(),
            Ready.Take(5).Select(r => new RenderedMessage(r.Contact.Id, r.Contact.Name, r.Subject, r.Body)).ToList());
    }

    private async Task<(Plan? Email, Plan? WhatsApp)> PlanAsync(RecruitmentSendRequest req, RecruitmentSettings settings, CancellationToken ct)
    {
        if (!req.Email && !req.WhatsApp) throw new ValidationException("Choose email, WhatsApp or both.");
        if (req.Email && string.IsNullOrWhiteSpace(req.EmailSubject)) throw new ValidationException("Enter an email subject.");
        if (req.Email && string.IsNullOrWhiteSpace(req.EmailBody)) throw new ValidationException("Enter the email message.");
        if (req.WhatsApp && string.IsNullOrWhiteSpace(req.WhatsAppBody)) throw new ValidationException("Enter the WhatsApp message.");
        if (req.WhatsAppBody?.Length > 3000) throw new ValidationException("The WhatsApp message is too long for a link. Keep it under 3,000 characters.");
        var ids = (req.ContactIds ?? []).Distinct().ToList();
        if (ids.Count == 0) throw new ValidationException("Select at least one contact.");
        if (ids.Count > MaxSelection) throw new ValidationException($"Select at most {MaxSelection:N0} contacts at a time.");

        var contacts = await db.RecruitmentContacts.Where(c => ids.Contains(c.Id)).OrderBy(c => c.Name).ThenBy(c => c.Id).ToListAsync(ct);
        var email = req.Email ? await PlanChannelAsync(RecruitmentChannel.Email, contacts, req.EmailSubject, req.EmailBody!, null, settings, ct) : null;
        var remaining = Math.Max(0, settings.DailyMessageLimit - (req.WhatsApp ? await WhatsAppUsedTodayAsync(ct) : 0));
        var whatsApp = req.WhatsApp ? await PlanChannelAsync(RecruitmentChannel.WhatsApp, contacts, null, req.WhatsAppBody!, remaining, settings, ct) : null;
        return (email, whatsApp);
    }

    private async Task<Plan> PlanChannelAsync(RecruitmentChannel channel, List<RecruitmentContact> contacts, string? subject, string body,
        int? remaining, RecruitmentSettings settings, CancellationToken ct)
    {
        var plan = new Plan();
        var hashes = contacts.Select(c => HashFor(c, channel)).Where(h => h is not null).Select(h => h!).ToList();
        var suppressed = await SuppressedAsync(contacts, ct);
        var recent = await RecentAsync(channel, hashes, settings, ct);
        foreach (var c in contacts)
        {
            var reason = BlockReason(c, channel, suppressed) ?? recent.GetValueOrDefault(HashFor(c, channel)!);
            if (reason is null && remaining is { } left && plan.Ready.Count >= left) reason = $"Over the limit of {settings.DailyMessageLimit} WhatsApp messages in 24 hours";
            var values = Values(c);
            var text = TemplateRenderer.Render(body, values);
            var title = subject is null ? null : TemplateRenderer.Render(subject, values);
            if (reason is null && text.Text.Length == 0) reason = "The message is empty for this contact";
            if (reason is not null)
            {
                plan.Skipped.Add(new SkippedRecipient(c.Id, c.Name, reason));
                continue;
            }
            plan.Missing.UnionWith(text.MissingVariables.Concat(title?.MissingVariables ?? []));
            plan.Ready.Add((c, title?.Text.ReplaceLineEndings(" "), text.Text));
        }
        return plan;
    }

    private static Dictionary<string, string?> Values(RecruitmentContact c) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Name"] = c.Name,
        ["FirstName"] = c.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(),
        ["City"] = c.City, ["Email"] = c.Email, ["Phone"] = c.E164, ["Mobile"] = c.Mobile, ["CountryCode"] = c.CountryCode,
    };

    private static string? HashFor(RecruitmentContact c, RecruitmentChannel channel) => channel == RecruitmentChannel.Email ? c.EmailHash : c.PhoneHash;

    /// <summary>Rules checked when planning, and again at the moment of sending because contacts change in between.</summary>
    private string? BlockReason(RecruitmentContact c, RecruitmentChannel channel, ISet<string> suppressed)
    {
        if (!c.IsActive) return "Deactivated";
        if (c.OptedOutAt is not null || (c.EmailHash is not null && suppressed.Contains(c.EmailHash)) || (c.PhoneHash is not null && suppressed.Contains(c.PhoneHash))) return "Opted out";
        if (messagingOptions.Value.RequireConsent && !c.ConsentGiven) return "No consent recorded";
        if (channel == RecruitmentChannel.Email)
            return c.Email is null ? "No email address" : c.EmailHash is null || c.EmailIssue is not null ? "Invalid email address" : null;
        return c.Mobile is null ? "No mobile number" : c.PhoneHash is null || c.PhoneIssue is not null ? "Invalid mobile number" : null;
    }

    private async Task<HashSet<string>> SuppressedAsync(IEnumerable<RecruitmentContact> contacts, CancellationToken ct)
    {
        var hashes = contacts.SelectMany(c => new[] { c.EmailHash, c.PhoneHash }).Where(h => h is not null).ToList();
        return (await db.OptOuts.Where(o => hashes.Contains(o.PhoneHash)).Select(o => o.PhoneHash).ToListAsync(ct)).ToHashSet();
    }

    /// <summary>Goes by address rather than contact, so deleting and adding a contact again does not get around it.</summary>
    private async Task<Dictionary<string, string>> RecentAsync(RecruitmentChannel channel, List<string> hashes, RecruitmentSettings settings, CancellationToken ct)
    {
        var since = Now.AddDays(-settings.DuplicateWindowDays);
        var found = await db.RecruitmentMessages.AsNoTracking()
            .Where(m => m.Channel == channel && hashes.Contains(m.RecipientHash) &&
                        (m.Status == RecruitmentMessageStatus.Pending || m.Status == RecruitmentMessageStatus.Sending ||
                         (m.Status == RecruitmentMessageStatus.LinkOpened && m.LinkOpenedAt >= since) || (m.Status == RecruitmentMessageStatus.Sent && m.SentAt >= since)))
            .Select(m => new { m.RecipientHash, m.Status }).ToListAsync(ct);
        var result = new Dictionary<string, string>();
        foreach (var m in found)
            result[m.RecipientHash] = m.Status switch
            {
                RecruitmentMessageStatus.Sent => $"Already sent in the last {settings.DuplicateWindowDays} days",
                RecruitmentMessageStatus.LinkOpened => "WhatsApp was opened recently but the result was not confirmed",
                _ => "Already waiting to be sent",
            };
        return result;
    }

    private Task<bool> HasPendingWhatsAppAsync(CancellationToken ct) =>
        db.RecruitmentMessages.AnyAsync(m => m.Channel == RecruitmentChannel.WhatsApp && m.Status == RecruitmentMessageStatus.Pending, ct);

    private Task<int> WhatsAppUsedTodayAsync(CancellationToken ct)
    {
        var since = Now.AddHours(-24);
        return db.RecruitmentMessages.CountAsync(m => m.Channel == RecruitmentChannel.WhatsApp && m.QueuedAt >= since && m.Status != RecruitmentMessageStatus.Cancelled, ct);
    }

    private RecruitmentRun NewRun(RecruitmentSettings s, string actor) =>
        new() { BatchSize = s.BatchSize, BatchDelayMinutes = s.BatchDelayMinutes, CreatedBy = actor, CreatedAt = Now };

    private RecruitmentMessage NewMessage(RecruitmentRun run, RecruitmentContact c, RecruitmentChannel channel, string to, string hash, string? subject, string body) => new()
    {
        Run = run, RunId = run.Id, ContactId = c.Id, ContactName = c.Name, Channel = channel, Recipient = to, RecipientHash = hash,
        Subject = subject, Body = body, QueuedAt = Now, NextAttemptAt = Now, CreatedAt = Now,
    };

    // ---------------------------------------------------------------- cancel and retry

    public async Task<int> CancelAsync(Guid runId, string actor, CancellationToken ct) => await LockedAsync(async () =>
    {
        var run = await db.RecruitmentRuns.FirstOrDefaultAsync(r => r.Id == runId, ct) ?? throw new NotFoundException("Send not found.");
        var waiting = await db.RecruitmentMessages.Where(m => m.RunId == runId && m.Status == RecruitmentMessageStatus.Pending).ToListAsync(ct);
        foreach (var m in waiting) { m.Status = RecruitmentMessageStatus.Cancelled; m.Error = "Cancelled by admin"; }
        run.CancelledAt = Now;
        Audit(actor, "SendCancelled", run: run, details: $"{waiting.Count} messages were not sent");
        await db.SaveChangesAsync(ct);
        await RefreshContactsAsync(waiting, ct);
        return waiting.Count;
    }, ct);

    /// <summary>Queues failed messages again. WhatsApp retries go to the end of the batches in progress, or start new ones.</summary>
    public async Task<(int Requeued, List<SkippedRecipient> Skipped)> RetryAsync(List<Guid>? messageIds, RecruitmentChannel? channel, string actor, CancellationToken ct) =>
        await LockedAsync(async () =>
        {
            var settings = await GetSettingsAsync(ct);
            var failed = await db.RecruitmentMessages.Include(m => m.Contact)
                .Where(m => (m.Status == RecruitmentMessageStatus.Failed || m.Status == RecruitmentMessageStatus.Bounced) &&
                            (messageIds == null || messageIds.Contains(m.Id)) && (channel == null || m.Channel == channel))
                .OrderByDescending(m => m.CreatedAt).Take(MaxSelection).ToListAsync(ct);
            var suppressed = await SuppressedAsync(failed.Where(m => m.Contact is not null).Select(m => m.Contact!), ct);
            var remaining = Math.Max(0, settings.DailyMessageLimit - await WhatsAppUsedTodayAsync(ct));
            var ready = new List<RecruitmentMessage>();
            var skipped = new List<SkippedRecipient>();
            foreach (var group in failed.GroupBy(m => m.Channel))
            {
                var hashes = group.Select(m => m.RecipientHash).Distinct().ToList();
                var recent = await RecentAsync(group.Key, hashes, settings, ct);
                var lastSent = await db.RecruitmentMessages.Where(m => m.Channel == group.Key && hashes.Contains(m.RecipientHash) && m.Status == RecruitmentMessageStatus.Sent)
                    .GroupBy(m => m.RecipientHash).Select(g => new { g.Key, At = g.Max(m => m.SentAt) }).ToDictionaryAsync(x => x.Key, x => x.At, ct);
                foreach (var m in group)
                {
                    var c = m.Contact;
                    var reason = c is null ? "Contact deleted"
                        : BlockReason(c, m.Channel, suppressed) ?? (HashFor(c, m.Channel) != m.RecipientHash ? "The address was changed; send a new message instead" : null)
                        ?? recent.GetValueOrDefault(m.RecipientHash) ?? (lastSent.GetValueOrDefault(m.RecipientHash) > m.CreatedAt ? "A later message was sent" : null);
                    // Messages from the last 24 hours are already part of the count.
                    var counts = m.Channel == RecruitmentChannel.WhatsApp && m.QueuedAt < Now.AddHours(-24);
                    if (reason is null && counts && remaining == 0) reason = $"Over the limit of {settings.DailyMessageLimit} WhatsApp messages in 24 hours";
                    if (reason is not null)
                    {
                        skipped.Add(new SkippedRecipient(m.ContactId ?? Guid.Empty, m.ContactName, reason));
                        continue;
                    }
                    if (counts) remaining--;
                    recent[m.RecipientHash] = "Already waiting to be sent"; // one retry per address
                    ready.Add(m);
                }
            }
            if (ready.Any(m => m.Channel == RecruitmentChannel.Email) && !emailOptions.Value.IsConfigured) throw new ValidationException("Email is not set up on the server yet.");

            var whatsApp = ready.Where(m => m.Channel == RecruitmentChannel.WhatsApp).OrderBy(m => m.ContactName).ToList();
            if (whatsApp.Count > 0)
            {
                var run = await db.RecruitmentRuns.Where(r => r.Messages.Any(m => m.Channel == RecruitmentChannel.WhatsApp && m.Status == RecruitmentMessageStatus.Pending)).FirstOrDefaultAsync(ct);
                var next = 1;
                if (run is null) db.RecruitmentRuns.Add(run = NewRun(settings, actor));
                else next = (await db.RecruitmentMessages.Where(m => m.RunId == run.Id).MaxAsync(m => m.BatchNumber, ct) ?? 0) + 1;
                for (var i = 0; i < whatsApp.Count; i++)
                {
                    whatsApp[i].Run = run;
                    whatsApp[i].BatchNumber = next + i / run.BatchSize;
                }
            }
            foreach (var m in ready)
            {
                m.Status = RecruitmentMessageStatus.Pending;
                m.Attempts = 0;
                m.QueuedAt = m.NextAttemptAt = Now;
                m.FailedAt = null;
                m.SentAt = null;
                m.ProviderMessageId = null;
                Audit(actor, "RetryQueued", m, m.Error);
                m.Error = null;
            }
            await db.SaveChangesAsync(ct);
            await RefreshContactsAsync(ready, ct);
            return (ready.Count, skipped);
        }, ct);

    // ---------------------------------------------------------------- WhatsApp click-to-chat

    /// <summary>The send that still has WhatsApp messages to open or confirm, or null.</summary>
    public async Task<WhatsAppQueue?> GetQueueAsync(CancellationToken ct)
    {
        var run = await db.RecruitmentRuns.AsNoTracking()
            .Where(r => r.Messages.Any(m => m.Channel == RecruitmentChannel.WhatsApp && m.Status == RecruitmentMessageStatus.Pending)).FirstOrDefaultAsync(ct)
            ?? await db.RecruitmentRuns.AsNoTracking()
                .Where(r => r.Messages.Any(m => m.Channel == RecruitmentChannel.WhatsApp && m.Status == RecruitmentMessageStatus.LinkOpened))
                .OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(ct);
        if (run is null) return null;
        var states = await db.RecruitmentMessages.AsNoTracking().Where(m => m.RunId == run.Id && m.Channel == RecruitmentChannel.WhatsApp)
            .GroupBy(m => m.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int C(RecruitmentMessageStatus s) => states.FirstOrDefault(x => x.Key == s)?.Count ?? 0;
        var counts = new RunCounts(states.Sum(s => s.Count), C(RecruitmentMessageStatus.Pending), C(RecruitmentMessageStatus.LinkOpened),
            C(RecruitmentMessageStatus.Sent), C(RecruitmentMessageStatus.Failed), C(RecruitmentMessageStatus.Invalid), C(RecruitmentMessageStatus.Cancelled));

        var (batch, availableAt) = await CurrentBatchAsync(run, ct);
        var current = batch is null ? [] : await db.RecruitmentMessages.AsNoTracking()
            .Where(m => m.RunId == run.Id && m.BatchNumber == batch && m.Status == RecruitmentMessageStatus.Pending).OrderBy(m => m.ContactName).ThenBy(m => m.Id).ToListAsync(ct);
        // Unconfirmed messages of earlier sends are included, or nobody would ever be asked about them.
        var opened = await db.RecruitmentMessages.AsNoTracking()
            .Where(m => m.Channel == RecruitmentChannel.WhatsApp && m.Status == RecruitmentMessageStatus.LinkOpened).OrderByDescending(m => m.LinkOpenedAt).Take(500).ToListAsync(ct);
        var batches = await db.RecruitmentMessages.Where(m => m.RunId == run.Id).MaxAsync(m => m.BatchNumber, ct) ?? 0;
        return new WhatsAppQueue(run.Id, run.CreatedAt, run.CreatedBy, run.BatchSize, run.BatchDelayMinutes, counts, batch, batches, availableAt, current, opened);
    }

    /// <summary>
    /// The first batch with unopened messages. It unlocks once the delay has passed since the last link opened in
    /// another batch, including a batch of an earlier send, so starting a new send does not skip the wait.
    /// </summary>
    private async Task<(int? Batch, DateTime? AvailableAt)> CurrentBatchAsync(RecruitmentRun run, CancellationToken ct)
    {
        var batch = await db.RecruitmentMessages.Where(m => m.RunId == run.Id && m.Channel == RecruitmentChannel.WhatsApp && m.Status == RecruitmentMessageStatus.Pending)
            .MinAsync(m => m.BatchNumber, ct);
        if (batch is null || run.LastOpenedBatch == batch) return (batch, null);
        var last = run.LastOpenedAt ?? await db.RecruitmentRuns.Where(r => r.Id != run.Id).MaxAsync(r => r.LastOpenedAt, ct);
        var available = last?.AddMinutes(run.BatchDelayMinutes);
        return (batch, available > Now ? available : null);
    }

    /// <summary>Returns the click-to-chat link and records that it was opened. It is not marked as sent.</summary>
    public async Task<string> OpenLinkAsync(Guid messageId, string actor, CancellationToken ct)
    {
        var (link, problem) = await LockedAsync<(string?, string?)>(async () =>
        {
            var m = await WhatsAppMessageAsync(messageId, ct);
            if (m.Status is not (RecruitmentMessageStatus.Pending or RecruitmentMessageStatus.LinkOpened))
                throw new ConflictException($"This message is already {Label(m.Status)}.");
            var c = m.Contact;
            var reason = c is null ? "Contact deleted" : BlockReason(c, RecruitmentChannel.WhatsApp, await SuppressedAsync([c], ct))
                ?? (c.PhoneHash != m.RecipientHash ? "The mobile number was changed after this message was prepared" : null);
            if (reason is not null)
            {
                m.Status = RecruitmentMessageStatus.Cancelled;
                m.Error = reason;
                Audit(actor, "WhatsAppBlocked", m, reason);
                await db.SaveChangesAsync(ct);
                await RefreshContactsAsync([m], ct);
                return (null, $"Not opened: {reason}.");
            }

            var first = m.Status == RecruitmentMessageStatus.Pending;
            if (first)
            {
                var (batch, availableAt) = await CurrentBatchAsync(m.Run!, ct);
                if (m.BatchNumber != batch) throw new ConflictException($"Finish batch {batch} first.");
                if (availableAt is { } at) throw new ConflictException($"Batch {batch} opens in {Math.Ceiling((at - Now).TotalMinutes)} minutes.");
                m.Status = RecruitmentMessageStatus.LinkOpened;
                m.Attempts++;
                m.Run!.LastOpenedBatch = m.BatchNumber;
                m.Run.LastOpenedAt = Now;
            }
            m.LinkOpenedAt = Now;
            Audit(actor, first ? "WhatsAppLinkOpened" : "WhatsAppLinkOpenedAgain", m);
            await db.SaveChangesAsync(ct);
            await RefreshContactsAsync([m], ct);
            return (DeepLinkProvider.BuildLink(m.Recipient, m.Body), null);
        }, ct);
        return link ?? throw new ConflictException(problem!);
    }

    /// <summary>Records what the admin saw in WhatsApp. An outcome can be corrected later.</summary>
    public async Task<RecruitmentMessage> SetResultAsync(Guid messageId, WhatsAppResult result, string? error, string actor, CancellationToken ct) => await LockedAsync(async () =>
    {
        var m = await WhatsAppMessageAsync(messageId, ct);
        if (result == WhatsAppResult.Skipped)
        {
            if (m.Status is not (RecruitmentMessageStatus.Pending or RecruitmentMessageStatus.LinkOpened)) throw new ConflictException($"This message is already {Label(m.Status)}.");
        }
        else if (m.LinkOpenedAt is null || m.Status is RecruitmentMessageStatus.Pending or RecruitmentMessageStatus.Cancelled)
        {
            throw new ConflictException("Open the message in WhatsApp first.");
        }

        var note = string.IsNullOrWhiteSpace(error) ? null : error.Trim();
        m.SentAt = result == WhatsAppResult.Sent ? m.Status == RecruitmentMessageStatus.Sent ? m.SentAt : Now : null;
        m.FailedAt = result is WhatsAppResult.Failed or WhatsAppResult.Invalid ? Now : null;
        (m.Status, m.Error) = result switch
        {
            WhatsAppResult.Sent => (RecruitmentMessageStatus.Sent, null),
            WhatsAppResult.Failed => (RecruitmentMessageStatus.Failed, note ?? "Marked as failed by the admin"),
            WhatsAppResult.Invalid => (RecruitmentMessageStatus.Invalid, note ?? NotOnWhatsApp),
            _ => (RecruitmentMessageStatus.Cancelled, note ?? "Skipped by the admin"),
        };
        if (m.Contact is { } c && c.PhoneHash == m.RecipientHash)
        {
            if (result == WhatsAppResult.Invalid) c.PhoneIssue = NotOnWhatsApp;
            else if (c.PhoneIssue == NotOnWhatsApp && result == WhatsAppResult.Sent) c.PhoneIssue = null;
            if (result == WhatsAppResult.Sent && c.Status == RecruitmentStatus.New) c.Status = RecruitmentStatus.Contacted;
        }
        Audit(actor, result switch
        {
            WhatsAppResult.Sent => "WhatsAppConfirmedSent", WhatsAppResult.Failed => "WhatsAppFailed", WhatsAppResult.Invalid => "WhatsAppInvalidNumber", _ => "WhatsAppSkipped"
        }, m, m.Error);
        await db.SaveChangesAsync(ct);
        await RefreshContactsAsync([m], ct);
        return m;
    }, ct);

    private async Task<RecruitmentMessage> WhatsAppMessageAsync(Guid id, CancellationToken ct) =>
        await db.RecruitmentMessages.Include(m => m.Contact).Include(m => m.Run).FirstOrDefaultAsync(m => m.Id == id && m.Channel == RecruitmentChannel.WhatsApp, ct)
        ?? throw new NotFoundException("Message not found.");

    private static string Label(RecruitmentMessageStatus s) => s == RecruitmentMessageStatus.Sent ? "confirmed as sent" : s.ToString().ToLowerInvariant();

    // ---------------------------------------------------------------- email

    /// <summary>Sends the next due email. Returns false when nothing is due.</summary>
    public async Task<bool> SendNextEmailAsync(CancellationToken ct)
    {
        if (!emailOptions.Value.IsConfigured) return false;
        var claimed = await db.RecruitmentMessages.FromSqlRaw("""
            UPDATE "RecruitmentMessages" SET "Status" = 'Sending', "LockedAt" = {0}
            WHERE "Id" = (
                SELECT "Id" FROM "RecruitmentMessages"
                WHERE "Channel" = 'Email' AND "Status" = 'Pending' AND "NextAttemptAt" <= {0}
                ORDER BY "NextAttemptAt", "Id" LIMIT 1
                FOR UPDATE SKIP LOCKED)
            RETURNING *
            """, Now).ToListAsync(ct);
        if (claimed.Count == 0) return false;
        var m = claimed[0];

        var c = m.ContactId is { } id ? await db.RecruitmentContacts.FirstOrDefaultAsync(x => x.Id == id, ct) : null;
        var reason = c is null ? "Contact deleted" : BlockReason(c, RecruitmentChannel.Email, await SuppressedAsync([c], ct))
            ?? (c.EmailHash != m.RecipientHash ? "The email address was changed after this message was prepared" : null);
        if (reason is not null)
        {
            m.Status = RecruitmentMessageStatus.Cancelled;
            m.Error = reason;
            Audit(SystemActor, "EmailBlocked", m, reason);
        }
        else
        {
            m.Attempts++;
            var result = await emailSender.SendAsync(new EmailMessage(m.Recipient, m.ContactName, m.Subject ?? "", m.Body, links.UnsubscribeUrl(m.RecipientHash)), ct);
            ApplyEmailResult(m, c!, result);
        }
        // The email is out by now, so its result is saved even when the server is shutting down.
        await db.SaveChangesAsync(CancellationToken.None);
        await RefreshContactsAsync([m], CancellationToken.None);
        return true;
    }

    private void ApplyEmailResult(RecruitmentMessage m, RecruitmentContact c, EmailResult r)
    {
        m.Error = r.Error;
        switch (r.Outcome)
        {
            case EmailOutcome.Accepted:
                m.Status = RecruitmentMessageStatus.Sent;
                m.SentAt = Now;
                m.ProviderMessageId = r.MessageId;
                if (c.Status == RecruitmentStatus.New) c.Status = RecruitmentStatus.Contacted;
                Audit(SystemActor, "EmailSent", m);
                break;
            case EmailOutcome.TemporaryFailure when m.Attempts < MaxEmailAttempts:
                m.Status = RecruitmentMessageStatus.Pending;
                m.NextAttemptAt = Now.AddSeconds(messagingOptions.Value.RetryBaseSeconds * Math.Pow(4, m.Attempts - 1));
                Audit(SystemActor, "EmailDelayed", m, $"Attempt {m.Attempts} of {MaxEmailAttempts}: {r.Error}");
                break;
            case EmailOutcome.InvalidAddress:
                m.Status = RecruitmentMessageStatus.Invalid;
                m.FailedAt = Now;
                c.EmailIssue = Clip("The mail server rejected this address: " + r.Error);
                Audit(SystemActor, "EmailInvalidAddress", m, r.Error);
                break;
            default:
                m.Status = RecruitmentMessageStatus.Failed;
                m.FailedAt = Now;
                Audit(SystemActor, "EmailFailed", m, r.Error);
                break;
        }
    }

    /// <summary>
    /// A worker that stopped mid-send may or may not have delivered the email. It is reported as failed rather than
    /// sent again automatically, so nobody gets the advertisement twice.
    /// </summary>
    public async Task RecoverInterruptedEmailsAsync(CancellationToken ct)
    {
        var cutoff = Now.AddMinutes(-10);
        var stuck = await db.RecruitmentMessages.Where(m => m.Status == RecruitmentMessageStatus.Sending && m.LockedAt < cutoff).ToListAsync(ct);
        if (stuck.Count == 0) return;
        foreach (var m in stuck)
        {
            m.Status = RecruitmentMessageStatus.Failed;
            m.FailedAt = Now;
            m.Error = "The server stopped while sending. This email may already have been delivered.";
            Audit(SystemActor, "EmailFailed", m, m.Error);
        }
        await db.SaveChangesAsync(ct);
        await RefreshContactsAsync(stuck, ct);
    }

    /// <summary>Applies bounces, complaints and unsubscribes reported by the email service after it accepted a message.</summary>
    public async Task<int> ApplyEmailEventsAsync(IEnumerable<EmailEvent> events, CancellationToken ct)
    {
        var applied = 0;
        foreach (var e in events)
        {
            var hash = string.IsNullOrWhiteSpace(e.Email) ? null : links.EmailHash(e.Email);
            var m = e.MessageId is null ? null : await db.RecruitmentMessages.Include(x => x.Contact).FirstOrDefaultAsync(x => x.ProviderMessageId == e.MessageId, ct);
            m ??= hash is null ? null : await db.RecruitmentMessages.Include(x => x.Contact)
                .Where(x => x.Channel == RecruitmentChannel.Email && x.RecipientHash == hash && x.SentAt != null).OrderByDescending(x => x.SentAt).FirstOrDefaultAsync(ct);
            hash = m?.RecipientHash ?? hash;
            // The service may also be used for other mail; only addresses we wrote to are our business.
            if (m is null || hash is null) continue;

            if (e.Kind is "optout" or "complaint")
            {
                await contactService.OptOutByEmailHashAsync(hash, e.Kind == "complaint" ? "Reported as spam" : "Unsubscribed", "email-service", ct);
                applied++;
                continue;
            }
            if (m.Status != RecruitmentMessageStatus.Sent) continue;
            var hard = e.Kind == "hard";
            m.Status = RecruitmentMessageStatus.Bounced;
            m.FailedAt = Now;
            m.Error = Clip(e.Reason ?? (hard ? "The address does not exist" : "The message was returned"));
            if (hard && m.Contact is { } c && c.EmailHash == hash) c.EmailIssue = Clip("Email was returned: " + m.Error);
            Audit("email-service", "EmailBounced", m, (hard ? "Permanent: " : "Temporary: ") + m.Error);
            await db.SaveChangesAsync(ct);
            await RefreshContactsAsync([m], ct);
            applied++;
        }
        return applied;
    }

    // ---------------------------------------------------------------- dashboard

    public async Task<RecruitmentSummary> GetSummaryAsync(CancellationToken ct)
    {
        var contacts = db.RecruitmentContacts.AsNoTracking();
        var messages = db.RecruitmentMessages.AsNoTracking();
        var reachable = contacts.Where(c => c.IsActive && c.OptedOutAt == null);
        var byStatus = await messages.GroupBy(m => new { m.Channel, m.Status }).Select(g => new { g.Key.Channel, g.Key.Status, Count = g.Count() }).ToListAsync(ct);
        int M(RecruitmentChannel ch, params RecruitmentMessageStatus[] s) => byStatus.Where(x => x.Channel == ch && s.Contains(x.Status)).Sum(x => x.Count);
        const RecruitmentChannel email = RecruitmentChannel.Email, whatsApp = RecruitmentChannel.WhatsApp;
        return new RecruitmentSummary(
            await contacts.CountAsync(ct), await contacts.CountAsync(c => c.IsActive, ct), await contacts.CountAsync(c => c.OptedOutAt != null, ct),
            await reachable.CountAsync(c => !c.ConsentGiven, ct),
            M(email, RecruitmentMessageStatus.Sent), M(email, RecruitmentMessageStatus.Failed, RecruitmentMessageStatus.Bounced, RecruitmentMessageStatus.Invalid),
            M(email, RecruitmentMessageStatus.Pending, RecruitmentMessageStatus.Sending),
            await messages.CountAsync(m => m.Channel == whatsApp && m.LinkOpenedAt != null, ct),
            M(whatsApp, RecruitmentMessageStatus.Sent), M(whatsApp, RecruitmentMessageStatus.Failed, RecruitmentMessageStatus.Invalid),
            await contacts.CountAsync(c => c.EmailStatus == EmailContactStatus.Invalid, ct), await contacts.CountAsync(c => c.WhatsAppStatus == WhatsAppContactStatus.Invalid, ct),
            await reachable.CountAsync(c => c.EmailStatus == EmailContactStatus.Pending, ct), await reachable.CountAsync(c => c.WhatsAppStatus == WhatsAppContactStatus.Pending, ct),
            await messages.Where(m => m.Channel == email).MaxAsync(m => m.SentAt, ct), await messages.Where(m => m.Channel == whatsApp).MaxAsync(m => m.SentAt, ct),
            await messages.Where(m => m.Channel == whatsApp).MaxAsync(m => m.LinkOpenedAt, ct),
            emailOptions.Value.IsConfigured, !string.IsNullOrWhiteSpace(emailOptions.Value.EventsToken),
            await WhatsAppUsedTodayAsync(ct), (await GetSettingsAsync(ct)).DailyMessageLimit);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Derives the status and last-sent time on the contact from its message history, so the two cannot drift apart.</summary>
    private async Task RefreshContactsAsync(IReadOnlyCollection<RecruitmentMessage> changed, CancellationToken ct)
    {
        foreach (var group in changed.Where(m => m.ContactId is not null).GroupBy(m => m.Channel))
        {
            var ids = group.Select(m => m.ContactId!.Value).Distinct().ToList();
            var contacts = await db.RecruitmentContacts.Where(c => ids.Contains(c.Id)).ToListAsync(ct);
            var history = (await db.RecruitmentMessages.AsNoTracking().Where(m => m.Channel == group.Key && m.ContactId != null && ids.Contains(m.ContactId.Value))
                .Select(m => new { m.ContactId, m.RecipientHash, m.Status, m.SentAt, m.QueuedAt }).ToListAsync(ct)).ToLookup(m => m.ContactId!.Value);
            foreach (var c in contacts)
            {
                var lastSent = history[c.Id].Max(m => m.SentAt);
                var latest = history[c.Id].Where(m => m.RecipientHash == HashFor(c, group.Key) && m.Status != RecruitmentMessageStatus.Cancelled)
                    .OrderByDescending(m => m.QueuedAt).FirstOrDefault()?.Status ?? RecruitmentMessageStatus.Pending;
                if (group.Key == RecruitmentChannel.Email)
                {
                    c.LastEmailSentAt = lastSent;
                    if (c.Email is not null)
                        c.EmailStatus = c.EmailIssue is not null ? EmailContactStatus.Invalid : latest switch
                        {
                            RecruitmentMessageStatus.Sent => EmailContactStatus.Sent,
                            RecruitmentMessageStatus.Failed or RecruitmentMessageStatus.Bounced or RecruitmentMessageStatus.Invalid => EmailContactStatus.Failed,
                            _ => EmailContactStatus.Pending,
                        };
                }
                else
                {
                    c.LastWhatsAppSentAt = lastSent;
                    if (c.Mobile is not null)
                        c.WhatsAppStatus = c.PhoneIssue is not null ? WhatsAppContactStatus.Invalid : latest switch
                        {
                            RecruitmentMessageStatus.LinkOpened => WhatsAppContactStatus.LinkOpened,
                            RecruitmentMessageStatus.Sent => WhatsAppContactStatus.Sent,
                            RecruitmentMessageStatus.Failed or RecruitmentMessageStatus.Invalid => WhatsAppContactStatus.Failed,
                            _ => WhatsAppContactStatus.Pending,
                        };
                }
            }
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Runs one change at a time across all server instances, so limits and batch delays cannot be raced.</summary>
    private Task<T> LockedAsync<T>(Func<Task<T>> action, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(5820417)", ct);
            var result = await action();
            await tx.CommitAsync(ct);
            return result;
        });

    private static string Clip(string s) => s.Length <= 500 ? s : s[..500];

    private void Audit(string actor, string action, RecruitmentMessage? m = null, string? details = null, RecruitmentRun? run = null) =>
        db.RecruitmentAudit.Add(new RecruitmentAudit
        {
            At = Now, Actor = actor, Action = action, ContactId = m?.ContactId, ContactName = m?.ContactName, RunId = run?.Id ?? m?.RunId, Details = details is null ? null : Clip(details),
        });
}
