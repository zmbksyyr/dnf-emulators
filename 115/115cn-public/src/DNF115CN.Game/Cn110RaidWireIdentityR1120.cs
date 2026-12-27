#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    private Task<bool> PublishModernWireR1120Async(
        ModernRaidRun run, GameConnectionState connection, string kind,
        ushort opcode, byte[] body, Func<Task<bool>> publish)
    {
        if (!kind.StartsWith("r1120:", StringComparison.Ordinal) || kind.Length > 160 || opcode == 0)
            throw new InvalidDataException("Invalid R1120 modern raid wire identity");
        return PublishModernWireR700Async(run, connection, kind, opcode, body, publish);
    }
}
