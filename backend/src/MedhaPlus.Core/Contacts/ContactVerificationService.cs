using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Recruitment;
using Microsoft.EntityFrameworkCore;
using PhoneNumbers;

namespace MedhaPlus.Core.Contacts;

public record VerifyFailure(Guid Id, string Name, string Reason);
public record VerifyResult(int Verified, List<VerifyFailure> Failed);

/// <summary>Checks phone numbers and emails, and moves contacts between "In review" and "Verified".</summary>
public class ContactVerificationService(AppDbContext db, RecruitmentLinks links)
{
    /// <summary>Normalised key that keeps one email address from being used by two contacts.</summary>
    public string? EmailHash(string? email) => string.IsNullOrWhiteSpace(email) ? null : links.EmailHash(email);

    /// <summary>Records what is wrong with the phone number and email, or clears earlier findings.</summary>
    public void Check(Contact c)
    {
        c.PhoneIssue = PhoneIssue(c.Phone);
        c.EmailIssue = RecruitmentValidator.CheckEmail(c.Email).Issue;
        c.CheckedAt = DateTime.UtcNow;
    }

    public static string? PhoneIssue(string phone)
    {
        var check = RecruitmentValidator.CheckPhone(null, phone);
        if (check.Issue is not null) return check.Issue;
        if (check.Mobile is null) return "The phone number is missing";
        var util = PhoneNumberUtil.GetInstance();
        return util.GetNumberType(util.Parse(check.E164, null)) == PhoneNumberType.FIXED_LINE ? "This is a landline, not a mobile number" : null;
    }

    /// <summary>Any change to an uploaded or verified contact has to be reviewed again.</summary>
    public static void SendToReview(Contact c)
    {
        c.Status = ContactStatus.InReview;
        c.VerifiedAt = null;
        c.VerifiedBy = null;
    }

    /// <summary>Marks contacts as verified. The phone number and email are checked again first, and contacts that fail stay in review.</summary>
    public async Task<VerifyResult> VerifyAsync(IEnumerable<Guid> ids, string actor, CancellationToken ct = default)
    {
        var list = ids.Distinct().ToList();
        var contacts = await db.Contacts.Where(c => list.Contains(c.Id)).OrderBy(c => c.Name).ToListAsync(ct);
        if (contacts.Count == 0) throw new NotFoundException("Contact not found.");
        var failed = new List<VerifyFailure>();
        var verified = 0;
        foreach (var c in contacts)
        {
            Check(c);
            var reasons = new List<string>();
            if (c.PhoneIssue is not null) reasons.Add("Phone: " + c.PhoneIssue);
            if (c.EmailIssue is not null) reasons.Add("Email: " + c.EmailIssue);
            else if (c.Email is not null && c.EmailHash is null) reasons.Add("Email: another contact uses this address");
            if (reasons.Count > 0)
            {
                SendToReview(c);
                failed.Add(new VerifyFailure(c.Id, c.Name, string.Join(". ", reasons)));
                continue;
            }
            if (c.Status != ContactStatus.Verified)
            {
                c.Status = ContactStatus.Verified;
                c.VerifiedAt = DateTime.UtcNow;
                c.VerifiedBy = actor;
            }
            verified++;
        }
        await db.SaveChangesAsync(ct);
        return new VerifyResult(verified, failed);
    }

    public async Task<int> ReturnToReviewAsync(IEnumerable<Guid> ids, CancellationToken ct = default)
    {
        var list = ids.Distinct().ToList();
        var contacts = await db.Contacts.Where(c => list.Contains(c.Id)).ToListAsync(ct);
        foreach (var c in contacts) SendToReview(c);
        await db.SaveChangesAsync(ct);
        return contacts.Count;
    }

    /// <summary>Contacts saved before these checks existed are checked once, at start-up.</summary>
    public async Task<int> CheckExistingAsync(CancellationToken ct = default)
    {
        var contacts = await db.Contacts.Where(c => c.CheckedAt == null).OrderBy(c => c.CreatedAt).ToListAsync(ct);
        if (contacts.Count == 0) return 0;
        var used = (await db.Contacts.Where(c => c.EmailHash != null).Select(c => c.EmailHash!).ToListAsync(ct)).ToHashSet();
        foreach (var c in contacts)
        {
            Check(c);
            var hash = EmailHash(c.Email);
            if (hash is not null && used.Add(hash)) c.EmailHash = hash;
        }
        await db.SaveChangesAsync(ct);
        return contacts.Count;
    }
}
