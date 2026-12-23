using MedhaPlus.Api.Auth;
using MedhaPlus.Api.Contracts;
using MedhaPlus.Core;
using MedhaPlus.Core.Contacts;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Exports;
using MedhaPlus.Core.Messaging;
using MedhaPlus.Core.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MedhaPlus.Api.Controllers;

[ApiController]
[Route("api/contacts")]
[Authorize(Policy = Policies.Read)]
public class ContactsController(AppDbContext db, IPhoneNormalizer phones, IHasher hasher, MessagingService messaging, ContactVerificationService verification) : ControllerBase
{
    /// <summary>List contacts. Search matches name, city, tags, or an exact phone number (phones are encrypted at rest).</summary>
    [HttpGet]
    public async Task<PagedResult<ContactDto>> List([FromQuery] string? search, [FromQuery] Guid? groupId, [FromQuery] string? tag,
        [FromQuery] bool? consent, [FromQuery] bool? optedOut, [FromQuery] ContactStatus? status, [FromQuery] bool? issues, [FromQuery] string? city, [FromQuery] string? state,
        [FromQuery] string? subject, [FromQuery] string? classOrDegree, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var q = db.Contacts.AsNoTracking().Include(c => c.Memberships).AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var phone = phones.Normalize(search);
            if (phone is not null)
            {
                var hash = hasher.Keyed(phone);
                q = q.Where(c => c.PhoneHash == hash);
            }
            else
            {
                var s = $"%{search.Trim()}%";
                q = q.Where(c => EF.Functions.ILike(c.Name, s) || (c.City != null && EF.Functions.ILike(c.City, s)) || (c.State != null && EF.Functions.ILike(c.State, s)) ||
                    (c.Subject != null && EF.Functions.ILike(c.Subject, s)) || (c.DegreeClass != null && EF.Functions.ILike(c.DegreeClass, s)) || c.Tags.Contains(search.Trim().ToLower()));
            }
        }
        if (groupId is { } gid) q = q.Where(c => c.Memberships.Any(m => m.GroupId == gid));
        if (!string.IsNullOrWhiteSpace(tag)) q = q.Where(c => c.Tags.Contains(tag));
        if (consent is { } cg) q = q.Where(c => c.ConsentGiven == cg);
        if (optedOut is { } oo) q = q.Where(c => (c.OptedOutAt != null) == oo);
        if (status is { } st) q = q.Where(c => c.Status == st);
        if (issues is { } bad) q = q.Where(c => (c.PhoneIssue != null || c.EmailIssue != null) == bad);
        if (!string.IsNullOrWhiteSpace(city)) q = q.Where(c => c.City == city);
        if (!string.IsNullOrWhiteSpace(state)) q = q.Where(c => c.State == state);
        if (!string.IsNullOrWhiteSpace(subject)) q = q.Where(c => c.Subject == subject);
        if (!string.IsNullOrWhiteSpace(classOrDegree)) q = q.Where(c => c.SchoolClass == classOrDegree || c.DegreeClass == classOrDegree);
        pageSize = Math.Clamp(pageSize, 1, 500);
        page = Math.Max(1, page);
        var total = await q.CountAsync(ct);
        var items = await q.OrderBy(c => c.Name).ThenBy(c => c.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<ContactDto>(items.Select(ContactDto.From).ToList(), total, page, pageSize);
    }

    /// <summary>Filter values and custom field names that are in use.</summary>
    [HttpGet("fields")]
    public async Task<ContactFieldsDto> Fields(CancellationToken ct)
    {
        var q = db.Contacts.AsNoTracking();
        Task<List<string>> Distinct(System.Linq.Expressions.Expression<Func<Contact, string?>> field) =>
            q.Select(field).Where(v => v != null).Select(v => v!).Distinct().OrderBy(v => v).ToListAsync(ct);
        var schools = await Distinct(c => c.SchoolClass);
        var degrees = await Distinct(c => c.DegreeClass);
        var custom = await db.Database.SqlQuery<string>($"""SELECT DISTINCT jsonb_object_keys("Attributes") AS "Value" FROM "Contacts" """).ToListAsync(ct);
        return new ContactFieldsDto(await Distinct(c => c.City), await Distinct(c => c.State), await Distinct(c => c.Subject),
            schools.OrderBy(s => s.Length).ThenBy(s => s).Concat(degrees).ToList(), custom.Order(StringComparer.OrdinalIgnoreCase).ToList(),
            await q.CountAsync(c => c.Status == ContactStatus.InReview, ct), await q.CountAsync(c => c.PhoneIssue != null || c.EmailIssue != null, ct));
    }

