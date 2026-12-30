#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>Only the two physical encounters in the pinned Judgment presets. Dummy slots are never player maps.</summary>
public sealed class PvfJudgmentAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
    private readonly Dictionary<int, QuestAdventureProfile> profiles = new();
    public QuestAdventureProfile Build(int dungeon)
    {
        var rule = content.GetPvfModernRaids()[15].PhasesFor(PvfMichaelaJudgment.Mode).Single().Judgment
            ?? throw new InvalidDataException("Judgment content was not compiled");
        var actor = dungeon == rule.Apostle.Dungeon ? rule.Apostle : dungeon == rule.Truth.Dungeon ? rule.Truth :
            throw new InvalidDataException("Not a physical Judgment encounter");
        if (!profiles.TryGetValue(dungeon, out var scene))
        {
            var builder = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string,int[]>()));
            var raw = builder.BuildObjectRaid(dungeon, envelope);
            var map = raw.Rooms[0].Map;
            // PVF main 05223779/05223795: both start cells are the boss cells; Heroes_Diff.tbl is in slot 4.
            uint expected = actor.Index == 601 ? 100016918u : 100016943u;
            if (map.MapId != expected || raw.MinimumLevel != 115 || raw.BasisLevel != 145 ||
                map.Records.Count(r => BinaryPrimitives.ReadInt32LittleEndian(r.AsSpan(8)) == actor.Boss) != 1)
                throw new InvalidDataException($"Judgment scene identity mismatch {dungeon}/{map.MapId}/{raw.MinimumLevel}/{raw.BasisLevel}/{map.Records.Length}");
            scene = (raw with { EntryDifficulties = [PvfMichaelaJudgment.Slot] }).SelectDifficulty(PvfMichaelaJudgment.Slot);
            profiles.Add(dungeon, scene);
        }
        return scene;
    }
}
