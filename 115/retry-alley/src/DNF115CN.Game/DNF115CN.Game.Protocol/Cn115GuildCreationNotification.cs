using System;
using System.Buffers.Binary;
using System.Text;

namespace DNF115CN.Game.Protocol;

/// <summary>Logical N672 body only. Transport framing/encryption remains in the existing writer.
/// Evidence establishes client field consumption, not original-server identity policy.
/// Caller must supply immutable server-owned pending snapshots after resolving both actors.</summary>
public static class Cn115GuildCreationNotification
{
    public const ushort OpCode = 672;
    // Three native 0x200-byte wide buffers are read with a 0x100-character bound.
    // Reserving one UTF-16 terminator is our conservative server policy.
    public const int MaximumCharacters = 255;
    private static readonly Encoding TextEncoding = CreateEncoding();

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static byte[] Encode(string guildName, byte creatorRealmId, string creatorCharacterName, string promotionText)
    {
        if (creatorRealmId is < 1 or > 249)
            throw new ArgumentOutOfRangeException(nameof(creatorRealmId));
        byte[] a = Text(guildName, nameof(guildName), false, false);
        byte[] c = Text(creatorCharacterName, nameof(creatorCharacterName), false, false);
        byte[] d = Text(promotionText, nameof(promotionText), true, true);
        byte[] body = new byte[checked(13 + a.Length + c.Length + d.Length)];
        int offset = 0;
        Put(body, ref offset, a);
        body[offset++] = creatorRealmId;
        Put(body, ref offset, c);
        Put(body, ref offset, d);
        return body;
    }

    private static byte[] Text(string text, string argument, bool emptyAllowed, bool multiline)
    {
        ArgumentNullException.ThrowIfNull(text, argument);
        if (text.Length > MaximumCharacters || (!emptyAllowed && string.IsNullOrWhiteSpace(text)))
            throw new ArgumentException("N672 text is blank or exceeds the bounded wide buffer", argument);
        foreach (char c in text)
            if (char.IsControl(c) && !(multiline && c is '\r' or '\n'))
                throw new ArgumentException("N672 text contains an unsupported control character", argument);
        byte[] encoded = TextEncoding.GetBytes(text);
        if (!string.Equals(TextEncoding.GetString(encoded), text, StringComparison.Ordinal))
            throw new ArgumentException("N672 CP936 round-trip mismatch", argument);
        return encoded;
    }

    private static void Put(byte[] body, ref int offset, byte[] text)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset, 4), checked((uint)text.Length));
        offset += 4;
        text.CopyTo(body, offset);
        offset += text.Length;
    }
}
