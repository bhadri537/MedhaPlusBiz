using MedhaPlus.Api.Auth;
using MedhaPlus.Api.Contracts;
using MedhaPlus.Core;
using MedhaPlus.Core.Contacts;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Messaging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace MedhaPlus.Api.Controllers;

[ApiController]
[Route("api/groups")]
[Authorize(Policy = Policies.Read)]
public class GroupsController(AppDbContext db, GroupService groups, MessagingService messaging) : ControllerBase
{
    [HttpGet]
    public async Task<List<GroupDto>> List(CancellationToken ct) =>
        await db.Groups.AsNoTracking().OrderBy(g => g.Name)
            .Select(g => new GroupDto(g.Id, g.Name, g.Description, g.Type, g.ExternalGroupId, g.InviteLink, g.JoinApprovalRequired, g.Members.Count, g.CreatedAt, g.AutoRule != null,
                AutoGroupService.ChannelOf(g.AutoRule), AutoGroupService.CategoryOf(g.AutoRule)))
            .ToListAsync(ct);

    [HttpGet("{id:guid}")]
    public async Task<GroupDto> Get(Guid id, CancellationToken ct) =>
        await db.Groups.AsNoTracking().Where(g => g.Id == id)
            .Select(g => new GroupDto(g.Id, g.Name, g.Description, g.Type, g.ExternalGroupId, g.InviteLink, g.JoinApprovalRequired, g.Members.Count, g.CreatedAt, g.AutoRule != null,
                AutoGroupService.ChannelOf(g.AutoRule), AutoGroupService.CategoryOf(g.AutoRule)))
            .FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Group not found.");

