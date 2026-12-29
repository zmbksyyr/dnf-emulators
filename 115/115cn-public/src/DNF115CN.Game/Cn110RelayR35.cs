#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110RelayR35
{
    public sealed record Snapshot(long CharacterId, int EquipmentRevision, int SkillRevision);
    public static Snapshot Sync(long characterId, int equipmentRevision, int skillRevision)
    {
        if(characterId<=0) throw new ArgumentOutOfRangeException(nameof(characterId));
        return new(characterId,equipmentRevision,skillRevision);
    }
    public static bool SkillEvolutionEnabled(int level) => level is 70 or 80;
}
