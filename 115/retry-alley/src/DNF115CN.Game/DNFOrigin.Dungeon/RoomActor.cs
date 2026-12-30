using System;
using System.Buffers.Binary;

namespace DNFOrigin.Dungeon;

/// <summary>
/// One actor row of a CN115 room map, decoded into the fields the timing work needs.
///
/// Row layout used by <c>StartMapCn115</c> and every consumer in the game assembly:
///   [0..6)   opaque row header
///   [6..8)   actor id (the id the death notification carries)
///   [8..12)  monster code (the "area id" / template)
///   [12]     level byte used by the reward roller
///   [13]     actor kind: 3 = boss, 5..9 = passive/cinematic, other = ordinary combatant
/// </summary>
public readonly record struct RoomActor(ushort Id, uint Monster, byte Kind, bool NonBlocking, bool ClearSignal)
{
    public const int MinimumRecordLength = 14;
    public const int IdOffset = 6;
    public const int MonsterOffset = 8;
    public const int KindOffset = 13;

    /// <summary>Passive actors (story props, retired actors) never take part in a room sweep.</summary>
    public bool IsPassive => BossRule.IsPassiveKind(Kind);

    /// <summary>An ordinary fighting actor: not passive, not a non blocking prop.</summary>
    public bool IsCombatant => !NonBlocking && !IsPassive;

    public bool IsBossKind => BossRule.IsBossKind(Kind);

    public static RoomActor FromRecord(ReadOnlySpan<byte> record, bool nonBlocking, bool clearSignal)
    {
        if (!TryFromRecord(record, nonBlocking, clearSignal, out RoomActor actor))
        {
            throw new ArgumentException($"Room record is shorter than {MinimumRecordLength} bytes", nameof(record));
        }

        return actor;
    }

    public static bool TryFromRecord(ReadOnlySpan<byte> record, bool nonBlocking, bool clearSignal, out RoomActor actor)
    {
        if (record.Length < MinimumRecordLength)
        {
            actor = default;
            return false;
        }

        actor = new RoomActor(
            BinaryPrimitives.ReadUInt16LittleEndian(record[IdOffset..]),
            BinaryPrimitives.ReadUInt32LittleEndian(record[MonsterOffset..]),
            record[KindOffset],
            nonBlocking,
            clearSignal);
        return true;
    }

    public override string ToString()
    {
        return $"actor={Id} monster={Monster} kind={Kind} nonBlocking={NonBlocking} clearSignal={ClearSignal}";
    }
}
