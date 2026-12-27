#nullable enable
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed class Cn110TunerRecoveryLeaseR129(
        Cn110TunerBattle team,
        QuestAdventureState state,
        uint dungeon,
        byte difficulty,
        GameConnectionState owner,
        DateTimeOffset touched)
    {
        public readonly object Gate = new();
        public Cn110TunerBattle Team { get; } = team;
        public QuestAdventureState State { get; } = state;
        public uint Dungeon { get; } = dungeon;
        public byte Difficulty { get; } = difficulty;
        public GameConnectionState Owner { get; set; } = owner;
        public DateTimeOffset Touched { get; set; } = touched;
    }

    internal static readonly TimeSpan TunerRecoveryWindowR129 = TimeSpan.FromMinutes(45);

    // Deliberately process-local. The battle object contains live room actors and per-member
    // unclaimed drops, so reconstructing it from a durable receipt would be unsafe.
    private readonly ConcurrentDictionary<(long Account, long Character), Cn110TunerRecoveryLeaseR129>
        Cn110TunerRecoveryR129 = new();

    private void RememberTunerRecoveryR129(Cn110TunerBattle.Participant participant)
    {
        Cn110TunerRecoveryR129[(participant.Player.AccountId, participant.Player.Id)] =
            new(participant.State.TunerBattle!, participant.State, participant.State.Profile.Id,
                participant.State.Profile.Difficulty, participant.Connection, Clock.GetUtcNow());
    }

    private static bool CanAutoCloseCompletedTuner(QuestAdventureState state, int rosterSize) =>
        rosterSize == 1 && state.Clear && state.Settled &&
        (state.ClearGoldClaimed || state.ClearGold.GetValueOrDefault() == 0) &&
        (state.EndkeeperOmen == null || state.EndkeeperOmenCommitted) &&
        state.Drops.Keys.All(state.PickedDrops.Contains);

    private static bool CanAutoCloseSettledSoloTunerForParty(QuestAdventureState state, int rosterSize, bool inMultiParty) =>
        inMultiParty && rosterSize == 1 && state.Clear && state.Settled &&
        (state.EndkeeperOmen == null || state.EndkeeperOmenCommitted);

    private async Task<bool> ResumeTunerRecoveryR129Async(
        GameConnectionState connection,
        uint dungeon,
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        if (connection.Session.AccountId is not long account ||
            connection.Session.SelectedCharacterId is not long character ||
            Cn115DungeonEntry.Parse(request.Span) is not { Quest: 0, Mode: 0, Practice: false } selection ||
            !Cn110TunerRecoveryR129.TryGetValue((account, character), out Cn110TunerRecoveryLeaseR129? lease) ||
            lease.Dungeon != dungeon || lease.Difficulty != selection.Difficulty)
            return false;

        Cn110TunerBattle.Participant? replacement = null;
        QuestAdventureState? completedRun = null;
        string? refusal = null;
        int nextActor = connection.NextOrdinaryMonster;
        lock (lease.Gate)
        {
            DateTimeOffset now = Clock.GetUtcNow();
            if (now - lease.Touched > TunerRecoveryWindowR129)
            {
                Cn110TunerRecoveryR129.TryRemove((account, character), out _);
                return false;
            }

            GameConnectionState previous = lease.Owner;
            if (ReferenceEquals(previous, connection))
                return false; // The existing same-connection retry path owns this case.

            // Do not let a second live login displace a battle participant. A new charge is
            // also forbidden while the matching lease exists.
            if (!previous.StreamBroken && !previous.Disconnected.IsCancellationRequested)
            {
                refusal = "该角色仍由原连接占用调律副本。";
            }
            else if (_characters.Find(account, character) is not { } player ||
                !connection.Session.Owns(connection.Session.ReadIdentity()) || connection.QuestAdventure != null)
            {
                refusal = "调律副本恢复会话已变化，请重新登录后再试。";
            }
            else
            {
                lock (lease.Team.Members)
                {
                    int index = lease.Team.Members.FindIndex(p =>
                        ReferenceEquals(p.State, lease.State) && p.Player.AccountId == account && p.Player.Id == character);
                    if (index < 0)
                    {
                        Cn110TunerRecoveryR129.TryRemove((account, character), out _);
                        return false;
                    }
                    bool inMultiParty = TunerAdmission?.Parties.Find(connection) is { } tp && Cn115PartyDirectory.HumanMemberCount(tp) > 1;
                    if (CanAutoCloseCompletedTuner(lease.State, lease.Team.Members.Count) ||
                        CanAutoCloseSettledSoloTunerForParty(lease.State, lease.Team.Members.Count, inMultiParty))
                    {
                        completedRun = lease.State;
                        Cn110TunerRecoveryR129.TryRemove((account, character), out _);
                    }
                    else
                    {
                        replacement = new(connection, player, lease.State, connection.Session.ReadIdentity());
                        lease.Team.Members[index] = replacement;
                        nextActor = Math.Max(nextActor,
                            lease.Team.Members.Select(m => m.Connection.NextOrdinaryMonster).DefaultIfEmpty().Max());
                    }
                }

                if (completedRun == null)
                {
                    lease.Owner = connection;
                    lease.Touched = now;
                    connection.NextOrdinaryMonster = nextActor;
                    connection.PendingQuestContinuation = null;
                    connection.PreviousQuestSettlement = null;
                    connection.QuestContinuationRetryRequested = false;
                    connection.ReturnedQuestCinematic = null;
                    connection.PendingNpcRangeCallbacks.Clear();
                    connection.QuestDungeonMenu = false;
                    connection.QuestAdventure = lease.State;
                }
            }
        }

        if (completedRun != null)
        {
            CloseDurableTunerR167(completedRun);
            CleanupReclaimedTunerRuntime(completedRun.RunId, new(account, character));
            _log.Write(ProtocolLogLevel.Info, "TUNER",
                $"Closed completed solo tuner run={completedRun.RunId} dungeon={dungeon}",
                connection.ConnectionId);
            return false;
        }

        if (refusal != null)
        {
            await Send(connection, 0, 488, TunerNotice(refusal), ct);
            return true;
        }
        if (replacement == null)
            return true;

        try
        {
            await SendPaidTunerEntry(replacement, ct);
            _log.Write(ProtocolLogLevel.Info, "TUNER",
                $"Recovered tuner run={replacement.State.RunId} dungeon={dungeon} " +
                $"room={replacement.State.Room} layer={replacement.State.Layer} " +
                $"clear={replacement.State.Clear} settled={replacement.State.Settled}",
                connection.ConnectionId);
        }
        catch (Exception ex) when (ex is IOException ||
            (ex is OperationCanceledException && connection.Disconnected.IsCancellationRequested))
        {
            _log.Write(ProtocolLogLevel.Warn, "TUNER",
                "Recovered tuner entry delivery interrupted: " + ex.Message, connection.ConnectionId);
        }
        return true;
    }

    private void ReleaseTunerRecoveryR129(CharacterRecord character, QuestAdventureState run)
    {
        CloseDurableTunerR167(run); // R167 durable close
        if (!Cn110TunerRecoveryR129.TryGetValue((character.AccountId, character.Id), out var lease) ||
            !ReferenceEquals(lease.State, run))
            return;

        lock (lease.Gate)
        {
            if (ReferenceEquals(lease.State, run))
                Cn110TunerRecoveryR129.TryRemove((character.AccountId, character.Id), out _);
        }
    }
}
