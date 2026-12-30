using System;
using System.IO;
using System.Text;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>Current C365 has no logical fields. N70 follows the complete native
/// category-zero reader, including its six fixed 28-byte position definitions.</summary>
public static class Cn115GuildMemberSnapshotWire
{
    public const ushort RequestOpCode = 365;
    public const ushort UpdateOpCode = 70;
    public const int MaximumNameBytes = 49;

    public static bool IsEmptyRequest(ReadOnlySpan<byte> body)
        => body.Length is 0 or 8 && body.IndexOfAnyExcept((byte)0) < 0;

    public static GuildDisplayEntityCn115.Entry Display(Cn115GuildStore.MemberSnapshot? snapshot)
    {
        if (snapshot is null) return new(0, Array.Empty<byte>(), 0, 0);
        Validate(snapshot.NameBytes, MaximumNameBytes);
        if (snapshot.NameBytes.Length == 0 || snapshot.GuildId is <= 0 or > uint.MaxValue)
            throw new InvalidDataException("Guild display identity/name is outside the native range");
        // [SERVER_POLICY] The persisted local guild ID is its stable display key.
        // Native N70 also writes presence=1. No unproven native rank bits are set.
        return new(checked((uint)snapshot.GuildId), snapshot.NameBytes, 1, 0);
    }

    public static byte[] Encode(Cn115GuildStore.MemberSnapshot? snapshot, byte realm)
    {
        if (realm is 0 or > 249) throw new ArgumentOutOfRangeException(nameof(realm));
        var display = Display(snapshot);
        byte[] introduction = snapshot?.Introduction ?? Array.Empty<byte>();
        Validate(introduction, Cn115GuildStore.MaxIntroductionBytes);
        // [SERVER_POLICY] One ASCII space visibly clears the name/notice. Length
        // zero selects localized defaults, and N70 skips an empty notice write.
        byte[] blank = [(byte)' '];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        void Text(byte[] value) { writer.Write((uint)value.Length); writer.Write(value); }
        Text(snapshot is null ? blank : display.Name);
        // [SERVER_POLICY] Unresolved scalar fields carry zero. Their byte widths
        // and order are native evidence. They grant no server-side authority.
        writer.Write((byte)0); writer.Write((byte)0); writer.Write((ushort)0); writer.Write((byte)0);
        Text(introduction.Length == 0 ? blank : introduction);
        writer.Write((byte)0); writer.Write((byte)0); writer.Write((byte)0);
        writer.Write(display.PackedFlags); writer.Write(0u);
        Text(Array.Empty<byte>()); Text(Array.Empty<byte>());
        writer.Write((ushort)0); Text(Array.Empty<byte>());
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding cp = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        string[] positions = ["访客", "会长", "副会长", "精英", "普通", "新进"];
        for (int i = 0; i < positions.Length; i++)
        {
            // Native indexes these fixed definitions by actor rank. The table
            // describes all ranks independently of the requesting member.
            // [SERVER_POLICY] Local titles match persisted ranks 1..5. Only
            // rank 1 advertises permissions; server handlers enforce authority.
            writer.Write(i == 1 ? uint.MaxValue : 0u);
            byte[] fixedName = new byte[24];
            cp.GetBytes(positions[i]).CopyTo(fixedName, 0);
            writer.Write(fixedName);
        }
        writer.Write((byte)0); // Native auxiliary vector, no authoritative rows.
        writer.Write(0u); writer.Write((byte)0); writer.Write(0u); writer.Write(0u);
        writer.Write((ushort)0); writer.Write((byte)0);
        writer.Write(realm); writer.Write(display.RawIdentity); writer.Write((byte)0);
        long created = 0;
        if (snapshot is not null && DateTimeOffset.TryParse(snapshot.CreatedAt, out var timestamp))
            created = timestamp.ToUnixTimeSeconds();
        // Native localtime32 is dereferenced without a null check.
        writer.Write((uint)Math.Clamp(created, 0, int.MaxValue));
        writer.Write(0u); writer.Write(0u); writer.Write(0ul);
        writer.Write(0u); writer.Write(0u); writer.Write(0u);
        writer.Write((byte)0); // [SERVER_POLICY] No unsolicited optional UI action.
        return stream.ToArray();
    }

    private static void Validate(byte[] bytes, int maximum)
    {
        if (bytes is null || bytes.Length > maximum || bytes.AsSpan().IndexOf((byte)0) >= 0)
            throw new InvalidDataException("Guild snapshot text exceeds native capacity or contains a terminator");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding cp = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        if (!cp.GetBytes(cp.GetString(bytes)).AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("Guild snapshot text does not round-trip through CP936");
    }
}
