using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/// <summary>Explicit host composition, never guessed realm aliases. Null dependencies
/// keep creation gated; no successful no-op durable/projection implementation exists.</summary>
public static class Cn115GuildCreateRegistration
{
    public sealed record Dependencies(IGuildCreateCharacters Characters, Cn115GuildCreatePending Pending,
        Func<string, bool> NameTaken, Func<byte, long, bool> HasMembership,
        Func<Cn115GuildCreatePending.Reservation, Action, GuildResult>? Commit,
        Func<GameConnectionState, long, CancellationToken, Task>? Refresh);

    public static IReadOnlyList<IGameMessageHandler> Attach(IProtocolLog log, Dependencies? dependencies,
        IEnumerable<IGameMessageHandler> existing)
    {
        var all = existing.ToList();
        if (dependencies is null)
        { log.Write(ProtocolLogLevel.Info, "GUILD-CREATE", "creation gated: no explicit host realm/durable/projection binding"); return all; }
        ArgumentNullException.ThrowIfNull(dependencies.Characters);
        ArgumentNullException.ThrowIfNull(dependencies.Pending);
        ArgumentNullException.ThrowIfNull(dependencies.NameTaken);
        ArgumentNullException.ThrowIfNull(dependencies.HasMembership);
        ushort[] ops = [156, 731, 733, 734, 68];
        if (all.Any(h => h.Category == 1 && ops.Contains(h.OpCode)))
            throw new InvalidOperationException("Guild creation opcode already occupied");
        var workflow = new Cn115GuildCreateWorkflow(dependencies, log);
        int at = all.FindIndex(h => h.Category == 1 && h.OpCode == 4);
        if (at < 0) throw new InvalidOperationException("Guild creation requires genuine C4 selection handler");
        all[at] = new SelectionObserver(all[at], dependencies.Pending);
        foreach (ushort op in ops) all.Add(new Handler(workflow, op));
        log.Write(ProtocolLogLevel.Info, "GUILD-CREATE",
            $"C156/C731/C733/C734 registered; C68 durable/projection ready={dependencies.Commit is not null && dependencies.Refresh is not null}");
        return all;
    }
    private sealed class Handler(Cn115GuildCreateWorkflow workflow, ushort opcode) : IGameMessageHandler
    {
        public byte Category => 1; public ushort OpCode => opcode;
        public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
            => workflow.HandleAsync(connection, opcode, frame, ct);
    }
    private sealed class SelectionObserver(IGameMessageHandler inner, Cn115GuildCreatePending pending) : IGameMessageHandler
    {
        public byte Category => inner.Category; public ushort OpCode => inner.OpCode;
        public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
        {
            var before = connection.Session.State;
            _ = inner.GetType().Name;
            Console.WriteLine($"[SELECT-TRACE] inner={inner.GetType().Name} before={before} len={frame.Length}");
            await inner.HandleAsync(connection, frame, ct).ConfigureAwait(false);
            Console.WriteLine($"[SELECT-TRACE] after={connection.Session.State}");
            if (before == SessionState.RosterReady && connection.Session.State == SessionState.CharacterSelected)
                pending.Observe(connection);
        }
    }
}
