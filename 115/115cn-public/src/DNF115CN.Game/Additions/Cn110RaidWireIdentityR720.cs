#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    private Task<bool> PublishModernWireR720Async(
        ModernRaidRun run, GameConnectionState connection, string kind,
        ushort opcode, byte[] body, Func<Task<bool>> publish)
    {
        if (!kind.StartsWith("r720:", StringComparison.Ordinal) || kind.Length > 96 || opcode == 0)
            throw new InvalidDataException("Invalid R720 modern raid wire identity");
        return PublishModernWireR700Async(run, connection, kind, opcode, body, publish);
    }
}

public sealed partial class Cn115LegacyRaidPreparation
{
    private Task<bool> PublishLegacyWireR720Async(
        RaidRun run, GameConnectionState connection, string kind,
        ushort opcode, byte[] body, Func<Task<bool>> publish)
    {
        if (!kind.StartsWith("r720:", StringComparison.Ordinal) || kind.Length > 96 || opcode == 0)
            throw new InvalidDataException("Invalid R720 legacy raid wire identity");
        return PublishLegacyWireR700Async(run, connection, kind, opcode, body, publish);
    }
}
