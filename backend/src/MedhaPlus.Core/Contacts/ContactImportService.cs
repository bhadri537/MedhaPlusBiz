using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace MedhaPlus.Core.Contacts;

public record ImportRow(int Line, Dictionary<string, string> Fields);

public record ImportOptions(Guid? GroupId, bool ConsentGiven, string? ConsentSource, bool UpdateExisting = true, List<string>? Tags = null);

public record ImportResult(int Created, int Updated, int Skipped, List<string> Errors);

/// <summary>Imports contacts from CSV, Excel (.xlsx) or vCard (.vcf, exported from a phone's address book).</summary>
public class ContactImportService(AppDbContext db, IPhoneNormalizer phones, IHasher hasher)
{
    internal static readonly string[] NameKeys = ["name", "full name", "fullname", "contact name", "display name"];
    internal static readonly string[] FirstNameKeys = ["first name", "firstname", "given name"];
    internal static readonly string[] LastNameKeys = ["last name", "lastname", "surname", "family name"];
    internal static readonly string[] PhoneKeys = ["phone", "mobile", "phone number", "mobile number", "whatsapp", "whatsapp number", "number", "phone 1 - value", "mobile phone", "contact number"];
    internal static readonly string[] EmailKeys = ["email", "e-mail", "email address", "e-mail 1 - value", "mail"];
    internal static readonly string[] CityKeys = ["city", "town", "location"];
    private static readonly string[] TagKeys = ["tags", "labels", "group membership"];
    internal static readonly string[] ConsentKeys = ["consent", "opted in", "optin", "opt-in"];