    /// <summary>
    /// Create a group. AppManaged groups distribute individual personalised messages to members.
    /// WhatsAppGroup creates a real group through the official Meta Groups API (Official Business Account required).
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Policies.Write)]
    public async Task<ActionResult<GroupDto>> Create(CreateGroupRequest req, CancellationToken ct)
    {
        var g = await groups.CreateAsync(req.Name, req.Description, req.Type, req.JoinApprovalRequired, req.ContactIds, ct);
        return CreatedAtAction(nameof(Get), new { id = g.Id }, await Get(g.Id, ct));
    }

    /// <summary>Shows the automatic groups for the current contacts without saving them.</summary>
    [HttpGet("automatic")]
    public Task<AutoGroupResult> PreviewAutomatic([FromServices] AutoGroupService auto, CancellationToken ct) => auto.RunAsync(false, ct);

    /// <summary>Creates or updates the automatic groups. Mail and phone groups are made separately, by city, school class and degree.</summary>
    [HttpPost("automatic")]
    [Authorize(Policy = Policies.Write)]
    public Task<AutoGroupResult> ApplyAutomatic([FromServices] AutoGroupService auto, CancellationToken ct) => auto.RunAsync(true, ct);

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.Write)]
    public async Task<GroupDto> Update(Guid id, UpdateGroupRequest req, CancellationToken ct)
    {
        var g = await db.Groups.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Group not found.");
        if (await db.Groups.AnyAsync(x => x.Name == req.Name.Trim() && x.Id != id, ct)) throw new ConflictException("Another group has this name.");
        g.Name = req.Name.Trim();
        g.Description = req.Description;
        await db.SaveChangesAsync(ct);
        return await Get(id, ct);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.Write)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        await db.Groups.Where(g => g.Id == id).ExecuteDeleteAsync(ct) == 0 ? NotFound() : NoContent();

    [HttpGet("{id:guid}/members")]
    public async Task<List<GroupMemberDto>> Members(Guid id, CancellationToken ct)
    {
        var members = await db.GroupMembers.AsNoTracking().Include(m => m.Contact).Where(m => m.GroupId == id).ToListAsync(ct);
        return members.OrderBy(m => m.Contact!.Name)
            .Select(m => new GroupMemberDto(m.ContactId, m.Contact!.Name, m.Contact.Phone, m.Contact.City, m.Contact.ConsentGiven, m.Contact.OptedOutAt, m.InviteStatus, m.AddedAt, m.Contact.Email, AutoGroupService.HasValidMail(m.Contact)))
            .ToList();
    }

    [HttpPost("{id:guid}/members")]
    [Authorize(Policy = Policies.Write)]
    public async Task<object> AddMembers(Guid id, BulkIdsRequest req, CancellationToken ct) => new { added = await groups.AddMembersAsync(id, req.Ids, ct) };

    [HttpPost("{id:guid}/members/remove")]
    [Authorize(Policy = Policies.Write)]
    public async Task<object> RemoveMembers(Guid id, BulkIdsRequest req, CancellationToken ct) => new { removed = await groups.RemoveMembersAsync(id, req.Ids, ct) };

    [HttpDelete("{id:guid}/members/{contactId:guid}")]
    [Authorize(Policy = Policies.Write)]
    public async Task<IActionResult> RemoveMember(Guid id, Guid contactId, CancellationToken ct) =>
        await groups.RemoveMembersAsync(id, [contactId], ct) == 0 ? NotFound() : NoContent();

    /// <summary>Creates a campaign that sends a personalised message to every member (draft unless autoApprove is true).</summary>
    [HttpPost("{id:guid}/send")]
    [Authorize(Policy = Policies.Write)]
    [EnableRateLimiting("send")]
    public async Task<CampaignDto> Send(Guid id, GroupSendRequest req, CancellationToken ct)
    {
        var group = await Get(id, ct);
        var campaign = await messaging.CreateCampaignAsync(new CampaignRequest(req.Name ?? $"{group.Name} - {DateTime.UtcNow:yyyy-MM-dd HH:mm}", req.Body, req.TemplateId,
            null, [id], req.MediaUrl, req.MediaType, req.Provider, req.BatchSize, req.BatchDelaySeconds, null), User.Actor(), User.Source(), ct);
        if (req.AutoApprove) campaign = await messaging.ApproveCampaignAsync(campaign.Id, User.Actor(), ct);
        return CampaignsController.ToDto(campaign, await messaging.GetStatsAsync(campaign.Id, ct));
    }

    /// <summary>
    /// WhatsApp groups only: sends the group invite link to members who have not joined yet. Members join only by tapping
    /// the link themselves, which is how WhatsApp records membership consent.
    /// </summary>
    [HttpPost("{id:guid}/invite")]
    [Authorize(Policy = Policies.Write)]
    [EnableRateLimiting("send")]
    public async Task<CampaignDto> Invite(Guid id, GroupInviteRequest req, CancellationToken ct)
    {
        var group = await db.Groups.FirstOrDefaultAsync(g => g.Id == id, ct) ?? throw new NotFoundException("Group not found.");
        if (string.IsNullOrWhiteSpace(group.InviteLink)) throw new ValidationException("This group has no invite link yet. Refresh it first.");
        var pending = await db.GroupMembers.Where(m => m.GroupId == id && m.InviteStatus != InviteStatus.Joined).ToListAsync(ct);
        if (pending.Count == 0) throw new ValidationException("All members have already joined.");
        var body = (req.Message ?? "Hi {FirstName}, you're invited to join our WhatsApp group \"{GroupName}\": {InviteLink}")
            .Replace("{GroupName}", group.Name).Replace("{InviteLink}", group.InviteLink);
        var campaign = await messaging.CreateCampaignAsync(new CampaignRequest($"Invite: {group.Name}", body, null, pending.Select(p => p.ContactId).ToList(), null,
            null, null, req.Provider, null, null, null), User.Actor(), User.Source(), ct);
        foreach (var m in pending) m.InviteStatus = InviteStatus.Invited;
        await db.SaveChangesAsync(ct);
        if (req.AutoApprove) campaign = await messaging.ApproveCampaignAsync(campaign.Id, User.Actor(), ct);
        return CampaignsController.ToDto(campaign, await messaging.GetStatsAsync(campaign.Id, ct));
    }

    [HttpPost("{id:guid}/invite-link")]
    [Authorize(Policy = Policies.Write)]
    public async Task<object> RefreshInviteLink(Guid id, [FromQuery] bool reset = false, CancellationToken ct = default) =>
        new { inviteLink = await groups.RefreshInviteLinkAsync(id, reset, ct) };

    /// <summary>Record a member's invite status manually (e.g. when they confirm they joined).</summary>
    [HttpPut("{id:guid}/members/{contactId:guid}/invite-status")]
    [Authorize(Policy = Policies.Write)]
    public async Task<IActionResult> SetInviteStatus(Guid id, Guid contactId, [FromQuery] InviteStatus status, CancellationToken ct)
    {
        var m = await db.GroupMembers.FirstOrDefaultAsync(x => x.GroupId == id && x.ContactId == contactId, ct);
        if (m is null) return NotFound();
        m.InviteStatus = status;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}
