using MedhaPlus.Core.Common;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace MedhaPlus.Core.Messaging;

public enum ForwardSource { Sent, Received, Channel }

/// <summary>An earlier message, ready to be used as the text of a new campaign.</summary>
/// <param name="From">Campaign, person or channel that the message belongs to.</param>
/// <param name="Body">Message text. Literal braces are escaped, so only real placeholders are filled in again.</param>
/// <param name="TemplateId">Set when the message used a template approved by Meta that still exists.</param>
/// <param name="PersonName">Set when the text was written for one person and may contain their name.</param>
/// <param name="MissingMedia">Kind of file that belongs to the message but is not stored here, so it can't be sent again.</param>
public record ForwardableMessage(Guid Id, string From, DateTime Date, string Body, string? MediaUrl, string? MediaType, Guid? TemplateId, string? PersonName, string? MissingMedia);

/// <summary>
/// Finds earlier WhatsApp messages to forward. The Cloud API and click-to-chat links have no forward function,
/// so forwarding means sending the same content as a new message.
/// </summary>
public class ForwardService(AppDbContext db)
{
    private static readonly MessageStatus[] NotSent = [MessageStatus.Pending, MessageStatus.Failed, MessageStatus.Skipped, MessageStatus.Cancelled];

    public async Task<PagedResult<ForwardableMessage>> SearchAsync(ForwardSource source, string? search, int page, int pageSize, CancellationToken ct = default)
    {
        pageSize = Math.Clamp(pageSize, 1, 100);
        page = Math.Max(1, page);
        var pattern = string.IsNullOrWhiteSpace(search) ? null : $"%{search.Trim()}%";
        var skip = (page - 1) * pageSize;
        return source switch
        {
            ForwardSource.Received => await ReceivedAsync(pattern, skip, page, pageSize, ct),
            ForwardSource.Channel => await ChannelAsync(pattern, skip, page, pageSize, ct),
            _ => await SentAsync(pattern, skip, page, pageSize, ct),
        };
    }

    private async Task<PagedResult<ForwardableMessage>> SentAsync(string? pattern, int skip, int page, int pageSize, CancellationToken ct)
    {
        // A campaign is listed once, with its placeholders, instead of once for each person who got it.
        var campaigns = db.Campaigns.AsNoTracking()
            .Where(c => c.Provider != EmailCampaignService.ProviderName && c.ApprovedAt != null)
            .Where(c => pattern == null || EF.Functions.ILike(c.Name, pattern) || EF.Functions.ILike(c.Body, pattern))
            .Select(c => new { c.Id, Date = c.CreatedAt, IsCampaign = true });
        var single = db.OutboundMessages.AsNoTracking()
            .Where(m => m.CampaignId == null && m.Provider != EmailCampaignService.ProviderName && !NotSent.Contains(m.Status))
            .Where(m => pattern == null || EF.Functions.ILike(m.RecipientName, pattern) || EF.Functions.ILike(m.Body, pattern))
            .Select(m => new { m.Id, Date = m.CreatedAt, IsCampaign = false });
        var all = campaigns.Concat(single);
        var total = await all.CountAsync(ct);
        var rows = await all.OrderByDescending(x => x.Date).ThenBy(x => x.Id).Skip(skip).Take(pageSize).ToListAsync(ct);

        var ids = rows.Select(r => r.Id).ToList();
        var campaignById = await db.Campaigns.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var singleById = await db.OutboundMessages.AsNoTracking().Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);
        var approved = await db.Templates.AsNoTracking().Where(t => t.Channel == RecruitmentChannel.WhatsApp && t.ProviderTemplateName != null && t.ProviderTemplateName != "").ToListAsync(ct);

        var items = rows.Select(r =>
        {
            if (r.IsCampaign)
            {
                var c = campaignById[r.Id];
                return new ForwardableMessage(c.Id, c.Name, r.Date, c.Body, c.MediaUrl, c.MediaType, approved.FirstOrDefault(t => t.Id == c.TemplateId)?.Id, null, null);
            }
            var m = singleById[r.Id];
            var name = string.IsNullOrWhiteSpace(m.RecipientName) ? null : m.RecipientName;
            var template = approved.FirstOrDefault(t => t.ProviderTemplateName == m.ProviderTemplateName && t.Language == m.TemplateLanguage);
            // The template's own text has the placeholders, so each person gets their own details.
            return template is null
                ? new ForwardableMessage(m.Id, name ?? m.Recipient, r.Date, TemplateRenderer.Escape(m.Body), m.MediaUrl, m.MediaType, null, name, null)
                : new ForwardableMessage(m.Id, name ?? m.Recipient, r.Date, template.Body, m.MediaUrl, m.MediaType, template.Id, null, null);
        }).ToList();
        return new PagedResult<ForwardableMessage>(items, total, page, pageSize);
    }

    private async Task<PagedResult<ForwardableMessage>> ReceivedAsync(string? pattern, int skip, int page, int pageSize, CancellationToken ct)
    {
        var q = db.InboundMessages.AsNoTracking()
            .Where(m => pattern == null || (m.FromName != null && EF.Functions.ILike(m.FromName, pattern)) || (m.Body != null && EF.Functions.ILike(m.Body, pattern)));
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(m => m.ReceivedAt).ThenBy(m => m.Id).Skip(skip).Take(pageSize).ToListAsync(ct);
        return new PagedResult<ForwardableMessage>(rows.Select(m => new ForwardableMessage(m.Id, m.FromName ?? m.From, m.ReceivedAt,
            TemplateRenderer.Escape(m.Body ?? ""), null, null, null, null, m.MediaId is null ? null : m.MessageType)).ToList(), total, page, pageSize);
    }

    private async Task<PagedResult<ForwardableMessage>> ChannelAsync(string? pattern, int skip, int page, int pageSize, CancellationToken ct)
    {
        var q = db.ChannelMessages.AsNoTracking().Include(m => m.Channel)
            .Where(m => pattern == null || EF.Functions.ILike(m.Text, pattern) || EF.Functions.ILike(m.Channel!.Name, pattern));
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(m => m.PostedAt).ThenBy(m => m.Id).Skip(skip).Take(pageSize).ToListAsync(ct);
        return new PagedResult<ForwardableMessage>(rows.Select(m => new ForwardableMessage(m.Id, m.Channel?.Name ?? "", m.PostedAt,
            TemplateRenderer.Escape(m.Text), null, null, null, null, m.Images.Count > 0 ? "image" : m.Attachments.Count > 0 ? "file" : null)).ToList(), total, page, pageSize);
    }
}
