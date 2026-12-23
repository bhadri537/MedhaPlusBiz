using System.Linq.Expressions;
using MedhaPlus.Core.Common;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Contacts;

public enum GroupChannel { Mail, Phone }
public enum GroupCategory { City, SchoolClass, Degree }

public record GroupFacets(Guid Id, string? City, string? State, string? SchoolClass, string? DegreeClass, bool HasMail, bool HasPhone);
public record PlannedGroup(string Rule, string Name, string Description, GroupChannel Channel, GroupCategory Category, List<Guid> ContactIds);
public record AutoGroupItem(string Name, string Description, GroupChannel Channel, GroupCategory Category, int Members, bool IsNew);
/// <summary>Unassigned contacts have neither a valid email address nor a valid phone number.</summary>
public record AutoGroupResult(List<AutoGroupItem> Groups, List<string> Removed, int Contacts, int MailContacts, int PhoneContacts, int Unassigned);

/// <summary>
/// Creates two sets of groups: mail groups for contacts with a valid email address and phone groups for contacts with a valid phone number.
/// Each set has groups by city, by school class and by degree, so a contact can be in up to three groups of each set.
/// </summary>
public class AutoGroupService(AppDbContext db, IOptions<MessagingOptions> options)
{
    public static List<PlannedGroup> Plan(IReadOnlyList<GroupFacets> contacts, int minSize) =>
        [.. PlanChannel(GroupChannel.Mail, contacts.Where(c => c.HasMail).ToList(), minSize), .. PlanChannel(GroupChannel.Phone, contacts.Where(c => c.HasPhone).ToList(), minSize)];

    /// <summary>The set that a group belongs to, read from its rule ("mail:city:guntur"). Null for groups that people created.</summary>
    public static GroupChannel? ChannelOf(string? rule) => rule?.Split(':')[0] switch
    {
        "mail" => GroupChannel.Mail,
        "phone" => GroupChannel.Phone,
        _ => null,
    };

    public static GroupCategory? CategoryOf(string? rule) => ChannelOf(rule) is null ? null : rule!.Split(':')[1] switch
    {
        "school" => GroupCategory.SchoolClass,
        "degree" or "degree-rest" => GroupCategory.Degree,
        _ => GroupCategory.City,
    };

    /// <summary>Mail groups accept only contacts with a valid email address, and phone groups only contacts with a valid phone number.</summary>
    public static bool Accepts(string? rule, Contact c) => ChannelOf(rule) switch
    {
        GroupChannel.Mail => HasValidMail(c),
        GroupChannel.Phone => HasPhoneNow(c),
        _ => true,
    };

    public static bool HasValidMail(Contact c) => HasMailNow(c);

    // An address that another contact already uses has no hash. It would be written to twice, so it does not count.
    private static readonly Expression<Func<Contact, bool>> HasMail = c => c.CheckedAt != null && c.EmailHash != null && c.EmailIssue == null;
    private static readonly Expression<Func<Contact, bool>> HasPhone = c => c.CheckedAt != null && c.PhoneIssue == null;
    private static readonly Func<Contact, bool> HasMailNow = HasMail.Compile();
    private static readonly Func<Contact, bool> HasPhoneNow = HasPhone.Compile();

