#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

internal sealed class Cn110SubjugationPartyCombatR120(string runId)
{
    internal sealed class Participant(long account, long character, byte seat,
        GameConnectionState connection, QuestAdventureState state)
    {
        internal long Account { get; } = account;
        internal long Character { get; } = character;
        internal byte Seat { get; } = seat;
        internal GameConnectionState Connection { get; set; } = connection;
        internal QuestAdventureState State { get; } = state;
    }

    private readonly object gate = new();
    private bool syncing;
    internal string RunId { get; } = runId;
    internal bool Started { get; private set; }
    internal Dictionary<(int, int), HashSet<ushort>> Deaths { get; } = new();
    internal List<Participant> Roster { get; } = new();

    internal Participant Bind(long account, long character, byte seat,
        GameConnectionState connection, QuestAdventureState state)
    {
        if (state.RunId != RunId || state.Subjugation?.EntryRoster is not { Length: > 1 } ||
            Roster.Any(p => p.Account == account || p.Character == character || p.Seat == seat))
            throw new InvalidOperationException("Invalid subjugation combat roster");
        state.SubjugationParty = this;
        var participant = new Participant(account, character, seat, connection, state);
        Roster.Add(participant);
        return participant;
    }

    internal void Start() => Started = true;

    internal bool TryBeginSync()
    {
        lock (gate)
        {
            if (!Started || syncing) return false;
            syncing = true;
            return true;
        }
    }

    internal void EndSync()
    {
        lock (gate) syncing = false;
    }

    internal Participant? Rebind(long account, long character, GameConnectionState connection)
    {
        Participant? participant = Roster.SingleOrDefault(p =>
            p.Account == account && p.Character == character);
        if (participant == null) return null;
        GameConnectionState prior = participant.Connection;
        if (!ReferenceEquals(prior, connection) && !prior.StreamBroken &&
            !prior.Disconnected.IsCancellationRequested) return null;
        uint maxNextDrop = Roster.Select(p => p.Connection.NextOrdinaryDrop).DefaultIfEmpty(1u).Max();
        connection.NextOrdinaryDrop = Math.Max(connection.NextOrdinaryDrop, maxNextDrop);
        participant.Connection = connection;
        connection.QuestAdventure = participant.State;
        return participant;
    }
}

