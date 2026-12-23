using MedhaPlus.Core.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Recruitment;

/// <summary>Sends queued recruitment emails and email campaigns one at a time, at the pace the email service allows.</summary>
public class RecruitmentEmailDispatcher(IServiceScopeFactory scopes, IOptions<EmailOptions> options, ILogger<RecruitmentEmailDispatcher> logger) : BackgroundService
{
    private bool _campaignsFirst;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        var gap = TimeSpan.FromMinutes(1.0 / Math.Max(1, options.Value.MaxPerMinute));
        while (!stoppingToken.IsCancellationRequested)
        {
            var people = 0;
            try
            {
                people = await SendNextAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Email iteration failed");
            }
            // Email services count people, not emails.
            await Task.Delay(people > 0 ? gap * people : TimeSpan.FromSeconds(3), stoppingToken);
        }
    }

    public async Task<bool> RunOnceAsync(CancellationToken ct) => await SendNextAsync(ct) > 0;

    /// <summary>Returns the number of people the email was for. Recruitment and campaigns take turns, so neither has to wait for the other to finish.</summary>
    private async Task<int> SendNextAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<RecruitmentMessagingService>();
        await service.RecoverInterruptedEmailsAsync(ct);
        var campaigns = scope.ServiceProvider.GetRequiredService<EmailCampaignService>();
        await campaigns.RecoverInterruptedAsync(ct);

        async Task<int> Recruitment() => await service.SendNextEmailAsync(ct) ? 1 : 0;
        _campaignsFirst = !_campaignsFirst;
        var people = _campaignsFirst ? await campaigns.SendNextAsync(ct) : await Recruitment();
        if (people > 0) return people;
        return _campaignsFirst ? await Recruitment() : await campaigns.SendNextAsync(ct);
    }
}
