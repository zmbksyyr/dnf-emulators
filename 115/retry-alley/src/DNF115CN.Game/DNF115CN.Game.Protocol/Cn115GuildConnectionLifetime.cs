using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace DNF115CN.Game.Protocol;

/// <summary>Only synchronous commit/invalidation use these locks. No network await
/// or cancellation callback runs inside. Selection remains under OperationGate.</summary>
public static class Cn115GuildConnectionLifetime
{
    private sealed class Lifetime
    {
        internal readonly object Gate = new();
        internal readonly long Order = Interlocked.Increment(ref nextOrder);
        internal bool Invalid;
    }
    private static long nextOrder;
    private static readonly ConditionalWeakTable<GameConnectionState, Lifetime> Lifetimes = new();
    private static Lifetime State(GameConnectionState c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return Lifetimes.GetValue(c, static _ => new Lifetime());
    }
    // Pending.gate callers only read: do not invert its order with Lifetime.Gate.
    public static bool IsInvalid(GameConnectionState c)
        => Volatile.Read(ref State(c).Invalid) || c.Disconnected.IsCancellationRequested;
    public static void Invalidate(GameConnectionState c)
    {
        var state = State(c);
        lock (state.Gate) Volatile.Write(ref state.Invalid, true);
    }
    public static T Commit<T>(GameConnectionState creator, GameConnectionState target, Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var a = State(creator); var b = State(target);
        var first = a.Order <= b.Order ? a : b; var second = a.Order <= b.Order ? b : a;
        lock (first.Gate) lock (second.Gate)
        {
            if (a.Invalid || b.Invalid || creator.Disconnected.IsCancellationRequested || target.Disconnected.IsCancellationRequested)
                throw new OperationCanceledException("Guild participant disconnected before durable commit");
            return action();
        }
    }
}
