using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using CsvHelper;
using MedhaPlus.Core.Channels;
using MedhaPlus.Core.Common;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Exports;

public record ChannelMessageRow(Guid Id, string Channel, DateTime PostedAt, string? Author, string Category, string Text, List<string> Links, List<string> Images, List<string> Attachments);

public record OutboundMessageRow(Guid Id, string? Campaign, string RecipientName, string Recipient, string Body, string Status, string? StatusReason,
    string Provider, string Source, string? MediaUrl, DateTime CreatedAt, DateTime? SentAt, DateTime? DeliveredAt, DateTime? ReadAt, DateTime? FailedAt, string? MailField);

public record InboundMessageRow(Guid Id, string From, string? FromName, string? Body, string MessageType, string Provider, DateTime ReceivedAt);

public record ContactRow(Guid Id, string Name, string Phone, string? Email, string? City, string? State, string? Pincode, string? Address,
    string? SchoolClass, string? DegreeClass, string? Subject, string? FatherName, string? DateOfBirth, string? Gender, ContactStatus Status, DateTime? VerifiedAt, string? VerifiedBy,
    string? PhoneIssue, string? EmailIssue, List<string> Tags, bool ConsentGiven, DateTime? ConsentAt, DateTime? OptedOutAt, Dictionary<string, string> Attributes);

public record ExportFile(byte[] Content, string ContentType, string FileName);

public record ExportRequest(
    string Dataset,
    string Format,
    Guid? ChannelId = null,
    Guid? CampaignId = null,
    DateTime? From = null,
    DateTime? To = null,
    string? Keyword = null,
    string? Category = null,
    string? Status = null);

