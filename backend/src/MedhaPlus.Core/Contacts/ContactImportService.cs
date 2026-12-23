using System.Globalization;
using System.Text;
using System.Text.Json;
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

public record ImportResult(int Created, int Updated, int Skipped, List<string> Errors, int Unchanged = 0, List<string>? Warnings = null);

/// <summary>Imports contacts from CSV, Excel (.xlsx) or vCard (.vcf, exported from a phone's address book).</summary>
public class ContactImportService(AppDbContext db, IPhoneNormalizer phones, IHasher hasher, ContactVerificationService verification)
{
    internal static readonly string[] NameKeys = ["name", "full name", "fullname", "contact name", "display name"];
    internal static readonly string[] FirstNameKeys = ["first name", "firstname", "given name"];
    internal static readonly string[] LastNameKeys = ["last name", "lastname", "surname", "family name"];
    internal static readonly string[] PhoneKeys = ["phone", "mobile", "phone number", "mobile number", "whatsapp", "whatsapp number", "number", "phone 1 - value", "mobile phone", "contact number"];
    internal static readonly string[] EmailKeys = ["email", "e-mail", "email address", "e-mail 1 - value", "mail"];
    internal static readonly string[] CityKeys = ["city", "town", "location"];
    private static readonly string[] TagKeys = ["tags", "labels", "group membership"];
    internal static readonly string[] ConsentKeys = ["consent", "opted in", "optin", "opt-in", "consentgiven", "consent given"];
    private static readonly string[] ConsentAtKeys = ["consentat", "consent date"];
    private static readonly string[] OptedOutKeys = ["optedoutat", "opted out"];
    private static readonly string[] DistrictKeys = ["district"];
    private static readonly string[] StateKeys = ["state", "province"];
    private static readonly string[] PincodeKeys = ["pincode", "pin code", "pin", "postal code", "zip"];
    private static readonly string[] AddressKeys = ["address", "postal address", "residential address"];
    private static readonly string[] SchoolClassKeys = ["schoolclass", "school class", "class", "grade", "standard", "std"];
    private static readonly string[] DegreeKeys = ["degreeclass", "degree class", "degree", "course", "course(highest_education)", "qualification", "highest qualification"];
    private static readonly string[] SubjectKeys = ["subject", "subjects", "specialization", "specialisation", "specialization(highest_education)", "stream"];
    private static readonly string[] FatherKeys = ["fathername", "father name", "father's name", "fathers name", "parent name"];
    private static readonly string[] BirthKeys = ["dateofbirth", "date of birth", "dob", "birth date"];
    private static readonly string[] GenderKeys = ["gender", "sex"];
    /// <summary>Columns in the app's own export that are set by the app, so a file can't mark its contacts as verified.</summary>
    private static readonly string[] IgnoredKeys = ["id", "status", "verifiedat", "verifiedby", "phoneissue", "emailissue", "attributes"];
    private static readonly HashSet<string> KnownKeys = new(new[]
    {
        NameKeys, FirstNameKeys, LastNameKeys, PhoneKeys, EmailKeys, CityKeys, TagKeys, ConsentKeys, ConsentAtKeys, OptedOutKeys, DistrictKeys, StateKeys,
        PincodeKeys, AddressKeys, SchoolClassKeys, DegreeKeys, SubjectKeys, FatherKeys, BirthKeys, GenderKeys, IgnoredKeys
    }.SelectMany(k => k), StringComparer.OrdinalIgnoreCase);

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

        int created = 0, updated = 0, unchanged = 0, skipped = 0;
        var errors = new List<string>();
        var warnings = new List<string>();
        var seen = new HashSet<string>();
        var parsed = new List<(ImportRow row, string phone, string hash, string? originalPhone)>();

        foreach (var row in rows)
        {
            var rawPhone = Pick(row.Fields, PhoneKeys);
            var phone = phones.Normalize(rawPhone);
            string? original = null;
            if (phone is null && FindMobile(rawPhone) is { } found)
            {
                phone = found;
                original = rawPhone;
                warnings.Add($"Line {row.Line}: used {found} from '{rawPhone}'");
            }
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
            parsed.Add((row, phone, hash, original));
        }

