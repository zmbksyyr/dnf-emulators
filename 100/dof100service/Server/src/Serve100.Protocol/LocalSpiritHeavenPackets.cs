namespace Serve100.Protocol;

public sealed record LocalSpiritHeavenWireCell(uint Monster, byte Kind, uint Passive, uint Reserved);

/// <summary>Dungeon 337 battle-rush board, timer and timeout notices. These
/// layouts are the 100cn class-0 forms only; the 115 server's opcode bodies
/// differ and are not used here.</summary>
public static class LocalSpiritHeavenPackets
{
    public const ushort BoardOpcode = 1476;
    public const ushort TimerOpcode = 1474;
    public const ushort ResultOpcode = 1477;

    public static byte[] Cells(IReadOnlyList<LocalSpiritHeavenWireCell> cells)
    {
        if (cells.Count != 25) throw new ProtocolException("Spirit Heaven board must contain 25 cells");
        var writer = new PacketWriter(336).U32(25);
        foreach (var cell in cells)
        {
            if (cell.Kind > 2 || (cell.Monster == 0 && (cell.Kind != 0 || cell.Passive != 0 || cell.Reserved != 0)))
                throw new ProtocolException("Spirit Heaven empty cell must be zero");
            writer.U32(cell.Monster).U8(cell.Kind).U32(cell.Passive).U32(cell.Reserved);
        }
        return writer.Raw(new byte[7]).Bytes();
    }

    public static byte[] Timer(uint remainingSeconds)
    {
        if (remainingSeconds > 2_147_483) throw new ProtocolException("Spirit Heaven timer exceeds native signed width");
        return new PacketWriter(16).U32(remainingSeconds).Raw(new byte[12]).Bytes();
    }

    public static byte[] Timeout() => new byte[8];
}
