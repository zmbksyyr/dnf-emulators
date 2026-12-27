#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Reconstructs the actual Artificial God room represented by a persisted
/// party checkpoint.  A party may be standing on a board location while its
/// active scene is the object definition's separate battle dungeon.
/// </summary>
internal static class Cn110NabelBattleRecoveryR59
{
    internal sealed record Route(QuestAdventureProfile Profile, int Room, bool ObjectBattle);

    internal static Route Select(
        ModernRaidRun run,
        ModernRaidRun.PartyState party,
        Func<int, byte, QuestAdventureProfile> scene)
    {
        if (!run.IsNabel || party.Location is not int locationIndex)
            throw new InvalidDataException("Artificial God recovery requires a placed party");

        PvfModernRaidCatalog.Location location = run.NabelLocation(locationIndex)
            ?? throw new InvalidDataException("Artificial God saved location is absent from the phase");

        if (party.NabelBattle is { Length: > 0 } battle)
        {
            if (!run.RuntimePhase.NabelObjects.TryGetValue(battle, out ModernRaidPhase.NabelObject? actor) ||
                !actor.Placed || actor.Dead || actor.Location != locationIndex)
                throw new InvalidDataException("Artificial God saved object battle is stale");

            PvfNabelCatalog.ObjectDefinition definition = run.NabelDefinition(battle)
                ?? throw new InvalidDataException("Artificial God saved object definition is missing");
            if (definition.BattleDungeon <= 0)
                throw new InvalidDataException("Artificial God saved object has no battle dungeon");

            QuestAdventureProfile profile = scene(definition.BattleDungeon, run.NabelModeValue);
            uint monster = checked((uint)definition.MonsterFor(actor.Level));
            int room = Array.FindIndex(profile.Rooms, candidate => candidate.Map.Records.Any(record =>
                record.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8)) == monster));
            if (room < 0)
                throw new InvalidDataException("Artificial God saved object monster is absent from its battle scene");
            return new Route(profile, room, ObjectBattle: true);
        }

        if (location.Coordinates is not { Length: 2 } coordinates)
            throw new InvalidDataException("Artificial God saved field has no authored cell");
        QuestAdventureProfile field = scene(location.DungeonIndex, run.NabelModeValue);
        int fieldRoom = Array.FindIndex(field.Rooms, candidate =>
            candidate.Map.Prefix[0] == coordinates[0] && candidate.Map.Prefix[1] == coordinates[1]);
        if (fieldRoom < 0)
            throw new InvalidDataException("Artificial God saved field is absent from its scene");
        return new Route(field, fieldRoom, ObjectBattle: false);
    }
}