    /// <summary>Marks contacts as verified after checking their phone number and email again. Contacts that fail stay in review.</summary>
    [HttpPost("verify")]
    [Authorize(Policy = Policies.Admin)]
    public Task<VerifyResult> Verify(BulkIdsRequest req, CancellationToken ct) => verification.VerifyAsync(req.Ids, User.Actor(), ct);

    [HttpPost("return-to-review")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<object> ReturnToReview(BulkIdsRequest req, CancellationToken ct) => new { changed = await verification.ReturnToReviewAsync(req.Ids, ct) };

    [HttpGet("{id:guid}")]
    public async Task<ContactDto> Get(Guid id, CancellationToken ct) =>
        ContactDto.From(await db.Contacts.AsNoTracking().Include(c => c.Memberships).FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Contact not found."));

    [HttpPost]
    [Authorize(Policy = Policies.Write)]
    public async Task<ActionResult<ContactDto>> Create(UpsertContactRequest req, CancellationToken ct)
    {
        var contact = new Contact();
        await ApplyAsync(contact, req, ct);
        db.Contacts.Add(contact);
        await db.SaveChangesAsync(ct);
        await SyncGroupsAsync(contact, req.GroupIds, ct);
        return CreatedAtAction(nameof(Get), new { id = contact.Id }, await Get(contact.Id, ct));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.Write)]
    public async Task<ContactDto> Update(Guid id, UpsertContactRequest req, CancellationToken ct)
    {
        var contact = await db.Contacts.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Contact not found.");
        await ApplyAsync(contact, req, ct);
        await db.SaveChangesAsync(ct);
        await SyncGroupsAsync(contact, req.GroupIds, ct);
        return await Get(id, ct);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.Write)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var deleted = await db.Contacts.Where(c => c.Id == id).ExecuteDeleteAsync(ct);
        return deleted == 0 ? NotFound() : NoContent();
    }

    [HttpPost("bulk-delete")]
    [Authorize(Policy = Policies.Write)]
    public async Task<object> BulkDelete(BulkIdsRequest req, CancellationToken ct) =>
        new { deleted = await db.Contacts.Where(c => req.Ids.Contains(c.Id)).ExecuteDeleteAsync(ct) };

    /// <summary>Import contacts from CSV, Excel (.xlsx) or vCard (.vcf). Name, phone, email, place, class, degree and subject columns map automatically; others become custom fields. New and changed contacts are set to "in review".</summary>
    [HttpPost("import")]
    [Authorize(Policy = Policies.Write)]
    [RequestSizeLimit(20 * 1024 * 1024)]
    public async Task<ContactImportResponse> Import(IFormFile file, [FromForm] Guid? groupId, [FromForm] bool consentGiven, [FromForm] string? consentSource,
        [FromForm] bool updateExisting = true, [FromForm] string? tags = null, [FromForm] bool updateGroups = false,
        [FromServices] ContactImportService importer = null!, [FromServices] AutoGroupService auto = null!, CancellationToken ct = default)
    {
        if (file is null || file.Length == 0) throw new ValidationException("Upload a non-empty file.");
        await using var stream = file.OpenReadStream();
        var tagList = tags?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var r = await importer.ImportAsync(stream, file.FileName, new ImportOptions(groupId, consentGiven, consentSource ?? $"import:{file.FileName}", updateExisting, tagList), ct);
        return new ContactImportResponse(r.Created, r.Updated, r.Unchanged, r.Skipped, r.Errors, r.Warnings ?? [], updateGroups ? await auto.RunAsync(true, ct) : null);
    }

    /// <summary>Sample CSV with the supported columns.</summary>
    [HttpGet("import/sample")]
    [AllowAnonymous]
    public FileContentResult SampleCsv() =>
        File(System.Text.Encoding.UTF8.GetBytes("Name,Phone,Email,City,State,School class,Degree,Subject,Company,Tags,Consent\nAsha Raman,+91 98400 00001,asha@example.com,Chennai,Tamil Nadu,,B.Com,Commerce,Raman Traders,lead;vip,yes\n"), "text/csv", "contacts-sample.csv");

    [HttpPost("{id:guid}/opt-out")]
    [Authorize(Policy = Policies.Write)]
    public async Task<ContactDto> OptOut(Guid id, OptOutRequest req, CancellationToken ct)
    {
        var contact = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Contact not found.");
        await messaging.OptOutAsync(contact.Phone, req.Reason ?? "Manual opt-out", "manual", ct);
        return await Get(id, ct);
    }

