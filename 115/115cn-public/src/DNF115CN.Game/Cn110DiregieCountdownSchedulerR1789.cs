#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    /// <summary>
    /// Scheduler fallback for the native Diregie preparation countdown.
    /// Some CN clients emit only the early empty C166.  The countdown is
    /// server-owned, so reaching its deadline must advance without requiring
    /// a second client packet.
    /// </summary>
    private static readonly TimeSpan DiregieDefaultStartDelayR1789 = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan DiregieStageAutoAdvanceDelayR1789 = TimeSpan.FromSeconds(3);

    private static bool DiregieCountdownReadyR1789(DiregieSingleRunR1740 run, DateTimeOffset now)
    {
        if (run.ObservedEarlyC166R1786)
            return DiregieCountdownGateR1786.Ready(run.NativeCountdownStartedAtR1786, now);
        return run.NativeCountdownStartedAtR1786 != default &&
            now >= run.NativeCountdownStartedAtR1786 &&
            now - run.NativeCountdownStartedAtR1786 >= DiregieDefaultStartDelayR1789;
    }

    private async Task AdvanceDiregieCountdownsR1789(CancellationToken ct)
    {
        DateTimeOffset now = Clock.GetUtcNow();
        foreach (var pair in diregieSingleRunsR1740.ToArray())
        {
            DiregieSingleRunR1740 run = pair.Value;
            Cn115RaidDirectory.Snapshot? group = raids.Find(pair.Key);
            Cn115RaidDirectory.Member? driver = group?.RunId == run.Id
                ? group.Members
                    .Where(member => member.Connection != null && Current(member) && !member.Connection.StreamBroken)
                    .OrderByDescending(member => run.StageClearedAtR1789.HasValue &&
                        member.Connection!.QuestAdventure is { Clear: true } scene &&
                        scene.MichaelaLobbyId == run.Id &&
                        run.OwnsCurrentStageScene(scene))
                    .ThenBy(member => member.Character == run.Owner.Character ? 0 : 1)
                    .ThenBy(member => member.Seat)
                    .FirstOrDefault()
                : null;
            if (group?.RunId != run.Id || driver?.Connection is not { } connection)
                continue;

            if (!run.NativeWorldProjectedR1780 && run.NativePartyPendingR1780 &&
                !run.NativeWorldTransitioningR1786 &&
                DiregieCountdownReadyR1789(run, now))
            {
                log.Write(ProtocolLogLevel.Info,"RAID",
                    $"Diregie countdown deadline reached group={group.Key}; scheduler projects native world",
                    connection.ConnectionId);
                await AdvanceDiregieNativeWorldR1786(connection,group,run,ct);
                continue;
            }

            if (run.StageClearedAtR1789 is { } clearedAt && !run.StageAdvancingR1789 &&
                now - clearedAt >= DiregieStageAutoAdvanceDelayR1789 &&
                connection.QuestAdventure is { Clear: true } clearScene &&
                run.OwnsCurrentStageScene(clearScene))
            {
                await AdvanceDiregieClearedStageR1789Async(
                    connection, group, run,
                    System.Text.Encoding.UTF8.GetBytes($"diregie-auto-advance:{run.Stage}"), ct);
            }
        }
    }
}
