#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record StoryMovieR319(int Room, short[] Position, int? Movie, byte? MoveX, byte? MoveY);
    private sealed record StoryGraphR319(int Room, byte Layered, short[]? Position);
    private sealed record StoryLayerR319(int Room, int Layer, byte Layered, short[] Position);
    private sealed record StoryVisitR319(int Room, short[] Position);
    private sealed record StoryIdentityR319(long Account, long Character, Cn115DungeonEntry Selection,
        string PvfFingerprint, string RulesHash);
    private sealed record StoryPayloadR319(
        int Version, string Kind, long Account, long Character, Cn115DungeonEntry Selection,
        string PvfFingerprint, string RulesHash, byte[] State,
        byte[]? PendingObjective, byte[]? PendingOdysseyExit, int? VisitingWarpRoom,
        int[] ReturnedWarps, DeferredQuestWarp? PendingWarpMove,
        StoryMovieR319? Movie, StoryGraphR319? Graph, StoryLayerR319? Layer,
        StoryVisitR319? Visit, bool? WeeklySettlementApplied);

    private sealed class StoryBindingR319(SqliteAdventureStore store, long account, long character,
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

    private static readonly ConditionalWeakTable<QuestAdventureState, StoryBindingR319> StoryBindingsR319 = new();

    public SqliteAdventureStore? StorySoloStoreR319 { get; set; }
    public string? StorySoloPvfR319 { get; set; }

    private void RememberStorySoloR319(GameConnectionState connection, CharacterRecord character,
        QuestAdventureState run, Cn115DungeonEntry selection)
    {
        if (StorySoloStoreR319 is not { } store || string.IsNullOrWhiteSpace(StorySoloPvfR319) ||
            !IsStorySoloR319(run) || run.OrdinaryPartyR175 != null ||
            Cn110SpecialSharedRunsR118.TryGetValue(run, out _)) return;
        string rules = StoryRulesR319(run.Profile);
        var binding = new StoryBindingR319(store, character.AccountId, character.Id,
            selection, StorySoloPvfR319!, rules, -1);
        long? revision = store.CreatePaidDungeonR159(binding.Account, binding.Character,
            new AdventureCheckpoint(run.RunId, -1, CaptureStoryR319(run, binding)));
        if (!revision.HasValue)
        {
            _log.Write(ProtocolLogLevel.Warn, "DUNGEON",
                $"R319 story checkpoint rejected run={run.RunId}", connection.ConnectionId);
            return;
        }
        binding.Revision = revision.Value;
        StoryBindingsR319.Remove(run);
        StoryBindingsR319.Add(run, binding);
        run.Revision = revision.Value;
    }

    private static void SaveDurableStorySoloR319(QuestAdventureState run)
    {
        if (!StoryBindingsR319.TryGetValue(run, out StoryBindingR319? binding) ||
            !binding.Writable || binding.Revision < 0) return;
        if (binding.Store.Save(binding.Account, binding.Character,
            new AdventureCheckpoint(run.RunId, binding.Revision, CaptureStoryR319(run, binding))))
        {
            binding.Revision++;
            run.Revision = binding.Revision;
        }
        else binding.Writable = false;
    }

    private static void CloseStorySoloR319(QuestAdventureState run)
    {
        if (!StoryBindingsR319.TryGetValue(run, out StoryBindingR319? binding) ||
            !binding.Writable || binding.Revision < 0) return;
        bool saved = binding.Store.Save(binding.Account, binding.Character,
            new AdventureCheckpoint(run.RunId, binding.Revision, CaptureStoryR319(run, binding), Closed: true));
        binding.Writable = false;
        if (saved) { binding.Revision++; run.Revision = binding.Revision; }
    }

    private async Task<bool> ResumeStorySoloR319Async(GameConnectionState connection,
        CharacterRecord character, QuestAdventureProfile profile, Cn115DungeonEntry selection,
        CancellationToken ct)
    {
        if (StorySoloStoreR319 is not { } store || string.IsNullOrWhiteSpace(StorySoloPvfR319) ||
            !IsStoryProfileR319(profile)) return false;
        SavedAdventure? saved = store.Find(character.AccountId, character.Id);
        if (saved == null || saved.Closed || !IsStoryPayloadR319(saved.Payload)) return false;
        StoryPayloadR319 payload;
        try { payload = ReadStoryR319(saved.Payload); }
        catch (InvalidDataException) { store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId); return false; }
        string rules = StoryRulesR319(profile);
        if (payload.Account != character.AccountId || payload.Character != character.Id ||
            payload.Selection != selection || payload.PvfFingerprint != StorySoloPvfR319 ||
            payload.RulesHash != rules)
        {
            store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId);
            return false;
        }
        QuestAdventureState run;
        try { run = RestoreStoryR319(saved, payload, profile); }
        catch (InvalidDataException) { store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId); return false; }
        if (run.OrdinaryFatigue == null && run.LegacySnapshotMissingFrozenAccess)
        {
            run.OrdinaryFatigue = OrdinaryFatigue?.Find(run.Profile);
        }
        StoryBindingsR319.Remove(run);
        StoryBindingsR319.Add(run, new(store, character.AccountId, character.Id, selection,
            StorySoloPvfR319!, rules, saved.Revision));
        connection.PendingQuestContinuation = null;
        connection.PreviousQuestSettlement = null;
        connection.QuestContinuationRetryRequested = false;
        connection.ReturnedQuestCinematic = null;
        connection.PendingNpcRangeCallbacks.Clear();
        connection.QuestDungeonMenu = false;
        connection.QuestAdventure = run;
        AdvanceRestoredAdventureCounters(connection, run);
        var resumeOwnerR1400Story = Cn110TownReturnOwnershipR780.Capture(
            connection, run, character.AccountId, character.Id);
        if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Story)) return true;
        run.PrepareAiReconnect();
        await Send(connection, 0, 28, Convert.FromHexString(run.Profile.InfoHex), ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Story)) return true;
        await InstallRoom(connection, run, ct, run.Layer >= 0 ? (byte)1 : (byte)0, forceFull: true);
        if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Story)) return true;
        await SendDungeonUserStateAsync(connection, character.Id, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Story)) return true;
        if (run.Settled)
        {
            await ReplayStorySettlementR114Async(connection, character, run, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, resumeOwnerR1400Story)) return true;
        }
        _log.Write(ProtocolLogLevel.Info, "DUNGEON",
            $"R319 restored story run={run.RunId} quest={run.Profile.Quest} room={run.Room} layer={run.Layer} settled={run.Settled}",
            connection.ConnectionId);
        return true;
    }

    private static bool IsStoryProfileR319(QuestAdventureProfile profile) =>
        !profile.Ordinary && profile.Quest != 0 && !profile.IsWeiyang && !profile.IsBoostUpTraining &&
        !profile.IsTrainingRoom && profile.Tournament == null;

    private static bool IsStorySoloR319(QuestAdventureState run) =>
        IsStoryProfileR319(run.Profile) && run.Legion == null && run.Raid == null;

    private static byte[] CaptureStoryR319(QuestAdventureState run, StoryBindingR319 binding)
    {
        Cn110StoryMovieWarpsR107.TryGetValue(run, out Cn110StoryMovieWarpReceiptR107? movie);
        Cn110StoryGraphRoomMovesR110.TryGetValue(run, out Cn110StoryGraphRoomMoveReceiptR110? graph);
        Cn110StoryLayerMovesR111.TryGetValue(run, out Cn110StoryLayerMoveReceiptR111? layer);
        Cn110StorySceneVisitsR112.TryGetValue(run, out Cn110StorySceneVisitReceiptR112? visit);
        Cn110StorySettlementsR114.TryGetValue(run, out Cn110StorySettlementReceiptR114? settlement);
        return JsonSerializer.SerializeToUtf8Bytes(new StoryPayloadR319(
            1, "cn110-story-solo-r319", binding.Account, binding.Character, binding.Selection,
            binding.Pvf, binding.Rules,
            run.CapturePaidDungeonR159(binding.Account, binding.Character,
                binding.Selection.Mode, binding.Selection.Practice, binding.Rules),
            run.PendingObjectiveRequest?.ToArray(), run.PendingOdysseyExitRequest?.ToArray(),
            run.VisitingWarpRoom, run.ReturnedWarps.Order().ToArray(), run.PendingWarpMove,
            movie == null ? null : new(movie.Room, movie.Position.ToArray(), movie.Movie, movie.MoveX, movie.MoveY),
            graph == null ? null : new(graph.Room, graph.Layered, graph.Position?.ToArray()),
            layer == null ? null : new(layer.Room, layer.Layer, layer.Layered, layer.Position.ToArray()),
            visit == null ? null : new(visit.Room, visit.Position.ToArray()),
            settlement?.WeeklySettlementApplied));
    }

    private static QuestAdventureState RestoreStoryR319(SavedAdventure saved,
        StoryPayloadR319 payload, QuestAdventureProfile expected)
    {
        if (payload.PvfFingerprint.Length != 64 || payload.RulesHash != StoryRulesR319(expected) ||
            payload.Selection.Dungeon != expected.Id || payload.Selection.Quest != expected.Quest ||
            payload.ReturnedWarps.Any(room => room < 0 || room >= expected.Rooms.Length))
            throw new InvalidDataException("R319 story identity changed");
        QuestAdventureState run = QuestAdventureState.RestorePaidDungeonR159(
            new SavedAdventure(saved.RunId, saved.Revision, payload.State, saved.Closed),
            payload.Account, payload.Character, payload.Selection, payload.RulesHash);
        if (!IsStorySoloR319(run) || StoryRulesR319(run.Profile) != payload.RulesHash)
            throw new InvalidDataException("R319 story profile changed");
        run.PendingObjectiveRequest = payload.PendingObjective?.ToArray();
        run.PendingOdysseyExitRequest = payload.PendingOdysseyExit?.ToArray();
        run.VisitingWarpRoom = payload.VisitingWarpRoom;
        run.ReturnedWarps.UnionWith(payload.ReturnedWarps);
        run.PendingWarpMove = payload.PendingWarpMove;
        if (payload.Movie is { } movie)
        {
            byte[]? move = movie.MoveX.HasValue && movie.MoveY.HasValue ? [movie.MoveX.Value, movie.MoveY.Value] : null;
            RememberStoryMovieWarpR107(run, movie.Room, movie.Position, movie.Movie, move);
        }
        if (payload.Graph is { } graph) RememberStoryGraphRoomMoveR110(run, graph.Room, graph.Layered, graph.Position);
        if (payload.Layer is { } layer) RememberStoryLayerMoveR111(run, layer.Room, layer.Layer, layer.Layered, layer.Position);
        if (payload.Visit is { } visit) RememberStorySceneVisitR112(run, visit.Room, visit.Position);
        if (payload.WeeklySettlementApplied.HasValue)
            RememberStorySettlementR114(run, payload.WeeklySettlementApplied.Value);
        return run;
    }

    private static bool IsStoryPayloadR319(byte[] bytes)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            return document.RootElement.TryGetProperty("Version", out JsonElement version) && version.GetInt32() == 1 &&
                document.RootElement.TryGetProperty("Kind", out JsonElement kind) && kind.GetString() == "cn110-story-solo-r319";
        }
        catch (JsonException) { return false; }
    }

    private static StoryPayloadR319 ReadStoryR319(byte[] bytes)
    {
        try
        {
            StoryPayloadR319 payload = JsonSerializer.Deserialize<StoryPayloadR319>(bytes)
                ?? throw new InvalidDataException("Missing R319 story snapshot");
            if (payload.Version != 1 || payload.Kind != "cn110-story-solo-r319" ||
                payload.State == null || payload.State.Length == 0 || payload.ReturnedWarps == null)
                throw new InvalidDataException("Unsupported R319 story snapshot");
            return payload;
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid R319 story snapshot", ex); }
    }

    private static string StoryRulesR319(QuestAdventureProfile profile)
    {
        string source = "cn110-story-solo-r319/" + JsonSerializer.Serialize(profile);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
    }
}