/// <summary>Converts messages, channel data and contacts to JSON or CSV.</summary>
public class ExportService(AppDbContext db, ChannelService channels, IOptions<StorageOptions> storage)
{
    public static readonly string[] Datasets = ["channel-messages", "outbound-messages", "inbound-messages", "contacts"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<ExportFile> ExportAsync(ExportRequest r, CancellationToken ct = default)
    {
        var format = (r.Format ?? "json").ToLowerInvariant();
        if (format is not ("json" or "csv")) throw new ValidationException("Format must be 'json' or 'csv'.");
        IReadOnlyList<object> rows = r.Dataset switch
        {
            "channel-messages" => await ChannelRowsAsync(r, ct),
            "outbound-messages" => await OutboundRowsAsync(r, ct),
            "inbound-messages" => await InboundRowsAsync(r, ct),
            "contacts" => await ContactRowsAsync(r, ct),
            _ => throw new ValidationException($"Unknown dataset '{r.Dataset}'. Use one of: {string.Join(", ", Datasets)}.")
        };
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        var name = $"{r.Dataset}-{stamp}.{format}";
        return format == "json"
            ? new ExportFile(JsonSerializer.SerializeToUtf8Bytes(rows, rows.GetType(), Json), "application/json", name)
            : new ExportFile(ToCsv(rows), "text/csv", name);
    }

    /// <summary>Writes an export to the configured export folder (used by scheduled exports).</summary>
    public async Task<string> SaveAsync(ExportRequest r, string? prefix, CancellationToken ct = default)
    {
        var file = await ExportAsync(r, ct);
        var dir = Path.GetFullPath(storage.Value.ExportPath);
        Directory.CreateDirectory(dir);
        var name = string.IsNullOrWhiteSpace(prefix) ? file.FileName : $"{Sanitize(prefix)}-{file.FileName}";
        await File.WriteAllBytesAsync(Path.Combine(dir, name), file.Content, ct);
        return name;
    }

    public static byte[] ToCsv(IReadOnlyList<object> rows)
    {
        using var ms = new MemoryStream();
        using (var writer = new StreamWriter(ms, new UTF8Encoding(true)))
        using (var csv = new CsvWriter(writer, CultureInfo.InvariantCulture))
        {
            if (rows.Count == 0) { writer.Flush(); return ms.ToArray(); }
            var props = rows[0].GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
            foreach (var p in props) csv.WriteField(p.Name);
            csv.NextRecord();
            foreach (var row in rows)
            {
                foreach (var p in props) csv.WriteField(FormatCell(p.GetValue(row)));
                csv.NextRecord();
            }
        }
        return ms.ToArray();
    }

    private static string FormatCell(object? v) => v switch
    {
        null => "",
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        IDictionary dict => string.Join("; ", dict.Keys.Cast<object>().Select(k => $"{k}={dict[k]}")),
        string s => s,
        IEnumerable e => string.Join("; ", e.Cast<object>()),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""
    };

    private async Task<IReadOnlyList<object>> ChannelRowsAsync(ExportRequest r, CancellationToken ct) =>
        await channels.Query(new ChannelMessageFilter(r.ChannelId, r.From, r.To, r.Keyword, r.Category))
            .Select(m => (object)new ChannelMessageRow(m.Id, m.Channel!.Name, m.PostedAt, m.Author, m.Category, m.Text, m.Links, m.Images, m.Attachments))
            .ToListAsync(ct);

    private async Task<IReadOnlyList<object>> OutboundRowsAsync(ExportRequest r, CancellationToken ct)
    {
        var q = db.OutboundMessages.AsNoTracking().Include(m => m.Campaign).AsQueryable();
        if (r.CampaignId is { } cid) q = q.Where(m => m.CampaignId == cid);
        if (r.From is { } f) q = q.Where(m => m.CreatedAt >= f.ToUniversalTime());
        if (r.To is { } t) q = q.Where(m => m.CreatedAt <= t.ToUniversalTime());
        if (Enum.TryParse<MessageStatus>(r.Status, true, out var st)) q = q.Where(m => m.Status == st);
        var list = await q.OrderByDescending(m => m.CreatedAt).ToListAsync(ct);
        return list.Select(m => (object)new OutboundMessageRow(m.Id, m.Campaign?.Name, m.RecipientName, m.Recipient, m.Body, m.Status.ToString(), m.StatusReason,
            m.Provider, m.Source, m.MediaUrl, m.CreatedAt, m.SentAt, m.DeliveredAt, m.ReadAt, m.FailedAt, m.MailField?.ToString())).ToList();
    }

    private async Task<IReadOnlyList<object>> InboundRowsAsync(ExportRequest r, CancellationToken ct)
    {
        var q = db.InboundMessages.AsNoTracking().AsQueryable();
        if (r.From is { } f) q = q.Where(m => m.ReceivedAt >= f.ToUniversalTime());
        if (r.To is { } t) q = q.Where(m => m.ReceivedAt <= t.ToUniversalTime());
        var list = await q.OrderByDescending(m => m.ReceivedAt).ToListAsync(ct);
        if (!string.IsNullOrWhiteSpace(r.Keyword)) list = list.Where(m => m.Body?.Contains(r.Keyword, StringComparison.OrdinalIgnoreCase) == true).ToList();
        return list.Select(m => (object)new InboundMessageRow(m.Id, m.From, m.FromName, m.Body, m.MessageType, m.Provider, m.ReceivedAt)).ToList();
    }

    private async Task<IReadOnlyList<object>> ContactRowsAsync(ExportRequest r, CancellationToken ct)
    {
        var list = await db.Contacts.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        return list.Select(c => (object)new ContactRow(c.Id, c.Name, c.Phone, c.Email, c.City, c.State, c.Pincode, c.Address, c.SchoolClass, c.DegreeClass,
            c.Subject, c.FatherName, c.DateOfBirth, c.Gender, c.Status, c.VerifiedAt, c.VerifiedBy, c.PhoneIssue, c.EmailIssue, c.Tags, c.ConsentGiven, c.ConsentAt, c.OptedOutAt, c.Attributes)).ToList();
    }

    private static string Sanitize(string s) => string.Concat(s.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '-')).Trim('-').ToLowerInvariant();
}
