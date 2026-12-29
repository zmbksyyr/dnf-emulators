#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed class Cn110PaidDungeonBindingR159(
        SqliteAdventureStore store,
        long account,
        long character,
        Cn115DungeonEntry selection,
        string rulesHash,
        long revision)
    {
        internal SqliteAdventureStore Store { get; } = store;
        internal long Account { get; } = account;
        internal long Character { get; } = character;
        internal Cn115DungeonEntry Selection { get; } = selection;
        internal string RulesHash { get; } = rulesHash;
        internal long Revision { get; set; } = revision;
        internal bool Writable { get; set; } = true;
    }

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110PaidDungeonBindingR159>
        Cn110PaidDungeonPersistenceR159 = new();

    public SqliteAdventureStore? PaidDungeonStoreR159 { get; set; }

    private void RememberDurablePaidRecoveryR159(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run,
        Cn115DungeonEntry selection)
    {
        if (run.LegacyHell == null && run.Wisdom == null && run.ParadoxBattle == null) return;
        SqliteAdventureStore? store = PaidDungeonStoreR159;
        if (store == null) return;
        string rules = PaidDungeonRulesHashR159(run.Profile, run.ParadoxBattle != null ? "paradox" : run.Wisdom != null ? "wisdom" : "legacy-hell");
        var binding = new Cn110PaidDungeonBindingR159(
            store, character.AccountId, character.Id, selection, rules, -1);
        Cn110PaidDungeonPersistenceR159.Remove(run);
        Cn110PaidDungeonPersistenceR159.Add(run, binding);
        byte[] payload = run.CapturePaidDungeonR159(
            binding.Account, binding.Character, selection.Mode, selection.Practice, rules);
        long? revision = store.CreatePaidDungeonR159(
            binding.Account,
            binding.Character,
            new AdventureCheckpoint(run.RunId, -1, payload));
        if (!revision.HasValue)
        {
            // R380 may have created the identical revision-zero checkpoint in the
            // same transaction that consumed the ticket/fatigue. Bind that row
            // instead of treating the durable precommit as a conflicting run.
            SavedAdventure? precommitted = store.Find(binding.Account, binding.Character);
            if (precommitted == null || precommitted.Closed ||
                precommitted.RunId != run.RunId ||
                !precommitted.Payload.AsSpan().SequenceEqual(payload))
            {
                binding.Writable = false;
                _log.Write(ProtocolLogLevel.Warn, "DUNGEON",
                    $"R159 checkpoint create rejected run={run.RunId} dungeon={run.Profile.Id}",
                    connection.ConnectionId);
                return;
            }
            revision = precommitted.Revision;
        }
        binding.Revision = revision.Value;
        run.Revision = revision.Value;
    }

    private static void SaveDurablePaidRecoveryR159(QuestAdventureState run)
    {
        if (!Cn110PaidDungeonPersistenceR159.TryGetValue(run, out Cn110PaidDungeonBindingR159? binding) ||
            !binding.Writable || binding.Revision < 0)
        {
            return;
        }
        byte[] payload = run.CapturePaidDungeonR159(
            binding.Account, binding.Character, binding.Selection.Mode,
            binding.Selection.Practice, binding.RulesHash);
        if (binding.Store.Save(
            binding.Account,
            binding.Character,
            new AdventureCheckpoint(run.RunId, binding.Revision, payload)))
        {
            binding.Revision++;
            run.Revision = binding.Revision;
        }
        else binding.Writable = false;
    }

    private static bool CloseDurablePaidRecoveryR159(QuestAdventureState run)
    {
        if (!Cn110PaidDungeonPersistenceR159.TryGetValue(run, out Cn110PaidDungeonBindingR159? binding) ||
            !binding.Writable || binding.Revision < 0)
        {
            return false;
        }
        byte[] payload = run.CapturePaidDungeonR159(
            binding.Account, binding.Character, binding.Selection.Mode,
            binding.Selection.Practice, binding.RulesHash);
        bool saved = binding.Store.Save(
            binding.Account,
            binding.Character,
            new AdventureCheckpoint(run.RunId, binding.Revision, payload, Closed: true));
        if (saved)
        {
            binding.Writable = false;
            binding.Revision++;
            run.Revision = binding.Revision;
        }
        return saved;
    }

    private async Task<bool> ResumeDurablePaidR159Async(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureProfile currentProfile,
        Cn115DungeonEntry selection,
        CancellationToken ct)
    {
        SqliteAdventureStore? store = PaidDungeonStoreR159;
        if (store == null) return false;
        SavedAdventure? saved = store.Find(character.AccountId, character.Id);
        if (saved == null || saved.Closed || !QuestAdventureState.IsPaidDungeonR159(saved.Payload)) return false;
        QuestAdventureState.Cn110PaidIdentityR159 identity;
        try { identity = QuestAdventureState.InspectPaidDungeonR159(saved.Payload); }
        catch (InvalidDataException)
        {
            store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId);
            return false;
        }
        if (identity.ParadoxCell.HasValue) return false;
        string kind = selection.Mode == 1 ? "legacy-hell" : identity.Selection.Mode == 0 ? "wisdom" : "ordinary";
        string rules = PaidDungeonRulesHashR159(currentProfile, kind);
        if (identity.Account != character.AccountId || identity.Character != character.Id ||
            identity.Selection != selection || identity.RulesHash != rules)
        {
            store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId);
            return false;
        }
        QuestAdventureState run;
        try { run = QuestAdventureState.RestorePaidDungeonR159(
            saved, character.AccountId, character.Id, selection, rules); }
        catch (InvalidDataException)
        {
            store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId);
            return false;
        }
        BindRestoredPaidR159(connection, character, run, selection, rules, saved.Revision);
        await ResumeRestoredPaidR159Async(connection, character, run, ct);
        return true;
    }

    private async Task<string?> ResumeDurableParadoxR159Async(
        GameConnectionState connection,
        CharacterRecord character,
        Cn110ParadoxCommandsR25.Command command,
        CancellationToken ct)
    {
        if (command.Action != 'e' || PaidDungeonStoreR159 == null || ParadoxBattles == null) return null;
        SqliteAdventureStore store = PaidDungeonStoreR159;
        SavedAdventure? saved = store.Find(character.AccountId, character.Id);
        if (saved == null || saved.Closed || !QuestAdventureState.IsPaidDungeonR159(saved.Payload)) return null;
        QuestAdventureState.Cn110PaidIdentityR159 identity;
        try { identity = QuestAdventureState.InspectPaidDungeonR159(saved.Payload); }
        catch (InvalidDataException)
        {
            store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId);
            return null;
        }
        int cell = command.Area * 7 + command.Cell;
        if (identity.Account != character.AccountId || identity.Character != character.Id ||
            identity.ParadoxCell != cell || !identity.ParadoxToken.HasValue)
            return null;
        Cn110ParadoxBattlesR26.Plan plan;
        try { plan = ParadoxBattles.Prepare(character.AccountId, character.Id, command.Area, command.Cell); }
        catch (InvalidDataException) { return null; }
        Cn110ParadoxBattlesR26.Battle replay;
        int? replayTicket;
        try { replay = ParadoxBattles.Admit(character.AccountId, character.Id, plan, out replayTicket); }
        catch (InvalidDataException) { return null; }
        if (replayTicket.HasValue || replay.Entry.Token != identity.ParadoxToken)
        {
            store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId);
            return null;
        }
        QuestAdventureProfile current = RemapActors(connection, plan.Profile.SelectDifficulty(0), character.Id)
            ?? throw new InvalidDataException("Cannot remap restored paradox actors");
        string rules = PaidDungeonRulesHashR159(current, "paradox");
        if (identity.RulesHash != rules)
        {
            store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId);
            return null;
        }
        QuestAdventureState run;
        try { run = QuestAdventureState.RestorePaidDungeonR159(
            saved, character.AccountId, character.Id, identity.Selection, rules); }
        catch (InvalidDataException)
        {
            store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId);
            return null;
        }
        if (run.ParadoxBattle?.Entry.Token != identity.ParadoxToken ||
            run.ParadoxBattle.Entry.Cell != cell) return null;
        BindRestoredPaidR159(connection, character, run, identity.Selection, rules, saved.Revision);
        await ResumeRestoredPaidR159Async(connection, character, run, ct);
        return $"已从持久快照重进迷宫{command.Area + 1}区{command.Cell}格。";
    }

    private async Task<bool> ResumeCommittedParadoxSettlementR1763Async(
        GameConnectionState connection,
        CharacterRecord character,
        LogicalSession.IdentityStamp owner,
        CancellationToken ct)
    {
        if (PaidDungeonStoreR159 == null || ParadoxBattles == null ||
            !connection.Session.Owns(owner) || connection.QuestAdventure != null)
            return false;

        SavedAdventure? saved = PaidDungeonStoreR159.Find(character.AccountId,character.Id);
        if (saved == null || saved.Closed || !QuestAdventureState.IsPaidDungeonR159(saved.Payload))
            return false;

        QuestAdventureState.Cn110PaidIdentityR159 identity;
        try { identity = QuestAdventureState.InspectPaidDungeonR159(saved.Payload); }
        catch (InvalidDataException) { return false; }
        if (identity.Account != character.AccountId || identity.Character != character.Id ||
            !identity.ParadoxCell.HasValue || !identity.ParadoxToken.HasValue)
            return false;

        QuestAdventureState run;
        try
        {
            run = QuestAdventureState.RestorePaidDungeonR159(
                saved,character.AccountId,character.Id,identity.Selection,identity.RulesHash);
            if (run.ParadoxBattle is not { } battle ||
                battle.Entry.Cell != identity.ParadoxCell.Value ||
                battle.Entry.Token != identity.ParadoxToken.Value ||
                PaidDungeonRulesHashR159(run.Profile,"paradox") != identity.RulesHash ||
                !run.Clear || !ParadoxBattles.HasSettlementReceipt(battle.Entry))
                return false;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
        {
            _log.Write(ProtocolLogLevel.Warn,"PARADOX",
                "Committed settlement recovery rejected: " + ex.Message,connection.ConnectionId);
            return false;
        }

        // The settlement receipt is the authority that board/rewards already
        // committed.  Mark only the restored presentation state as settled;
        // ReplayPaidSettlementR240Async never grants durable rewards again.
        run.Settled = true;
        BindRestoredPaidR159(connection,character,run,identity.Selection,identity.RulesHash,saved.Revision);
        if (!connection.Session.Owns(owner)) return false;
        await ResumeRestoredPaidR159Async(connection,character,run,ct);
        if (!connection.Session.Owns(owner) || !ReferenceEquals(connection.QuestAdventure,run)) return true;
        await ReplayPaidSettlementR240Async(connection,character,run,ct);
        _log.Write(ProtocolLogLevel.Info,"PARADOX",
            $"Committed settlement presentation restored token={identity.ParadoxToken:N}",connection.ConnectionId);
        return true;
    }

    private void BindRestoredPaidR159(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run,
        Cn115DungeonEntry selection,
        string rules,
        long revision)
    {
        Cn110PaidDungeonPersistenceR159.Remove(run);
        Cn110PaidDungeonPersistenceR159.Add(run,
            new Cn110PaidDungeonBindingR159(PaidDungeonStoreR159!, character.AccountId, character.Id,
                selection, rules, revision));
        Cn110DungeonRecoveryR121[(character.AccountId, character.Id)] =
            new Cn110DungeonRecoveryLeaseR121(run, run.ParadoxBattle == null ? selection : null,
                connection, Clock.GetUtcNow());
    }

    private async Task ResumeRestoredPaidR159Async(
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
        var resumeOwnerR1400Paid = Cn110TownReturnOwnershipR780.Capture(
            connection, run, character.AccountId, character.Id);
        if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Paid)) return;
        run.PrepareAiReconnect();
        await Send(connection, 0, 28, Convert.FromHexString(run.Profile.InfoHex), ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Paid)) return;
        if (run.Wisdom != null)
        {
            if (_inventory != null)
            {
                await _inventory.SendBagsAsync(connection, character, ct);
                if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Paid)) return;
            }
            await Send(connection, 0, 1766, run.Wisdom.Preview, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Paid)) return;
        }
        ushort[] deaths = run.Dead.ToArray();
        await InstallRoom(connection, run, ct,
            layered: run.Layer >= 0 ? (byte)1 : (byte)0,
            forceFull: true);
        if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Paid)) return;
        run.Dead.UnionWith(deaths);
        await SendDungeonUserStateAsync(connection, character.Id, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Paid)) return;
        _log.Write(ProtocolLogLevel.Info, "DUNGEON",
            $"R159 durable restore run={run.RunId} dungeon={run.Profile.Id} room={run.Room} layer={run.Layer}",
            connection.ConnectionId);
    }

    private static string PaidDungeonRulesHashR159(QuestAdventureProfile profile, string kind)
    {
        var text = new StringBuilder($"cn110-paid-r159-v1/{kind}/{profile.Id}/{profile.Quest}/{profile.Difficulty}");
        text.Append('/').Append(profile.SelectionHex).Append('/').Append(profile.RewardsHex);
        foreach (QuestAdventureRoom room in profile.Rooms)
        {
            text.Append('/').Append(room.Map.MapId).Append(':').Append(room.StatusHex);
            foreach (QuestAdventureRoom layer in room.Layers)
                text.Append('/').Append(layer.Map.MapId).Append(':').Append(layer.StatusHex);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
