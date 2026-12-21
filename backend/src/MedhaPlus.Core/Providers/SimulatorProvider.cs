using System.Collections.Concurrent;
using MedhaPlus.Core.Common;
using MedhaPlus.Core.Domain;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Providers;

/// <summary>
/// Local development provider. Pretends to send and later reports delivered/read (or failed) so the whole
/// pipeline - queue, retries, status tracking, webhooks, dashboard - can be exercised without Meta access.
/// </summary>
public class SimulatorProvider(IOptions<SimulatorOptions> options, TimeProvider clock) : IWhatsAppProvider
{
    public const string ProviderName = "simulator";
    private readonly ConcurrentQueue<(DateTime due, StatusUpdate update)> _pending = new();
    private readonly SimulatorOptions _opt = options.Value;

    public string Name => ProviderName;
    public string DisplayName => "Simulator (local testing, nothing leaves the app)";
    public bool IsConfigured => true;
    public ProviderCapabilities Capabilities { get; } = new(true, true, true, false, false, false);

    public Task<SendResult> SendAsync(OutgoingMessage message, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var id = "sim." + Guid.NewGuid().ToString("N");
        if (Random.Shared.NextDouble() < _opt.FailureRate)
        {
            // Half of simulated failures are transient (retried), half permanent.
            return Task.FromResult(Random.Shared.Next(2) == 0
                ? SendResult.Fail("Simulated temporary network error", transient: true)
                : SendResult.Fail("Simulated: recipient is not on WhatsApp", transient: false));
        }
        _pending.Enqueue((now.AddSeconds(_opt.DeliveredAfterSeconds), new StatusUpdate(id, MessageStatus.Delivered, now.AddSeconds(_opt.DeliveredAfterSeconds))));
        _pending.Enqueue((now.AddSeconds(_opt.ReadAfterSeconds), new StatusUpdate(id, MessageStatus.Read, now.AddSeconds(_opt.ReadAfterSeconds))));
        return Task.FromResult(SendResult.Ok(id));
    }

    /// <summary>Returns simulated receipts that are due.</summary>
    public IReadOnlyList<StatusUpdate> DrainDue()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var due = new List<StatusUpdate>();
        var keep = new List<(DateTime, StatusUpdate)>();
        while (_pending.TryDequeue(out var item))
        {
            if (item.due <= now) due.Add(item.update); else keep.Add(item);
        }
        foreach (var k in keep) _pending.Enqueue(k);
        return due;
    }
}
