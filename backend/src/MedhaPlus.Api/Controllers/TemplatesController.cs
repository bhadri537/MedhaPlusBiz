using MedhaPlus.Api.Auth;
using MedhaPlus.Api.Contracts;
using MedhaPlus.Core;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Messaging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MedhaPlus.Api.Controllers;

[ApiController]
[Route("api/templates")]
[Authorize(Policy = Policies.Read)]
public class TemplatesController(AppDbContext db) : ControllerBase
{
    private static TemplateDto ToDto(MessageTemplate t) => new(t.Id, t.Name, t.Body, t.Category, t.MediaUrl, t.MediaType, t.ProviderTemplateName, t.Language,
        t.ProviderTemplateParams, TemplateRenderer.ExtractVariables($"{t.Subject} {t.Body}").ToList(), t.CreatedAt, t.UpdatedAt, t.Channel, t.Subject);

    /// <summary>List templates, optionally for one channel (WhatsApp or Email).</summary>
    [HttpGet]
    public async Task<List<TemplateDto>> List([FromQuery] RecruitmentChannel? channel, CancellationToken ct) =>
        (await db.Templates.AsNoTracking().Where(t => channel == null || t.Channel == channel).OrderBy(t => t.Name).ToListAsync(ct)).Select(ToDto).ToList();

    [HttpGet("{id:guid}")]
    public async Task<TemplateDto> Get(Guid id, CancellationToken ct) =>
        ToDto(await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Template not found."));

    [HttpPost]
    [Authorize(Policy = Policies.Write)]
    public async Task<ActionResult<TemplateDto>> Create(UpsertTemplateRequest req, CancellationToken ct)
    {
        if (await db.Templates.AnyAsync(t => t.Name == req.Name.Trim(), ct)) throw new ConflictException("A template with this name exists.");
        var t = new MessageTemplate();
        Apply(t, req);
        db.Templates.Add(t);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = t.Id }, ToDto(t));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.Write)]
    public async Task<TemplateDto> Update(Guid id, UpsertTemplateRequest req, CancellationToken ct)
    {
        var t = await db.Templates.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Template not found.");
        if (await db.Templates.AnyAsync(x => x.Name == req.Name.Trim() && x.Id != id, ct)) throw new ConflictException("A template with this name exists.");
        Apply(t, req);
        await db.SaveChangesAsync(ct);
        return ToDto(t);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.Write)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        await db.Templates.Where(t => t.Id == id).ExecuteDeleteAsync(ct) == 0 ? NotFound() : NoContent();

    /// <summary>Render a template or body for a contact (or for sample variables) without sending anything.</summary>
    [HttpPost("render")]
    public async Task<RenderPreviewResponse> Render(RenderPreviewRequest req, CancellationToken ct)
    {
        var body = req.Body;
        if (string.IsNullOrWhiteSpace(body) && req.TemplateId is { } tid)
            body = (await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tid, ct))?.Body;
        if (string.IsNullOrWhiteSpace(body)) throw new ValidationException("Provide a body or templateId.");
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (req.ContactId is { } cid)
        {
            var c = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == cid, ct) ?? throw new NotFoundException("Contact not found.");
            values = TemplateRenderer.ValuesFor(c, req.Variables);
        }
        else if (req.Variables is not null)
        {
            foreach (var (k, v) in req.Variables) values[k] = v;
        }
        var r = TemplateRenderer.Render(body, values);
        return new RenderPreviewResponse(r.Text, r.MissingVariables, TemplateRenderer.ExtractVariables(body));
    }

    private static void Apply(MessageTemplate t, UpsertTemplateRequest req)
    {
        if (req.Channel == RecruitmentChannel.Email && string.IsNullOrWhiteSpace(req.Subject)) throw new ValidationException("An email template needs a subject.");
        t.Name = req.Name.Trim();
        t.Body = req.Body;
        t.Channel = req.Channel;
        t.Subject = req.Channel == RecruitmentChannel.Email && !string.IsNullOrWhiteSpace(req.Subject) ? req.Subject.Trim() : null;
        t.Category = req.Category;
        t.MediaUrl = string.IsNullOrWhiteSpace(req.MediaUrl) ? null : req.MediaUrl;
        t.MediaType = string.IsNullOrWhiteSpace(req.MediaType) ? null : req.MediaType;
        t.ProviderTemplateName = string.IsNullOrWhiteSpace(req.ProviderTemplateName) ? null : req.ProviderTemplateName.Trim();
        t.Language = string.IsNullOrWhiteSpace(req.Language) ? "en" : req.Language;
        t.ProviderTemplateParams = req.ProviderTemplateParams ?? [];
        t.UpdatedAt = DateTime.UtcNow;
    }
}
