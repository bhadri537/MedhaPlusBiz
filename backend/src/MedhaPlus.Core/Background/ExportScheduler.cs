using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Exports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MedhaPlus.Core.Background;

/// <summary>Runs due export schedules and writes the files to the export folder.</summary>
public class ExportScheduler(IServiceScopeFactory scopes, ILogger<ExportScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await RunDueAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Export scheduler iteration failed");
            }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }

    public static async Task<int> RunDueAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var exports = sp.GetRequiredService<ExportService>();
        var now = DateTime.UtcNow;
        var due = await db.ExportSchedules.Where(s => s.Enabled && s.NextRunAt <= now).ToListAsync(ct);
        foreach (var s in due) await RunAsync(s, exports, ct);
        await db.SaveChangesAsync(ct);
        return due.Count;
    }

    public static async Task RunAsync(ExportSchedule s, ExportService exports, CancellationToken ct)
    {
        // Each run exports the window since the previous run (or the full interval on the first run).
        var from = s.LastRunAt ?? DateTime.UtcNow.AddHours(-s.IntervalHours);
        var now = DateTime.UtcNow;
        s.LastFile = await exports.SaveAsync(new ExportRequest(s.Dataset, s.Format, s.ChannelId, null, s.Dataset == "contacts" ? null : from, now, s.Keyword, s.Category), s.Name, ct);
        s.LastRunAt = now;
        s.NextRunAt = now.AddHours(Math.Max(1, s.IntervalHours));
    }
}
