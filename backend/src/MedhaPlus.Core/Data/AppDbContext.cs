using System.Text.Json;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace MedhaPlus.Core.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options, IFieldEncryptor encryptor) : DbContext(options)
{
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<ApiUsage> ApiUsage => Set<ApiUsage>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<ContactGroup> Groups => Set<ContactGroup>();
    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();
    public DbSet<MessageTemplate> Templates => Set<MessageTemplate>();
    public DbSet<Campaign> Campaigns => Set<Campaign>();
    public DbSet<OutboundMessage> OutboundMessages => Set<OutboundMessage>();
    public DbSet<InboundMessage> InboundMessages => Set<InboundMessage>();
    public DbSet<WhatsAppChannel> Channels => Set<WhatsAppChannel>();
    public DbSet<ChannelMessage> ChannelMessages => Set<ChannelMessage>();
    public DbSet<ExportSchedule> ExportSchedules => Set<ExportSchedule>();
    public DbSet<WebhookSubscription> WebhookSubscriptions => Set<WebhookSubscription>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<OptOut> OptOuts => Set<OptOut>();
    public DbSet<RecruitmentContact> RecruitmentContacts => Set<RecruitmentContact>();
    public DbSet<RecruitmentRun> RecruitmentRuns => Set<RecruitmentRun>();
    public DbSet<RecruitmentMessage> RecruitmentMessages => Set<RecruitmentMessage>();
    public DbSet<RecruitmentAudit> RecruitmentAudit => Set<RecruitmentAudit>();
    public DbSet<RecruitmentSettings> RecruitmentSettings => Set<RecruitmentSettings>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        var encrypted = new ValueConverter<string, string>(v => encryptor.Encrypt(v), v => encryptor.Decrypt(v));
        var encryptedNullable = new ValueConverter<string?, string?>(
            v => v == null ? null : encryptor.Encrypt(v), v => v == null ? null : encryptor.Decrypt(v));

        b.Entity<AppUser>(e =>
        {
            e.HasIndex(x => x.Email).IsUnique();
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.Role).HasMaxLength(32);
        });

        b.Entity<ApiKey>(e =>
        {
            e.HasIndex(x => x.Prefix).IsUnique();
            e.Property(x => x.Name).HasMaxLength(128);
        });

        b.Entity<ApiUsage>(e =>
        {
            e.HasIndex(x => new { x.Day, x.Caller, x.Endpoint }).IsUnique();
            e.Property(x => x.Endpoint).HasMaxLength(256);
        });

        b.Entity<Contact>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Phone).HasConversion(encrypted);
            e.Property(x => x.Email).HasConversion(encryptedNullable);
            e.Property(x => x.Address).HasConversion(encryptedNullable);
            e.Property(x => x.FatherName).HasConversion(encryptedNullable);
            e.Property(x => x.DateOfBirth).HasConversion(encryptedNullable);
            e.Property(x => x.City).HasMaxLength(120);
            e.Property(x => x.State).HasMaxLength(120);
            e.Property(x => x.Pincode).HasMaxLength(16);
            e.Property(x => x.SchoolClass).HasMaxLength(16);
            e.Property(x => x.DegreeClass).HasMaxLength(120);
            e.Property(x => x.Subject).HasMaxLength(120);
            e.Property(x => x.Gender).HasMaxLength(32);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).HasDefaultValue(ContactStatus.InReview).HasSentinel((ContactStatus)(-1));
            e.HasIndex(x => x.EmailHash).IsUnique();
            e.HasIndex(x => x.Status);
            e.Property(x => x.Attributes).HasColumnType("jsonb").HasConversion(JsonConverter<Dictionary<string, string>>(), DictionaryComparer());
            e.HasIndex(x => x.PhoneHash).IsUnique();
            e.HasIndex(x => x.Name);
        });

        b.Entity<ContactGroup>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(32);
            e.HasIndex(x => x.AutoRule).IsUnique();
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<GroupMember>(e =>
        {
            e.HasKey(x => new { x.GroupId, x.ContactId });
            e.Property(x => x.InviteStatus).HasConversion<string>().HasMaxLength(32);
            e.HasOne(x => x.Group).WithMany(g => g.Members).HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Contact).WithMany(c => c.Memberships).HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<MessageTemplate>(e =>
        {
            e.Property(x => x.Channel).HasConversion<string>().HasMaxLength(16).HasDefaultValue(RecruitmentChannel.WhatsApp).HasSentinel((RecruitmentChannel)(-1));
            e.Property(x => x.Subject).HasMaxLength(300);
            e.Property(x => x.Name).HasMaxLength(200);
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<Campaign>(e =>
        {
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Provider).HasMaxLength(32);
            e.Property(x => x.Subject).HasMaxLength(300);
            e.HasIndex(x => x.CreatedAt);
        });

        b.Entity<OutboundMessage>(e =>
        {
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Recipient).HasConversion(encrypted);
            e.Property(x => x.MailField).HasConversion<string>().HasMaxLength(8);
            e.Property(x => x.Provider).HasMaxLength(32);
            e.HasOne(x => x.Campaign).WithMany(c => c.Messages).HasForeignKey(x => x.CampaignId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
            e.HasIndex(x => x.ProviderMessageId);
            e.HasIndex(x => new { x.DedupeHash, x.CreatedAt });
            e.HasIndex(x => x.CreatedAt);
            e.HasIndex(x => x.ContactId);
        });

        b.Entity<InboundMessage>(e =>
        {
            e.Property(x => x.From).HasConversion(encrypted);
            e.HasIndex(x => x.ProviderMessageId).IsUnique();
            e.HasIndex(x => x.ReceivedAt);
        });

        b.Entity<WhatsAppChannel>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<ChannelMessage>(e =>
        {
            e.HasOne(x => x.Channel).WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ChannelId, x.ContentHash }).IsUnique();
            e.HasIndex(x => x.PostedAt);
            e.HasIndex(x => x.Category);
        });

        b.Entity<WebhookSubscription>(e => e.Property(x => x.Secret).HasConversion(encrypted));

        b.Entity<WebhookDelivery>(e =>
        {
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
        });

        b.Entity<OptOut>(e =>
        {
            e.HasIndex(x => x.PhoneHash).IsUnique();
            e.Property(x => x.Kind).HasMaxLength(16).HasDefaultValue(OptOut.PhoneKind);
        });

        b.Entity<RecruitmentContact>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.City).HasMaxLength(120);
            e.Property(x => x.CountryCode).HasMaxLength(8);
            e.Property(x => x.Email).HasConversion(encryptedNullable);
            e.Property(x => x.Mobile).HasConversion(encryptedNullable);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.EmailStatus).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.WhatsAppStatus).HasConversion<string>().HasMaxLength(32);
            e.HasIndex(x => x.EmailHash).IsUnique();
            e.HasIndex(x => x.PhoneHash).IsUnique();
            e.HasIndex(x => x.Name);
        });

        b.Entity<RecruitmentRun>(e => e.HasIndex(x => x.CreatedAt));

        b.Entity<RecruitmentMessage>(e =>
        {
            e.Property(x => x.ContactName).HasMaxLength(200);
            e.Property(x => x.Recipient).HasConversion(encrypted);
            e.Property(x => x.Channel).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.HasOne(x => x.Run).WithMany(r => r.Messages).HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.Channel, x.Status, x.NextAttemptAt });
            e.HasIndex(x => x.RecipientHash);
            e.HasIndex(x => x.ProviderMessageId);
            e.HasIndex(x => x.CreatedAt);
        });

        b.Entity<RecruitmentAudit>(e =>
        {
            e.Property(x => x.Action).HasMaxLength(64);
            e.HasIndex(x => x.At);
            e.HasIndex(x => x.ContactId);
        });

        b.Entity<RecruitmentSettings>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasData(new RecruitmentSettings());
        });
    }

    private static ValueConverter<T, string> JsonConverter<T>() where T : new() =>
        new(v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
            v => JsonSerializer.Deserialize<T>(v, JsonSerializerOptions.Default) ?? new T());

    private static ValueComparer<Dictionary<string, string>> DictionaryComparer() =>
        new((a, b) => JsonSerializer.Serialize(a, JsonSerializerOptions.Default) == JsonSerializer.Serialize(b, JsonSerializerOptions.Default),
            v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default).GetHashCode(),
            v => new Dictionary<string, string>(v, StringComparer.OrdinalIgnoreCase));
}
