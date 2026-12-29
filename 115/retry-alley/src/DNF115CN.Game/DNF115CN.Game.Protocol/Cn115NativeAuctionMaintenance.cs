using System;
using System.Threading;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>Explicit native-registration lifetime for durable publish recovery and item expiry.</summary>
public sealed class Cn115NativeAuctionMaintenance : IDisposable
{
    private readonly object gate = new();
    private readonly Cn115NativeAuctionPublish publish;
    private readonly IProtocolLog log;
    private readonly Cn115GoldConsignment? goldReturns;
    private readonly Cn115NativeAuctionTrade? ordinaryTrade;
    private readonly Cn115NativeGoldTrade? goldTrade;
    private readonly Timer timer;
    private bool disposed;

    public Cn115NativeAuctionMaintenance(Cn115NativeAuctionPublish publish, IProtocolLog log, TimeSpan? interval = null,
        Cn115GoldConsignment? goldReturns = null, Cn115NativeAuctionTrade? ordinaryTrade = null, Cn115NativeGoldTrade? goldTrade = null)
    {
        this.publish = publish ?? throw new ArgumentNullException(nameof(publish));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
        this.goldReturns = goldReturns;
        this.ordinaryTrade = ordinaryTrade;
        this.goldTrade = goldTrade;
        TimeSpan period = interval ?? TimeSpan.FromSeconds(5);
        if (period <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        timer = new Timer(_ => Tick(), null, TimeSpan.Zero, period);
    }

    private void Tick()
    {
        if (!Monitor.TryEnter(gate)) return;
        try
        {
            if (disposed) return;
            int handled = RunPhase("publish", publish.Sweep);
            // Existing returns plus only the verified native trade prefixes.
            // Never drain unrelated legacy gold sale/purchase journals.
            handled += RunPhase("gold-returns", () => goldReturns?.RecoverPendingGoldReturns(50) ?? 0);
            handled += RunPhase("ordinary-purchases", () => ordinaryTrade?.RecoverPurchases(50) ?? 0);
            handled += RunPhase("gold-trade", () => goldTrade?.Recover(50) ?? 0);
            if (handled > 0) log.Write(ProtocolLogLevel.Info, "AUCTION-NATIVE", $"native maintenance recovered/returned={handled}", null);
        }
        catch (Exception ex)
        {
            try { log.Write(ProtocolLogLevel.Warn, "AUCTION-NATIVE", $"native maintenance deferred: {ex.GetType().Name}: {ex.Message}", null); }
            catch { /* Diagnostic sinks must not terminate a timer thread. */ }
        }
        finally { Monitor.Exit(gate); }
    }

    private int RunPhase(string phase, Func<int> recover)
    {
        try { return recover(); }
        catch (Exception ex)
        {
            try { log.Write(ProtocolLogLevel.Warn, "AUCTION-NATIVE", $"native maintenance phase={phase} deferred: {ex.GetType().Name}: {ex.Message}", null); }
            catch { /* Diagnostic sinks must not skip other maintenance phases. */ }
            return 0;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            timer.Dispose();
        }
    }
}
