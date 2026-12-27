#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    private async Task AdvanceMichaelaCountdownsR1794(CancellationToken ct)
    {
        DateTimeOffset now = Clock.GetUtcNow();
        foreach (var pair in michaelaLobbies.ToArray())
        {
            Lobby31 lobby = pair.Value;
            if (lobby.NativeWorldProjectedR1784 || !lobby.NativePartyPendingR1784 ||
                lobby.NativeWorldTransitioningR1794 || !lobby.Clock.Ready(now))
                continue;
            Cn115RaidDirectory.Snapshot? group = raids.Find(pair.Key);
            Cn115RaidDirectory.Member? leaderSeat = group?.Members.FirstOrDefault(m => m.Character == lobby.Owner.Character && Current(m))
                ?? group?.Members.FirstOrDefault(Current);
            GameConnectionState? connection = leaderSeat?.Connection;
            if (group?.RunId != lobby.Id || connection == null) continue;
            log.Write(ProtocolLogLevel.Info,"RAID",
                $"Michaela solo countdown deadline reached group={group.Key}; scheduler projects native world",
                connection.ConnectionId);
            await AdvanceMichaelaNativeWorldR1794(connection,group,lobby,ct);
        }
    }

    private async Task AdvanceMichaelaNativeWorldR1794(GameConnectionState c,
        Cn115RaidDirectory.Snapshot group, Lobby31 lobby, CancellationToken ct)
    {
        if (lobby.NativeWorldProjectedR1784 || !lobby.NativePartyPendingR1784 ||
            lobby.NativeWorldTransitioningR1794 ||
            c.Session.SelectedCharacterId is not long actor || actor <= 0 || actor > ushort.MaxValue)
            return;
        lobby.NativeWorldTransitioningR1794 = true;
        try
        {
            TimeSpan remaining = lobby.Clock.ReadyAt - Clock.GetUtcNow();
            if (remaining > TimeSpan.Zero)
            {
                // Never block OperationGate with Task.Delay; the 1s scheduler ticks
                // AdvanceMichaelaCountdownsR1794 once ReadyAt is reached.
                Schedule(michaelaOnly: true);
                return;
            }
            if (lobby.NativeWorldProjectedR1784 || !lobby.NativePartyPendingR1784) return;
            lobby.NativePartyPendingR1784 = false;
            if (!await PublishMichaelaNativeWorldR1784(c,group,lobby,checked((ushort)actor),ct))
            {
                lobby.NativePartyPendingR1784 = true;
                return;
            }
            lobby.NativeWorldProjectedR1784 = true;
            await TickMichaela(group.Key,lobby,Clock.GetUtcNow(),ct);
        }
        finally
        {
            lobby.NativeWorldTransitioningR1794 = false;
        }
    }
}
