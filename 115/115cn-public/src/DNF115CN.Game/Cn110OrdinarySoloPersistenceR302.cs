#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed class OrdinarySoloBindingR302(
        SqliteAdventureStore store, long account, long character,
        Cn115DungeonEntry selection, string pvf, string rules, long revision)
    {
        internal SqliteAdventureStore Store { get; } = store;
        internal long Account { get; } = account;
        internal long Character { get; } = character;
        internal Cn115DungeonEntry Selection { get; } = selection;
        internal string Pvf { get; } = pvf;
        internal string Rules { get; } = rules;
        internal long Revision { get; set; } = revision;
        internal bool Writable { get; set; } = true;
    }

    private static readonly ConditionalWeakTable<QuestAdventureState, OrdinarySoloBindingR302>
        OrdinarySoloPersistenceR302 = new();

    public SqliteAdventureStore? OrdinarySoloStoreR302 { get; set; }
    public string? OrdinarySoloPvfR302 { get; set; }

    private void RememberOrdinarySoloR302(
        GameConnectionState connection, CharacterRecord character, QuestAdventureState run,
        Cn115DungeonEntry selection)
    {
        if (Cn110OrdinaryEntriesR98.TryGetValue(run, out _) && run.OrdinaryPartyR175 == null &&
            !run.Profile.IsTrainingRoom && !Cn110SpecialSharedRunsR118.TryGetValue(run, out _))
        {
            run.FreezeAccess(GmDrops ?? Fatigue?.GmDrops);
        }
        if (OrdinarySoloStoreR302 is not { } store || string.IsNullOrWhiteSpace(OrdinarySoloPvfR302) ||
            !Cn110OrdinaryEntriesR98.TryGetValue(run, out _) || run.OrdinaryPartyR175 != null ||
            run.Profile.IsTrainingRoom || Cn110SpecialSharedRunsR118.TryGetValue(run, out _)) return;
        string rules = OrdinarySoloRulesR302(run.Profile);
        var binding = new OrdinarySoloBindingR302(store, character.AccountId, character.Id,
            selection, OrdinarySoloPvfR302!, rules, -1);
        byte[] payload = run.CaptureOrdinarySoloR302(binding.Account, binding.Character,
            binding.Selection, binding.Pvf, binding.Rules);
        long? revision = store.CreatePaidDungeonR159(binding.Account, binding.Character,
            new AdventureCheckpoint(run.RunId, -1, payload));
        if (!revision.HasValue)
        {
            _log.Write(ProtocolLogLevel.Warn, "DUNGEON",
                $"R302 ordinary checkpoint rejected run={run.RunId}", connection.ConnectionId);
            return;
        }
        binding.Revision = revision.Value;
        OrdinarySoloPersistenceR302.Remove(run);
        OrdinarySoloPersistenceR302.Add(run, binding);
        run.Revision = revision.Value;
    }

    private static void SaveDurableOrdinarySoloR302(QuestAdventureState run)
    {
        if (!OrdinarySoloPersistenceR302.TryGetValue(run, out OrdinarySoloBindingR302? binding) ||
            !binding.Writable || binding.Revision < 0) return;
        byte[] payload = run.CaptureOrdinarySoloR302(binding.Account, binding.Character,
            binding.Selection, binding.Pvf, binding.Rules);
        if (binding.Store.Save(binding.Account, binding.Character,
            new AdventureCheckpoint(run.RunId, binding.Revision, payload)))
        {
            binding.Revision++;
            run.Revision = binding.Revision;
        }
        else binding.Writable = false;
    }

    private static void CloseOrdinarySoloR302(QuestAdventureState run)
    {
        if (!OrdinarySoloPersistenceR302.TryGetValue(run, out OrdinarySoloBindingR302? binding) ||
            !binding.Writable || binding.Revision < 0) return;
        byte[] payload = run.CaptureOrdinarySoloR302(binding.Account, binding.Character,
            binding.Selection, binding.Pvf, binding.Rules);
        bool saved = binding.Store.Save(binding.Account, binding.Character,
            new AdventureCheckpoint(run.RunId, binding.Revision, payload, Closed: true));
        binding.Writable = false;
        if (saved) { binding.Revision++; run.Revision = binding.Revision; }
    }

    private async Task<bool> ResumeOrdinarySoloR302Async(
        GameConnectionState connection, CharacterRecord character, QuestAdventureProfile profile,
        Cn115DungeonEntry selection, CancellationToken ct)
    {
        if (OrdinarySoloStoreR302 is not { } store || string.IsNullOrWhiteSpace(OrdinarySoloPvfR302) ||
            !profile.Ordinary || profile.IsTrainingRoom || profile.IsBoostUpTraining || profile.IsWeiyang ||
            profile.Tournament != null) return false;
        SavedAdventure? saved = store.Find(character.AccountId, character.Id);
        if (saved == null || saved.Closed || !QuestAdventureState.IsOrdinarySoloR302(saved.Payload)) return false;
        string rules = OrdinarySoloRulesR302(profile);
        QuestAdventureState.OrdinarySoloIdentityR302 identity;
        try { identity = QuestAdventureState.InspectOrdinarySoloR302(saved.Payload); }
        catch (InvalidDataException) { store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId); return false; }
        if (identity.Account != character.AccountId || identity.Character != character.Id ||
            identity.Selection != selection || identity.PvfFingerprint != OrdinarySoloPvfR302 ||
            identity.RulesHash != rules)
        {
            store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId);
            return false;
        }
        QuestAdventureState run;
        try
        {
            run = QuestAdventureState.RestoreOrdinarySoloR302(saved, character.AccountId,
                character.Id, selection, OrdinarySoloPvfR302!, rules);
        }
        catch (InvalidDataException) { store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId); return false; }
        if (run.OrdinaryFatigue == null && run.LegacySnapshotMissingFrozenAccess)
        {
            run.OrdinaryFatigue = OrdinaryFatigue?.Find(run.Profile);
        }
        OrdinarySoloPersistenceR302.Remove(run);
        OrdinarySoloPersistenceR302.Add(run, new(store, character.AccountId, character.Id,
            selection, OrdinarySoloPvfR302!, rules, saved.Revision));
        connection.PendingQuestContinuation = null;
        connection.PreviousQuestSettlement = null;
        connection.QuestContinuationRetryRequested = false;
        connection.ReturnedQuestCinematic = null;
        connection.PendingNpcRangeCallbacks.Clear();
        connection.QuestDungeonMenu = false;
        connection.QuestAdventure = run;
        AdvanceRestoredAdventureCounters(connection, run);
        var resumeOwnerR1400Ordinary = Cn110TownReturnOwnershipR780.Capture(
            connection, run, character.AccountId, character.Id);
        if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Ordinary)) return true;
        run.PrepareAiReconnect();
        await Send(connection, 0, 28, Convert.FromHexString(run.Profile.InfoHex), ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Ordinary)) return true;
        await InstallRoom(connection, run, ct, layered: run.Layer >= 0 ? (byte)1 : (byte)0, forceFull: true);
        if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Ordinary)) return true;
        await SendDungeonUserStateAsync(connection, character.Id, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Ordinary)) return true;
        if (run.Settled)
        {
            await ReplayOrdinarySettlementR92Async(connection, character, run, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Ordinary)) return true;
        }
        _log.Write(ProtocolLogLevel.Info, "DUNGEON",
            $"R302 restored ordinary run={run.RunId} room={run.Room} layer={run.Layer} settled={run.Settled}",
            connection.ConnectionId);
        return true;
    }

    private static string OrdinarySoloRulesR302(QuestAdventureProfile profile)
    {
        var text = new StringBuilder($"cn110-ordinary-solo-r302/{profile.Id}/{profile.Difficulty}/{profile.Quest}");
        foreach (QuestAdventureRoom room in profile.Rooms)
        {
            text.Append('/').Append(room.Map.MapId);
            foreach (QuestAdventureRoom layer in room.Layers) text.Append(':').Append(layer.Map.MapId);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