        var hashes = parsed.Select(p => p.hash).ToList();
        var existing = await db.Contacts.Where(c => hashes.Contains(c.PhoneHash)).ToDictionaryAsync(c => c.PhoneHash, ct);
        var optedOut = (await db.OptOuts.Where(o => hashes.Contains(o.PhoneHash)).Select(o => o.PhoneHash).ToListAsync(ct)).ToHashSet();
        var emailHashes = parsed.Select(p => verification.EmailHash(Pick(p.row.Fields, EmailKeys))).OfType<string>().Distinct().ToList();
        var emailOwners = await db.Contacts.Where(c => c.EmailHash != null && emailHashes.Contains(c.EmailHash)).ToDictionaryAsync(c => c.EmailHash!, c => c.PhoneHash, ct);
        var existingMembers = group is null
            ? new HashSet<Guid>()
            : (await db.GroupMembers.Where(m => m.GroupId == group.Id).Select(m => m.ContactId).ToListAsync(ct)).ToHashSet();

        foreach (var (row, phone, hash, originalPhone) in parsed)
        {
            var f = row.Fields;
            var email = Pick(f, EmailKeys);
            var emailHash = verification.EmailHash(email);
            if (emailHash is not null && emailOwners.TryGetValue(emailHash, out var owner) && owner != hash)
            {
                skipped++;
                errors.Add($"Line {row.Line}: duplicate, another contact already has this email address");
                continue;
            }

            var isNew = !existing.TryGetValue(hash, out var contact);
            if (contact is null)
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

            var before = isNew ? null : Snapshot(contact);
            var name = Pick(f, NameKeys) ?? string.Join(' ', new[] { Pick(f, FirstNameKeys), Pick(f, LastNameKeys) }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (!string.IsNullOrWhiteSpace(name)) contact.Name = name.Length > 200 ? name[..200] : name;
            if (string.IsNullOrWhiteSpace(contact.Name)) contact.Name = phone;
            if (emailHash is not null)
            {
                if (contact.EmailHash is not null) emailOwners.Remove(contact.EmailHash);
                contact.Email = email;
                contact.EmailHash = emailHash;
                emailOwners[emailHash] = hash;
            }
            ApplyProfile(contact, f);
            foreach (var (k, v) in CustomFields(f)) contact.Attributes[k] = v;
            if (originalPhone is not null) contact.Attributes["PhoneInFile"] = originalPhone;
            var tags = (Pick(f, TagKeys) ?? "").Split([',', ';', ':'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(t => !t.StartsWith('*')).Concat(options.Tags ?? []).Distinct(StringComparer.OrdinalIgnoreCase);
            contact.Tags = contact.Tags.Union(tags, StringComparer.OrdinalIgnoreCase).ToList();

            if (Pick(f, OptedOutKeys) is not null && optedOut.Add(hash))
                db.OptOuts.Add(new OptOut { PhoneHash = hash, Reason = "Opted out in uploaded file", Source = "import" });
            if (optedOut.Contains(hash)) contact.OptedOutAt ??= DateTime.UtcNow;
            // A clear "no" in the file counts for more than the choice made for the whole file.
            var consentInFile = Pick(f, ConsentKeys);
            if ((IsTruthy(consentInFile) || options.ConsentGiven && !IsRefusal(consentInFile)) && !contact.ConsentGiven && contact.OptedOutAt is null)
            {
                contact.ConsentGiven = true;
                contact.ConsentSource = options.ConsentSource ?? "import";
                contact.ConsentAt = DateTime.TryParse(Pick(f, ConsentAtKeys), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? at : DateTime.UtcNow;
            }

            // Uploading the same data again must not undo an admin's verification.
            if (before is not null && before == Snapshot(contact))
            {
                unchanged++;
                AddMember(group, contact, existingMembers);
                continue;
            }
            if (!isNew) updated++;
            verification.Check(contact);
            // After the check: mail and phone groups accept only valid addresses.
            AddMember(group, contact, existingMembers);
            ContactVerificationService.SendToReview(contact);
            contact.UpdatedAt = DateTime.UtcNow;
            if (contact.PhoneIssue is not null) warnings.Add($"Line {row.Line}: check the phone number. {contact.PhoneIssue}");
            if (contact.EmailIssue is not null) warnings.Add($"Line {row.Line}: check the email. {contact.EmailIssue}");
        }

        await db.SaveChangesAsync(ct);
        return new ImportResult(created, updated, skipped, errors.Take(200).ToList(), unchanged, warnings.Take(200).ToList());
    }

    private static void ApplyProfile(Contact c, Dictionary<string, string> f)
    {
        var (city, state) = ContactProfile.CleanPlace(Pick(f, CityKeys) ?? Pick(f, DistrictKeys), Pick(f, StateKeys));
        // A new place replaces the old one as a whole, so that a city is never paired with another state.
        if (city is not null) (c.City, c.State) = (city, state ?? (city == c.City ? c.State : null));
        else if (state is not null && state != c.State) (c.City, c.State) = (null, state);

        var classes = new[] { Pick(f, SchoolClassKeys), Pick(f, DegreeKeys) }.Select(ContactProfile.CleanClass).ToList();
        c.SchoolClass = classes.Select(x => x.SchoolClass).FirstOrDefault(x => x is not null) ?? c.SchoolClass;
        c.DegreeClass = classes.Select(x => x.DegreeClass).LastOrDefault(x => x is not null) ?? c.DegreeClass;
        c.Subject = ContactProfile.CleanSubject(Pick(f, SubjectKeys), classes[1].DegreeClass) ?? c.Subject;
        c.Pincode = Pick(f, PincodeKeys) is { Length: <= 16 } pin ? pin : c.Pincode;
        c.Address = ContactProfile.Tidy(Pick(f, AddressKeys)) ?? c.Address;
        c.FatherName = ContactProfile.Tidy(Pick(f, FatherKeys)) ?? c.FatherName;
        c.DateOfBirth = ContactProfile.CleanDate(Pick(f, BirthKeys)) ?? c.DateOfBirth;
        c.Gender = Pick(f, GenderKeys) is { Length: <= 32 } g ? g : c.Gender;
    }

    /// <summary>Every column without its own field is kept as a custom field, so nothing in the file is lost.</summary>
    private static Dictionary<string, string> CustomFields(Dictionary<string, string> f)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // The app's own export has all custom fields in one column: "Company=Raman Traders; Level=Senior".
        if (f.TryGetValue("attributes", out var packed) && packed.Contains('='))
        {
            string? last = null;
            foreach (var part in packed.Split("; "))
            {
                var i = part.IndexOf('=');
                if (i > 0 && part[..i].All(char.IsLetterOrDigit)) result[last = part[..i]] = part[(i + 1)..].Trim();
                else if (last is not null) result[last] += "; " + part;
            }
        }
        foreach (var (k, v) in f)
            if (!KnownKeys.Contains(k) && !string.IsNullOrWhiteSpace(v) && ToPlaceholderKey(k) is { Length: > 0 } key) result[key] = v.Trim();
        // The district is only a custom field when the file also has a city.
        if (Pick(f, CityKeys) is not null && Pick(f, DistrictKeys) is { } district) result["District"] = district;
        return result;
    }

    /// <summary>Finds the mobile number in a cell such as "044-28112345 9840000001".</summary>
    private string? FindMobile(string? raw)
    {
        if (raw is null) return null;
        foreach (var separators in new[] { " ,;/|&\n", " ,;/|&\n-" })
        {
            var found = raw.Split(separators.ToCharArray(), StringSplitOptions.RemoveEmptyEntries)
                .Where(p => p.Count(char.IsAsciiDigit) >= 10).Select(phones.Normalize)
                .FirstOrDefault(p => p is not null && ContactVerificationService.PhoneIssue(p) is null);
            if (found is not null) return found;
        }
        return null;
    }

    private static string Snapshot(Contact c) => JsonSerializer.Serialize(new
    {
        c.Name, c.Email, c.City, c.State, c.Pincode, c.Address, c.SchoolClass, c.DegreeClass, c.Subject, c.FatherName, c.DateOfBirth, c.Gender,
        Attributes = c.Attributes.OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase).ToList()
    });

    private void AddMember(ContactGroup? group, Contact contact, HashSet<Guid> existingMembers)
    {
        if (group is null || !AutoGroupService.Accepts(group.AutoRule, contact) || !existingMembers.Add(contact.Id)) return;
        db.GroupMembers.Add(new GroupMember { GroupId = group.Id, ContactId = contact.Id });
    }

    internal static string? Pick(Dictionary<string, string> fields, string[] keys)
    {
        foreach (var k in keys)
            if (fields.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
        return null;
    }

    internal static bool IsRefusal(string? v) => v is not null && new[] { "no", "n", "false", "0", "opted out", "optout" }.Contains(v.Trim().ToLowerInvariant());
    internal static bool IsTruthy(string? v) => v is not null && new[] { "yes", "y", "true", "1", "opted in", "optin" }.Contains(v.Trim().ToLowerInvariant());

    /// <summary>"Company Name" becomes "CompanyName" so it can be used as {CompanyName}.</summary>
    private static string ToPlaceholderKey(string header) =>
        string.Concat(string.Concat(header.Select(ch => char.IsLetterOrDigit(ch) ? ch : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));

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
                fields[headers[i]] = cell.DataType switch
                {
                    XLDataType.Number => cell.GetDouble().ToString("0.######", CultureInfo.InvariantCulture),
                    XLDataType.DateTime => cell.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    _ => cell.GetString()
                };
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
