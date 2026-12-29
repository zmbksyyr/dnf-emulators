using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>CN115 N97 attachment list followed by linked incoming-text records.</summary>
public static class Cn115MailListWire
{
    public const int MaximumBodyBytes = 511;
    private const ushort IncomingTextKind = 1;
    private const string EmptyBody = "奖励附件已送达，请在有效期内领取。";
    // 147591EB0 sets code page 936; 1401C6390 -> 14758A040 uses
    // MultiByteToWideChar with that code page, NOT UTF-8. Keep persistence UTF-8.
    private static readonly Encoding NativeEncoding = CodePagesEncodingProvider.Instance.GetEncoding(
        936, new EncoderReplacementFallback("?"), DecoderFallback.ExceptionFallback)!;

    public static byte[] Build(IReadOnlyList<WireMailCn115> mails, IReadOnlyList<string> bodies)
    {
        if (mails.Count != bodies.Count) throw new ArgumentException("Mail/body count mismatch");
        // The shared protocol assembly still has a UTF-8 legacy sender writer.
        // Obtain its validated item/currency/avatar layout with one ASCII sentinel,
        // then replace ONLY each length-prefixed sender field. This keeps the
        // deployed Protocol.dll unchanged and preserves every non-text byte.
        byte[] attachments = SystemMailCn115.List(mails.Select(m => m with { Sender = "M" }).ToArray());
        byte[][] senders = mails.Select(m => Text(m.Sender, 29, "系统")).ToArray();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(attachments, 0, 2);
        int cursor = 2;
        for (int i = 0; i < mails.Count; i++)
        {
            WireMailCn115 m = mails[i];
            int length = checked(266 + (m.Creature ? 6 : 0)
                + (m.Avatar ? checked(12 + m.Sockets.Length + m.Auxiliary.Length) : 0));
            if (cursor + length > attachments.Length
                || BinaryPrimitives.ReadInt64LittleEndian(attachments.AsSpan(cursor)) != m.Id
                || BinaryPrimitives.ReadUInt32LittleEndian(attachments.AsSpan(cursor + 12)) != 1
                || attachments[cursor + 16] != (byte)'M')
                throw new InvalidDataException("Native mail attachment layout changed");
            writer.Write(attachments, cursor, 12);
            WriteText(writer, senders[i]);
            writer.Write(attachments, cursor + 17, length - 17);
            cursor = checked(cursor + length);
        }
        if (cursor + 4 > attachments.Length || attachments.Length - cursor - 4 >= 8
            || attachments.AsSpan(cursor).IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("Native mail attachment footer layout changed");
        writer.Write(attachments, cursor, 2); // Preserve the first u16 footer field.
        writer.Write(checked((ushort)mails.Count));
        for (int i = 0; i < mails.Count; i++)
        {
            WireMailCn115 m = mails[i];
            // 1433C39F0 uses this link as lookup key; C0B90 updates body without
            // clearing the attachment ID or adding another row/item vector entry.
            writer.Write(m.Id);
            writer.Write(0u);
            WriteText(writer, senders[i]);
            WriteText(writer, Body(bodies[i]));
            writer.Write(m.Lifetime);
            writer.Write(IncomingTextKind);
            writer.Write((byte)0);
        }
        byte[] result = stream.ToArray();
        Array.Resize(ref result, checked((result.Length + 7) / 8 * 8));
        return result;
    }

    private static byte[] Body(string value)
    {
        string clean = (value ?? string.Empty).Replace("\0", string.Empty).Trim();
        if (clean.Length == 0 || clean.StartsWith("chn_", StringComparison.OrdinalIgnoreCase)) clean = EmptyBody;
        return Text(clean, MaximumBodyBytes, EmptyBody);
    }

    private static byte[] Text(string value, int maximumBytes, string fallback)
    {
        string clean = (value ?? string.Empty).Replace("\0", string.Empty).Trim();
        if (clean.Length == 0) clean = fallback;
        using var bytes = new MemoryStream();
        foreach (Rune rune in clean.EnumerateRunes())
        {
            // CP936 has no supplementary-plane characters; one scalar produces
            // one replacement, rather than two replacements for its surrogates.
            byte[] encoded = rune.Value > 0xFFFF ? new byte[] { (byte)'?' } : NativeEncoding.GetBytes(rune.ToString());
            // Native reader consumes bytes only for 0 < length < capacity.
            // Truncate at an encoded character boundary, including DBCS text.
            if (bytes.Length + encoded.Length > maximumBytes) break;
            bytes.Write(encoded);
        }
        return bytes.ToArray();
    }

    private static void WriteText(BinaryWriter writer, byte[] bytes)
    {
        writer.Write(checked((uint)bytes.Length));
        writer.Write(bytes);
    }
}
