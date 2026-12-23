using MedhaPlus.Core.Common;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Contacts;

public record GroupFacets(Guid Id, string? City, string? State, string? SchoolClass, string? DegreeClass, string? Subject);
public record PlannedGroup(string Rule, string Name, string Description, List<Guid> ContactIds);
public record AutoGroupItem(string Name, string Description, int Members, bool IsNew);
public record AutoGroupResult(List<AutoGroupItem> Groups, List<string> Removed, int Contacts, int Unassigned);

/// <summary>
/// Creates the fewest groups that still say something useful about their members. A contact is in exactly one automatic group: the most
/// specific combination of city, class and subject that enough other contacts share. The rest move up to their city, then their state.
/// </summary>
public class AutoGroupService(AppDbContext db, IOptions<MessagingOptions> options)
{
    private const string Rest = "*";

    public static List<PlannedGroup> Plan(IReadOnlyList<GroupFacets> contacts, int minSize)
    {
        var open = contacts.Select(c => new Facts(c.Id, c.City, c.State, c.SchoolClass ?? c.DegreeClass, ContactProfile.SubjectArea(c.Subject, c.DegreeClass))).ToList();
        var plan = new List<PlannedGroup>();
        var splitPlaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Take(Func<Facts, string?[]> parts, string kind)
        {
            var groups = open.Select(f => (f, p: parts(f))).Where(x => x.p.All(v => v is not null))
                .GroupBy(x => string.Join("|", x.p).ToLowerInvariant())
                .Where(g => g.Count() >= minSize).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
            foreach (var g in groups)
            {
                var p = g.First().p!;
                var isPlaceOnly = p.Length == 1;
                var name = isPlaceOnly && splitPlaces.Contains(p[0]!) ? $"{p[0]} · Other" : string.Join(" · ", p);
                if (!isPlaceOnly) splitPlaces.Add(p[0]!);
                plan.Add(new PlannedGroup($"{kind}:{g.Key}", name, "Automatic group: " + string.Join(", ", p), g.Select(x => x.f.Id).ToList()));
            }
            var taken = groups.SelectMany(g => g.Select(x => x.f.Id)).ToHashSet();
            open.RemoveAll(f => taken.Contains(f.Id));
        }

        Take(f => [f.City, f.Class, f.Subject], "city-class-subject");
        Take(f => [f.City, f.Class], "city-class");
        Take(f => [f.City, f.Subject], "city-subject");
        // Cities that are too small on their own are combined within their state.
        Take(f => [f.City], "city");
        var placed = plan.SelectMany(g => g.ContactIds).ToHashSet();
        splitPlaces.UnionWith(contacts.Where(c => c.State is not null && placed.Contains(c.Id)).Select(c => c.State!));
        Take(f => [f.State, f.Class, f.Subject], "state-class-subject");
        Take(f => [f.State, f.Class], "state-class");
        Take(f => [f.State, f.Subject], "state-subject");
        Take(f => [f.State], "state");
        if (open.Count > 0)
            plan.Add(new PlannedGroup(Rest, "Other places", "Automatic group: contacts from places with too few contacts for their own group", open.Select(f => f.Id).ToList()));
        return plan;
    }

    /// <summary>Shows or saves the automatic groups. Groups that people created themselves are never changed.</summary>
    public Task<AutoGroupResult> RunAsync(bool apply, CancellationToken ct = default) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(() => RunOnceAsync(apply, ct));

    private async Task<AutoGroupResult> RunOnceAsync(bool apply, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = apply ? await db.Database.BeginTransactionAsync(ct) : null;
        // Two uploads finishing together must not create the same groups twice.
        if (apply) await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(727401)", ct);

        var contacts = await db.Contacts.AsNoTracking().OrderBy(c => c.Id)
            .Select(c => new GroupFacets(c.Id, c.City, c.State, c.SchoolClass, c.DegreeClass, c.Subject)).ToListAsync(ct);
        var plan = Plan(contacts, Math.Max(1, options.Value.AutoGroupMinSize));
        var existing = await db.Groups.Where(g => g.AutoRule != null).ToDictionaryAsync(g => g.AutoRule!, ct);
        var names = (await db.Groups.Where(g => g.AutoRule == null).Select(g => g.Name).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        plan = plan.Select(p => p with { Name = UniqueName(p.Name, names) }).ToList();
        var removed = existing.Where(e => plan.All(p => p.Rule != e.Key)).Select(e => e.Value).ToList();
        var result = new AutoGroupResult(plan.Select(p => new AutoGroupItem(p.Name, p.Description, p.ContactIds.Count, !existing.ContainsKey(p.Rule))).ToList(),
            removed.Select(g => g.Name).Order().ToList(), contacts.Count, contacts.Count - plan.Sum(p => p.ContactIds.Count));
        if (!apply) return result;

        db.Groups.RemoveRange(removed);
        // Names are unique, so names that move between groups are released first.
        foreach (var g in existing.Values.Except(removed)) g.Name = $"~{g.Id}";
        await db.SaveChangesAsync(ct);

        var autoIds = existing.Values.Select(g => g.Id).ToList();
        var members = (await db.GroupMembers.Where(m => autoIds.Contains(m.GroupId)).ToListAsync(ct)).ToLookup(m => m.GroupId);
        foreach (var p in plan)
        {
            if (!existing.TryGetValue(p.Rule, out var group))
            {
                group = new ContactGroup { AutoRule = p.Rule };
                db.Groups.Add(group);
            }
            group.Name = p.Name;
            group.Description = p.Description;
            var wanted = p.ContactIds.ToHashSet();
            db.GroupMembers.RemoveRange(members[group.Id].Where(m => !wanted.Contains(m.ContactId)));
            foreach (var id in wanted.Except(members[group.Id].Select(m => m.ContactId)))
                db.GroupMembers.Add(new GroupMember { GroupId = group.Id, ContactId = id, InviteStatus = InviteStatus.Joined });
        }
        await db.SaveChangesAsync(ct);
        await tx!.CommitAsync(ct);
        return result;
    }

    /// <summary>A group made by hand, or a state with the same name as a city, may already use the name.</summary>
    private static string UniqueName(string name, HashSet<string> used)
    {
        var candidate = name;
        for (var i = 1; !used.Add(candidate); i++) candidate = i == 1 ? $"{name} (automatic)" : $"{name} (automatic {i})";
        return candidate;
    }

    private record Facts(Guid Id, string? City, string? State, string? Class, string? Subject);
}
