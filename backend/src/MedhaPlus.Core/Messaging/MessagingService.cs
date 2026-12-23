using MedhaPlus.Core.Common;
using MedhaPlus.Core.Contacts;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Providers;
using MedhaPlus.Core.Recruitment;
using MedhaPlus.Core.Security;
using MedhaPlus.Core.Webhooks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Messaging;

public record SendMessageRequest(
    Guid? ContactId,
    string? Phone,
    string? Name,
    string? Body,
    Guid? TemplateId,
    Dictionary<string, string>? Variables,
    string? MediaUrl,
    string? MediaType,
    string? Provider);

public record CampaignRequest(
    string Name,
    string? Body,
    Guid? TemplateId,
    List<Guid>? ContactIds,
    List<Guid>? GroupIds,
    string? MediaUrl,
    string? MediaType,
    string? Provider,
    int? BatchSize,
    int? BatchDelaySeconds,
    DateTime? ScheduledAt,
    // Email only (Provider "email"). A choice for a person overrides the choice for their group. The default is Bcc.
    string? Subject = null,
    Dictionary<Guid, MailField>? GroupFields = null,
    Dictionary<Guid, MailField>? ContactFields = null,
    // Formatted text. Replaces Body, which is then worked out from it.
    string? BodyHtml = null,
    // Addresses that are not in the contact list.
    List<ExtraRecipient>? ExtraRecipients = null,
    // WhatsApp only: numbers that are not in the contact list.
    List<ExtraPhone>? ExtraPhones = null);

public record ExtraPhone(string Phone, string? Name = null);

public record ExtraRecipient(string Email, string? Name = null, MailField Field = MailField.Bcc);

public record CampaignStats(int Total, int Pending, int Queued, int Sent, int Delivered, int Read, int Failed, int Skipped, int AwaitingManual, int Cancelled);

