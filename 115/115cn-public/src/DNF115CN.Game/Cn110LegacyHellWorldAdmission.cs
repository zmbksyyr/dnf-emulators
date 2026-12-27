#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110LegacyHellWorldAdmission
{
    internal sealed record Coverage(int World, int Ticket, int[] Quests, int[] Dungeons);

    // Native e67e50 first limits the selected dungeon to the current world-map,
    // then applies the town gate and e67f60 quest completion predicate.  Keep
    // this decision in one place so the seven unlocked worlds cannot silently
    // fall back to a same-named dungeon from another world-map.
    internal static PvfLegacyHellCatalog.World Resolve(
        PvfLegacyHellCatalog catalog,
        PvfDungeonTownGates gates,
        SqliteCharacterStore characters,
        GameConnectionState connection,
        CharacterRecord player,
        uint dungeon,
        int maze)
    {
        if (catalog.FindRoute(checked((int)dungeon), maze) is null)
            throw new InvalidDataException("Selected map is not a current traditional Hell route");

        IReadOnlyList<uint> completed = characters.CompletedQuests(player.AccountId, player.Id);
        uint town = connection.QuestTownId ?? player.TownId;
        uint area = connection.QuestTownId.HasValue ? connection.QuestTownArea : player.AreaId;
        var worlds = catalog.Worlds
            .Where(world => world.Dungeons.Contains(checked((int)dungeon)))
            .Where(world => gates.Allows(world.Id, town, area, player.Level, completed))
            .Where(world => world.Quests.All(quest => quest > 0 && completed.Contains(checked((uint)quest))))
            .ToArray();
        return worlds.Length == 1
            ? worlds[0]
            : throw new InvalidDataException("Hell world-map, selected map or prerequisite quest is not available");
    }

    // Static, side-effect-free coverage projection used by evidence and future
    // client-update audits.  It deliberately reports PVF data instead of
    // hard-coding the current seven world IDs into admission behavior.
    internal static Coverage[] Project(PvfLegacyHellCatalog catalog) => catalog.Worlds
        .Where(world => world.Quests.Length != 0)
        .Select(world => new Coverage(
            world.Id,
            world.Ticket,
            world.Quests.ToArray(),
            world.Dungeons.Where(dungeon => catalog.FindRoute(dungeon) is not null).Distinct().Order().ToArray()))
        .OrderBy(world => world.World)
        .ToArray();
}
