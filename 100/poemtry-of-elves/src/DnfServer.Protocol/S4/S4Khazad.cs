using System.Buffers.Binary;
namespace DnfServer.Protocol.S4;

// Native client index 11: 128-bit key, eight-round Khazad.
internal sealed partial class S4Khazad
{
    private readonly ulong[] enc = new ulong[9], dec = new ulong[9];
    private static byte S(int value) => (byte)T[7][value];
    private static ulong Round(ulong value)
    {
        ulong result = 0;
        for (int i = 0; i < 8; i++) result ^= T[i][(byte)(value >> (56 - i * 8))];
        return result;
    }
    public S4Khazad(byte[] key)
    {
        ulong older = BinaryPrimitives.ReadUInt64BigEndian(key), previous = BinaryPrimitives.ReadUInt64BigEndian(key.AsSpan(8));
        for (int r = 0; r <= 8; r++)
        {
            ulong constant = 0;
            for (int i = 0; i < 8; i++) constant = (constant << 8) | S(r * 8 + i);
            ulong next = Round(previous) ^ older ^ constant;
            enc[r] = next; older = previous; previous = next;
        }
        dec[0] = enc[8]; dec[8] = enc[0];
        for (int r = 1; r < 8; r++)
        {
            ulong substituted = 0;
            for (int i = 0; i < 8; i++) substituted = (substituted << 8) | S((byte)(enc[8-r] >> (56-i*8)));
            dec[r] = Round(substituted);
        }
    }
    public byte[] Transform(byte[] input, bool decrypt)
    {
        var keys = decrypt ? dec : enc;
        var output = new byte[input.Length];
        for (int offset = 0; offset < input.Length; offset += 8)
        {
            ulong state = BinaryPrimitives.ReadUInt64BigEndian(input.AsSpan(offset)) ^ keys[0];
            for (int r = 1; r < 8; r++) state = Round(state) ^ keys[r];
            ulong last = 0;
            for (int i = 0; i < 8; i++) last |= T[i][(byte)(state >> (56-i*8))] & (0xffUL << (56-i*8));
            BinaryPrimitives.WriteUInt64BigEndian(output.AsSpan(offset), last ^ keys[8]);
        }
        return output;
    }
}
