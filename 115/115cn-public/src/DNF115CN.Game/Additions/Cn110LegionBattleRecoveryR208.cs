#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115LegionPreparation
{
    internal void PersistBattleSceneR208(GameConnectionState connection, LegionBattle battle, string reason)
    {
        if (connection.Session.AccountId is not long account ||
            connection.Session.SelectedCharacterId is not long character)
            throw new InvalidDataException("Missing legion scene owner");
        var owner = new SpecialDungeonOwner(account, character);
        LegionRun current = RequiredRun(owner, battle.RunId, connection.ConnectionId);
        byte[] state = JsonSerializer.SerializeToUtf8Bytes(new
        {
            battle.RunId,
            battle.Attempt,
            current.Content,
            current.RulesHash,
            current.Difficulty,
            current.Phase,
            Members = battle.Members.OrderBy(member => member.Seat).Select(member => new
            {
                member.Account, member.Character, member.Seat, member.State.Room, member.State.Loaded,
                member.State.Clear, member.State.LegionPlacement,
                Layers = member.State.LayerCursors.OrderBy(pair => pair.Key).ToArray()
            }),
            Deaths = battle.Deaths.OrderBy(pair => pair.Key.Item1).ThenBy(pair => pair.Key.Item2)
                .Select(pair => new { pair.Key.Item1, pair.Key.Item2, Actors = pair.Value.Order().ToArray() })
        });
        string hash = Convert.ToHexString(SHA256.HashData(state));
        string key = $"battle-r208:{battle.Attempt}:{reason}:{hash}";
        byte[] identity = Encoding.UTF8.GetBytes(string.Join('|', battle.RunId, battle.Attempt,
            current.Content, current.RulesHash, current.Difficulty, current.Phase, reason, hash));
        var committed = runs.Execute(owner, battle.RunId, key, identity, Clock.GetUtcNow(), next =>
        {
            if (!next.Owns(account, character, connection.ConnectionId) ||
                next.Content != current.Content || next.RulesHash != current.RulesHash ||
                next.Difficulty != current.Difficulty || next.Phase != current.Phase ||
                next.Attempt != battle.Attempt)
                throw new InvalidDataException("Legion scene changed before persistence");
            next.RememberBattleR208(battle);
            return new LegionRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
        });
        if (committed is null)
            throw new InvalidDataException("Legion scene persistence conflicted");
    }

    private bool TryRestoreBattleR208(LegionRun run, out LegionBattle battle)
    {
        LegionRun.BattleCheckpointR208? saved = run.BattleSnapshotR208;
        if (saved is null)
        {
            battle = null!;
            return false;
        }
        int hpMult = saved.HpMultiplier > 0 ? saved.HpMultiplier : run.ApocalypseHpMultiplier;
        battle = new LegionBattle(run.Id.ToString("N"), run.Attempt, saved.Rules, hpMult);
        battle.DynamicActors.AddRange(saved.DynamicActors.Select(actor =>
            new LegionBattle.DynamicActor(actor.Room, actor.Actor, actor.Code, actor.Level, actor.Rank)));
        battle.InitializeMonsters();
        foreach (var room in saved.Deaths.GroupBy(death => (death.Room, death.Layer)))
            battle.Deaths[room.Key] = room.Select(death => death.Actor).ToHashSet();
        return true;
    }

    private static void ApplyRestoredMemberR208(LegionRun run, LegionBattle.Participant participant)
    {
        LegionRun.BattleCheckpointR208 saved = run.BattleSnapshotR208
            ?? throw new InvalidDataException("Missing durable legion battle scene");
        LegionRun.BattleMemberR208 member = saved.Members.Single(value =>
            value.Account == participant.Account && value.Character == participant.Character &&
            value.Seat == participant.Seat);
        participant.State.Room = member.Room;
        participant.State.LayerCursors.Clear();
        foreach (LegionRun.BattleLayerR208 layer in member.Layers)
            participant.State.LayerCursors.Add(layer.Room, layer.Layer);
        participant.State.LegionPlacement = member.Placement.ToArray();
        participant.State.Clear = member.Clear || run.State != LegionRun.RunState.Fighting;
        participant.State.Loaded = false; // a new connection must acknowledge its room again
    }
}