/// <summary>Personalisation, compliance checks, campaign approval/batching and status tracking.</summary>
public class MessagingService(
    AppDbContext db,
    IOptions<MessagingOptions> options,
    IPhoneNormalizer phones,
    IHasher hasher,
    ProviderRegistry providers,
    WebhookService webhooks,
    IOptions<EmailOptions> emailOptions,
    IOptions<StorageOptions> storage,
    RecruitmentLinks links,
    TimeProvider clock)
{
    private readonly MessagingOptions _opt = options.Value;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    // ---------------------------------------------------------------- single messages

    /// <summary>Sends one personalised message immediately (queued for the background dispatcher).</summary>
    public async Task<OutboundMessage> SendAsync(SendMessageRequest req, string source, CancellationToken ct = default)
    {
        var provider = providers.Resolve(req.Provider, _opt.DefaultProvider);
        var template = req.TemplateId is { } tid ? await GetTemplateAsync(tid, ct) : null;
        var bodyTemplate = FirstNonEmpty(req.Body, template?.Body) ?? throw new ValidationException("Provide a message body or a templateId.");

        Contact contact;
        if (req.ContactId is { } cid)
        {
            contact = await db.Contacts.FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw new NotFoundException("Contact not found.");
        }
        else
        {
            var phone = phones.Normalize(req.Phone) ?? throw new ValidationException("A valid contactId or phone number is required.");
            var hash = hasher.Keyed(phone);
            // Ad-hoc numbers are looked up so consent and opt-out rules still apply.
            contact = await db.Contacts.FirstOrDefaultAsync(c => c.PhoneHash == hash, ct)
                      ?? new Contact { Name = req.Name ?? "", Phone = phone, PhoneHash = hash };
        }

        var msg = BuildMessage(contact, bodyTemplate, template, req.Variables, req.MediaUrl ?? template?.MediaUrl,
            req.MediaType ?? template?.MediaType, provider.Name, source, campaign: null);
        await ApplyComplianceAsync(msg, contact, ct);
        if (msg.Status == MessageStatus.Pending)
        {
            msg.Status = MessageStatus.Queued;
            msg.NextAttemptAt = Now;
        }
        db.OutboundMessages.Add(msg);
        await db.SaveChangesAsync(ct);
        return msg;
    }

    // ---------------------------------------------------------------- campaigns (bulk / groups)

    /// <summary>Creates a draft campaign with one rendered message per recipient, ready for preview and approval.</summary>
    public async Task<Campaign> CreateCampaignAsync(CampaignRequest req, string? actor, string source, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Name)) throw new ValidationException("Campaign name is required.");
        if (EmailCampaignService.ProviderName.Equals(req.Provider, StringComparison.OrdinalIgnoreCase)) return await CreateEmailCampaignAsync(req, actor, source, ct);
        var provider = providers.Resolve(req.Provider, _opt.DefaultProvider);
        var template = req.TemplateId is { } tid ? await GetTemplateAsync(tid, ct) : null;
        // A picture or file can go without text.
        var bodyTemplate = FirstNonEmpty(req.Body, template?.Body)
                           ?? (FirstNonEmpty(req.MediaUrl, template?.MediaUrl) is null ? throw new ValidationException("Provide a message body, a file or a templateId.") : "");
        var batchSize = Math.Clamp(req.BatchSize ?? 50, 1, _opt.MaxBatchSize);
        var delay = Math.Clamp(req.BatchDelaySeconds ?? 60, 0, 24 * 3600);

        var groupIds = req.GroupIds?.Distinct().ToList() ?? [];
        var groups = await db.Groups.Where(g => groupIds.Contains(g.Id)).ToListAsync(ct);
        if (groups.Count != groupIds.Count) throw new NotFoundException("One or more groups were not found.");
        // Members of a mail group are chosen for their email address. Their phone number may be wrong.
        if (groups.FirstOrDefault(g => AutoGroupService.ChannelOf(g.AutoRule) == GroupChannel.Mail) is { } mail)
            throw new ValidationException($"\"{mail.Name}\" is a mail group. Send it by email, or choose a phone group for WhatsApp.");

        // Real WhatsApp groups get a single group message when the Cloud API is used; otherwise members are messaged individually.
        var officialGroups = groups.Where(g => g.Type == GroupType.WhatsAppGroup && g.ExternalGroupId != null && provider.Capabilities.OfficialGroups).ToList();
        var distributedGroupIds = groups.Except(officialGroups).Select(g => g.Id).ToList();

        var contactIds = new HashSet<Guid>(req.ContactIds ?? []);
        var memberIds = await db.GroupMembers.Where(m => distributedGroupIds.Contains(m.GroupId)).Select(m => m.ContactId).ToListAsync(ct);
        contactIds.UnionWith(memberIds);
        var extras = await ExtraPhonesAsync(req.ExtraPhones ?? [], contactIds, ct);
        if (contactIds.Count == 0 && extras.Count == 0 && officialGroups.Count == 0) throw new ValidationException("Select a contact or a group with members, or add a phone number.");

        var contacts = await db.Contacts.Where(c => contactIds.Contains(c.Id)).OrderBy(c => c.Name).ToListAsync(ct);
        var campaign = new Campaign
        {
            Name = req.Name.Trim(),
            Body = bodyTemplate,
            TemplateId = template?.Id,
            MediaUrl = req.MediaUrl ?? template?.MediaUrl,
            MediaType = req.MediaType ?? template?.MediaType,
            Provider = provider.Name,
            BatchSize = batchSize,
            BatchDelaySeconds = delay,
            ScheduledAt = req.ScheduledAt?.ToUniversalTime(),
            GroupIds = groupIds,
            CreatedBy = actor,
        };

        var optedOut = await OptedOutHashesAsync(contacts.Concat(extras).Select(c => c.PhoneHash), ct);
        foreach (var contact in contacts.Concat(extras))
        {
            var msg = BuildMessage(contact, bodyTemplate, template, null, campaign.MediaUrl, campaign.MediaType, provider.Name, source, campaign);
            await ApplyComplianceAsync(msg, contact, ct, optedOut);
            campaign.Messages.Add(msg);
        }
        foreach (var g in officialGroups)
        {
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["Name"] = g.Name, ["GroupName"] = g.Name };
            var rendered = TemplateRenderer.Render(bodyTemplate, values);
            campaign.Messages.Add(new OutboundMessage
            {
                Campaign = campaign, GroupId = g.Id, RecipientName = $"[WhatsApp group] {g.Name}", Recipient = g.ExternalGroupId!,
                Body = rendered.Text, MediaUrl = campaign.MediaUrl, MediaType = campaign.MediaType, Provider = provider.Name,
                Source = source, DedupeHash = HmacHasher.Sha256($"group:{g.Id}|{rendered.Text}|{campaign.MediaUrl}"),
                ProviderTemplateName = template?.ProviderTemplateName, TemplateLanguage = template?.Language,
            });
        }

        db.Campaigns.Add(campaign);
        await db.SaveChangesAsync(ct);
        return campaign;
    }

    /// <summary>Creates a draft email campaign: one row per person, split into emails of at most BatchSize people.</summary>
    private async Task<Campaign> CreateEmailCampaignAsync(CampaignRequest req, string? actor, string source, CancellationToken ct)
    {
        if (!emailOptions.Value.IsConfigured) throw new ValidationException("Email is not set up on the server. Set SMTP_HOST and EMAIL_FROM.");
        var template = req.TemplateId is { } tid ? await GetTemplateAsync(tid, ct, RecruitmentChannel.Email) : null;
        var subject = RenderShared(FirstNonEmpty(req.Subject, template?.Subject) ?? throw new ValidationException("Enter a subject for the email."), "subject").ReplaceLineEndings(" ");
        if (subject.Length > 300) throw new ValidationException("The subject can have at most 300 characters.");
        string? html = null;
        string body;
        if (!string.IsNullOrWhiteSpace(req.BodyHtml))
        {
            if (req.BodyHtml.Length > 500_000) throw new ValidationException("The message text is too long.");
            html = EmailHtml.Clean(RenderShared(req.BodyHtml, "message"));
            body = EmailHtml.ToText(html);
            if (body.Length == 0) throw new ValidationException("The message is empty.");
        }
        else body = RenderShared(FirstNonEmpty(req.Body, template?.Body) ?? throw new ValidationException("Provide a message body or a templateId."), "message");
        EmailCampaignService.CheckFiles(html, req.MediaUrl, storage.Value);

        var groupIds = req.GroupIds?.Distinct().ToList() ?? [];
        if (await db.Groups.CountAsync(g => groupIds.Contains(g.Id), ct) != groupIds.Count) throw new NotFoundException("One or more groups were not found.");
        var members = await db.GroupMembers.Where(m => groupIds.Contains(m.GroupId)).Select(m => new { m.GroupId, m.ContactId }).ToListAsync(ct);
        // Someone in several groups is listed once, in the first of To, Cc and Bcc.
        var fields = members.GroupBy(m => m.ContactId).ToDictionary(g => g.Key, g => g.Min(m => req.GroupFields?.GetValueOrDefault(m.GroupId, MailField.Bcc) ?? MailField.Bcc));
        foreach (var id in req.ContactIds ?? []) fields.TryAdd(id, MailField.Bcc);
        foreach (var (id, field) in req.ContactFields ?? []) if (fields.ContainsKey(id)) fields[id] = field;

        var extras = await ExtraRecipientsAsync(req.ExtraRecipients ?? [], fields, ct);
        if (fields.Count == 0 && extras.Count == 0) throw new ValidationException("Select a group or contact, or add an email address.");

        var contacts = await db.Contacts.Where(c => fields.Keys.Contains(c.Id)).ToListAsync(ct);
        var campaign = new Campaign
        {
            Name = req.Name.Trim(), Subject = subject, Body = body, BodyHtml = html, TemplateId = template?.Id, MediaUrl = req.MediaUrl, MediaType = req.MediaType,
            Provider = EmailCampaignService.ProviderName, BatchSize = Math.Clamp(req.BatchSize ?? 50, 1, EmailCampaignService.MaxPerEmail),
            BatchDelaySeconds = Math.Clamp(req.BatchDelaySeconds ?? 60, 0, 24 * 3600), ScheduledAt = req.ScheduledAt?.ToUniversalTime(), GroupIds = groupIds, CreatedBy = actor,
        };
        var optedOut = await OptedOutHashesAsync(contacts.SelectMany(c => new[] { c.PhoneHash, c.EmailHash ?? "" }).Concat(extras.Keys), ct);
        string Dedupe(string? emailHash) => HmacHasher.Sha256($"email:{emailHash}|{subject}|{html ?? body}|{campaign.MediaUrl}");
        foreach (var (hash, x) in extras)
        {
            // Someone chose this address by typing it, so there is no consent record to check. The opt-out list still applies.
            var skip = optedOut.Contains(hash) ? "Recipient opted out" : await DuplicateReasonAsync(Dedupe(hash), ct);
            campaign.Messages.Add(new OutboundMessage
            {
                Campaign = campaign, RecipientName = x.Name ?? x.Email, Recipient = x.Email, MailField = x.Field, Body = body, MediaUrl = campaign.MediaUrl, MediaType = campaign.MediaType,
                Provider = campaign.Provider, Source = source, DedupeHash = Dedupe(hash), Status = skip is null ? MessageStatus.Pending : MessageStatus.Skipped, StatusReason = skip,
            });
        }
        foreach (var c in contacts)
        {
            var msg = new OutboundMessage
            {
                Campaign = campaign, ContactId = c.Id, RecipientName = c.Name, Recipient = c.Email ?? "", MailField = fields[c.Id], Body = body,
                MediaUrl = campaign.MediaUrl, MediaType = campaign.MediaType, Provider = campaign.Provider, Source = source,
                DedupeHash = Dedupe(c.EmailHash),
            };
            if (!AutoGroupService.HasValidMail(c)) (msg.Status, msg.StatusReason) = (MessageStatus.Skipped, "No valid email address");
            else if (optedOut.Contains(c.EmailHash!)) (msg.Status, msg.StatusReason) = (MessageStatus.Skipped, "Recipient opted out");
            else await ApplyComplianceAsync(msg, c, ct, optedOut);
            campaign.Messages.Add(msg);
        }
        var ready = 0;
        foreach (var m in campaign.Messages.Where(m => m.Status == MessageStatus.Pending).OrderBy(m => m.MailField).ThenBy(m => m.RecipientName).ThenBy(m => m.Id))
            m.MailBatch = ready++ / campaign.BatchSize;
        db.Campaigns.Add(campaign);
        await db.SaveChangesAsync(ct);
        return campaign;
    }

    /// <summary>Checks typed-in addresses. An address that belongs to a contact is added as that contact, so that the contact's consent and opt-out count.</summary>
    private async Task<Dictionary<string, ExtraRecipient>> ExtraRecipientsAsync(List<ExtraRecipient> typed, Dictionary<Guid, MailField> fields, CancellationToken ct)
    {
        if (typed.Count > 500) throw new ValidationException("Add at most 500 addresses by hand. Upload longer lists on the Contacts page.");
        var extras = new Dictionary<string, ExtraRecipient>();
        foreach (var x in typed)
        {
            var check = RecruitmentValidator.CheckEmail(x.Email);
            if (check.Value is null) continue;
            if (check.Issue is not null) throw new ValidationException($"{x.Email}: {check.Issue}." + (check.Suggestion is null ? "" : $" Did you mean {check.Suggestion}?"));
            var name = x.Name?.ReplaceLineEndings(" ").Trim();
            if (name?.Length > 200) name = name[..200];
            extras.TryAdd(links.EmailHash(check.Value), new ExtraRecipient(check.Value, string.IsNullOrEmpty(name) ? null : name, x.Field));
        }
        var known = await db.Contacts.Where(c => c.EmailHash != null && extras.Keys.Contains(c.EmailHash)).Select(c => new { c.Id, c.EmailHash }).ToListAsync(ct);
        foreach (var c in known)
        {
            fields.TryAdd(c.Id, extras[c.EmailHash!].Field);
            extras.Remove(c.EmailHash!);
        }
        return extras;
    }

    /// <summary>
    /// Checks typed-in numbers. A number that belongs to a contact is added to contactIds, so that the contact's consent and opt-out count.
    /// The others are returned as people who are not saved. Someone chose them by typing, so they need no consent record, but the opt-out list applies.
    /// </summary>
    private async Task<List<Contact>> ExtraPhonesAsync(List<ExtraPhone> typed, HashSet<Guid> contactIds, CancellationToken ct)
    {
        if (typed.Count > 500) throw new ValidationException("Add at most 500 numbers by hand. Upload longer lists on the Contacts page.");
        var extras = new Dictionary<string, Contact>();
        foreach (var x in typed)
        {
            var phone = phones.Normalize(x.Phone) ?? throw new ValidationException($"{x.Phone} is not a valid phone number.");
            var name = x.Name?.ReplaceLineEndings(" ").Trim() ?? "";
            var hash = hasher.Keyed(phone);
            extras.TryAdd(hash, new Contact { Name = name.Length > 200 ? name[..200] : name, Phone = phone, PhoneHash = hash, ConsentGiven = true });
        }
        var known = await db.Contacts.Where(c => extras.Keys.Contains(c.PhoneHash)).Select(c => new { c.Id, c.PhoneHash }).ToListAsync(ct);
        foreach (var c in known)
        {
            contactIds.Add(c.Id);
            extras.Remove(c.PhoneHash);
        }
        return extras.Values.ToList();
    }

    /// <summary>Everyone gets the same email, so a placeholder needs a fallback such as {FirstName|there}.</summary>
    private static string RenderShared(string text, string part)
    {
        var r = TemplateRenderer.Render(text, new Dictionary<string, string?>());
        return r.MissingVariables.Count == 0 ? r.Text
            : throw new ValidationException($"Everyone gets the same email, so {{{r.MissingVariables[0]}}} in the {part} can't be filled in for each person. Remove it or add a fallback, such as {{{r.MissingVariables[0]}|there}}.");
    }

    /// <summary>Approves a draft: eligible messages are queued in batches spaced by the campaign delay.</summary>
    public async Task<Campaign> ApproveCampaignAsync(Guid id, string? actor, CancellationToken ct = default)
    {
        var campaign = await db.Campaigns.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Campaign not found.");
        if (campaign.Status != CampaignStatus.Draft) throw new ConflictException($"Campaign is {campaign.Status}; only drafts can be approved.");

        var pending = await db.OutboundMessages.Where(m => m.CampaignId == id && m.Status == MessageStatus.Pending)
            .OrderBy(m => m.RecipientName).ThenBy(m => m.Id).ToListAsync(ct);
        var start = campaign.ScheduledAt is { } s && s > Now ? s : Now;
        for (var i = 0; i < pending.Count; i++)
        {
            pending[i].Status = MessageStatus.Queued;
            pending[i].NextAttemptAt = start.AddSeconds((pending[i].MailBatch ?? i / campaign.BatchSize) * (double)campaign.BatchDelaySeconds);
        }
        campaign.Status = pending.Count == 0 ? CampaignStatus.Completed : CampaignStatus.Approved;
        campaign.ApprovedAt = Now;
        campaign.ApprovedBy = actor;
        if (pending.Count == 0) campaign.CompletedAt = Now;
        await db.SaveChangesAsync(ct);
        return campaign;
    }

    public async Task<Campaign> CancelCampaignAsync(Guid id, CancellationToken ct = default)
    {
        var campaign = await db.Campaigns.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Campaign not found.");
        if (campaign.Status is CampaignStatus.Completed or CampaignStatus.Cancelled) throw new ConflictException($"Campaign is already {campaign.Status}.");
        await db.OutboundMessages
            .Where(m => m.CampaignId == id && (m.Status == MessageStatus.Pending || m.Status == MessageStatus.Queued || m.Status == MessageStatus.AwaitingManualSend))
            .ForEachAsync(m => { m.Status = MessageStatus.Cancelled; m.StatusReason = "Campaign cancelled"; }, ct);
        campaign.Status = CampaignStatus.Cancelled;
        campaign.CompletedAt = Now;
        await db.SaveChangesAsync(ct);
        return campaign;
    }

    /// <summary>Re-queues failed messages of a campaign (or all failed messages when id is null).</summary>
    public async Task<int> RetryFailedAsync(Guid? campaignId, CancellationToken ct = default)
    {
        var failed = await db.OutboundMessages
            .Where(m => m.Status == MessageStatus.Failed && (campaignId == null || m.CampaignId == campaignId))
            .ToListAsync(ct);
        foreach (var m in failed)
        {
            m.Status = MessageStatus.Queued;
            m.Attempts = 0;
            m.NextAttemptAt = Now;
            m.StatusReason = "Retry requested";
            m.FailedAt = null;
        }
        if (campaignId is { } cid)
        {
            var campaign = await db.Campaigns.FirstOrDefaultAsync(c => c.Id == cid, ct);
            if (campaign is { Status: CampaignStatus.Completed } && failed.Count > 0) { campaign.Status = CampaignStatus.Running; campaign.CompletedAt = null; }
        }
        await db.SaveChangesAsync(ct);
        return failed.Count;
    }

    public async Task<CampaignStats> GetStatsAsync(Guid campaignId, CancellationToken ct = default)
    {
        var counts = await db.OutboundMessages.Where(m => m.CampaignId == campaignId)
            .GroupBy(m => m.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int C(MessageStatus s) => counts.FirstOrDefault(x => x.Key == s)?.Count ?? 0;
        return new CampaignStats(counts.Sum(x => x.Count), C(MessageStatus.Pending), C(MessageStatus.Queued) + C(MessageStatus.Sending),
            C(MessageStatus.Sent), C(MessageStatus.Delivered), C(MessageStatus.Read), C(MessageStatus.Failed),
            C(MessageStatus.Skipped), C(MessageStatus.AwaitingManualSend), C(MessageStatus.Cancelled));
    }

    // ---------------------------------------------------------------- user-controlled (deep link) workflow

    public async Task<OutboundMessage> MarkManualAsync(Guid messageId, MessageStatus result, CancellationToken ct = default)
    {
        var m = await db.OutboundMessages.FirstOrDefaultAsync(x => x.Id == messageId, ct) ?? throw new NotFoundException("Message not found.");
        if (m.Status != MessageStatus.AwaitingManualSend) throw new ConflictException("Only messages awaiting manual sending can be confirmed.");
        if (result == MessageStatus.Failed)
        {
            m.Status = MessageStatus.Failed;
            m.FailedAt = Now;
            m.StatusReason = "Not on WhatsApp or could not be sent (reported by user)";
        }
        else if (result == MessageStatus.Sent)
        {
            m.Status = MessageStatus.Sent;
            m.SentAt = Now;
            m.StatusReason = "Confirmed sent by user";
        }
        else
        {
            m.Status = MessageStatus.Skipped;
            m.StatusReason = "Skipped by user";
        }
        await webhooks.EnqueueAsync(WebhookEvents.MessageStatus, StatusPayload(m), ct);
        await db.SaveChangesAsync(ct);
        await CompleteFinishedCampaignsAsync(ct);
        return m;
    }

    // ---------------------------------------------------------------- provider callbacks

    private static int Rank(MessageStatus s) => s switch
    {
        MessageStatus.Sent => 1,
        MessageStatus.Delivered => 2,
        MessageStatus.Read => 3,
        _ => 0
    };

    public async Task<int> ApplyStatusUpdatesAsync(IReadOnlyList<StatusUpdate> updates, CancellationToken ct = default)
    {
        if (updates.Count == 0) return 0;
        var ids = updates.Select(u => u.ProviderMessageId).Distinct().ToList();
        var messages = await db.OutboundMessages.Where(m => m.ProviderMessageId != null && ids.Contains(m.ProviderMessageId)).ToListAsync(ct);
        var changed = 0;
        foreach (var u in updates.OrderBy(u => u.Timestamp))
        {
            var m = messages.FirstOrDefault(x => x.ProviderMessageId == u.ProviderMessageId);
            if (m is null) continue;
            if (u.Status == MessageStatus.Failed)
            {
                if (Rank(m.Status) >= 2) continue;
                m.Status = MessageStatus.Failed;
                m.FailedAt = u.Timestamp;
                m.StatusReason = u.Error ?? "Failed (reported by provider)";
            }
            else
            {
                if (Rank(u.Status) <= Rank(m.Status)) continue; // never regress (receipts can arrive out of order)
                m.Status = u.Status;
                if (u.Status >= MessageStatus.Sent) m.SentAt ??= u.Timestamp;
                if (u.Status >= MessageStatus.Delivered) m.DeliveredAt ??= u.Timestamp;
                if (u.Status == MessageStatus.Read) m.ReadAt ??= u.Timestamp;
            }
            changed++;
            await webhooks.EnqueueAsync(WebhookEvents.MessageStatus, StatusPayload(m), ct);
        }
        await db.SaveChangesAsync(ct);
        return changed;
    }

    public async Task<InboundMessage?> RecordInboundAsync(IncomingMessage incoming, string provider, CancellationToken ct = default)
    {
        if (await db.InboundMessages.AnyAsync(m => m.ProviderMessageId == incoming.ProviderMessageId, ct)) return null;
        var phone = phones.Normalize(incoming.From) ?? incoming.From;
        var hash = hasher.Keyed(phone);
        var contact = await db.Contacts.FirstOrDefaultAsync(c => c.PhoneHash == hash, ct);
        var inbound = new InboundMessage
        {
            From = phone, FromName = incoming.FromName ?? contact?.Name, ContactId = contact?.Id, Body = incoming.Body,
            MessageType = incoming.Type, MediaId = incoming.MediaId, Provider = provider,
            ProviderMessageId = incoming.ProviderMessageId, ReceivedAt = incoming.Timestamp,
        };
        db.InboundMessages.Add(inbound);

        var text = incoming.Body?.Trim().ToUpperInvariant();
        if (text is not null && _opt.OptOutKeywords.Contains(text))
        {
            await OptOutAsync(phone, "Replied " + text, "inbound", ct, save: false);
        }
        await webhooks.EnqueueAsync(WebhookEvents.MessageReceived, new
        {
            inbound.Id, from = phone, inbound.FromName, inbound.ContactId, inbound.Body, inbound.MessageType, inbound.ReceivedAt
        }, ct);
        await db.SaveChangesAsync(ct);
        return inbound;
    }

    // ---------------------------------------------------------------- consent / opt-out

    public async Task OptOutAsync(string phoneE164, string? reason, string source, CancellationToken ct = default, bool save = true)
    {
        var hash = hasher.Keyed(phoneE164);
        if (!await db.OptOuts.AnyAsync(o => o.PhoneHash == hash, ct) && !db.OptOuts.Local.Any(o => o.PhoneHash == hash))
            db.OptOuts.Add(new OptOut { PhoneHash = hash, Reason = reason, Source = source });
        var contact = await db.Contacts.FirstOrDefaultAsync(c => c.PhoneHash == hash, ct);
        if (contact is not null)
        {
            contact.OptedOutAt ??= Now;
            contact.UpdatedAt = Now;
        }
        // The same person may also be on the tutor recruitment list.
        var tutor = await db.RecruitmentContacts.FirstOrDefaultAsync(c => c.PhoneHash == hash, ct);
        if (tutor is not null) tutor.OptedOutAt ??= Now;
        if (contact is not null)
        {
            // Stop anything not yet sent to this number.
            var waiting = await db.OutboundMessages
                .Where(m => m.ContactId == contact.Id && (m.Status == MessageStatus.Pending || m.Status == MessageStatus.Queued))
                .ToListAsync(ct);
            foreach (var m in waiting) { m.Status = MessageStatus.Skipped; m.StatusReason = "Recipient opted out"; }
        }
        await webhooks.EnqueueAsync(WebhookEvents.ContactOptedOut, new { contactId = contact?.Id, reason, source }, ct);
        if (save) await db.SaveChangesAsync(ct);
    }

    public async Task OptInAsync(Contact contact, string source, CancellationToken ct = default)
    {
        var hash = contact.PhoneHash;
        await db.OptOuts.Where(o => o.PhoneHash == hash).ExecuteDeleteAsync(ct);
        contact.OptedOutAt = null;
        contact.ConsentGiven = true;
        contact.ConsentSource = source;
        contact.ConsentAt = Now;
        contact.UpdatedAt = Now;
        await db.SaveChangesAsync(ct);
    }

    // ---------------------------------------------------------------- campaign lifecycle (used by dispatcher)

    public async Task CompleteFinishedCampaignsAsync(CancellationToken ct = default)
    {
        var active = await db.Campaigns.Where(c => c.Status == CampaignStatus.Approved || c.Status == CampaignStatus.Running).ToListAsync(ct);
        foreach (var c in active)
        {
            var open = await db.OutboundMessages.AnyAsync(m => m.CampaignId == c.Id &&
                (m.Status == MessageStatus.Queued || m.Status == MessageStatus.Sending || m.Status == MessageStatus.Pending || m.Status == MessageStatus.AwaitingManualSend), ct);
            var started = await db.OutboundMessages.AnyAsync(m => m.CampaignId == c.Id && m.Status != MessageStatus.Queued && m.Status != MessageStatus.Pending && m.Status != MessageStatus.Skipped, ct);
            if (!open)
            {
                c.Status = CampaignStatus.Completed;
                c.CompletedAt = Now;
                await webhooks.EnqueueAsync(WebhookEvents.CampaignCompleted, new { c.Id, c.Name, stats = await GetStatsAsync(c.Id, ct) }, ct);
            }
            else if (started && c.Status == CampaignStatus.Approved)
            {
                c.Status = CampaignStatus.Running;
            }
        }
        await db.SaveChangesAsync(ct);
    }

    public static object StatusPayload(OutboundMessage m) => new
    {
        messageId = m.Id, m.CampaignId, m.ContactId, status = m.Status.ToString(), m.StatusReason, m.ProviderMessageId,
        m.Provider, m.SentAt, m.DeliveredAt, m.ReadAt, m.FailedAt
    };

    // ---------------------------------------------------------------- helpers

    private OutboundMessage BuildMessage(Contact contact, string bodyTemplate, MessageTemplate? template,
        IReadOnlyDictionary<string, string>? variables, string? mediaUrl, string? mediaType, string provider, string source, Campaign? campaign)
    {
        var values = TemplateRenderer.ValuesFor(contact, variables);
        var rendered = TemplateRenderer.Render(bodyTemplate, values);
        var templateParams = template?.ProviderTemplateParams.Select(p => values.GetValueOrDefault(p) ?? "").ToList() ?? [];
        return new OutboundMessage
        {
            Campaign = campaign,
            ContactId = contact.Id == Guid.Empty || db.Entry(contact).State == EntityState.Detached ? null : contact.Id,
            RecipientName = contact.Name,
            Recipient = contact.Phone,
            Body = rendered.Text,
            MediaUrl = mediaUrl,
            MediaType = mediaType,
            Provider = provider,
            Source = source,
            ProviderTemplateName = template?.ProviderTemplateName,
            TemplateLanguage = template?.Language,
            TemplateParameters = templateParams,
            StatusReason = rendered.MissingVariables.Count > 0 ? "Missing values: " + string.Join(", ", rendered.MissingVariables) : null,
            DedupeHash = HmacHasher.Sha256($"{contact.PhoneHash}|{rendered.Text}|{mediaUrl}"),
        };
    }

    private async Task ApplyComplianceAsync(OutboundMessage msg, Contact contact, CancellationToken ct, ISet<string>? optedOut = null)
    {
        string? reason = null;
        var isOptedOut = contact.OptedOutAt != null ||
                         (optedOut?.Contains(contact.PhoneHash) ?? await db.OptOuts.AnyAsync(o => o.PhoneHash == contact.PhoneHash, ct));
        if (isOptedOut) reason = "Recipient opted out";
        else if (_opt.RequireConsent && !contact.ConsentGiven) reason = "No consent recorded for this contact";
        else if (string.IsNullOrWhiteSpace(msg.Body) && string.IsNullOrWhiteSpace(msg.MediaUrl)) reason = "Message is empty after personalisation";
        else reason = await DuplicateReasonAsync(msg.DedupeHash, ct);
        if (reason is not null)
        {
            msg.Status = MessageStatus.Skipped;
            msg.StatusReason = reason;
        }
    }

    private async Task<string?> DuplicateReasonAsync(string dedupeHash, CancellationToken ct)
    {
        var since = Now.AddHours(-_opt.DuplicateWindowHours);
        var dup = await db.OutboundMessages.AnyAsync(m => m.DedupeHash == dedupeHash && m.CreatedAt >= since &&
            m.Status != MessageStatus.Failed && m.Status != MessageStatus.Skipped && m.Status != MessageStatus.Cancelled && m.Status != MessageStatus.Pending, ct);
        return dup ? $"Duplicate: same message already sent to this recipient in the last {_opt.DuplicateWindowHours}h" : null;
    }

    private async Task<HashSet<string>> OptedOutHashesAsync(IEnumerable<string> hashes, CancellationToken ct)
    {
        var list = hashes.ToList();
        return (await db.OptOuts.Where(o => list.Contains(o.PhoneHash)).Select(o => o.PhoneHash).ToListAsync(ct)).ToHashSet();
    }

    private async Task<MessageTemplate> GetTemplateAsync(Guid id, CancellationToken ct, RecruitmentChannel channel = RecruitmentChannel.WhatsApp) =>
        await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.Channel == channel, ct) ?? throw new NotFoundException($"{channel} template not found.");

    private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
