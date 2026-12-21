using MedhaPlus.Core.Common;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Channels;

public record ChannelMessageFilter(
    Guid? ChannelId = null,
    DateTime? From = null,
    DateTime? To = null,
    string? Keyword = null,
    string? Category = null,
    bool? HasLinks = null,
    int Page = 1,
    int PageSize = 50);

public record ChannelImportResult(int Imported, int Duplicates, int Total);

public record ChannelStat(Guid ChannelId, string Channel, int Messages, int WithLinks, int WithMedia, DateTime? FirstMessage, DateTime? LastMessage, Dictionary<string, int> Categories);

public class ChannelService(AppDbContext db, IOptions<ChannelOptions> options)
{
    private readonly ChannelOptions _opt = options.Value;

    public async Task<ChannelImportResult> ImportAsync(Guid channelId, Stream stream, string fileName, bool dayFirst, CancellationToken ct = default)
    {
        var channel = await db.Channels.FirstOrDefaultAsync(c => c.Id == channelId, ct) ?? throw new NotFoundException("Channel not found.");
        var parsed = ChannelExportParser.Parse(stream, fileName, dayFirst);
        var existing = (await db.ChannelMessages.Where(m => m.ChannelId == channelId).Select(m => m.ContentHash).ToListAsync(ct)).ToHashSet();
        var imported = 0;
        foreach (var p in parsed)
        {
            var hash = HmacHasher.Sha256($"{p.PostedAt:O}|{p.Author}|{p.Text}|{string.Join(',', p.Attachments)}");
            if (!existing.Add(hash)) continue;
            db.ChannelMessages.Add(new ChannelMessage
            {
                ChannelId = channelId, PostedAt = p.PostedAt, Author = p.Author, Text = p.Text, Links = p.Links,
                Images = p.Images, Attachments = p.Attachments, Category = Categorize(p.Text), ContentHash = hash,
                Source = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant() + "-import",
            });
            imported++;
        }
        channel.LastImportedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return new ChannelImportResult(imported, parsed.Count - imported, parsed.Count);
    }

    public string Categorize(string text)
    {
        foreach (var (category, keywords) in _opt.Categories)
            if (keywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase))) return category;
        return "General";
    }

    public IQueryable<ChannelMessage> Query(ChannelMessageFilter f)
    {
        var q = db.ChannelMessages.AsNoTracking().Include(m => m.Channel).AsQueryable();
        if (f.ChannelId is { } cid) q = q.Where(m => m.ChannelId == cid);
        if (f.From is { } from) q = q.Where(m => m.PostedAt >= from.ToUniversalTime());
        if (f.To is { } to) q = q.Where(m => m.PostedAt <= to.ToUniversalTime());
        if (!string.IsNullOrWhiteSpace(f.Category)) q = q.Where(m => m.Category == f.Category);
        if (f.HasLinks == true) q = q.Where(m => m.Links.Count > 0);
        if (!string.IsNullOrWhiteSpace(f.Keyword))
        {
            var pattern = $"%{f.Keyword.Trim()}%";
            q = db.Database.IsNpgsql()
                ? q.Where(m => EF.Functions.ILike(m.Text, pattern) || (m.Author != null && EF.Functions.ILike(m.Author, pattern)))
                : q.Where(m => m.Text.ToLower().Contains(f.Keyword.ToLower()));
        }
        return q.OrderByDescending(m => m.PostedAt);
    }

    public async Task<PagedResult<ChannelMessage>> SearchAsync(ChannelMessageFilter f, CancellationToken ct = default)
    {
        var q = Query(f);
        var size = Math.Clamp(f.PageSize, 1, 500);
        var page = Math.Max(1, f.Page);
        return new PagedResult<ChannelMessage>(await q.Skip((page - 1) * size).Take(size).ToListAsync(ct), await q.CountAsync(ct), page, size);
    }

    public async Task<List<ChannelStat>> StatsAsync(CancellationToken ct = default)
    {
        var rows = await db.ChannelMessages.AsNoTracking()
            .GroupBy(m => new { m.ChannelId, m.Category })
            .Select(g => new
            {
                g.Key.ChannelId, g.Key.Category, Count = g.Count(),
                Links = g.Count(m => m.Links.Count > 0), Media = g.Count(m => m.Attachments.Count > 0),
                First = g.Min(m => m.PostedAt), Last = g.Max(m => m.PostedAt)
            }).ToListAsync(ct);
        var channels = await db.Channels.AsNoTracking().ToListAsync(ct);
        return channels.Select(c =>
        {
            var r = rows.Where(x => x.ChannelId == c.Id).ToList();
            return new ChannelStat(c.Id, c.Name, r.Sum(x => x.Count), r.Sum(x => x.Links), r.Sum(x => x.Media),
                r.Count > 0 ? r.Min(x => x.First) : null, r.Count > 0 ? r.Max(x => x.Last) : null,
                r.ToDictionary(x => x.Category, x => x.Count));
        }).OrderByDescending(s => s.Messages).ToList();
    }
}
