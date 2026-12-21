using System.Collections.Concurrent;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MedhaPlus.Core.Background;

/// <summary>Counts API calls in memory and flushes daily aggregates to the database every 15 seconds.</summary>
public class ApiUsageTracker(IServiceScopeFactory scopes, ILogger<ApiUsageTracker> logger) : BackgroundService
{
    private ConcurrentDictionary<(DateOnly Day, string Caller, string Endpoint), long> _counts = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _keysUsed = new();

    public void Record(string caller, string endpoint, Guid? apiKeyId)
    {
        var key = (DateOnly.FromDateTime(DateTime.UtcNow), caller, endpoint.Length > 250 ? endpoint[..250] : endpoint);
        _counts.AddOrUpdate(key, 1, (_, v) => v + 1);
        if (apiKeyId is { } id) _keysUsed[id] = DateTime.UtcNow;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
            catch (OperationCanceledException) { }
            try { await FlushAsync(CancellationToken.None); }
            catch (Exception ex) { logger.LogError(ex, "Failed to flush API usage"); }
        }
    }

    public async Task FlushAsync(CancellationToken ct)
    {
        var batch = Interlocked.Exchange(ref _counts, new());
        var keys = _keysUsed.ToArray();
        _keysUsed.Clear();
        if (batch.IsEmpty && keys.Length == 0) return;

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        foreach (var ((day, caller, endpoint), count) in batch)
        {
            var row = await db.ApiUsage.FirstOrDefaultAsync(u => u.Day == day && u.Caller == caller && u.Endpoint == endpoint, ct);
            if (row is null) db.ApiUsage.Add(new ApiUsage { Day = day, Caller = caller, Endpoint = endpoint, Count = count });
            else row.Count += count;
        }
        foreach (var (id, at) in keys)
        {
            var k = await db.ApiKeys.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (k is null) continue;
            k.LastUsedAt = at;
            k.UsageCount += batch.Where(b => b.Key.Caller == $"key:{id}").Sum(b => b.Value);
        }
        await db.SaveChangesAsync(ct);
    }
}
