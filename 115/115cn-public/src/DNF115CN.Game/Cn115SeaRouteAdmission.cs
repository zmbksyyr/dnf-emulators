using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private readonly ConcurrentDictionary<uint, uint[]> seaFame = new();

    internal static bool IsRestoredSeaRoute(uint id) => id is 100005062 or 100005064;

    private string? SeaEntryRefusal(GameConnectionState connection, CharacterRecord player, Cn115DungeonEntry entry)
    {
        if (entry.Quest != 0 || entry.Mode != 0 || entry.Practice || entry.Difficulty > (entry.Dungeon == 100005062 ? 0 : 4))
            return "Unsupported sea dungeon selection";
        if (player.Level < 115) return "Sea dungeon requires level 115";
        if (SeaGroundRewards == null || TunerAdmission == null || OrdinaryFatigue == null || PvfGameContent.Current == null || _inventory == null)
            return "Sea dungeon admission services unavailable";
        if (TunerAdmission.Parties.Find(connection) is { } party &&
            (party.Closing || party.RunId != null || Cn115PartyDirectory.HumanMemberCount(party) != 1 || party.Leader != player.Id))
            return "Sea dungeon requires individual admission";
        if (!TunerAdmission.AtGate(entry.Dungeon, connection, player, _characters))
            return "Sea dungeon entrance or quest prerequisite not met";
        uint[] requirements = seaFame.GetOrAdd(entry.Dungeon, dungeon =>
        {
            var docs = PvfGameContent.Current!.Source;
            var section = PvfSpecialFields.Blocks(docs.Read("etc/dungeonetc/antievilinfo.etc"), "specific info")
                .Single(row => PvfSpecialFields.OptionalInteger(row, "dungeon index") == dungeon);
            var pairs = PvfSpecialFields.Blocks(section, "difficult").Single();
            string[] modes = dungeon == 100005062 ? ["normal"] : ["normal", "expert", "master", "king", "slayer"];
            if (pairs.Count != modes.Length * 2) throw new InvalidDataException("Unexpected sea dungeon fame table");
            return modes.Select((mode, i) => pairs[2*i].Text == mode && pairs[2*i+1].IsInteger && pairs[2*i+1].Bits >= 0
                ? (uint)pairs[2*i+1].Bits : throw new InvalidDataException("Invalid sea dungeon fame requirement")).ToArray();
        });
        var required = requirements[entry.Difficulty];
        var actual = required == 0 ? 0u : _inventory.Fame(player);
        return actual < required ? $"Sea dungeon fame required={required} available={actual}" : null;
    }
}
