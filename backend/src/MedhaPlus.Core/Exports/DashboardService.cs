using MedhaPlus.Core.Channels;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace MedhaPlus.Core.Exports;

public record DailyPoint(DateOnly Day, int Sent, int Delivered, int Read, int Failed);

public record CampaignSummary(Guid Id, string Name, string Status, DateTime CreatedAt, int Total, int Sent, int Delivered, int Read, int Failed, int Skipped);

public record ApiUsagePoint(DateOnly Day, string Caller, long Count);

public record DashboardSummary(
    int Contacts,
    int OptedOut,
    int Groups,
    int Templates,
    int Channels,
    int ChannelMessages,
    int InboundMessages,
    Dictionary<string, int> MessagesByStatus,
    List<DailyPoint> Daily,
    List<CampaignSummary> RecentCampaigns,
    List<ChannelStat> ChannelStats,
    List<ApiUsagePoint> ApiUsage);

public class DashboardService(AppDbContext db, ChannelService channels)
{
    public async Task<DashboardSummary> GetAsync(int days = 14, CancellationToken ct = default)
    {
        days = Math.Clamp(days, 1, 90);
        var since = DateTime.UtcNow.Date.AddDays(-(days - 1));

        var byStatus = await db.OutboundMessages.GroupBy(m => m.Status).Select(g => new { g.Key, C = g.Count() }).ToListAsync(ct);

        var recent = await db.OutboundMessages.AsNoTracking().Where(m => m.CreatedAt >= since)
            .Select(m => new { m.CreatedAt, m.Status, m.SentAt, m.DeliveredAt, m.ReadAt, m.FailedAt }).ToListAsync(ct);
        var daily = Enumerable.Range(0, days).Select(i => DateOnly.FromDateTime(since.AddDays(i))).Select(d => new DailyPoint(d,
            recent.Count(m => m.SentAt.HasValue && DateOnly.FromDateTime(m.SentAt.Value) == d),
            recent.Count(m => m.DeliveredAt.HasValue && DateOnly.FromDateTime(m.DeliveredAt.Value) == d),
            recent.Count(m => m.ReadAt.HasValue && DateOnly.FromDateTime(m.ReadAt.Value) == d),
            recent.Count(m => m.FailedAt.HasValue && DateOnly.FromDateTime(m.FailedAt.Value) == d))).ToList();

        var campaigns = await db.Campaigns.AsNoTracking().OrderByDescending(c => c.CreatedAt).Take(10)
            .Select(c => new
            {
                c.Id, c.Name, c.Status, c.CreatedAt,
                Total = c.Messages.Count(),
                Sent = c.Messages.Count(m => m.Status == MessageStatus.Sent || m.Status == MessageStatus.Delivered || m.Status == MessageStatus.Read),
                Delivered = c.Messages.Count(m => m.Status == MessageStatus.Delivered || m.Status == MessageStatus.Read),
                Read = c.Messages.Count(m => m.Status == MessageStatus.Read),
                Failed = c.Messages.Count(m => m.Status == MessageStatus.Failed),
                Skipped = c.Messages.Count(m => m.Status == MessageStatus.Skipped),
            }).ToListAsync(ct);

        var usageSince = DateOnly.FromDateTime(since);
        var usage = await db.ApiUsage.AsNoTracking().Where(u => u.Day >= usageSince)
            .GroupBy(u => new { u.Day, u.Caller }).Select(g => new ApiUsagePoint(g.Key.Day, g.Key.Caller, g.Sum(x => x.Count)))
            .ToListAsync(ct);

        return new DashboardSummary(
            await db.Contacts.CountAsync(ct),
            await db.Contacts.CountAsync(c => c.OptedOutAt != null, ct),
            await db.Groups.CountAsync(ct),
            await db.Templates.CountAsync(ct),
            await db.Channels.CountAsync(ct),
            await db.ChannelMessages.CountAsync(ct),
            await db.InboundMessages.CountAsync(ct),
            Enum.GetValues<MessageStatus>().ToDictionary(s => s.ToString(), s => byStatus.FirstOrDefault(x => x.Key == s)?.C ?? 0),
            daily,
            campaigns.Select(c => new CampaignSummary(c.Id, c.Name, c.Status.ToString(), c.CreatedAt, c.Total, c.Sent, c.Delivered, c.Read, c.Failed, c.Skipped)).ToList(),
            await channels.StatsAsync(ct),
            usage.OrderBy(u => u.Day).ToList());
    }
}
