using MedhaPlus.Core.Common;
using MedhaPlus.Core.Contacts;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Recruitment;

public record RecruitmentContactInput(string Name, string? Email, string? CountryCode, string? Mobile, string? City,
    RecruitmentStatus Status = RecruitmentStatus.New, bool IsActive = true, bool ConsentGiven = false, string? ConsentSource = null);

public record RecruitmentContactFilter(string? Search = null, RecruitmentStatus? Status = null, EmailContactStatus? EmailStatus = null,
    WhatsAppContactStatus? WhatsAppStatus = null, bool? Active = null, bool InvalidOnly = false);

public enum RecruitmentBulkAction { Activate, Deactivate, Delete, RecordConsent, OptOut }

/// <summary>Hashes used for lookups, and the unsubscribe links in emails.</summary>
public class RecruitmentLinks(IHasher hasher, IOptions<MessagingOptions> options)
{
    public string EmailHash(string email) => hasher.Keyed("email:" + email.Trim().ToLowerInvariant());
    public string PhoneHash(string e164) => hasher.Keyed(e164);

    public string UnsubscribeUrl(string emailHash) =>
        $"{options.Value.PublicBaseUrl.TrimEnd('/')}/api/recruitment/unsubscribe?t={emailHash}.{Sign(emailHash)}";

    /// <summary>Returns the email hash in the token, or null when the token was not made by this server.</summary>
    public string? ReadUnsubscribeToken(string? token)
    {
        var parts = (token ?? "").Split('.');
        if (parts.Length != 2) return null;
        var expected = System.Text.Encoding.UTF8.GetBytes(Sign(parts[0]));
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expected, System.Text.Encoding.UTF8.GetBytes(parts[1])) ? parts[0] : null;
    }

    private string Sign(string emailHash) => hasher.Keyed("unsubscribe:" + emailHash)[..32];
}

