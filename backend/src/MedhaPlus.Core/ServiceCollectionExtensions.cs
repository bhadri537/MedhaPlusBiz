using MedhaPlus.Core.Background;
using MedhaPlus.Core.Channels;
using MedhaPlus.Core.Common;
using MedhaPlus.Core.Contacts;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Exports;
using MedhaPlus.Core.Messaging;
using MedhaPlus.Core.Providers;
using MedhaPlus.Core.Recruitment;
using MedhaPlus.Core.Security;
using MedhaPlus.Core.Webhooks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MedhaPlus.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddMedhaPlusCore(this IServiceCollection services, IConfiguration config, bool runBackgroundWorkers = true)
    {
        services.Configure<SecurityOptions>(config.GetSection(SecurityOptions.Section));
        services.Configure<MessagingOptions>(config.GetSection(MessagingOptions.Section));
        services.Configure<MetaOptions>(config.GetSection(MetaOptions.Section));
        services.Configure<SimulatorOptions>(config.GetSection(SimulatorOptions.Section));
        services.Configure<EmailOptions>(config.GetSection(EmailOptions.Section));
        services.Configure<StorageOptions>(config.GetSection(StorageOptions.Section));
        services.Configure<ChannelOptions>(o =>
        {
            var section = config.GetSection(ChannelOptions.Section).GetSection("Categories");
            if (section.Exists())
                o.Categories = section.GetChildren().ToDictionary(c => c.Key, c => c.Get<string[]>() ?? []);
        });

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IFieldEncryptor, AesGcmFieldEncryptor>();
        services.AddSingleton<IHasher, HmacHasher>();
        services.AddSingleton<IPhoneNormalizer, PhoneNormalizer>();

        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(config.GetConnectionString("Default"),
            npg => npg.EnableRetryOnFailure(3)));

        // WhatsApp providers. Register additional official providers here.
        services.AddSingleton<SimulatorProvider>();
        services.AddSingleton<IWhatsAppProvider>(sp => sp.GetRequiredService<SimulatorProvider>());
        services.AddSingleton<IWhatsAppProvider, DeepLinkProvider>();
        services.AddHttpClient<MetaCloudApiProvider>(c => c.Timeout = TimeSpan.FromSeconds(30)).AddStandardResilienceHandler();
        services.AddTransient<IWhatsAppProvider>(sp => sp.GetRequiredService<MetaCloudApiProvider>());
        services.AddTransient<IWhatsAppGroupProvider>(sp => sp.GetRequiredService<MetaCloudApiProvider>());
        services.AddScoped<ProviderRegistry>();

        services.AddHttpClient("webhooks", c => c.Timeout = TimeSpan.FromSeconds(15));

        services.AddScoped<ApiKeyService>();
        services.AddScoped<MessagingService>();
        services.AddScoped<ForwardService>();
        services.AddScoped<EmailCampaignService>();
        services.AddScoped<ContactImportService>();
        services.AddScoped<ContactVerificationService>();
        services.AddScoped<AutoGroupService>();
        services.AddScoped<GroupService>();
        services.AddScoped<ChannelService>();
        services.AddScoped<ExportService>();
        services.AddScoped<DashboardService>();
        services.AddScoped<WebhookService>();
        services.AddScoped<DataSeeder>();
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddSingleton<RecruitmentLinks>();
        services.AddScoped<RecruitmentContactService>();
        services.AddScoped<RecruitmentMessagingService>();
        services.AddSingleton<RecruitmentEmailDispatcher>();

        services.AddSingleton<ApiUsageTracker>();
        services.AddSingleton<MessageDispatcher>();
        if (runBackgroundWorkers)
        {
            services.AddHostedService(sp => sp.GetRequiredService<ApiUsageTracker>());
            services.AddHostedService(sp => sp.GetRequiredService<MessageDispatcher>());
            services.AddHostedService<WebhookDispatcher>();
            services.AddHostedService(sp => sp.GetRequiredService<RecruitmentEmailDispatcher>());
            services.AddHostedService<ExportScheduler>();
        }
        return services;
    }
}