    private static IEnumerable<PlannedGroup> PlanChannel(GroupChannel channel, List<GroupFacets> contacts, int minSize)
    {
        var prefix = channel.ToString().ToLowerInvariant();
        var valid = channel == GroupChannel.Mail ? "a valid email address" : "a valid phone number";
        var plan = new List<PlannedGroup>();

        void Add(GroupCategory category, string rule, string name, string about, IEnumerable<GroupFacets> members) =>
            plan.Add(new PlannedGroup($"{prefix}:{rule}", $"{channel} · {name}", $"Automatic group: contacts {about} with {valid}", channel, category, members.Select(c => c.Id).ToList()));

        // Cities that are too small for their own group are combined within their state.
        var cities = Split(contacts, c => c.City, v => v.ToLowerInvariant(), minSize, out var rest);
        foreach (var (key, name, members) in cities) Add(GroupCategory.City, $"city:{key}", name, $"in {name}", members);
        var splitStates = cities.SelectMany(g => g.Members).Select(c => c.State).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, name, members) in Split(rest, c => c.State, v => v.ToLowerInvariant(), minSize, out rest))
            Add(GroupCategory.City, $"state:{key}", splitStates.Contains(name) ? $"{name} · Other cities" : name, $"in {name} whose city has no group of its own", members);
        if (rest.Count > 0) Add(GroupCategory.City, "city-rest", "Other places", "from small or unknown places", rest);

        // There are at most twelve school classes, so each one gets a group.
        foreach (var (key, name, members) in Split(contacts, c => c.SchoolClass, v => v.ToLowerInvariant(), 1, out _).OrderBy(g => g.Name.Length).ThenBy(g => g.Name, StringComparer.Ordinal))
            Add(GroupCategory.SchoolClass, $"school:{key}", name, $"in {name}", members);

        // "B.A." and "BA" are the same degree.
        foreach (var (key, name, members) in Split(contacts, c => c.DegreeClass, DegreeKey, minSize, out rest))
            Add(GroupCategory.Degree, $"degree:{key}", name, $"with the degree {name}", members);
        rest = rest.Where(c => c.DegreeClass is not null).ToList();
        if (rest.Count > 0) Add(GroupCategory.Degree, "degree-rest", "Other degrees", "with a less common degree", rest);
        return plan;
    }

    private static List<(string Key, string Name, List<GroupFacets> Members)> Split(List<GroupFacets> contacts, Func<GroupFacets, string?> value, Func<string, string> key, int minSize,
        out List<GroupFacets> rest)
    {
        var groups = contacts.Where(c => !string.IsNullOrWhiteSpace(value(c))).GroupBy(c => key(value(c)!)).Where(g => g.Count() >= minSize)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            // The most common spelling becomes the name.
            .Select(g => (g.Key, g.GroupBy(c => value(c)!).OrderByDescending(n => n.Count()).ThenBy(n => n.Key, StringComparer.Ordinal).First().Key, g.ToList())).ToList();
        var taken = groups.SelectMany(g => g.Item3).Select(c => c.Id).ToHashSet();
        rest = contacts.Where(c => !taken.Contains(c.Id)).ToList();
        return groups;
    }

    private static string DegreeKey(string v)
    {
        var letters = string.Concat(v.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        return letters.Length == 0 ? v.ToLowerInvariant() : letters;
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
            .Select(c => new GroupFacets(c.Id, c.City, c.State, c.SchoolClass, c.DegreeClass, false, false)).ToListAsync(ct);
        var withMail = (await db.Contacts.Where(HasMail).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        var withPhone = (await db.Contacts.Where(HasPhone).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        contacts = contacts.Select(c => c with { HasMail = withMail.Contains(c.Id), HasPhone = withPhone.Contains(c.Id) }).ToList();
        var plan = Plan(contacts, Math.Max(1, options.Value.AutoGroupMinSize));
        var existing = await db.Groups.Where(g => g.AutoRule != null).ToDictionaryAsync(g => g.AutoRule!, ct);
        var names = (await db.Groups.Where(g => g.AutoRule == null).Select(g => g.Name).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        plan = plan.Select(p => p with { Name = UniqueName(p.Name, names) }).ToList();
        var removed = existing.Where(e => plan.All(p => p.Rule != e.Key)).Select(e => e.Value).ToList();
        var result = new AutoGroupResult(plan.Select(p => new AutoGroupItem(p.Name, p.Description, p.Channel, p.Category, p.ContactIds.Count, !existing.ContainsKey(p.Rule))).ToList(),
            removed.Select(g => g.Name).Order().ToList(), contacts.Count, contacts.Count(c => c.HasMail), contacts.Count(c => c.HasPhone),
            contacts.Count(c => !c.HasMail && !c.HasPhone));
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
}
