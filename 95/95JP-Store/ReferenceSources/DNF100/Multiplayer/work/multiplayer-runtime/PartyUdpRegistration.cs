using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Dnf100.Multiplayer;

internal static class PartyUdpRegistration
{
    internal const int KeySize = 32;
    private static ReadOnlySpan<byte> Prefix => "DNF-P2P1"u8;

    internal static bool IsControl(ReadOnlySpan<byte> packet) =>
        packet.Length == Prefix.Length + 16 && packet.StartsWith(Prefix);

    internal static byte[] Create(ReadOnlySpan<byte> key, int port)
    {
        var packet = new byte[Prefix.Length + 16];
        Prefix.CopyTo(packet);
        Sign(key, port, packet.AsSpan(Prefix.Length));
        return packet;
    }

    internal static bool Matches(ReadOnlySpan<byte> packet, ReadOnlySpan<byte> key, int port)
    {
        if (key.Length != KeySize || !IsControl(packet)) return false;
        Span<byte> expected = stackalloc byte[16];
        Sign(key, port, expected);
        return CryptographicOperations.FixedTimeEquals(expected, packet[Prefix.Length..]);
    }

    private static void Sign(ReadOnlySpan<byte> key, int port, Span<byte> destination)
    {
        Span<byte> message = stackalloc byte[Prefix.Length + 2];
        Prefix.CopyTo(message);
        BinaryPrimitives.WriteUInt16BigEndian(message[Prefix.Length..], checked((ushort)port));
        Span<byte> hash = stackalloc byte[32];
        HMACSHA256.HashData(key, message, hash);
        hash[..destination.Length].CopyTo(destination);
        CryptographicOperations.ZeroMemory(hash);
    }
}
