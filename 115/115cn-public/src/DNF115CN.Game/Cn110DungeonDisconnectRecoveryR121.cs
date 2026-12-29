#nullable enable
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed class Cn110DungeonRecoveryLeaseR121(
        QuestAdventureState run,
        Cn115DungeonEntry? selection,
        GameConnectionState owner,
        DateTimeOffset touched)
    {
        public readonly object Gate = new();
        public QuestAdventureState Run { get; } = run;
        public Cn115DungeonEntry? Selection { get; } = selection;
        public GameConnectionState Owner { get; set; } = owner;
        public DateTimeOffset Touched { get; set; } = touched;
    }

    private readonly ConcurrentDictionary<(long Account, long Character), Cn110DungeonRecoveryLeaseR121>
        Cn110DungeonRecoveryR121 = new();

    private void RememberPaidDungeonRecoveryR121(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run,
        Cn115DungeonEntry selection)
    {
        if (run.LegacyHell == null && run.Wisdom == null &&
            run.Subjugation?.EntryRoster is not { Length: > 1 })
            return;

        Cn110DungeonRecoveryR121[(character.AccountId, character.Id)] =
            new(run, selection, connection, Clock.GetUtcNow());
    }

    private void RememberParadoxRecoveryR121(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run)
    {
        if (run.ParadoxBattle == null)
            return;

        Cn110DungeonRecoveryR121[(character.AccountId, character.Id)] =
            new(run, null, connection, Clock.GetUtcNow());
    }

    private async Task<bool> ResumePaidDungeonRecoveryR121Async(
        GameConnectionState connection,
        CharacterRecord character,
        Cn115DungeonEntry selection,
        CancellationToken ct)
    {
        if (!Cn110DungeonRecoveryR121.TryGetValue(
                (character.AccountId, character.Id), out Cn110DungeonRecoveryLeaseR121? lease) ||
            !lease.Selection.HasValue || lease.Selection.Value != selection)
            return false;

        if (!TryClaimDungeonRecoveryR121(connection, character, lease))
            return false;

        await ResumeDungeonRecoveryR121Async(connection, character, lease.Run, ct);
        _log.Write(ProtocolLogLevel.Info, "DUNGEON",
            $"Recovered paid dungeon run={lease.Run.RunId} dungeon={lease.Run.Profile.Id} " +
            $"room={lease.Run.Room} layer={lease.Run.Layer} clear={lease.Run.Clear} settled={lease.Run.Settled}",
            connection.ConnectionId);
        return true;
    }

    private async Task<string?> ResumeParadoxRecoveryR121Async(
        GameConnectionState connection,
        CharacterRecord character,
        Cn110ParadoxCommandsR25.Command command,
        CancellationToken ct)
    {
        if (command.Action != 'e')
            return null;

        if (!Cn110DungeonRecoveryR121.TryGetValue(
                (character.AccountId, character.Id), out Cn110DungeonRecoveryLeaseR121? lease) ||
            lease.Run.ParadoxBattle is not { } battle ||
            battle.Entry.Cell != command.Area * 7 + command.Cell)
            return await ResumeDurableParadoxR159Async(connection, character, command, ct);

        if (!TryClaimDungeonRecoveryR121(connection, character, lease))
            return "该迷宫节点仍由同一账号的在线连接占用。";

        await ResumeDungeonRecoveryR121Async(connection, character, lease.Run, ct);
        _log.Write(ProtocolLogLevel.Info, "PARADOX",
            $"Recovered node token={battle.Entry.Token:N} cell={battle.Entry.Cell} " +
            $"room={lease.Run.Room} layer={lease.Run.Layer} clear={lease.Run.Clear} settled={lease.Run.Settled}",
            connection.ConnectionId);
        return $"已重进迷宫{command.Area + 1}区{command.Cell}格，保留当前房间、掉落与结算阶段。";
    }

    private bool TryClaimDungeonRecoveryR121(
        GameConnectionState connection,
        CharacterRecord character,
        Cn110DungeonRecoveryLeaseR121 lease)
    {
        lock (lease.Gate)
        {
            DateTimeOffset now = Clock.GetUtcNow();
            if (now - lease.Touched > TimeSpan.FromMinutes(45))
            {
                Cn110DungeonRecoveryR121.TryRemove(
                    (character.AccountId, character.Id), out _);
                return false;
            }

            GameConnectionState owner = lease.Owner;
            bool ownerCurrent = ReferenceEquals(owner, connection) ||
                (!owner.StreamBroken && !owner.Disconnected.IsCancellationRequested &&
                 owner.Session.AccountId == character.AccountId &&
                 owner.Session.SelectedCharacterId == character.Id);
            if (ownerCurrent && !ReferenceEquals(owner, connection))
                return false;

            lease.Owner = connection;
            lease.Touched = now;
            return true;
        }
    }

    private async Task ResumeDungeonRecoveryR121Async(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run,
        CancellationToken ct)
    {
        connection.PendingQuestContinuation = null;
        connection.PreviousQuestSettlement = null;
        connection.QuestContinuationRetryRequested = false;
        connection.ReturnedQuestCinematic = null;
        connection.PendingNpcRangeCallbacks.Clear();
        connection.QuestDungeonMenu = false;
        connection.QuestAdventure = run;
        AdvanceRestoredAdventureCounters(connection, run);
        RebindSubjugationRecoveryR120(connection, character, run);

        var ownerR640 = connection.Session.ReadIdentity();
        bool CurrentR640() => ownerR640.Account == character.AccountId && ownerR640.Character == character.Id &&
            connection.Session.Owns(ownerR640) && ReferenceEquals(connection.QuestAdventure,run) &&
            !connection.Disconnected.IsCancellationRequested;
        if (!CurrentR640()) return;

        await Send(connection, 0, 28, Convert.FromHexString(run.Profile.InfoHex), ct);
        if (!CurrentR640()) return;
        if (run.Wisdom != null)
        {
            if (_inventory != null)
            {
                await _inventory.SendBagsAsync(connection, character, ct);
                if (!CurrentR640()) return;
            }
            await Send(connection, 0, 1766, run.Wisdom.Preview, ct);
            if (!CurrentR640()) return;
        }

        ushort[] committedDeaths = run.Dead.ToArray();
        await InstallRoom(connection, run, ct,
            layered: run.Layer >= 0 ? (byte)1 : (byte)0,
            forceFull: true);
        if (!CurrentR640()) return;
        foreach (ushort actor in committedDeaths)
            run.Dead.Add(actor);
        await SendDungeonUserStateAsync(connection, character.Id, ct);
        if (!CurrentR640()) return;
    }

    private void ReleaseDungeonRecoveryR121(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run)
    {
        if (!Cn110DungeonRecoveryR121.TryGetValue(
                (character.AccountId, character.Id), out Cn110DungeonRecoveryLeaseR121? lease) ||
            !ReferenceEquals(lease.Run, run))
            return;

        lock (lease.Gate)
        {
            if (ReferenceEquals(lease.Run, run))
                Cn110DungeonRecoveryR121.TryRemove((character.AccountId, character.Id), out _);
        }
    }

    private void AbandonParadoxRecoveryR121(CharacterRecord character)
    {
        if (!Cn110DungeonRecoveryR121.TryGetValue(
                (character.AccountId, character.Id), out Cn110DungeonRecoveryLeaseR121? lease) ||
            lease.Run.ParadoxBattle == null)
            return;

        lock (lease.Gate)
        {
            if (lease.Run.ParadoxBattle != null)
                Cn110DungeonRecoveryR121.TryRemove((character.AccountId, character.Id), out _);
        }
    }
}
