#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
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
    private const int Cn110SpecialRulePayloadVersionR151 = 1;

    private sealed record Cn110SpecialRuleSceneR151(int Room, int Layer);

    private sealed record Cn110SpecialRulePayloadR151(
        int Version,
        string RunId,
        long Account,
        long Character,
        string TeamHash,
        string RulesHash,
        int ChannelType,
        uint Dungeon,
        byte Difficulty,
        bool Practice,
        int Room,
        int Layer,
        Cn110SpecialRuleSceneR151[] Scenes,
        uint[] RouteMaps,
        int[] TrialBossOrder,
        string[] LifeRequests,
        int Revives,
        DateTimeOffset Deadline,
        bool Failed,
        bool Clear,
        bool Settled,
        int Mode,
        Cn110SpecialRuleSnapshotR143? Result,
        int ReviveBonus = 0);

    private sealed class Cn110SpecialRulePersistenceBindingR151(
        SqliteSpecialDungeonStore store,
        SpecialDungeonOwner owner,
        string content,
        string rulesHash,
        string teamHash,
        long revision)
    {
        internal SqliteSpecialDungeonStore Store { get; } = store;
        internal SpecialDungeonOwner Owner { get; } = owner;
        internal string Content { get; } = content;
        internal string RulesHash { get; } = rulesHash;
        internal string TeamHash { get; } = teamHash;
        internal long Revision { get; set; } = revision;
        internal bool Writable { get; set; } = true;
    }

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110SpecialRulePersistenceBindingR151>
        Cn110SpecialRulePersistenceR151 = new();

    public SqliteSpecialDungeonStore? SpecialRuleStoreR151 { get; set; }

    private void StartSpecialRulePersistenceR151(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run,
        Cn110SpecialRuleStateR143 state)
    {
        SqliteSpecialDungeonStore? store = SpecialRuleStoreR151;
        if (store == null) return;
        var owner = new SpecialDungeonOwner(character.AccountId, character.Id);
        string content = SpecialRuleContentR151(state.ChannelType);
        string rules = SpecialRuleHashR151(run.Profile, state.ChannelType);
        string team = SpecialRuleTeamHashR151(connection, character.Id);
        var binding = new Cn110SpecialRulePersistenceBindingR151(store, owner, content, rules, team, -1);
        Cn110SpecialRulePersistenceR151.Remove(run);
        Cn110SpecialRulePersistenceR151.Add(run, binding);
        byte[] payload = CaptureSpecialRulePayloadR151(run, state, binding);
        long? revision = store.CreateSpecialRuleR151(
            owner,
            new SpecialDungeonCheckpoint(run.RunId, content, rules, -1, payload));
        if (!revision.HasValue)
        {
            binding.Writable = false;
            _log.Write(ProtocolLogLevel.Warn, "SPECIAL",
                $"R151 checkpoint create rejected run={run.RunId} dungeon={run.Profile.Id}",
                connection.ConnectionId);
            return;
        }
        binding.Revision = revision.Value;
    }

    private static void PersistSpecialRulesR151(QuestAdventureState run)
    {
        if (!Cn110SpecialRuleRunsR143.TryGetValue(run, out Cn110SpecialRuleStateR143? state) ||
            !Cn110SpecialRulePersistenceR151.TryGetValue(run, out Cn110SpecialRulePersistenceBindingR151? binding) ||
            !binding.Writable || binding.Revision < 0)
        {
            return;
        }
        byte[] payload = CaptureSpecialRulePayloadR151(run, state, binding);
        long? revision = binding.Store.UpdateSpecialRuleR151(
            binding.Owner,
            new SpecialDungeonCheckpoint(run.RunId, binding.Content, binding.RulesHash, binding.Revision, payload));
        if (revision.HasValue) binding.Revision = revision.Value;
        else binding.Writable = false;
    }

    private static void CloseSpecialRulesR151(QuestAdventureState run)
    {
        if (!Cn110SpecialRuleRunsR143.TryGetValue(run, out Cn110SpecialRuleStateR143? state) ||
            !Cn110SpecialRulePersistenceR151.TryGetValue(run, out Cn110SpecialRulePersistenceBindingR151? binding) ||
            !binding.Writable || binding.Revision < 0)
        {
            return;
        }
        byte[] payload = CaptureSpecialRulePayloadR151(run, state, binding);
        bool closed = binding.Store.CloseSpecialRuleR151(
            binding.Owner,
            new SpecialDungeonCheckpoint(run.RunId, binding.Content, binding.RulesHash, binding.Revision, payload));
        binding.Writable = false;
        if (closed) binding.Revision++;
    }

    private async Task<bool> ResumeSpecialRulesR151Async(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureProfile profile,
        Cn115DungeonEntry selection,
        CancellationToken ct)
    {
        SqliteSpecialDungeonStore? store = SpecialRuleStoreR151;
        if (store == null) return false;
        int? channelType = SpecialChannelTown?.SharedRuntime(
            connection,
            character,
            profile.Id,
            DateOnly.FromDateTime(Clock.GetLocalNow().DateTime));
        if (!channelType.HasValue) return false;

        var owner = new SpecialDungeonOwner(character.AccountId, character.Id);
        SavedSpecialDungeon? saved = store.Find(owner.Account, owner.Character);
        if (saved == null) return false;
        if (!saved.Content.StartsWith("cn110-rule:", StringComparison.Ordinal)) return false;

        string content = SpecialRuleContentR151(channelType.Value);
        string rules = SpecialRuleHashR151(profile, channelType.Value);
        string team = SpecialRuleTeamHashR151(connection, character.Id);
        Cn110SpecialRulePayloadR151? payload = null;
        try { payload = JsonSerializer.Deserialize<Cn110SpecialRulePayloadR151>(saved.Payload); }
        catch (JsonException) { }
        if (saved.Closed || saved.Content != content || saved.RulesHash != rules ||
            payload == null || !ValidSpecialRulePayloadR151(payload, saved, owner, profile, selection, channelType.Value, team) ||
            (channelType.Value == 101 && Clock.GetLocalNow() >= payload.Deadline))
        {
            store.RejectSpecialRuleR151(owner, saved.RunId);
            return false;
        }

        var run = new QuestAdventureState(profile)
        {
            RunId = saved.RunId,
            Room = payload.Room,
            Loaded = false,
            Clear = payload.Clear,
            Settled = payload.Settled,
            OrdinaryFatigue = OrdinaryFatigue?.Find(profile)
        };
        if (payload.Layer >= 0) run.Layer = payload.Layer;
        run.Visited.UnionWith(payload.Scenes.Select(scene => (scene.Room, scene.Layer)));
        run.LifeRequests.UnionWith(payload.LifeRequests);

        var state = new Cn110SpecialRuleStateR143(
            payload.ChannelType,
            payload.Dungeon,
            Clock.GetLocalNow(),
            payload.Deadline,
            payload.Mode,
            payload.TrialBossOrder.ToArray())
        {
            LastLifeRequestCount = CountSpecialRuleLifeEventsR143(payload.ChannelType, payload.LifeRequests),
            Revives = payload.Revives,
            ReviveBonus = Math.Clamp(payload.ReviveBonus, 0, 4),
            Failed = payload.Failed,
            Frozen = payload.Result
        };
        state.Scenes.UnionWith(payload.Scenes.Select(scene => (scene.Room, scene.Layer)));
        state.RouteMaps.AddRange(payload.RouteMaps);
        Cn110SpecialRuleRunsR143.Remove(run);
        Cn110SpecialRuleRunsR143.Add(run, state);
        Cn110SpecialSharedRunsR118.Remove(run);
        Cn110SpecialSharedRunsR118.Add(run,
            new Cn110SpecialSharedBindingR118(payload.ChannelType, payload.Dungeon,
                payload.ChannelType switch { 101 => "moon-lake", 122 => "final-trial", 130 => "ember-resistance", _ => "world-boss-infection" }));
        Cn110SpecialRulePersistenceR151.Remove(run);
        Cn110SpecialRulePersistenceR151.Add(run,
            new Cn110SpecialRulePersistenceBindingR151(store, owner, content, rules, team, saved.Revision));

        connection.PendingQuestContinuation = null;
        connection.PreviousQuestSettlement = null;
        connection.QuestContinuationRetryRequested = false;
        connection.ReturnedQuestCinematic = null;
        connection.PendingNpcRangeCallbacks.Clear();
        connection.QuestDungeonMenu = false;
        connection.QuestAdventure = run;
        if (run.Settled)
            await ReplaySpecialSharedCompletionR120Async(connection, character, run, ct);
        await Send(connection, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
        await InstallRoom(connection, run, ct,
            layered: run.Layer >= 0 ? (byte)1 : (byte)0,
            forceFull: true);
        await SendDungeonUserStateAsync(connection, character.Id, ct);
        _log.Write(ProtocolLogLevel.Info, "SPECIAL",
            $"R151 restored run={run.RunId} dungeon={run.Profile.Id} room={run.Room} layer={run.Layer}",
            connection.ConnectionId);
        return true;
    }

    private static bool ValidSpecialRulePayloadR151(
        Cn110SpecialRulePayloadR151 payload,
        SavedSpecialDungeon saved,
        SpecialDungeonOwner owner,
        QuestAdventureProfile profile,
        Cn115DungeonEntry selection,
        int channelType,
        string team)
    {
        if (payload.Version != Cn110SpecialRulePayloadVersionR151 || payload.RunId != saved.RunId ||
            saved.Owners.Length != 1 || saved.Owners[0] != owner ||
            payload.Account != owner.Account || payload.Character != owner.Character ||
            payload.TeamHash != team || payload.RulesHash != saved.RulesHash ||
            payload.ChannelType != channelType || payload.Dungeon != profile.Id ||
            payload.Difficulty != profile.Difficulty || payload.Practice != profile.IsPractice ||
            selection.Dungeon != profile.Id || selection.Difficulty != profile.Difficulty ||
            selection.Practice != profile.IsPractice ||
            payload.Scenes == null || payload.RouteMaps == null || payload.TrialBossOrder == null ||
            payload.LifeRequests == null || payload.Room < 0 || payload.Room >= profile.Rooms.Length ||
            payload.Layer < -1 || payload.Layer >= profile.Rooms[payload.Room].Layers.Length ||
            payload.Scenes.Any(scene => scene.Room < 0 || scene.Room >= profile.Rooms.Length ||
                scene.Layer < -1 || scene.Layer >= profile.Rooms[scene.Room].Layers.Length) ||
            payload.RouteMaps.Length > 12 || payload.LifeRequests.Length > 64 ||
            payload.Revives < 0 || payload.Revives > 64)
        {
            return false;
        }
        return channelType != 122 ||
            payload.TrialBossOrder.Order().SequenceEqual(new[] { 0, 1, 2 });
    }

    private static byte[] CaptureSpecialRulePayloadR151(
        QuestAdventureState run,
        Cn110SpecialRuleStateR143 state,
        Cn110SpecialRulePersistenceBindingR151 binding)
        => JsonSerializer.SerializeToUtf8Bytes(new Cn110SpecialRulePayloadR151(
            Cn110SpecialRulePayloadVersionR151,
            run.RunId,
            binding.Owner.Account,
            binding.Owner.Character,
            binding.TeamHash,
            binding.RulesHash,
            state.ChannelType,
            state.Dungeon,
            run.Profile.Difficulty,
            run.Profile.IsPractice,
            run.Room,
            run.Layer,
            state.Scenes.OrderBy(scene => scene.Room).ThenBy(scene => scene.Layer)
                .Select(scene => new Cn110SpecialRuleSceneR151(scene.Room, scene.Layer)).ToArray(),
            state.RouteMaps.ToArray(),
            state.TrialBossOrder.ToArray(),
            run.LifeRequests.Order(StringComparer.Ordinal).ToArray(),
            state.Revives,
            state.Deadline,
            state.Failed,
            run.Clear,
            run.Settled,
            state.Mode,
            state.Frozen,
            state.ReviveBonus));

    public bool AbandonSpecialRuleR151(CharacterRecord character)
    {
        SqliteSpecialDungeonStore? store = SpecialRuleStoreR151;
        if (store == null) return false;
        var owner = new SpecialDungeonOwner(character.AccountId, character.Id);
        SavedSpecialDungeon? saved = store.Find(owner.Account, owner.Character);
        if (saved == null || saved.Closed || !saved.Content.StartsWith("cn110-rule:", StringComparison.Ordinal))
            return false;
        store.RejectSpecialRuleR151(owner, saved.RunId);
        return true;
    }

    private static string SpecialRuleContentR151(int channelType) => channelType switch
    {
        101 => "cn110-rule:moon-lake",
        122 => "cn110-rule:final-trial",
        130 => "cn110-rule:ember-resistance",
        113 => "cn110-rule:world-boss-infection",
        _ => throw new InvalidDataException("Unsupported CN110 special-rule content")
    };

    private static string SpecialRuleHashR151(QuestAdventureProfile profile, int channelType)
    {
        var text = new StringBuilder($"cn110-special-rule-r151-v1/{channelType}/{profile.Id}/{profile.Difficulty}/{profile.IsPractice}");
        foreach (QuestAdventureRoom room in profile.Rooms)
        {
            text.Append('/').Append(room.Map.MapId).Append(':').Append(room.StatusHex);
            foreach (QuestAdventureRoom layer in room.Layers)
                text.Append('/').Append(layer.Map.MapId).Append(':').Append(layer.StatusHex);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static string SpecialRuleTeamHashR151(GameConnectionState connection, long character)
    {
        IEnumerable<long> published = connection.PublishedRoster == null
            ? Array.Empty<long>()
            : connection.PublishedRoster.Values;
        long[] members = published.Append(character).Distinct().Order().ToArray();
        byte[] bytes = new byte[members.Length * sizeof(long)];
        for (int index = 0; index < members.Length; index++)
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(index * sizeof(long)), members[index]);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}
