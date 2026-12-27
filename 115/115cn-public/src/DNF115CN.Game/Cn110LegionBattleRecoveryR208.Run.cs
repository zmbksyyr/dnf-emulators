#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

/// <summary>
/// Durable, protocol-neutral legion battle scene.  The exact remapped PVF
/// profile is retained because actor ids are allocated per process and cannot
/// safely be regenerated after a restart.
/// </summary>
public sealed partial class LegionRun
{
    public sealed record BattleLayerR208(int Room, int Layer);

    public sealed record BattleMemberR208(
        long Account, long Character, byte Seat, int Room, bool Loaded, bool Clear,
        byte[] Placement, BattleLayerR208[] Layers);

    public sealed record BattleDeathR208(int Room, int Layer, ushort Actor);

    public sealed record BattleDynamicR208(int Room, ushort Actor, uint Code, byte Level, byte Rank);

    public sealed record BattleCheckpointR208(
        int Version, string Content, string Difficulty, string RulesHash,
        int Phase, long Attempt, PvfLegionStageProfile Rules,
        BattleMemberR208[] Members, BattleDeathR208[] Deaths,
        BattleDynamicR208[] DynamicActors,
        int HpMultiplier = 1);

    public sealed partial record Checkpoint
    {
        public BattleCheckpointR208? BattleR208 { get; set; }
    }

    private BattleCheckpointR208? battleR208;

    public BattleCheckpointR208? BattleSnapshotR208 => CopyBattleR208(battleR208);

    public void BeginBattleR208(LegionBattle battle)
    {
        ValidateBattleIdentityR208(battle, requireAllActive: true);
        battleR208 = CaptureBattleR208(battle, existing: null);
        ValidateBattleCheckpointR208(battleR208);
    }

    public void RememberBattleR208(LegionBattle battle)
    {
        ValidateBattleIdentityR208(battle, requireAllActive: false);
        if (battleR208 is null)
            throw new InvalidDataException("Legion battle scene was not admitted durably");
        battleR208 = CaptureBattleR208(battle, battleR208);
        ValidateBattleCheckpointR208(battleR208);
    }

    private void SyncBattleDifficultyR208()
    {
        if (battleR208 is not null)
            battleR208 = battleR208 with { Difficulty = Difficulty };
    }

    private void ResetBattleR208() => battleR208 = null;

    private void RestoreBattleR208(BattleCheckpointR208? saved)
    {
        battleR208 = CopyBattleR208(saved);
        if (battleR208 is not null)
            ValidateBattleCheckpointR208(battleR208);
    }

    private void ValidateBattleIdentityR208(LegionBattle battle, bool requireAllActive)
    {
        if (battle.RunId != Id.ToString("N") || battle.Attempt != Attempt ||
            battle.Rules.Profile.Id != Stage.Dungeon || battle.Members.Count == 0 ||
            battle.Members.Select(member => member.Account).Distinct().Count() != battle.Members.Count ||
            battle.Members.Select(member => member.Character).Distinct().Count() != battle.Members.Count ||
            battle.Members.Select(member => member.Seat).Distinct().Count() != battle.Members.Count)
            throw new InvalidDataException("Legion battle identity changed");

        if (requireAllActive)
        {
            if (!ActiveMembers.OrderBy(member => member.Seat).Select(member => (member.Account, member.Character, member.Seat))
                    .SequenceEqual(battle.Members.OrderBy(member => member.Seat)
                        .Select(member => (member.Account, member.Character, member.Seat))))
                throw new InvalidDataException("Legion battle identity changed");
            return;
        }

        var knownMembers = Members.Select(member => (member.Account, member.Character, member.Seat)).ToHashSet();
        if (battle.Members.Any(member => !knownMembers.Contains((member.Account, member.Character, member.Seat))))
            throw new InvalidDataException("Legion battle identity changed");
    }

