using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Recruitment;

/// <summary>Sends queued recruitment emails one at a time, at the pace the email service allows.</summary>
public class RecruitmentEmailDispatcher(IServiceScopeFactory scopes, IOptions<EmailOptions> options, ILogger<RecruitmentEmailDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        var gap = TimeSpan.FromMinutes(1.0 / Math.Max(1, options.Value.MaxPerMinute));
        while (!stoppingToken.IsCancellationRequested)
        {
            var sent = false;
            try
            {
                sent = await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Recruitment email iteration failed");
            }
            await Task.Delay(sent ? gap : TimeSpan.FromSeconds(3), stoppingToken);
        }
    }

    public async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<RecruitmentMessagingService>();
        await service.RecoverInterruptedEmailsAsync(ct);
        return await service.SendNextEmailAsync(ct);
    }
}