    public static IReadOnlyList<ImportRow> Parse(Stream stream, string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".csv" or ".txt" => ParseCsv(stream),
            ".xlsx" or ".xlsm" => ParseExcel(stream),
            ".vcf" => ParseVcf(stream),
            _ => throw new ValidationException($"Unsupported file type '{ext}'. Use .csv, .xlsx or .vcf.")
        };
    }

    public async Task<ImportResult> ImportAsync(Stream stream, string fileName, ImportOptions options, CancellationToken ct = default)
    {
        var rows = Parse(stream, fileName);
        return await ImportRowsAsync(rows, options, ct);
    }

    public async Task<ImportResult> ImportRowsAsync(IReadOnlyList<ImportRow> rows, ImportOptions options, CancellationToken ct = default)
    {
        ContactGroup? group = null;
        if (options.GroupId is { } gid)
            group = await db.Groups.FirstOrDefaultAsync(g => g.Id == gid, ct) ?? throw new NotFoundException("Group not found.");

        int created = 0, updated = 0, skipped = 0;
        var errors = new List<string>();
        var seen = new HashSet<string>();
        var parsed = new List<(ImportRow row, string phone, string hash)>();

        foreach (var row in rows)
        {
            var rawPhone = Pick(row.Fields, PhoneKeys);
            var phone = phones.Normalize(rawPhone);
            if (phone is null)
            {
                skipped++;
                errors.Add($"Line {row.Line}: invalid or missing phone '{rawPhone}'");
                continue;
            }
            var hash = hasher.Keyed(phone);
            if (!seen.Add(hash))
            {
                skipped++;
                errors.Add($"Line {row.Line}: duplicate phone in file");
                continue;
            }
            parsed.Add((row, phone, hash));
        }

        var hashes = parsed.Select(p => p.hash).ToList();
        var existing = await db.Contacts.Where(c => hashes.Contains(c.PhoneHash)).ToDictionaryAsync(c => c.PhoneHash, ct);
        var existingMembers = group is null
            ? new HashSet<Guid>()
            : (await db.GroupMembers.Where(m => m.GroupId == group.Id).Select(m => m.ContactId).ToListAsync(ct)).ToHashSet();

        foreach (var (row, phone, hash) in parsed)
        {
            var f = row.Fields;
            var name = Pick(f, NameKeys) ?? string.Join(' ', new[] { Pick(f, FirstNameKeys), Pick(f, LastNameKeys) }.Where(s => !string.IsNullOrWhiteSpace(s)));
            var consentCell = Pick(f, ConsentKeys);
            var consent = options.ConsentGiven || IsTruthy(consentCell);
            var tags = (Pick(f, TagKeys) ?? "").Split([',', ';', ':'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(t => !t.StartsWith('*')).Concat(options.Tags ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var known = NameKeys.Concat(FirstNameKeys).Concat(LastNameKeys).Concat(PhoneKeys).Concat(EmailKeys).Concat(CityKeys).Concat(TagKeys).Concat(ConsentKeys).ToHashSet();
            var attributes = f.Where(kv => !known.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                .ToDictionary(kv => ToPlaceholderKey(kv.Key), kv => kv.Value.Trim(), StringComparer.OrdinalIgnoreCase);

            if (!existing.TryGetValue(hash, out var contact))
            {
                contact = new Contact { Phone = phone, PhoneHash = hash };
                db.Contacts.Add(contact);
                existing[hash] = contact;
                created++;
            }
            else if (!options.UpdateExisting)
            {
                skipped++;
                AddMember(group, contact, existingMembers);
                continue;
            }
            else
            {
                updated++;
            }

            if (!string.IsNullOrWhiteSpace(name)) contact.Name = name.Trim();
            if (string.IsNullOrWhiteSpace(contact.Name)) contact.Name = phone;
            contact.Email = Pick(f, EmailKeys) ?? contact.Email;
            contact.City = Pick(f, CityKeys) ?? contact.City;
            foreach (var (k, v) in attributes) contact.Attributes[k] = v;
            contact.Tags = contact.Tags.Union(tags, StringComparer.OrdinalIgnoreCase).ToList();
            if (consent && !contact.ConsentGiven && contact.OptedOutAt is null)
            {
                contact.ConsentGiven = true;
                contact.ConsentSource = options.ConsentSource ?? "import";
                contact.ConsentAt = DateTime.UtcNow;
            }
            contact.UpdatedAt = DateTime.UtcNow;
            AddMember(group, contact, existingMembers);
        }

        await db.SaveChangesAsync(ct);
        return new ImportResult(created, updated, skipped, errors.Take(200).ToList());
    }

    private void AddMember(ContactGroup? group, Contact contact, HashSet<Guid> existingMembers)
    {
        if (group is null || !existingMembers.Add(contact.Id)) return;
        db.GroupMembers.Add(new GroupMember { GroupId = group.Id, ContactId = contact.Id });
    }

    internal static string? Pick(Dictionary<string, string> fields, string[] keys)
    {
        foreach (var k in keys)
            if (fields.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
        return null;
    }

    internal static bool IsTruthy(string? v) => v is not null && new[] { "yes", "y", "true", "1", "opted in", "optin" }.Contains(v.Trim().ToLowerInvariant());

    /// <summary>"Company Name" becomes "CompanyName" so it can be used as {CompanyName}.</summary>
    private static string ToPlaceholderKey(string header) =>
        string.Concat(CultureInfo.InvariantCulture.TextInfo.ToTitleCase(header).Where(char.IsLetterOrDigit));

    private static string NormalizeHeader(string h) => h.Trim().Trim('\uFEFF').ToLowerInvariant();

    private static List<ImportRow> ParseCsv(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            DetectDelimiter = true, MissingFieldFound = null, BadDataFound = null, TrimOptions = TrimOptions.Trim,
        };
        using var csv = new CsvReader(reader, config);
        var rows = new List<ImportRow>();
        if (!csv.Read() || !csv.ReadHeader()) return rows;
        var headers = csv.HeaderRecord!.Select(NormalizeHeader).ToArray();
        while (csv.Read())
        {
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < headers.Length; i++)
                if (!string.IsNullOrEmpty(headers[i])) fields[headers[i]] = csv.GetField(i) ?? "";
            rows.Add(new ImportRow(csv.Parser.Row, fields));
        }
        return rows;
    }

    private static List<ImportRow> ParseExcel(Stream stream)
    {
        using var wb = new XLWorkbook(stream);
        var ws = wb.Worksheets.First();
        var range = ws.RangeUsed();
        var rows = new List<ImportRow>();
        if (range is null) return rows;
        var headerRow = range.FirstRow();
        var headers = headerRow.Cells().Select(c => NormalizeHeader(c.GetString())).ToArray();
        foreach (var row in range.RowsUsed().Skip(1))
        {
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < headers.Length; i++)
            {
                if (string.IsNullOrEmpty(headers[i])) continue;
                var cell = row.Cell(i + 1);
                // Phone numbers stored as numbers must not be rendered in scientific notation.
                fields[headers[i]] = cell.DataType == XLDataType.Number ? cell.GetDouble().ToString("0", CultureInfo.InvariantCulture) : cell.GetString();
            }
            rows.Add(new ImportRow(row.RowNumber(), fields));
        }
        return rows;
    }

    private static List<ImportRow> ParseVcf(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var rows = new List<ImportRow>();
        Dictionary<string, string>? current = null;
        int line = 0, start = 0;
        string? raw;
        var unfolded = new List<(int, string)>();
        while ((raw = reader.ReadLine()) is not null)
        {
            line++;
            // RFC 6350 line folding: continuation lines start with a space or tab.
            if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t') && unfolded.Count > 0)
                unfolded[^1] = (unfolded[^1].Item1, unfolded[^1].Item2 + raw[1..]);
            else
                unfolded.Add((line, raw));
        }
        foreach (var (no, l) in unfolded)
        {
            if (l.Equals("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase)) { current = new(StringComparer.OrdinalIgnoreCase); start = no; continue; }
            if (l.Equals("END:VCARD", StringComparison.OrdinalIgnoreCase))
            {
                if (current is not null) rows.Add(new ImportRow(start, current));
                current = null;
                continue;
            }
            if (current is null) continue;
            var idx = l.IndexOf(':');
            if (idx < 0) continue;
            var prop = l[..idx].Split(';')[0].ToUpperInvariant();
            if (prop.Contains('.')) prop = prop[(prop.IndexOf('.') + 1)..]; // item1.TEL
            var value = l[(idx + 1)..].Trim();
            switch (prop)
            {
                case "FN": current["name"] = value; break;
                case "N" when !current.ContainsKey("name"):
                    var parts = value.Split(';');
                    current["name"] = string.Join(' ', new[] { parts.ElementAtOrDefault(1), parts.ElementAtOrDefault(0) }.Where(p => !string.IsNullOrWhiteSpace(p)));
                    break;
                case "TEL" when !current.ContainsKey("phone"): current["phone"] = value.Replace("tel:", ""); break;
                case "EMAIL" when !current.ContainsKey("email"): current["email"] = value; break;
                case "ADR" when !current.ContainsKey("city"):
                    var adr = value.Split(';');
                    if (adr.Length > 3 && !string.IsNullOrWhiteSpace(adr[3])) current["city"] = adr[3];
                    break;
                case "ORG": current["company"] = value.TrimEnd(';'); break;
            }
        }
        return rows;
    }
}
