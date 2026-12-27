#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed class Cn110BoostUpBindingR246(
        SqliteAdventureStore store, long account, long character,
        Cn115DungeonEntry selection, BoostUpTrainingState training,
        string rules, long revision)
    {
        internal SqliteAdventureStore Store { get; } = store;
        internal long Account { get; } = account;
        internal long Character { get; } = character;
        internal Cn115DungeonEntry Selection { get; } = selection;
        internal BoostUpTrainingState Training { get; } = training;
        internal string Rules { get; } = rules;
        internal long Revision { get; set; } = revision;
        internal bool Writable { get; set; } = true;
    }

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110BoostUpBindingR246>
        Cn110BoostUpPersistenceR246 = new();

    private void RememberBoostUpR246(
        GameConnectionState connection, CharacterRecord character,
        QuestAdventureState run, Cn115DungeonEntry selection)
    {
        if (!run.Profile.IsBoostUpTraining || Training?.State(character) is not { } training ||
            PaidDungeonStoreR159 is not { } store) return;
        string rules = BoostUpRulesR246(run.Profile, training);
        var binding = new Cn110BoostUpBindingR246(store, character.AccountId, character.Id,
            selection, training, rules, -1);
        Cn110BoostUpPersistenceR246.Remove(run);
        Cn110BoostUpPersistenceR246.Add(run, binding);
        long? revision = store.CreatePaidDungeonR159(character.AccountId, character.Id,
            new AdventureCheckpoint(run.RunId, -1,
                run.CaptureBoostUpR246(character.AccountId, character.Id, selection, training, rules)));
        if (!revision.HasValue)
        {
            binding.Writable = false;
            _log.Write(ProtocolLogLevel.Warn, "TRAINING",
                $"R246 checkpoint create rejected run={run.RunId}", connection.ConnectionId);
            return;
        }
        binding.Revision = revision.Value;
        run.Revision = revision.Value;
    }

    private static void SaveBoostUpR246(QuestAdventureState run)
    {
        if (!Cn110BoostUpPersistenceR246.TryGetValue(run, out var binding) ||
            !binding.Writable || binding.Revision < 0) return;
        byte[] payload = run.CaptureBoostUpR246(binding.Account, binding.Character,
            binding.Selection, binding.Training, binding.Rules);
        if (binding.Store.Save(binding.Account, binding.Character,
            new AdventureCheckpoint(run.RunId, binding.Revision, payload)))
        {
            binding.Revision++;
            run.Revision = binding.Revision;
        }
        else binding.Writable = false;
    }

    private static void CloseBoostUpR246(QuestAdventureState run)
    {
        if (!Cn110BoostUpPersistenceR246.TryGetValue(run, out var binding) ||
            !binding.Writable || binding.Revision < 0) return;
        byte[] payload = run.CaptureBoostUpR246(binding.Account, binding.Character,
            binding.Selection, binding.Training, binding.Rules);
        binding.Store.Save(binding.Account, binding.Character,
            new AdventureCheckpoint(run.RunId, binding.Revision, payload, Closed: true));
        binding.Writable = false;
    }

    private async Task<bool> ResumeBoostUpR246Async(
        GameConnectionState connection, CharacterRecord character,
        QuestAdventureProfile current, Cn115DungeonEntry selection,
        CancellationToken ct)
    {
        if (!current.IsBoostUpTraining || Training is not { } trainingService ||
            trainingService.State(character) is not { } training || PaidDungeonStoreR159 is not { } store)
            return false;
        SavedAdventure? saved = store.Find(character.AccountId, character.Id);
        if (saved == null || saved.Closed || !QuestAdventureState.IsBoostUpR246(saved.Payload)) return false;
        QuestAdventureState.Cn110BoostUpIdentityR246 identity;
        try { identity = QuestAdventureState.InspectBoostUpR246(saved.Payload); }
        catch (InvalidDataException) { store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId); return false; }
        string rules = BoostUpRulesR246(current, training);
        if (identity.Account != character.AccountId || identity.Character != character.Id ||
            identity.Selection != selection || identity.TrainingRun != training.Run ||
            identity.TrainingFingerprint != training.Fingerprint || identity.RulesHash != rules)
        {
            store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId);
            return false;
        }
        QuestAdventureState run;
        try { run = QuestAdventureState.RestoreBoostUpR246(saved, character.AccountId, character.Id,
            selection, training.Run, training.Fingerprint, rules); }
        catch (InvalidDataException) { store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId); return false; }
        if (!trainingService.BindBattle(connection, character, run)) return false;
        var binding = new Cn110BoostUpBindingR246(store, character.AccountId, character.Id,
            selection, training, rules, saved.Revision);
        Cn110BoostUpPersistenceR246.Remove(run);
        Cn110BoostUpPersistenceR246.Add(run, binding);
        connection.QuestAdventure = run;
        AdvanceRestoredAdventureCounters(connection, run);
        connection.QuestDungeonMenu = false;
        connection.PendingQuestContinuation = null;
        connection.PreviousQuestSettlement = null;
        connection.QuestContinuationRetryRequested = false;
        connection.ReturnedQuestCinematic = null;
        connection.PendingNpcRangeCallbacks.Clear();
        await Send(connection, 0, 28, Convert.FromHexString(run.Profile.InfoHex), ct);
        ushort[] deaths = run.Dead.ToArray();
        await InstallRoom(connection, run, ct, layered: run.Layer >= 0 ? (byte)1 : (byte)0, forceFull: true);
        run.Dead.UnionWith(deaths);
        await SendDungeonUserStateAsync(connection, character.Id, ct);
        if (run.Clear && run.Settled)
        {
            byte[] result = Convert.FromHexString(run.Profile.ResultHex);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(9), checked((ushort)character.Id));
            await Send(connection, 0, 34, result, ct);
            await connection.Sink.SendAsync(_progression.BuildExperienceFrame(connection, character),
                "CN115 restored BoostUp experience", ct);
            await Send(connection, 0, 35,
                DungeonRewardsCn115.Common(Convert.FromHexString(run.Profile.RewardsHex), 0u, 0u, 0u),
                ct, compressed: true);
        }
        _log.Write(ProtocolLogLevel.Info, "TRAINING",
            $"R246 restored run={run.RunId} dungeon={run.Profile.Id} room={run.Room} settled={run.Settled}",
            connection.ConnectionId);
        return true;
    }

    private bool HasBoostUpRecoveryR246(
        CharacterRecord character, Cn115DungeonEntry selection)
    {
        if (Training?.State(character) is not { } training || PaidDungeonStoreR159 is not { } store)
            return false;
        SavedAdventure? saved = store.Find(character.AccountId, character.Id);
        if (saved == null || saved.Closed || !QuestAdventureState.IsBoostUpR246(saved.Payload)) return false;
        try
        {
            QuestAdventureState.Cn110BoostUpIdentityR246 identity =
                QuestAdventureState.InspectBoostUpR246(saved.Payload);
            return identity.Account == character.AccountId && identity.Character == character.Id &&
                identity.Selection == selection && identity.TrainingRun == training.Run &&
                identity.TrainingFingerprint == training.Fingerprint;
        }
        catch (InvalidDataException) { return false; }
    }

    private static string BoostUpRulesR246(QuestAdventureProfile profile, BoostUpTrainingState training)
    {
        var text = new StringBuilder($"cn110-boost-up-r246-v1/{profile.Id}/{profile.Difficulty}/{training.Fingerprint}/{training.Run}");
        text.Append('/').Append(profile.SelectionHex).Append('/').Append(profile.ResultHex).Append('/').Append(profile.RewardsHex);
        foreach (QuestAdventureRoom room in profile.Rooms)
            text.Append('/').Append(room.Map.MapId).Append(':').Append(room.StatusHex);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
