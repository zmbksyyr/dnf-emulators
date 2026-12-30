using System;
using System.Threading;
using DNF115CN.Game.Diagnostics;
namespace DNF115CN.Game.Protocol;

/// <summary>Process-owned forward-recovery loop; it never registers opcodes or creates new purchases.</summary>
public sealed class Cn115GoldRecoveryWorker : IDisposable
{
    private readonly object gate = new();
    private readonly Timer timer;
    private bool disposed;
    public Cn115GoldRecoveryWorker(Cn115GoldConsignment service, IProtocolLog log, int batch = 50, TimeSpan? interval = null)
    {
        var period = interval ?? TimeSpan.FromSeconds(5);
        if (period <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        timer = new Timer(_ =>
        {
            if (!Monitor.TryEnter(gate)) return;
            try
            {
                if (disposed) return;
                try { service.RecoverPending(batch); }
                catch (Exception ex) { try { log.Write(ProtocolLogLevel.Warn, "AUCTION", "Gold recovery postponed: " + ex.GetType().Name, null); } catch { /* A diagnostic sink must never terminate a timer thread. */ } }
            }
            finally { Monitor.Exit(gate); }
        }, null, TimeSpan.Zero, period);
    }
    public void Dispose()
    {
        lock (gate) { disposed = true; timer.Dispose(); }
    }
}
