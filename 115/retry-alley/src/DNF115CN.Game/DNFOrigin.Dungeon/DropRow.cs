using System;

namespace DNFOrigin.Dungeon;

/// <summary>
/// One ground row exactly as the N38 body carries it: a 32 bit ground key, the 212 byte
/// item core, a flags word and two actor references.
/// </summary>
public readonly record struct DropRow(uint Key, byte[] Core, uint Flags, ushort Owner, ushort Actor)
{
    public const int CoreLength = 212;

    public bool IsValid => Key != 0 && Core is { Length: CoreLength };

    public static DropRow Create(uint key, byte[] core, uint flags = 0, ushort owner = 0, ushort actor = 0)
    {
        ArgumentNullException.ThrowIfNull(core);
        if (key == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(key), "Ground keys start at 1");
        }

        if (core.Length != CoreLength)
        {
            throw new ArgumentException($"Ground core must be {CoreLength} bytes, got {core.Length}", nameof(core));
        }

        return new DropRow(key, core, flags, owner, actor);
    }

    /// <summary>Deterministic filler core, used by the offline tests and by dry runs.</summary>
    public static DropRow Synthetic(uint key, byte seed, ushort owner = 0, ushort actor = 0)
    {
        byte[] core = new byte[CoreLength];
        for (int i = 0; i < core.Length; i++)
        {
            core[i] = (byte)(seed + i);
        }

        return new DropRow(key, core, 0u, owner, actor);
    }
}
