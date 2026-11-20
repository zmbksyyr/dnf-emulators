using System.Buffers.Binary;
using System.Text.Json;
using DnfServer.Game;
namespace DnfServer.Host;

// Opt-in local diagnostics; packet data never leaves the configured directory.
internal sealed class SessionCapture
{
    private readonly string? _path;
    private int _received;
    internal SessionCapture(GameSession session)
    {
        string? root = Environment.GetEnvironmentVariable("DNF_CAPTURE_DIR");
        if (string.IsNullOrWhiteSpace(root)) return;
        _path = Path.Combine(Path.GetFullPath(root), session.Id.ToString());
        Directory.CreateDirectory(_path);
        File.WriteAllText(Path.Combine(_path, "session.json"), JsonSerializer.Serialize(new {
            session.Id, session.ChannelId, session.Seed, keyMaterial = Convert.ToBase64String(session.KeyMaterial)
        }));
    }
    internal void Hello(byte[] info, byte[] login)
    {
        if (_path == null) return;
        File.WriteAllBytes(Path.Combine(_path, "hello-info.bin"), info);
        File.WriteAllBytes(Path.Combine(_path, "hello-login.bin"), login);
    }
    internal void Request(byte[] header, byte[] wire, byte[] decoded)
    {
        ushort opcode = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(1));
        ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(11));
        uint expected = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(7));
        uint actual = Checksum(sequence, decoded);
        if (_path != null)
        {
            string prefix = Path.Combine(_path, $"recv-{++_received:D5}-op{opcode}");
            File.WriteAllBytes(prefix + "-header.bin", header);
            File.WriteAllBytes(prefix + "-wire.bin", wire);
            File.WriteAllBytes(prefix + "-decoded.bin", decoded);
        }
        if (actual != expected)
            Console.WriteLine($"[s4-crc] opcode={opcode} sequence={sequence} decoded={actual:X8} expected={expected:X8} raw={Checksum(sequence,wire):X8} MISMATCH; diagnostics only, decoder not yet verified");
    }
    internal static uint Checksum(ushort sequence, ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        static uint Add(uint value, byte octet) {
            value ^= octet;
            for (int i=0;i<8;i++) value = (value >> 1) ^ ((value & 1) != 0 ? 0x4DB89129u : 0u);
            return value;
        }
        crc=Add(crc,(byte)sequence);crc=Add(crc,(byte)(sequence>>8));
        foreach(byte value in data) crc=Add(crc,value);
        return ~crc;
    }
}