    /// <summary>Records consent and removes the number from the opt-out list. Only do this when the contact asked to be messaged again.</summary>
    [HttpPost("{id:guid}/opt-in")]
    [Authorize(Policy = Policies.Write)]
    public async Task<ContactDto> OptIn(Guid id, CancellationToken ct)
    {
        var contact = await db.Contacts.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Contact not found.");
        await messaging.OptInAsync(contact, $"manual:{User.Actor()}", ct);
        return await Get(id, ct);
    }

    [HttpGet("export")]
    [Authorize(Policy = Policies.Write)]
    public async Task<FileContentResult> Export([FromQuery] string format = "csv", [FromServices] ExportService exports = null!, CancellationToken ct = default)
    {
        var file = await exports.ExportAsync(new ExportRequest("contacts", format), ct);
        return File(file.Content, file.ContentType, file.FileName);
    }

    private async Task ApplyAsync(Contact c, UpsertContactRequest req, CancellationToken ct)
    {
        var phone = phones.Normalize(req.Phone) ?? throw new ValidationException($"'{req.Phone}' is not a valid phone number.");
        var hash = hasher.Keyed(phone);
        if (await db.Contacts.AnyAsync(x => x.PhoneHash == hash && x.Id != c.Id, ct)) throw new ConflictException("Another contact already uses this phone number.");
        var emailHash = verification.EmailHash(req.Email);
        if (emailHash is not null && await db.Contacts.AnyAsync(x => x.EmailHash == emailHash && x.Id != c.Id, ct)) throw new ConflictException("Another contact already uses this email address.");
        if (!string.IsNullOrWhiteSpace(req.DateOfBirth) && ContactProfile.CleanDate(req.DateOfBirth) is null) throw new ValidationException("Enter the date of birth as YYYY-MM-DD.");
        // A verified contact goes back to review when the details that were verified change.
        if (c.Phone != phone || c.EmailHash != emailHash || c.Name != req.Name.Trim()) ContactVerificationService.SendToReview(c);
        c.Name = req.Name.Trim();
        c.Phone = phone;
        c.PhoneHash = hash;
        c.Email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim();
        c.EmailHash = emailHash;
        (c.City, c.State) = ContactProfile.CleanPlace(req.City, req.State);
        // Either box accepts a school class or a degree.
        var (school, degreeInSchool) = ContactProfile.CleanClass(req.SchoolClass);
        var (schoolInDegree, degree) = ContactProfile.CleanClass(req.DegreeClass);
        c.SchoolClass = school ?? schoolInDegree;
        c.DegreeClass = degree ?? degreeInSchool;
        c.Subject = ContactProfile.CleanSubject(req.Subject, c.DegreeClass);
        c.Pincode = ContactProfile.Tidy(req.Pincode);
        c.Address = ContactProfile.Tidy(req.Address);
        c.FatherName = ContactProfile.Tidy(req.FatherName);
        c.DateOfBirth = ContactProfile.CleanDate(req.DateOfBirth);
        c.Gender = ContactProfile.Tidy(req.Gender);
        verification.Check(c);
        c.Attributes = new Dictionary<string, string>(req.Attributes ?? [], StringComparer.OrdinalIgnoreCase);
        c.Tags = req.Tags?.Select(t => t.Trim().ToLowerInvariant()).Where(t => t.Length > 0).Distinct().ToList() ?? [];
        if (req.ConsentGiven && !c.ConsentGiven)
        {
            c.ConsentGiven = true;
            c.ConsentSource = req.ConsentSource ?? $"manual:{User.Actor()}";
            c.ConsentAt = DateTime.UtcNow;
        }
        else if (!req.ConsentGiven)
        {
            c.ConsentGiven = false;
        }
        c.UpdatedAt = DateTime.UtcNow;
        if (await db.OptOuts.AnyAsync(o => o.PhoneHash == hash, ct)) c.OptedOutAt ??= DateTime.UtcNow;
    }

    private async Task SyncGroupsAsync(Contact c, List<Guid>? groupIds, CancellationToken ct)
    {
        if (groupIds is null) return;
        var current = await db.GroupMembers.Where(m => m.ContactId == c.Id).ToListAsync(ct);
        // A mail or phone group no longer fits when the email address or phone number became invalid.
        var valid = (await db.Groups.AsNoTracking().Where(g => groupIds.Contains(g.Id)).ToListAsync(ct)).Where(g => AutoGroupService.Accepts(g.AutoRule, c)).Select(g => g.Id).ToList();
        db.GroupMembers.RemoveRange(current.Where(m => !valid.Contains(m.GroupId)));
        foreach (var gid in valid.Except(current.Select(m => m.GroupId)))
            db.GroupMembers.Add(new GroupMember { GroupId = gid, ContactId = c.Id, InviteStatus = InviteStatus.Joined });
        await db.SaveChangesAsync(ct);
    }
}
