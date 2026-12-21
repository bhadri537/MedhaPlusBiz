using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CsvHelper;
using CsvHelper.Configuration;

namespace MedhaPlus.Core.Channels;

public record ParsedChannelMessage(DateTime PostedAt, string? Author, string Text, List<string> Links, List<string> Images, List<string> Attachments);

/// <summary>
/// Parses user-authorised exports of WhatsApp content: the official "Export chat" .txt format (Android and iOS),
/// plus JSON and CSV files. No scraping and no unofficial WhatsApp interfaces are used.
/// </summary>
public static partial class ChannelExportParser
{
    // Android: "31/12/2023, 21:15 - Author: text"  |  iOS: "[31/12/23, 9:15:03 PM] Author: text"
    [GeneratedRegex(@"^\u200e?\[?(?<date>\d{1,4}[./-]\d{1,2}[./-]\d{1,4}),?\s+(?<time>\d{1,2}[:.]\d{2}(?:[:.]\d{2})?(?:[\s\u202f\u00a0]*[AaPp]\.?\s?[Mm]\.?)?)\]?(?:\s[-–]\s|\s)(?<rest>.*)$")]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@"https?://[^\s<>""')\]]+", RegexOptions.IgnoreCase)]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"<attached:\s*(?<f>[^>]+)>|(?<f>[\w\-. ]+\.\w{2,5})\s\(file attached\)", RegexOptions.IgnoreCase)]
    private static partial Regex AttachmentRegex();

    private static readonly HashSet<string> ImageExtensions = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic"];

    public static IReadOnlyList<ParsedChannelMessage> Parse(Stream stream, string fileName, bool dayFirst = true)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var content = reader.ReadToEnd();
        return ext switch
        {
            ".txt" => ParseWhatsAppText(content, dayFirst),
            ".json" => ParseJson(content),
            ".csv" => ParseCsv(content),
            _ => throw new ValidationException($"Unsupported file type '{ext}'. Use a WhatsApp export (.txt), .json or .csv.")
        };
    }

    public static List<ParsedChannelMessage> ParseWhatsAppText(string content, bool dayFirst = true)
    {
        var lines = content.Replace("\r\n", "\n").Split('\n');
        var headers = lines.Select(l => HeaderRegex().Match(l)).ToList();
        dayFirst = DetectDayFirst(headers.Where(m => m.Success).Select(m => m.Groups["date"].Value), dayFirst);

        var result = new List<ParsedChannelMessage>();
        DateTime? date = null;
        string? author = null;
        var text = new StringBuilder();

        void Flush()
        {
            if (date is null) return;
            var body = text.ToString().Trim();
            if (body.Length > 0) result.Add(Build(date.Value, author, body));
            text.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var m = headers[i];
            if (m.Success && TryParseDate(m.Groups["date"].Value, m.Groups["time"].Value, dayFirst, out var dt))
            {
                Flush();
                date = dt;
                var rest = m.Groups["rest"].Value;
                var colon = rest.IndexOf(": ", StringComparison.Ordinal);
                // System lines ("Messages are end-to-end encrypted") have no author.
                if (colon > 0 && colon < 60) { author = rest[..colon].Trim('\u200e', ' '); text.Append(rest[(colon + 2)..]); }
                else { author = null; text.Append(rest); }
            }
            else if (date is not null)
            {
                text.Append('\n').Append(lines[i]);
            }
        }
        Flush();
        return result;
    }

    public static ParsedChannelMessage Build(DateTime postedAt, string? author, string text, IEnumerable<string>? extraLinks = null, IEnumerable<string>? extraAttachments = null)
    {
        text = text.Replace("\u200e", "").Trim();
        var attachments = AttachmentRegex().Matches(text).Select(a => a.Groups["f"].Value.Trim())
            .Concat(extraAttachments ?? []).Where(a => a.Length > 0).Distinct().ToList();
        var clean = AttachmentRegex().Replace(text, "").Replace("<Media omitted>", "").Trim();
        if (text.Contains("<Media omitted>")) attachments.Add("(media omitted from export)");
        var links = LinkRegex().Matches(clean).Select(l => l.Value.TrimEnd('.', ',', ';')).Concat(extraLinks ?? []).Distinct().ToList();
        var images = attachments.Where(a => ImageExtensions.Contains(Path.GetExtension(a).ToLowerInvariant())).ToList();
        return new ParsedChannelMessage(DateTime.SpecifyKind(postedAt, DateTimeKind.Utc), author, clean, links, images, attachments);
    }

    private static bool DetectDayFirst(IEnumerable<string> dates, bool fallback)
    {
        foreach (var d in dates)
        {
            var parts = d.Split('/', '.', '-');
            if (parts.Length < 3 || parts[0].Length == 4) continue;
            if (int.TryParse(parts[0], out var a) && a > 12) return true;
            if (int.TryParse(parts[1], out var b) && b > 12) return false;
        }
        return fallback;
    }

    private static bool TryParseDate(string date, string time, bool dayFirst, out DateTime result)
    {
        var d = date.Replace('.', '/').Replace('-', '/');
        var t = Regex.Replace(time, @"[\u202f\u00a0]", " ").Replace(".", ":").ToUpperInvariant().Replace("A:M:", "AM").Replace("P:M:", "PM").Replace("A:M", "AM").Replace("P:M", "PM");
        t = Regex.Replace(t, @"\s*(AM|PM)$", " $1");
        string[] dateFormats = d.Split('/')[0].Length == 4
            ? ["yyyy/M/d"]
            : dayFirst ? ["d/M/yy", "d/M/yyyy"] : ["M/d/yy", "M/d/yyyy"];
        string[] timeFormats = ["H:mm", "H:mm:ss", "h:mm tt", "h:mm:ss tt"];
        var formats = dateFormats.SelectMany(df => timeFormats.Select(tf => $"{df} {tf}")).ToArray();
        return DateTime.TryParseExact($"{d} {t}", formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out result);
    }

    private static List<ParsedChannelMessage> ParseJson(string content)
    {
        using var doc = JsonDocument.Parse(content);
        var root = doc.RootElement;
        var items = root.ValueKind == JsonValueKind.Array ? root : root.TryGetProperty("messages", out var m) ? m : throw new ValidationException("JSON must be an array of messages or an object with a 'messages' array.");
        var result = new List<ParsedChannelMessage>();
        foreach (var e in items.EnumerateArray())
        {
            var text = Str(e, "text", "message", "content", "body") ?? "";
            var dateRaw = Str(e, "postedAt", "date", "timestamp", "time", "datetime");
            if (!TryParseLooseDate(dateRaw, out var dt)) continue;
            result.Add(Build(dt, Str(e, "author", "sender", "from"), text, Arr(e, "links"), Arr(e, "attachments", "media", "images")));
        }
        return result;
    }

    private static List<ParsedChannelMessage> ParseCsv(string content)
    {
        using var csv = new CsvReader(new StringReader(content), new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            PrepareHeaderForMatch = a => a.Header.Trim().ToLowerInvariant(), MissingFieldFound = null, BadDataFound = null, DetectDelimiter = true,
        });
        var result = new List<ParsedChannelMessage>();
        csv.Read();
        csv.ReadHeader();
        var headers = csv.HeaderRecord!.Select(h => h.Trim().ToLowerInvariant()).ToList();
        string? Get(params string[] names) { foreach (var n in names) { var i = headers.IndexOf(n); if (i >= 0) return csv.GetField(i); } return null; }
        while (csv.Read())
        {
            if (!TryParseLooseDate(Get("postedat", "date", "timestamp", "time", "datetime"), out var dt)) continue;
            var links = (Get("links") ?? "").Split([' ', ';', '|'], StringSplitOptions.RemoveEmptyEntries);
            var atts = (Get("attachments", "media", "images") ?? "").Split([';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            result.Add(Build(dt, Get("author", "sender", "from"), Get("text", "message", "content", "body") ?? "", links, atts));
        }
        return result;
    }

    private static bool TryParseLooseDate(string? raw, out DateTime dt)
    {
        dt = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (long.TryParse(raw, out var unix)) { dt = (unix > 10_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(unix) : DateTimeOffset.FromUnixTimeSeconds(unix)).UtcDateTime; return true; }
        return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt);
    }

    private static string? Str(JsonElement e, params string[] names)
    {
        foreach (var n in names)
            foreach (var p in e.EnumerateObject())
                if (p.Name.Equals(n, StringComparison.OrdinalIgnoreCase))
                    return p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.ToString();
        return null;
    }

    private static IEnumerable<string> Arr(JsonElement e, params string[] names)
    {
        foreach (var n in names)
            foreach (var p in e.EnumerateObject())
                if (p.Name.Equals(n, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Array)
                    foreach (var v in p.Value.EnumerateArray())
                        if (v.ValueKind == JsonValueKind.String) yield return v.GetString()!;
    }
}