public sealed partial class Cn115QuestAdventure
{
    private async System.Threading.Tasks.Task SyncSubjugationRoomR120Async(
        GameConnectionState source, QuestAdventureState run,
        System.Threading.CancellationToken ct)
    {
        Cn110SubjugationPartyCombatR120? battle = run.SubjugationParty;
        if (battle == null || !battle.TryBeginSync()) return;
        CheckpointSubjugationRestartR122(source, run);
        try
        {
            foreach (Cn110SubjugationPartyCombatR120.Participant member in battle.Roster.ToArray())
            {
                if (ReferenceEquals(member.Connection, source) || member.Connection.StreamBroken ||
                    member.Connection.Disconnected.IsCancellationRequested ||
                    !ReferenceEquals(member.Connection.QuestAdventure, member.State)) continue;
                QuestAdventureState target = member.State;
                target.Room = run.Room;
                target.Layer = run.Layer;
                target.EntryDirection = run.EntryDirection;
                target.Clear = run.Clear;
                target.Loaded = false;
                try
                {
                    using CancellationTokenSource peerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct, member.Connection.Disconnected);
                    peerTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                    await InstallRoom(member.Connection, target, peerTimeout.Token,
                        target.Layer >= 0 ? (byte)1 : (byte)0, forceFull: true);
                }
                catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException error &&
                    (Cn110PartyRoomMoveIsolationR65.IsDisconnectedRecipient(error, member.Connection, ct) || !ct.IsCancellationRequested)))
                {
                    _log.Write(ProtocolLogLevel.Warn, "SUBJUGATION",
                        $"Subjugation room sync isolated for member={member.Character}: {ex.Message}",
                        member.Connection.ConnectionId);
                }
            }
        }
        finally { battle.EndSync(); }
    }

    private async System.Threading.Tasks.Task FanoutSubjugationDeathR120Async(
        GameConnectionState source, QuestAdventureState run, ushort monster,
        IReadOnlyList<DungeonDropCn115.Drop> drops, byte[] actor,
        System.Threading.CancellationToken ct)
    {
        Cn110SubjugationPartyCombatR120? battle = run.SubjugationParty;
        if (battle == null) return;
        CheckpointSubjugationRestartR122(source, run);
        uint nextDropFloor = source.NextOrdinaryDrop;
        foreach (DungeonDropCn115.Drop drop in drops)
        {
            if (drop.Key < uint.MaxValue && drop.Key + 1 > nextDropFloor)
                nextDropFloor = drop.Key + 1;
        }
        foreach (Cn110SubjugationPartyCombatR120.Participant member in battle.Roster.ToArray())
        {
            if (ReferenceEquals(member.Connection, source)) continue;
            // Advance teammate's drop key floor monotonically, and keep source's drops exclusively owned
            // by source (never duplicate source's keys into target.Drops) to prevent multi-member pickup
            // duplication and subsequent target.Drops.Add key collisions.
            member.Connection.NextOrdinaryDrop = Math.Max(member.Connection.NextOrdinaryDrop, nextDropFloor);
            if (member.Connection.StreamBroken || member.Connection.Disconnected.IsCancellationRequested ||
                !ReferenceEquals(member.Connection.QuestAdventure, member.State)) continue;
            QuestAdventureState target = member.State;
            try
            {
                using CancellationTokenSource peerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct, member.Connection.Disconnected);
                peerTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                await SendGroundDeath(member.Connection, target, monster, Array.Empty<DungeonDropCn115.Drop>(), actor, peerTimeout.Token);
            }
            catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException error &&
                (Cn110PartyDeathFanoutR66.IsDisconnectedRecipient(error, member.Connection, ct) || !ct.IsCancellationRequested)))
            {
                _log.Write(ProtocolLogLevel.Warn, "SUBJUGATION",
                    $"Subjugation death fanout isolated for member={member.Character}: {ex.Message}",
                    member.Connection.ConnectionId);
            }
        }
    }

    private async System.Threading.Tasks.Task FanoutSubjugationClearR120Async(
        GameConnectionState source, QuestAdventureState run,
        System.Threading.CancellationToken ct)
    {
        if (!run.Clear || run.SubjugationParty is not { } battle) return;
        CheckpointSubjugationRestartR122(source, run);
        foreach (Cn110SubjugationPartyCombatR120.Participant member in battle.Roster.ToArray())
        {
            QuestAdventureState target = member.State;
            target.Clear = true;
            if (ReferenceEquals(member.Connection, source) || member.Connection.StreamBroken ||
                member.Connection.Disconnected.IsCancellationRequested ||
                !ReferenceEquals(member.Connection.QuestAdventure, member.State)) continue;
            try
            {
                using CancellationTokenSource peerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct, member.Connection.Disconnected);
                peerTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                await Send(member.Connection, 0, 31,
                    Convert.FromHexString(target.Profile.ClearHex), peerTimeout.Token);
            }
            catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException error &&
                (Cn110SharedDeathFanoutR67.IsDisconnectedRecipient(error, member.Connection, ct) || !ct.IsCancellationRequested)))
            {
                _log.Write(ProtocolLogLevel.Warn, "SUBJUGATION",
                    $"Subjugation clear fanout isolated for member={member.Character}: {ex.Message}",
                    member.Connection.ConnectionId);
            }
        }
    }

    private void RebindSubjugationRecoveryR120(GameConnectionState connection,
        CharacterRecord character, QuestAdventureState run)
    {
        run.SubjugationParty?.Rebind(character.AccountId, character.Id, connection);
    }

    private void RememberSubjugationRecoveryR120(
        IReadOnlyList<Cn110SubjugationPartyRuntimeR119.Member> members,
        Cn115DungeonEntry selection)
    {
        foreach (Cn110SubjugationPartyRuntimeR119.Member member in members)
        {
            CharacterRecord? character = _characters.Find(member.Account, member.Character);
            if (character != null)
                RememberPaidDungeonRecoveryR121(member.Connection, character, member.State, selection);
        }
    }
}