    private BattleCheckpointR208 CaptureBattleR208(LegionBattle battle, BattleCheckpointR208? existing)
    {
        var activeCharacters = ActiveMembers.Select(member => member.Character).ToHashSet();
        var capturedByCharacter = new Dictionary<long, BattleMemberR208>();
        if (existing is not null)
        {
            foreach (BattleMemberR208 prior in existing.Members)
            {
                if (activeCharacters.Contains(prior.Character))
                {
                    capturedByCharacter[prior.Character] = prior with
                    {
                        Placement = prior.Placement.ToArray(),
                        Layers = prior.Layers.ToArray()
                    };
                }
            }
        }
        foreach (LegionBattle.Participant member in battle.Members)
        {
            if (activeCharacters.Count == 0 || activeCharacters.Contains(member.Character))
            {
                capturedByCharacter[member.Character] = new BattleMemberR208(
                    member.Account, member.Character, member.Seat,
                    member.State.Room, member.State.Loaded, member.State.Clear,
                    member.State.LegionPlacement.ToArray(),
                    member.State.LayerCursors.OrderBy(pair => pair.Key)
                        .Select(pair => new BattleLayerR208(pair.Key, pair.Value)).ToArray());
            }
        }
        return new BattleCheckpointR208(
            1, Content, Difficulty, RulesHash, Phase, Attempt, battle.Rules,
            capturedByCharacter.Values.OrderBy(member => member.Seat).ToArray(),
            battle.Deaths.OrderBy(pair => pair.Key.Item1).ThenBy(pair => pair.Key.Item2)
                .SelectMany(pair => pair.Value.Order().Select(actor =>
                    new BattleDeathR208(pair.Key.Item1, pair.Key.Item2, actor))).ToArray(),
            battle.DynamicActors.OrderBy(actor => actor.Room).ThenBy(actor => actor.Actor)
                .Select(actor => new BattleDynamicR208(actor.Room, actor.Actor, actor.Code, actor.Level, actor.Rank))
                .ToArray(),
            battle.HpMultiplier);
    }

    private void ValidateBattleCheckpointR208(BattleCheckpointR208 saved)
    {
        var knownMembers = Members.Select(member => (member.Account, member.Character, member.Seat)).ToHashSet();
        var savedMembers = saved.Members.Select(member => (member.Account, member.Character, member.Seat)).ToHashSet();
        if (saved.Version != 1 || saved.Content != Content || saved.Difficulty != Difficulty ||
            saved.RulesHash != RulesHash || saved.Phase != Phase || saved.Attempt != Attempt ||
            saved.Rules.Profile.Id != Stage.Dungeon || saved.Members.Length == 0 ||
            saved.Members.Length > Members.Count ||
            saved.Members.Select(member => member.Account).Distinct().Count() != saved.Members.Length ||
            saved.Members.Select(member => member.Character).Distinct().Count() != saved.Members.Length ||
            saved.Members.Select(member => member.Seat).Distinct().Count() != saved.Members.Length ||
            savedMembers.Any(member => !knownMembers.Contains(member)) ||
            ActiveMembers.Any(member => !savedMembers.Contains((member.Account, member.Character, member.Seat))))
            throw new InvalidDataException("Invalid durable legion battle identity");

        QuestAdventureProfile profile = saved.Rules.Profile;
        if (profile.Rooms.Length == 0 || saved.Members.Any(member =>
                member.Room < 0 || member.Room >= profile.Rooms.Length || member.Placement.Length > 4096 ||
                member.Layers.GroupBy(layer => layer.Room).Any(group => group.Count() != 1) ||
                member.Layers.Any(layer => layer.Room < 0 || layer.Room >= profile.Rooms.Length ||
                    layer.Layer < -1 || layer.Layer >= profile.Rooms[layer.Room].Layers.Length)))
            throw new InvalidDataException("Invalid durable legion member scene");

        var authored = profile.Rooms.SelectMany((room, roomIndex) => room.Scenes.SelectMany((scene, sceneIndex) =>
            scene.Map.Records.Select(row => (Room: roomIndex, Layer: sceneIndex - 1,
                Actor: System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6)))))).ToHashSet();
        if (saved.DynamicActors.Any(actor => actor.Room < 0 || actor.Room >= profile.Rooms.Length ||
                actor.Actor == 0 || actor.Code == 0) ||
            saved.DynamicActors.Select(actor => actor.Actor).Distinct().Count() != saved.DynamicActors.Length ||
            saved.Deaths.Distinct().Count() != saved.Deaths.Length || saved.Deaths.Any(death =>
                !authored.Contains((death.Room, death.Layer, death.Actor)) &&
                !(death.Layer == -1 && saved.DynamicActors.Any(actor => actor.Room == death.Room && actor.Actor == death.Actor))))
            throw new InvalidDataException("Invalid durable legion actor scene");
    }

    private static BattleCheckpointR208? CopyBattleR208(BattleCheckpointR208? saved)
    {
        if (saved is null) return null;
        return saved with
        {
            Members = saved.Members.Select(member => member with
            {
                Placement = member.Placement.ToArray(),
                Layers = member.Layers.ToArray()
            }).ToArray(),
            Deaths = saved.Deaths.ToArray(),
            DynamicActors = saved.DynamicActors.ToArray()
        };
    }
}
