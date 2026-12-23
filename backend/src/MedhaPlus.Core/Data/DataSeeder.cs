using MedhaPlus.Core.Channels;
using MedhaPlus.Core.Contacts;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace MedhaPlus.Core.Data;

/// <summary>Applies migrations, creates the first admin user and (optionally) demo data.</summary>
public class DataSeeder(AppDbContext db, IHasher hasher, ChannelService channels, ContactVerificationService verification, IConfiguration config, ILogger<DataSeeder> logger)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        if (db.Database.IsRelational()) await db.Database.MigrateAsync(ct);
        else await db.Database.EnsureCreatedAsync(ct);

        if (!await db.Users.AnyAsync(ct))
        {
            var email = config["Seed:AdminEmail"] ?? "admin@medhaplus.local";
            var password = config["Seed:AdminPassword"] ?? throw new InvalidOperationException("Seed:AdminPassword must be configured for the first admin user.");
            var user = new AppUser { Email = email.ToLowerInvariant(), DisplayName = "Administrator", Role = Roles.Admin };
            user.PasswordHash = new PasswordHasher<AppUser>().HashPassword(user, password);
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Created admin user {Email}", email);
        }

        // Sample data goes into an empty database only. Checking contacts alone is not enough: once the
        // sample contacts are deleted, the sample groups and channels are still there, and adding them
        // again breaks their unique names and stops the API at start-up.
        if (config.GetValue("Seed:SampleData", false) && !await HasUserDataAsync(ct))
        {
            await SeedSampleDataAsync(ct);
            logger.LogInformation("Sample data created");
        }

        var count = await verification.CheckExistingAsync(ct);
        if (count > 0) logger.LogInformation("Checked the phone number and email of {Count} contacts", count);
    }

    // Templates are not checked: migrations add some templates of their own.
    private async Task<bool> HasUserDataAsync(CancellationToken ct) =>
        await db.Contacts.AnyAsync(ct) || await db.Groups.AnyAsync(ct) || await db.Channels.AnyAsync(ct);

    private async Task SeedSampleDataAsync(CancellationToken ct)
    {
        (string name, string phone, string email, string city, bool consent, string company)[] people =
        [
            ("Asha Raman", "+919840000001", "asha@example.com", "Chennai", true, "Raman Traders"),
            ("Vikram Iyer", "+919840000002", "vikram@example.com", "Bengaluru", true, "Iyer Tech"),
            ("Meera Nair", "+919840000003", "meera@example.com", "Kochi", true, "Nair Foods"),
            ("Rahul Verma", "+919840000004", "rahul@example.com", "Delhi", true, "Verma & Co"),
            ("Priya Shah", "+919840000005", "priya@example.com", "Mumbai", true, "Shah Textiles"),
            ("Karthik Subramanian", "+919840000006", "karthik@example.com", "Chennai", true, "KS Logistics"),
            ("Divya Menon", "+919840000007", "divya@example.com", "Hyderabad", false, "Menon Studio"),
            ("Arjun Das", "+919840000008", "arjun@example.com", "Kolkata", true, "Das Electronics"),
        ];
        var contacts = people.Select(p => new Contact
        {
            Name = p.name, Phone = p.phone, PhoneHash = hasher.Keyed(p.phone), Email = p.email, City = p.city,
            ConsentGiven = p.consent, ConsentSource = p.consent ? "sample-data" : null, ConsentAt = p.consent ? DateTime.UtcNow : null,
            Attributes = new(StringComparer.OrdinalIgnoreCase) { ["Company"] = p.company },
            Tags = p.city == "Chennai" ? ["chennai", "lead"] : ["customer"],
        }).ToList();
        db.Contacts.AddRange(contacts);

        var vip = new ContactGroup { Name = "VIP Customers", Description = "High value customers" };
        var chennai = new ContactGroup { Name = "Chennai Leads", Description = "Leads from Chennai events" };
        db.Groups.AddRange(vip, chennai);
        foreach (var c in contacts.Take(5)) db.GroupMembers.Add(new GroupMember { Group = vip, ContactId = c.Id, InviteStatus = InviteStatus.Joined });
        foreach (var c in contacts.Where(c => c.City == "Chennai")) db.GroupMembers.Add(new GroupMember { Group = chennai, ContactId = c.Id, InviteStatus = InviteStatus.Joined });

        db.Templates.AddRange(
            new MessageTemplate { Name = "Welcome", Category = "Onboarding", Body = "Hi {FirstName}, welcome to MedhaPlus! We're glad to have {Company|your team} with us. Reply STOP to opt out." },
            new MessageTemplate { Name = "Festival offer", Category = "Marketing", Body = "Hello {Name}, our festive offer is live for customers in {City|your city}: 20% off until Sunday. Reply STOP to opt out." },
            new MessageTemplate { Name = "Appointment reminder", Category = "Utility", Body = "Hi {FirstName}, this is a reminder of your appointment on {Date|the scheduled date}. Reply YES to confirm." });

        var jobs = new WhatsAppChannel { Name = "Tech Jobs Digest", Description = "Job postings channel (sample data)" };
        var deals = new WhatsAppChannel { Name = "Deals Daily", Description = "Offers and discounts channel (sample data)" };
        db.Channels.AddRange(jobs, deals);
        await db.SaveChangesAsync(ct);

        var baseDate = DateTime.UtcNow.Date.AddDays(-6);
        string[] jobPosts =
        [
            "We're hiring a Senior .NET Developer in Chennai. Apply: https://example.com/jobs/101",
            "Webinar this Friday: Building APIs with ASP.NET Core. Register at https://example.com/events/apis",
            "Opening for React engineers (3+ yrs), remote. Details https://example.com/jobs/102",
            "Breaking: major cloud provider announced new regions in India.",
            "Vacancy: QA Automation Engineer, Bengaluru. https://example.com/jobs/103",
        ];
        string[] dealPosts =
        [
            "Flat 30% off on laptops this weekend only! https://example.com/deals/laptops",
            "Coupon SAVE10 gives 10% off on all accessories",
            "Mega sale starts tomorrow 9 AM. Set a reminder!",
            "New arrivals in smart watches https://example.com/deals/watches",
        ];
        AddChannelMessages(jobs, jobPosts, baseDate);
        AddChannelMessages(deals, dealPosts, baseDate);
        await db.SaveChangesAsync(ct);
    }

    private void AddChannelMessages(WhatsAppChannel channel, string[] posts, DateTime baseDate)
    {
        for (var i = 0; i < posts.Length; i++)
        {
            var parsed = ChannelExportParser.Build(baseDate.AddDays(i).AddHours(9 + i), channel.Name, posts[i]);
            db.ChannelMessages.Add(new ChannelMessage
            {
                ChannelId = channel.Id, PostedAt = parsed.PostedAt, Author = parsed.Author, Text = parsed.Text, Links = parsed.Links,
                Images = parsed.Images, Attachments = parsed.Attachments, Category = channels.Categorize(parsed.Text),
                ContentHash = HmacHasher.Sha256($"{channel.Id}|{i}|{parsed.Text}"), Source = "sample-data",
            });
        }
    }
}
