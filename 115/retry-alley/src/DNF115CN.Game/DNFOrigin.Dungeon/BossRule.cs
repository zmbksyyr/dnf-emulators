using System;

namespace DNFOrigin.Dungeon;

/// <summary>
/// Identity hints a run carries in addition to the actor kind byte. All zero means
/// "this run declares no special boss", which is the common case.
/// </summary>
public readonly record struct BossHints(
    uint BossEntranceMonster,
    uint AbyssBoss,
    uint AbyssAuxiliaryBoss,
    uint WisdomFinalMonster)
{
    public static BossHints None => default;

    public bool IsEmpty =>
        BossEntranceMonster == 0 && AbyssBoss == 0 && AbyssAuxiliaryBoss == 0 && WisdomFinalMonster == 0;
}

public enum BossVerdict
{
    None = 0,

    /// <summary>Row kind byte is 3. This is the same byte the game assembly uses for the
    /// N38 boss flag and for the boss experience bucket.</summary>
    KindByte = 1,

    /// <summary>Monster code equals the run's boss gate monster.</summary>
    BossEntrance = 2,

    /// <summary>Monster code equals the abyss main boss.</summary>
    AbyssBoss = 3,

    /// <summary>Monster code equals the abyss auxiliary boss.</summary>
    AbyssAuxiliary = 4,

    /// <summary>Monster code equals the wisdom final monster.</summary>
    WisdomFinal = 5,
}

/// <summary>
/// Boss judgement, kept as a pure function so it can be asserted offline without a
/// server, a room, or a database.
/// </summary>
public static class BossRule
{
    public const byte BossKind = 3;
    public const byte PassiveKindMin = 5;
    public const byte PassiveKindMax = 9;

    public static bool IsBossKind(byte kind) => kind == BossKind;

    /// <summary>Kinds 5..9 are the retired / cinematic actors the game never rewards.</summary>
    public static bool IsPassiveKind(byte kind) => kind >= PassiveKindMin && kind <= PassiveKindMax;

    public static BossVerdict Judge(in RoomActor actor, BossHints hints)
    {
        if (IsBossKind(actor.Kind))
        {
            return BossVerdict.KindByte;
        }

        if (actor.Monster == 0)
        {
            return BossVerdict.None;
        }

        if (hints.BossEntranceMonster != 0 && actor.Monster == hints.BossEntranceMonster)
        {
            return BossVerdict.BossEntrance;
        }

        if (hints.AbyssBoss != 0 && actor.Monster == hints.AbyssBoss)
        {
            return BossVerdict.AbyssBoss;
        }

        if (hints.AbyssAuxiliaryBoss != 0 && actor.Monster == hints.AbyssAuxiliaryBoss)
        {
            return BossVerdict.AbyssAuxiliary;
        }

        if (hints.WisdomFinalMonster != 0 && actor.Monster == hints.WisdomFinalMonster)
        {
            return BossVerdict.WisdomFinal;
        }

        return BossVerdict.None;
    }

    public static bool IsBoss(in RoomActor actor, BossHints hints) => Judge(actor, hints) != BossVerdict.None;

    /// <summary>Convenience for call sites that only hold the raw map row.</summary>
    public static bool IsBossRecord(ReadOnlySpan<byte> record, BossHints hints)
    {
        return RoomActor.TryFromRecord(record, nonBlocking: false, clearSignal: false, out RoomActor actor)
            && IsBoss(actor, hints);
    }

    /// <summary>Kind-byte-only form, for logs and for the unpatched replay path.</summary>
    public static bool IsBossRecord(ReadOnlySpan<byte> record) => IsBossRecord(record, BossHints.None);
}