/// <summary>The tutor recruitment list: validation, editing, import, consent and opt-out.</summary>
public class RecruitmentContactService(AppDbContext db, RecruitmentLinks links, TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public IQueryable<RecruitmentContact> Query(RecruitmentContactFilter f)
    {
        var q = db.RecruitmentContacts.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            // Emails and numbers are encrypted, so they can only be found by their exact value.
            var email = RecruitmentValidator.CheckEmail(f.Search);
            var phone = RecruitmentValidator.CheckPhone(null, f.Search);
            if (email.Value is not null && email.Value.Contains('@'))
            {
                var hash = links.EmailHash(email.Value);
                q = q.Where(c => c.EmailHash == hash);
            }
            else if (phone.IsValid)
            {
                var hash = links.PhoneHash(phone.E164!);
                q = q.Where(c => c.PhoneHash == hash);
            }
            else
            {
                var s = "%" + f.Search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                q = q.Where(c => EF.Functions.ILike(c.Name, s) || (c.City != null && EF.Functions.ILike(c.City, s)));
            }
        }
        if (f.Status is { } st) q = q.Where(c => c.Status == st);
        if (f.EmailStatus is { } es) q = q.Where(c => c.EmailStatus == es);
        if (f.WhatsAppStatus is { } ws) q = q.Where(c => c.WhatsAppStatus == ws);
        if (f.Active is { } a) q = q.Where(c => c.IsActive == a);
        if (f.InvalidOnly) q = q.Where(c => c.EmailStatus == EmailContactStatus.Invalid || c.WhatsAppStatus == WhatsAppContactStatus.Invalid);
        return q.OrderBy(c => c.Name).ThenBy(c => c.Id);
    }

    public async Task<RecruitmentContact> GetAsync(Guid id, CancellationToken ct) =>
        await db.RecruitmentContacts.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Contact not found.");

    public async Task<RecruitmentContact> SaveAsync(Guid? id, RecruitmentContactInput input, string actor, CancellationToken ct)
    {
        var c = id is { } existing ? await GetAsync(existing, ct) : new RecruitmentContact();
        if (string.IsNullOrWhiteSpace(input.Name)) throw new ValidationException("Name is required.");
        if (string.IsNullOrWhiteSpace(input.Email) && string.IsNullOrWhiteSpace(input.Mobile))
            throw new ValidationException("Enter an email address or a mobile number.");

        Apply(c, input, actor);
        if (c.EmailHash is not null && await db.RecruitmentContacts.AnyAsync(x => x.EmailHash == c.EmailHash && x.Id != c.Id, ct))
            throw new ConflictException("Another contact already uses this email address.");
        if (c.PhoneHash is not null && await db.RecruitmentContacts.AnyAsync(x => x.PhoneHash == c.PhoneHash && x.Id != c.Id, ct))
            throw new ConflictException("Another contact already uses this mobile number.");

        var hashes = new[] { c.EmailHash, c.PhoneHash };
        if (await db.OptOuts.AnyAsync(o => hashes.Contains(o.PhoneHash), ct)) c.OptedOutAt ??= Now;
        if (id is null) db.RecruitmentContacts.Add(c);
        Audit(actor, id is null ? "ContactCreated" : "ContactUpdated", c, IssueText(c));
        await db.SaveChangesAsync(ct);
        return c;
    }

    /// <summary>Copies the input and re-checks an address when it changed, so a bounce is only cleared by a correction.</summary>
    private void Apply(RecruitmentContact c, RecruitmentContactInput input, string actor)
    {
        c.Name = Clip(input.Name.Trim(), 200);
        c.City = string.IsNullOrWhiteSpace(input.City) ? null : Clip(input.City.Trim(), 120);
        c.Status = input.Status;
        c.IsActive = input.IsActive;

        var email = RecruitmentValidator.CheckEmail(input.Email);
        if (email.Value != c.Email)
        {
            c.Email = email.Value;
            c.EmailHash = email.IsValid ? links.EmailHash(email.Value!) : null;
            c.EmailIssue = email.Issue;
            c.EmailStatus = email.Value is null ? null : email.IsValid ? EmailContactStatus.Pending : EmailContactStatus.Invalid;
        }
        var phone = RecruitmentValidator.CheckPhone(input.CountryCode, input.Mobile);
        if (phone.Mobile != c.Mobile || phone.CountryCode != c.CountryCode)
        {
            c.CountryCode = Clip(phone.CountryCode, 8);
            c.Mobile = phone.Mobile;
            c.PhoneHash = phone.IsValid ? links.PhoneHash(phone.E164!) : null;
            c.PhoneIssue = phone.Issue;
            c.WhatsAppStatus = phone.Mobile is null ? null : phone.IsValid ? WhatsAppContactStatus.Pending : WhatsAppContactStatus.Invalid;
        }

        if (input.ConsentGiven && !c.ConsentGiven) GiveConsent(c, input.ConsentSource, actor);
        else if (!input.ConsentGiven) c.ConsentGiven = false;
        c.UpdatedAt = Now;
    }

    private void GiveConsent(RecruitmentContact c, string? source, string actor)
    {
        c.ConsentGiven = true;
        c.ConsentSource = string.IsNullOrWhiteSpace(source) ? $"manual:{actor}" : source.Trim();
        c.ConsentAt = Now;
        c.UpdatedAt = Now;
    }

    public async Task<int> BulkAsync(List<Guid> ids, RecruitmentBulkAction action, string? consentSource, string actor, CancellationToken ct)
    {
        var contacts = await db.RecruitmentContacts.Where(c => ids.Contains(c.Id)).ToListAsync(ct);
        foreach (var c in contacts)
        {
            switch (action)
            {
                case RecruitmentBulkAction.Activate or RecruitmentBulkAction.Deactivate:
                    c.IsActive = action == RecruitmentBulkAction.Activate;
                    c.UpdatedAt = Now;
                    Audit(actor, c.IsActive ? "ContactActivated" : "ContactDeactivated", c);
                    break;
                case RecruitmentBulkAction.RecordConsent:
                    if (c.ConsentGiven) break;
                    GiveConsent(c, consentSource, actor);
                    Audit(actor, "ConsentRecorded", c, c.ConsentSource);
                    break;
                case RecruitmentBulkAction.OptOut:
                    await OptOutAsync(c, "Marked by admin", "manual", actor, ct);
                    break;
                case RecruitmentBulkAction.Delete:
                    Audit(actor, "ContactDeleted", c);
                    db.RecruitmentContacts.Remove(c);
                    break;
            }
        }
        if (action is RecruitmentBulkAction.Delete or RecruitmentBulkAction.Deactivate)
        {
            var found = contacts.Select(c => c.Id).ToList();
            await CancelWaitingAsync(found, action == RecruitmentBulkAction.Delete ? "Contact deleted" : "Contact deactivated", ct);
        }
        await db.SaveChangesAsync(ct);
        return contacts.Count;
    }

    // ---------------------------------------------------------------- opt-out

    /// <summary>Opts the person out of both channels, and suppresses the address and number even if the contact is deleted and added again.</summary>
    public async Task OptOutAsync(RecruitmentContact c, string reason, string source, string actor, CancellationToken ct)
    {
        await SuppressAsync(c.EmailHash, OptOut.EmailKind, reason, source, ct);
        await SuppressAsync(c.PhoneHash, OptOut.PhoneKind, reason, source, ct);
        if (c.PhoneHash is not null && await db.Contacts.FirstOrDefaultAsync(x => x.PhoneHash == c.PhoneHash, ct) is { } customer) customer.OptedOutAt ??= Now;
        if (c.OptedOutAt is null) Audit(actor, "OptedOut", c, reason);
        c.OptedOutAt ??= Now;
        c.UpdatedAt = Now;
        await CancelWaitingAsync([c.Id], "Recipient opted out", ct);
    }

    /// <summary>Used by the unsubscribe link and by provider events, where the contact may already be gone.</summary>
    public async Task OptOutByEmailHashAsync(string emailHash, string reason, string source, CancellationToken ct)
    {
        var c = await db.RecruitmentContacts.FirstOrDefaultAsync(x => x.EmailHash == emailHash, ct);
        if (c is not null) await OptOutAsync(c, reason, source, source, ct);
        else await SuppressAsync(emailHash, OptOut.EmailKind, reason, source, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<RecruitmentContact> OptInAsync(Guid id, string actor, CancellationToken ct)
    {
        var c = await GetAsync(id, ct);
        var hashes = new[] { c.EmailHash, c.PhoneHash };
        db.OptOuts.RemoveRange(await db.OptOuts.Where(o => hashes.Contains(o.PhoneHash)).ToListAsync(ct));
        if (c.PhoneHash is not null && await db.Contacts.FirstOrDefaultAsync(x => x.PhoneHash == c.PhoneHash, ct) is { } customer) customer.OptedOutAt = null;
        c.OptedOutAt = null;
        GiveConsent(c, null, actor);
        Audit(actor, "OptedIn", c);
        await db.SaveChangesAsync(ct);
        return c;
    }

    private async Task SuppressAsync(string? hash, string kind, string reason, string source, CancellationToken ct)
    {
        if (hash is null || db.OptOuts.Local.Any(o => o.PhoneHash == hash) || await db.OptOuts.AnyAsync(o => o.PhoneHash == hash, ct)) return;
        db.OptOuts.Add(new OptOut { PhoneHash = hash, Kind = kind, Reason = reason, Source = source });
    }

    private async Task CancelWaitingAsync(List<Guid> contactIds, string reason, CancellationToken ct)
    {
        var waiting = await db.RecruitmentMessages
            .Where(m => m.ContactId != null && contactIds.Contains(m.ContactId.Value) && m.Status == RecruitmentMessageStatus.Pending).ToListAsync(ct);
        foreach (var m in waiting) { m.Status = RecruitmentMessageStatus.Cancelled; m.Error = reason; }
    }

    // ---------------------------------------------------------------- import

    /// <summary>
    /// Imports a CSV, Excel or vCard file. Rows with a bad address are kept and flagged, so they can be corrected on screen.
    /// </summary>
    public async Task<ImportResult> ImportAsync(Stream stream, string fileName, bool consentGiven, string actor, CancellationToken ct)
    {
        var rows = ContactImportService.Parse(stream, fileName).Select(r =>
        {
            var f = r.Fields;
            var name = ContactImportService.Pick(f, ContactImportService.NameKeys) ?? string.Join(' ', new[]
            {
                ContactImportService.Pick(f, ContactImportService.FirstNameKeys), ContactImportService.Pick(f, ContactImportService.LastNameKeys)
            }.Where(s => s is not null));
            Enum.TryParse<RecruitmentStatus>((ContactImportService.Pick(f, ["recruitment status", "status"]) ?? "").Replace(" ", ""), true, out var status);
            if (!Enum.IsDefined(status)) status = RecruitmentStatus.New;
            return (r.Line, new RecruitmentContactInput(name,
                ContactImportService.Pick(f, ContactImportService.EmailKeys),
                ContactImportService.Pick(f, ["country code", "countrycode", "isd code", "dial code"]),
                ContactImportService.Pick(f, ContactImportService.PhoneKeys),
                ContactImportService.Pick(f, ContactImportService.CityKeys), status, true,
                consentGiven || ContactImportService.IsTruthy(ContactImportService.Pick(f, ContactImportService.ConsentKeys)), $"import:{fileName}"));
        }).ToList();
        return await ImportRowsAsync(rows, fileName, actor, ct);
    }

    /// <summary>Copies people from the main contact list, with the consent already recorded there.</summary>
    public async Task<ImportResult> ImportFromContactsAsync(Guid? groupId, string actor, CancellationToken ct)
    {
        var source = await db.Contacts.AsNoTracking().Where(c => groupId == null || c.Memberships.Any(m => m.GroupId == groupId))
            .OrderBy(c => c.Name).ToListAsync(ct);
        var rows = source.Select((c, i) => (i + 1, new RecruitmentContactInput(c.Name, c.Email, null, c.Phone, c.City,
            RecruitmentStatus.New, true, c.ConsentGiven, c.ConsentSource))).ToList();
        return await ImportRowsAsync(rows, "Contacts", actor, ct);
    }

    private async Task<ImportResult> ImportRowsAsync(List<(int Line, RecruitmentContactInput Input)> rows, string sourceName, string actor, CancellationToken ct)
    {
        int created = 0, updated = 0, skipped = 0;
        var errors = new List<string>();
        var all = await db.RecruitmentContacts.ToListAsync(ct);
        var byEmail = all.Where(c => c.EmailHash != null).ToDictionary(c => c.EmailHash!);
        var byPhone = all.Where(c => c.PhoneHash != null).ToDictionary(c => c.PhoneHash!);
        // Rows with a bad address have no hash, so importing the same file twice matches them on what was typed.
        var invalid = all.Where(c => c.EmailHash == null && c.PhoneHash == null).ToDictionaryFirst(TypedKey);
        var suppressed = (await db.OptOuts.Select(o => o.PhoneHash).ToListAsync(ct)).ToHashSet();

        foreach (var (line, input) in rows)
        {
            if (string.IsNullOrWhiteSpace(input.Email) && string.IsNullOrWhiteSpace(input.Mobile))
            {
                skipped++;
                errors.Add($"Line {line}: no email address or mobile number");
                continue;
            }
            var probe = new RecruitmentContact();
            Apply(probe, input with { Name = input.Name.Trim() is { Length: > 0 } n ? n : "(no name)" }, actor);

            var emailMatch = probe.EmailHash is null ? null : byEmail.GetValueOrDefault(probe.EmailHash);
            var phoneMatch = probe.PhoneHash is null ? null : byPhone.GetValueOrDefault(probe.PhoneHash);
            if (emailMatch is not null && phoneMatch is not null && emailMatch != phoneMatch)
            {
                skipped++;
                errors.Add($"Line {line}: the email and the mobile number belong to two different contacts");
                continue;
            }
            var match = phoneMatch ?? emailMatch ?? (probe.EmailHash is null && probe.PhoneHash is null ? invalid.GetValueOrDefault(TypedKey(probe)) : null);
            RecruitmentContact c;
            if (match is null)
            {
                c = probe;
                db.RecruitmentContacts.Add(c);
                created++;
            }
            else
            {
                // Fill gaps and take corrections, but keep the status and consent already on record.
                c = match;
                if (c.EmailHash is not null) byEmail.Remove(c.EmailHash);
                if (c.PhoneHash is not null) byPhone.Remove(c.PhoneHash);
                var useEmail = probe.EmailHash is not null || c.Email is null;
                var usePhone = probe.PhoneHash is not null || c.Mobile is null;
                Apply(c, new RecruitmentContactInput(string.IsNullOrWhiteSpace(input.Name) ? c.Name : input.Name,
                    useEmail && probe.Email is not null ? probe.Email : c.Email,
                    usePhone && probe.Mobile is not null ? probe.CountryCode : c.CountryCode,
                    usePhone && probe.Mobile is not null ? probe.Mobile : c.Mobile,
                    input.City ?? c.City, c.Status, c.IsActive, c.ConsentGiven || input.ConsentGiven, input.ConsentSource), actor);
                updated++;
            }
            if (c.EmailHash is not null) byEmail[c.EmailHash] = c;
            if (c.PhoneHash is not null) byPhone[c.PhoneHash] = c;
            if (c.EmailHash is null && c.PhoneHash is null) invalid.TryAdd(TypedKey(c), c);
            if ((c.EmailHash is not null && suppressed.Contains(c.EmailHash)) || (c.PhoneHash is not null && suppressed.Contains(c.PhoneHash))) c.OptedOutAt ??= Now;
            if (IssueText(c) is { } issue) errors.Add($"Line {line}: {c.Name} was imported, but needs a correction. {issue}");
        }
        db.RecruitmentAudit.Add(new RecruitmentAudit { At = Now, Actor = actor, Action = "ContactsImported", Details = $"{sourceName}: {created} new, {updated} updated, {skipped} skipped" });
        await db.SaveChangesAsync(ct);
        return new ImportResult(created, updated, skipped, errors.Take(200).ToList());
    }

    private static string TypedKey(RecruitmentContact c) => $"{c.Name}|{c.Email}|{c.CountryCode}{c.Mobile}".ToLowerInvariant();

    private static string? IssueText(RecruitmentContact c)
    {
        var parts = new[] { c.EmailIssue is null ? null : $"Email: {c.EmailIssue}.", c.PhoneIssue is null ? null : $"Mobile number: {c.PhoneIssue}." };
        var text = string.Join(' ', parts.Where(p => p is not null));
        return text.Length == 0 ? null : text;
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    private void Audit(string actor, string action, RecruitmentContact c, string? details = null) =>
        db.RecruitmentAudit.Add(new RecruitmentAudit { At = Now, Actor = actor, Action = action, ContactId = c.Id, ContactName = c.Name, Details = details });
}

internal static class DictionaryExtensions
{
    public static Dictionary<string, T> ToDictionaryFirst<T>(this IEnumerable<T> items, Func<T, string> key)
    {
        var d = new Dictionary<string, T>();
        foreach (var i in items) d.TryAdd(key(i), i);
        return d;
    }
}
