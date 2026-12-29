#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class QuestAdventureState
{
    internal sealed record Cn110PaidIdentityR159(
        long Account,
        long Character,
        Cn115DungeonEntry Selection,
        string RulesHash,
        int? ParadoxCell,
        Guid? ParadoxToken);
    private sealed record Cn110PaidDeadR159(int Room, int Layer, ushort[] Actors);
    private sealed record Cn110PaidSceneR159(int Room, int Layer);
    private sealed record Cn110PaidDropR159(uint Key, int Room, int Layer, DungeonDropCn115.Drop Drop);

    private sealed record Cn110PaidPayloadR159(
        int Version,
        string Kind,
        long Account,
        long Character,
        uint Dungeon,
        byte Difficulty,
        byte Mode,
        bool Practice,
        string RulesHash,
        QuestAdventureProfile Profile,
        LegacyHellRun? LegacyHell,
        WisdomRun? Wisdom,
        Cn110ParadoxBattlesR26.Battle? Paradox,
        int Room,
        bool Loaded,
        bool Clear,
        bool Settled,
        bool Terminal,
        Dictionary<int, int> Layers,
        Cn110PaidDeadR159[] Dead,
        Cn110PaidSceneR159[] Visited,
        int[] ReturnedScenes,
        bool DeferredLayerMove,
        byte? EntryDirection,
        Cn110PaidDropR159[] Drops,
        uint[] Picked,
        Dictionary<uint, byte[]> PickupReplies,
        uint MonsterExperience,
        uint BossExperience,
        uint? ClearGold,
        bool ClearGoldClaimed,
        Dictionary<ushort, uint[]> DeathDrops,
        DungeonCharacterLife? Life,
        string[] LifeRequests,
        int[] ClearedPhysicalRooms,
        Cn115OrdinaryCards.Plan? Cards,
        PvfAbyssRewards.Prepared? Abyss,
        uint MonsterKills = 0,
        uint BossKills = 0,
        Cn110OrdinaryFatigue.Rule? OrdinaryFatigue = null,
        Cn110FrozenAccessSnapshot? FrozenAccess = null);

    internal byte[] CapturePaidDungeonR159(
        long account,
        long character,
        byte mode,
        bool practice,
        string rulesHash)
    {
        var payload = new Cn110PaidPayloadR159(
            1,
            "cn110-paid-r159",
            account,
            character,
            Profile.Id,
            Profile.Difficulty,
            mode,
            practice,
            rulesHash,
            Profile,
            LegacyHell,
            Wisdom,
            ParadoxBattle,
            Room,
            Loaded,
            Clear,
            Settled,
            TerminalSceneReached,
            new Dictionary<int, int>(LayerCursors),
            _dead.OrderBy(pair => pair.Key.Item1).ThenBy(pair => pair.Key.Item2)
                .Select(pair => new Cn110PaidDeadR159(pair.Key.Item1, pair.Key.Item2, pair.Value.Order().ToArray())).ToArray(),
            Visited.OrderBy(scene => scene.Room).ThenBy(scene => scene.Layer)
                .Select(scene => new Cn110PaidSceneR159(scene.Room, scene.Layer)).ToArray(),
            ReturnedScenes.Order().ToArray(),
            DeferredLayerMove,
            EntryDirection,
            Drops.OrderBy(pair => pair.Key).Select(pair => new Cn110PaidDropR159(
                pair.Key, pair.Value.Room, DropLayers.GetValueOrDefault(pair.Key, -1), pair.Value.Drop)).ToArray(),
            PickedDrops.Order().ToArray(),
            PickupReplies.ToDictionary(pair => pair.Key, pair => pair.Value),
            MonsterExperience,
            BossExperience,
            ClearGold,
            ClearGoldClaimed,
            new Dictionary<ushort, uint[]>(DeathDrops),
            Life,
            LifeRequests.Order(StringComparer.Ordinal).ToArray(),
            ClearedPhysicalRooms.Order().ToArray(),
            Cards,
            Abyss,
            MonsterKills,
            BossKills,
            OrdinaryFatigue,
            FrozenAccess);
        return JsonSerializer.SerializeToUtf8Bytes(payload);
    }

    internal static QuestAdventureState RestorePaidDungeonR159(
        SavedAdventure saved,
        long account,
        long character,
        Cn115DungeonEntry selection,
        string rulesHash)
    {
        Cn110PaidPayloadR159 payload;
        try { payload = JsonSerializer.Deserialize<Cn110PaidPayloadR159>(saved.Payload)
            ?? throw new InvalidDataException("Missing R159 paid-dungeon snapshot"); }
        catch (JsonException ex) { throw new InvalidDataException("Invalid R159 paid-dungeon snapshot", ex); }
        if (payload.Version != 1 || payload.Kind != "cn110-paid-r159" ||
            payload.Account != account || payload.Character != character ||
            payload.Dungeon != selection.Dungeon || payload.Difficulty != selection.Difficulty ||
            payload.Mode != selection.Mode || payload.Practice != selection.Practice ||
            payload.RulesHash != rulesHash || payload.Profile.Id != payload.Dungeon ||
            payload.Profile.Difficulty != payload.Difficulty ||
            payload.Room < 0 || payload.Room >= payload.Profile.Rooms.Length ||
            payload.Layers == null || payload.Dead == null || payload.Visited == null ||
            payload.ReturnedScenes == null || payload.Drops == null || payload.Picked == null ||
            payload.PickupReplies == null || payload.DeathDrops == null || payload.LifeRequests == null ||
            payload.ClearedPhysicalRooms == null ||
            payload.Layers.Any(pair => pair.Key < 0 || pair.Key >= payload.Profile.Rooms.Length ||
                pair.Value < -1 || pair.Value >= payload.Profile.Rooms[pair.Key].Layers.Length) ||
            payload.Dead.Any(dead => dead.Room < 0 || dead.Room >= payload.Profile.Rooms.Length ||
                dead.Layer < -1 || dead.Layer >= payload.Profile.Rooms[dead.Room].Layers.Length) ||
            payload.Visited.Any(scene => scene.Room < 0 || scene.Room >= payload.Profile.Rooms.Length ||
                scene.Layer < -1 || scene.Layer >= payload.Profile.Rooms[scene.Room].Layers.Length) ||
            payload.Drops.Any(drop => drop.Room < 0 || drop.Room >= payload.Profile.Rooms.Length ||
                drop.Layer < -1 || drop.Layer >= payload.Profile.Rooms[drop.Room].Layers.Length) ||
            (payload.FrozenAccess != null && payload.FrozenAccess.Access == null))
        {
            throw new InvalidDataException("R159 paid-dungeon snapshot does not match this entry");
        }

        foreach (Cn110PaidDeadR159 dead in payload.Dead)
        {
            QuestAdventureRoom room = dead.Layer < 0
                ? payload.Profile.Rooms[dead.Room]
                : payload.Profile.Rooms[dead.Room].Layers[dead.Layer];
            HashSet<ushort> actors = room.Map.Records
                .Select(row => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6))).ToHashSet();
            if (dead.Actors.Any(actor => !actors.Contains(actor)))
                throw new InvalidDataException("R159 death actor is outside its saved room");
        }

        var run = new QuestAdventureState(payload.Profile)
        {
            RunId = saved.RunId,
            Revision = saved.Revision,
            LegacyHell = payload.LegacyHell,
            Wisdom = payload.Wisdom,
            ParadoxBattle = payload.Paradox,
            Room = payload.Room,
            Loaded = false,
            Clear = payload.Clear,
            Settled = payload.Settled,
            TerminalSceneReached = payload.Terminal,
            DeferredLayerMove = payload.DeferredLayerMove,
            EntryDirection = payload.EntryDirection,
            MonsterExperience = payload.MonsterExperience,
            MonsterKills = payload.MonsterKills,
            BossExperience = payload.BossExperience,
            BossKills = payload.BossKills,
            ClearGold = payload.ClearGold,
            ClearGoldClaimed = payload.ClearGoldClaimed,
            Life = payload.Life,
            Cards = payload.Cards,
            Abyss = payload.Abyss,
            OrdinaryFatigue = payload.OrdinaryFatigue,
            FrozenAccess = payload.FrozenAccess,
            LegacySnapshotMissingFrozenAccess = payload.FrozenAccess == null
        };
        foreach (KeyValuePair<int, int> layer in payload.Layers) run.LayerCursors.Add(layer.Key, layer.Value);
        foreach (Cn110PaidDeadR159 dead in payload.Dead)
            run._dead.Add((dead.Room, dead.Layer), dead.Actors.ToHashSet());
        run.Visited.UnionWith(payload.Visited.Select(scene => (scene.Room, scene.Layer)));
        run.ReturnedScenes.UnionWith(payload.ReturnedScenes);
        foreach (Cn110PaidDropR159 drop in payload.Drops)
        {
            if (drop.Key != drop.Drop.Key) throw new InvalidDataException("R159 drop key changed");
            run.Drops.Add(drop.Key, (drop.Room, drop.Drop));
            run.DropLayers.Add(drop.Key, drop.Layer);
        }
        run.PickedDrops.UnionWith(payload.Picked);
        foreach (KeyValuePair<uint, byte[]> reply in payload.PickupReplies) run.PickupReplies.Add(reply.Key, reply.Value);
        foreach (KeyValuePair<ushort, uint[]> deathDrop in payload.DeathDrops) run.DeathDrops.Add(deathDrop.Key, deathDrop.Value);
        run.LifeRequests.UnionWith(payload.LifeRequests);
        run.ClearedPhysicalRooms.UnionWith(payload.ClearedPhysicalRooms);
        if (run.PickedDrops.Any(key => !run.Drops.ContainsKey(key)) ||
            run.DeathDrops.Values.SelectMany(keys => keys).Any(key => !run.Drops.ContainsKey(key)))
            throw new InvalidDataException("R159 saved drop reference is missing");
        return run;
    }

    internal static bool IsPaidDungeonR159(byte[] payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            return document.RootElement.TryGetProperty("Version", out JsonElement version) && version.GetInt32() == 1 &&
                document.RootElement.TryGetProperty("Kind", out JsonElement kind) && kind.GetString() == "cn110-paid-r159";
        }
        catch (JsonException) { return false; }
    }

    internal static Cn110PaidIdentityR159 InspectPaidDungeonR159(byte[] bytes)
    {
        Cn110PaidPayloadR159 payload;
        try { payload = JsonSerializer.Deserialize<Cn110PaidPayloadR159>(bytes)
            ?? throw new InvalidDataException("Missing R159 identity"); }
        catch (JsonException ex) { throw new InvalidDataException("Invalid R159 identity", ex); }
        if (payload.Version != 1 || payload.Kind != "cn110-paid-r159")
            throw new InvalidDataException("Unsupported R159 identity");
        return new Cn110PaidIdentityR159(
            payload.Account,
            payload.Character,
            new Cn115DungeonEntry(payload.Dungeon, payload.Profile.Quest, payload.Difficulty, payload.Mode, payload.Practice),
            payload.RulesHash,
            payload.Paradox?.Entry.Cell,
            payload.Paradox?.Entry.Token);
    }
}
