using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Providers;
using Microsoft.EntityFrameworkCore;

namespace MedhaPlus.Core.Contacts;

public class GroupService(AppDbContext db, IWhatsAppGroupProvider groupProvider)
{
    public async Task<ContactGroup> CreateAsync(string name, string? description, GroupType type, bool joinApprovalRequired, IEnumerable<Guid>? contactIds, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("Group name is required.");
        if (await db.Groups.AnyAsync(g => g.Name == name.Trim(), ct)) throw new ConflictException($"A group named '{name}' already exists.");
        var group = new ContactGroup { Name = name.Trim(), Description = description, Type = type, JoinApprovalRequired = joinApprovalRequired };

        if (type == GroupType.WhatsAppGroup)
        {
            if (!groupProvider.IsConfigured)
                throw new ValidationException("WhatsApp groups need the Meta Cloud API with an Official Business Account. Configure WhatsApp:Meta or create an app-managed group.");
            var created = await groupProvider.CreateGroupAsync(group.Name, description, joinApprovalRequired, ct);
            group.ExternalGroupId = created.ExternalGroupId;
            group.InviteLink = created.InviteLink;
        }

        db.Groups.Add(group);
        await db.SaveChangesAsync(ct);
        if (contactIds is not null) await AddMembersAsync(group.Id, contactIds, ct);
        return group;
    }

    public async Task<int> AddMembersAsync(Guid groupId, IEnumerable<Guid> contactIds, CancellationToken ct = default)
    {
        var group = await db.Groups.FirstOrDefaultAsync(g => g.Id == groupId, ct) ?? throw new NotFoundException("Group not found.");
        var ids = contactIds.Distinct().ToList();
        var valid = (await db.Contacts.AsNoTracking().Where(c => ids.Contains(c.Id)).ToListAsync(ct)).Where(c => AutoGroupService.Accepts(group.AutoRule, c)).Select(c => c.Id).ToList();
        var existing = await db.GroupMembers.Where(m => m.GroupId == groupId).Select(m => m.ContactId).ToListAsync(ct);
        var toAdd = valid.Except(existing).ToList();
        foreach (var id in toAdd)
        {
            // Members of real WhatsApp groups must join via the invite link themselves (membership consent).
            db.GroupMembers.Add(new GroupMember
            {
                GroupId = groupId, ContactId = id,
                InviteStatus = group.Type == GroupType.WhatsAppGroup ? InviteStatus.None : InviteStatus.Joined
            });
        }
        await db.SaveChangesAsync(ct);
        return toAdd.Count;
    }

    public async Task<int> RemoveMembersAsync(Guid groupId, IEnumerable<Guid> contactIds, CancellationToken ct = default)
    {
        var ids = contactIds.ToList();
        return await db.GroupMembers.Where(m => m.GroupId == groupId && ids.Contains(m.ContactId)).ExecuteDeleteAsync(ct);
    }

    public async Task<string?> RefreshInviteLinkAsync(Guid groupId, bool reset, CancellationToken ct = default)
    {
        var group = await db.Groups.FirstOrDefaultAsync(g => g.Id == groupId, ct) ?? throw new NotFoundException("Group not found.");
        if (group.Type != GroupType.WhatsAppGroup || group.ExternalGroupId is null)
            throw new ValidationException("Invite links exist only for WhatsApp groups created through the Groups API.");
        group.InviteLink = reset
            ? await groupProvider.ResetInviteLinkAsync(group.ExternalGroupId, ct)
            : await groupProvider.GetInviteLinkAsync(group.ExternalGroupId, ct);
        await db.SaveChangesAsync(ct);
        return group.InviteLink;
    }

    public async Task ApplyInviteLinksAsync(IEnumerable<GroupLinkUpdate> updates, CancellationToken ct = default)
    {
        foreach (var u in updates)
        {
            var g = await db.Groups.FirstOrDefaultAsync(x => x.ExternalGroupId == u.ExternalGroupId, ct);
            if (g is not null) g.InviteLink = u.InviteLink;
        }
        await db.SaveChangesAsync(ct);
    }
}
