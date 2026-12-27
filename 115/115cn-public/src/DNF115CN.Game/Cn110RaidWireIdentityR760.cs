#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    private Task<bool> PublishModernWireR760Async(
        ModernRaidRun run, GameConnectionState connection, string kind,
        ushort opcode, byte[] body, Func<Task<bool>> publish)
    {
        if (!kind.StartsWith("r760:", StringComparison.Ordinal) || kind.Length > 112 || opcode == 0)
            throw new InvalidDataException("Invalid R760 modern raid wire identity");
        return PublishModernWireR700Async(run, connection, kind, opcode, body, publish);
    }
}

public sealed partial class Cn115LegacyRaidPreparation
{
    private Task<bool> PublishLegacyWireR760Async(
        RaidRun run, GameConnectionState connection, string kind,
        ushort opcode, byte[] body, Func<Task<bool>> publish)
    {
        if (!kind.StartsWith("r760:", StringComparison.Ordinal) || kind.Length > 112 || opcode == 0)
            throw new InvalidDataException("Invalid R760 legacy raid wire identity");
        return PublishLegacyWireR700Async(run, connection, kind, opcode, body, publish);
    }
}
