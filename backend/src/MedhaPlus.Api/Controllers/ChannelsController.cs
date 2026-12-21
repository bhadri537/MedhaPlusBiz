using MedhaPlus.Api.Auth;
using MedhaPlus.Api.Contracts;
using MedhaPlus.Core;
using MedhaPlus.Core.Background;
using MedhaPlus.Core.Channels;
using MedhaPlus.Core.Common;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Exports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Api.Controllers;

/// <summary>
/// WhatsApp Channel message reader. Meta offers no official API to read channels you follow, so content comes from
/// user-authorised exports (WhatsApp "Export chat" .txt, or JSON/CSV) uploaded here. No scraping is performed.
/// </summary>
[ApiController]
[Route("api/channels")]
[Authorize(Policy = Policies.Read)]
public class ChannelsController(AppDbContext db, ChannelService channels) : ControllerBase
{
    [HttpGet]
    public async Task<List<ChannelDto>> List(CancellationToken ct)
    {
        var counts = await db.ChannelMessages.GroupBy(m => m.ChannelId).Select(g => new { g.Key, C = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.C, ct);
        return (await db.Channels.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct))
            .Select(c => new ChannelDto(c.Id, c.Name, c.Description, c.Url, c.IsMonitored, c.CreatedAt, c.LastImportedAt, counts.GetValueOrDefault(c.Id))).ToList();
    }

    [HttpPost]
    [Authorize(Policy = Policies.Write)]
    public async Task<ChannelDto> Create(UpsertChannelRequest req, CancellationToken ct)
    {
        if (await db.Channels.AnyAsync(c => c.Name == req.Name.Trim(), ct)) throw new ConflictException("A channel with this name exists.");
        var c = new WhatsAppChannel { Name = req.Name.Trim(), Description = req.Description, Url = req.Url, IsMonitored = req.IsMonitored };
        db.Channels.Add(c);
        await db.SaveChangesAsync(ct);
        return new ChannelDto(c.Id, c.Name, c.Description, c.Url, c.IsMonitored, c.CreatedAt, null, 0);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.Write)]
    public async Task<ChannelDto> Update(Guid id, UpsertChannelRequest req, CancellationToken ct)
    {
        var c = await db.Channels.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Channel not found.");
        c.Name = req.Name.Trim();
        c.Description = req.Description;
        c.Url = req.Url;
        c.IsMonitored = req.IsMonitored;
        await db.SaveChangesAsync(ct);
        return new ChannelDto(c.Id, c.Name, c.Description, c.Url, c.IsMonitored, c.CreatedAt, c.LastImportedAt, await db.ChannelMessages.CountAsync(m => m.ChannelId == id, ct));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.Write)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        await db.Channels.Where(c => c.Id == id).ExecuteDeleteAsync(ct) == 0 ? NotFound() : NoContent();

    /// <summary>Upload a user-authorised export (.txt from WhatsApp "Export chat", .json or .csv). Duplicate messages are ignored.</summary>
    [HttpPost("{id:guid}/import")]
    [Authorize(Policy = Policies.Write)]
    [RequestSizeLimit(50 * 1024 * 1024)]
    public async Task<ChannelImportResult> Import(Guid id, IFormFile file, [FromForm] bool dayFirst = true, CancellationToken ct = default)
    {
        if (file is null || file.Length == 0) throw new ValidationException("Upload a non-empty file.");
        await using var stream = file.OpenReadStream();
        return await channels.ImportAsync(id, stream, file.FileName, dayFirst, ct);
    }

    /// <summary>Search extracted channel messages by channel, date range, keyword and category.</summary>
    [HttpGet("messages")]
    public async Task<PagedResult<ChannelMessageDto>> Messages([FromQuery] Guid? channelId, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] string? keyword, [FromQuery] string? category, [FromQuery] bool? hasLinks, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var r = await channels.SearchAsync(new ChannelMessageFilter(channelId, from, to, keyword, category, hasLinks, page, pageSize), ct);
        return new PagedResult<ChannelMessageDto>(r.Items.Select(ChannelMessageDto.From).ToList(), r.Total, r.Page, r.PageSize);
    }

    [HttpPut("messages/{messageId:guid}/category")]
    [Authorize(Policy = Policies.Write)]
    public async Task<IActionResult> SetCategory(Guid messageId, UpdateCategoryRequest req, CancellationToken ct)
    {
        var m = await db.ChannelMessages.FirstOrDefaultAsync(x => x.Id == messageId, ct);
        if (m is null) return NotFound();
        m.Category = req.Category.Trim();
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpGet("categories")]
    public async Task<List<string>> Categories([FromServices] IOptions<ChannelOptions> options, CancellationToken ct)
    {
        var used = await db.ChannelMessages.Select(m => m.Category).Distinct().ToListAsync(ct);
        return options.Value.Categories.Keys.Append("General").Concat(used).Distinct().OrderBy(x => x).ToList();
    }

    [HttpGet("stats")]
    public Task<List<ChannelStat>> Stats(CancellationToken ct) => channels.StatsAsync(ct);

    /// <summary>Export channel messages as structured JSON or CSV with the same filters as the search.</summary>
    [HttpGet("messages/export")]
    public async Task<FileContentResult> Export([FromQuery] string format = "json", [FromQuery] Guid? channelId = null, [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null, [FromQuery] string? keyword = null, [FromQuery] string? category = null,
        [FromServices] ExportService exports = null!, CancellationToken ct = default)
    {
        var file = await exports.ExportAsync(new ExportRequest("channel-messages", format, channelId, null, from, to, keyword, category), ct);
        return File(file.Content, file.ContentType, file.FileName);
    }
}

[ApiController]
[Route("api/exports")]
[Authorize(Policy = Policies.Read)]
public class ExportsController(AppDbContext db, ExportService exports, IOptions<StorageOptions> storage) : ControllerBase
{
    /// <summary>Generic export: dataset = channel-messages | outbound-messages | inbound-messages | contacts; format = json | csv.</summary>
    [HttpGet("{dataset}")]
    public async Task<FileContentResult> Export(string dataset, [FromQuery] string format = "json", [FromQuery] Guid? channelId = null, [FromQuery] Guid? campaignId = null,
        [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null, [FromQuery] string? keyword = null, [FromQuery] string? category = null,
        [FromQuery] string? status = null, CancellationToken ct = default)
    {
        if (dataset == "contacts" && !User.IsInRole(Roles.Admin) && !User.IsInRole(Roles.Operator)) throw new ValidationException("Viewers cannot export contacts.");
        var file = await exports.ExportAsync(new ExportRequest(dataset, format, channelId, campaignId, from, to, keyword, category, status), ct);
        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpGet("schedules")]
    public async Task<List<ExportScheduleDto>> Schedules(CancellationToken ct) =>
        (await db.ExportSchedules.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct)).Select(ExportScheduleDto.From).ToList();

    [HttpPost("schedules")]
    [Authorize(Policy = Policies.Write)]
    public async Task<ExportScheduleDto> CreateSchedule(UpsertExportScheduleRequest req, CancellationToken ct)
    {
        var s = new ExportSchedule();
        Apply(s, req);
        s.NextRunAt = DateTime.UtcNow;
        db.ExportSchedules.Add(s);
        await db.SaveChangesAsync(ct);
        return ExportScheduleDto.From(s);
    }

    [HttpPut("schedules/{id:guid}")]
    [Authorize(Policy = Policies.Write)]
    public async Task<ExportScheduleDto> UpdateSchedule(Guid id, UpsertExportScheduleRequest req, CancellationToken ct)
    {
        var s = await db.ExportSchedules.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Schedule not found.");
        Apply(s, req);
        await db.SaveChangesAsync(ct);
        return ExportScheduleDto.From(s);
    }

    [HttpDelete("schedules/{id:guid}")]
    [Authorize(Policy = Policies.Write)]
    public async Task<IActionResult> DeleteSchedule(Guid id, CancellationToken ct) =>
        await db.ExportSchedules.Where(s => s.Id == id).ExecuteDeleteAsync(ct) == 0 ? NotFound() : NoContent();

    [HttpPost("schedules/{id:guid}/run")]
    [Authorize(Policy = Policies.Write)]
    public async Task<ExportScheduleDto> RunNow(Guid id, CancellationToken ct)
    {
        var s = await db.ExportSchedules.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Schedule not found.");
        await ExportScheduler.RunAsync(s, exports, ct);
        await db.SaveChangesAsync(ct);
        return ExportScheduleDto.From(s);
    }

    /// <summary>Files produced by scheduled exports.</summary>
    [HttpGet("files")]
    public List<ExportFileDto> Files()
    {
        var dir = new DirectoryInfo(Path.GetFullPath(storage.Value.ExportPath));
        if (!dir.Exists) return [];
        return dir.GetFiles().OrderByDescending(f => f.CreationTimeUtc).Take(200)
            .Select(f => new ExportFileDto(f.Name, f.Length, f.CreationTimeUtc)).ToList();
    }

    [HttpGet("files/{name}")]
    public IActionResult Download(string name)
    {
        var dir = Path.GetFullPath(storage.Value.ExportPath);
        var path = Path.GetFullPath(Path.Combine(dir, Path.GetFileName(name)));
        if (!path.StartsWith(dir, StringComparison.Ordinal) || !System.IO.File.Exists(path)) return NotFound();
        return PhysicalFile(path, name.EndsWith(".json") ? "application/json" : "text/csv", Path.GetFileName(path));
    }

    private static void Apply(ExportSchedule s, UpsertExportScheduleRequest req)
    {
        if (!ExportService.Datasets.Contains(req.Dataset)) throw new ValidationException($"Dataset must be one of {string.Join(", ", ExportService.Datasets)}.");
        if (req.Format is not ("json" or "csv")) throw new ValidationException("Format must be json or csv.");
        s.Name = req.Name.Trim();
        s.Dataset = req.Dataset;
        s.Format = req.Format;
        s.ChannelId = req.ChannelId;
        s.Keyword = req.Keyword;
        s.Category = req.Category;
        s.IntervalHours = req.IntervalHours;
        s.Enabled = req.Enabled;
    }
}
