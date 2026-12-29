#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;

namespace DNF115CN.Game.Protocol;

/// <summary>Public C737 profile; never includes the private C154 notice or applies for membership.</summary>
public static class Cn115GuildPublicProfile
{
    // [SERVER_POLICY] This is a detached, read-only public projection. Unknown historical
    // metadata remains NULL in persistence. There is no approval, membership or visitor write.
    // Local profiles expose only the 7 configured interests; missing interests yield no tags.
    // Capacity is the representable member-count ceiling, not an invented paid upgrade.
    // Untracked popularity, ranking and extension values have no local data (0).
    private const int RepresentableCapacity = ushort.MaxValue;
    private const int MaxText = 255;
    private static readonly Encoding Cp936 = CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static bool TryEncode(Cn115GuildWire.SnapshotRequest request, Cn115GuildStore.SnapshotInput? input,
        IGuildHallRules rules, out byte[] reply)
    {
        reply = Array.Empty<byte>();
        if (input is null || input.GuildId is <= 0 or > uint.MaxValue
            || input.MemberCount is < 1 or > RepresentableCapacity || input.MasterCharacterId is not > 0
            || input.Experience is null or < 0 || input.JoinMode is > 1
            || request.CachedGuildId is > 0 && request.CachedGuildId != input.GuildId
            || !request.NameBytes.AsSpan().SequenceEqual(input.NameBytes)
            || !Cn115GuildText.TryDecode(input.NameBytes, Cn115GuildWire.ApplyRequest.MaxNameBytes, out string name, out _)
            || !string.Equals(name, input.Name, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(input.MasterName) || input.MasterName.Length > 12
            || !DateTimeOffset.TryParseExact(input.CreatedAt, "O", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var created)) return false;
        // The current [guild level exp] has 5 grades with levels 1..10 in each.
        long xp = input.Experience.Value;
        int tier = rules.TierForExperience(xp);
        if (!Cn115GuildWire.TryNativeGradeFromTier(tier, out sbyte grade)) return false;
        byte level = 0;
        long previous = -1;
        for (byte current = 1; current <= 10; ++current)
        {
            long floor = rules.MinimumExperienceForGuildLevel(tier, current);
            if (floor < 0 || floor <= previous) return false;
            if (xp >= floor) level = current;
            previous = floor;
        }
        if (level == 0) return false;
        long epoch = created.ToUnixTimeSeconds();
        if (epoch is < 1 or > int.MaxValue) return false;
        uint interests = input.InclinationMask ?? 0;
        if ((interests & ~0x7fu) != 0 || BitOperations.PopCount(interests) > 3) return false;
        byte[] master;
        try { master = Cp936.GetBytes(input.MasterName); }
        catch (EncoderFallbackException) { return false; }
        if (!Cn115GuildText.TryDecode(master, 24, out string masterName, out _) || masterName != input.MasterName) return false;
        // C731 permits CR/LF and C732 permits long text. Clip for display at a complete CP936
        // character only, without mutating the promotion or falling back to the internal notice.
        if (!TryPromotion(input.Promotion, out var promotion)) return false;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        void Text(byte[] value) { writer.Write(value.Length); writer.Write(value); }
        writer.Write((byte)1);
        writer.Write((uint)input.GuildId);
        Text(input.NameBytes);
        writer.Write((ushort)input.MemberCount);
        Text(promotion);
        writer.Write(0u); // no local visitor counter
        writer.Write((byte)BitOperations.PopCount(interests));
        for (byte bit = 0; bit < 7; ++bit)
            if ((interests & (1u << bit)) != 0) writer.Write(bit);
        Text(master);
        writer.Write(input.JoinMode ?? (byte)0); // view only: no join operation for a legacy NULL
        writer.Write(0u); // no local auxiliary metric at +176
        writer.Write(0u); // unranked, not a simulated leaderboard position
        writer.Write((int)epoch);
        writer.Write((uint)RepresentableCapacity);
        writer.Write(0u); // consumed extension, not used by the profile window
        writer.Write((byte)grade); // signed index into exactly five images
        writer.Write(level); // numeric level within this grade
        writer.Flush();
        reply = stream.ToArray();
        return true;
    }

    private static bool TryPromotion(byte[]? value, out byte[] result)
    {
        result = Array.Empty<byte>();
        if (value is null || value.Length == 0) return true;
        if (value.Length > Cn115GuildWire.SettingsRequest.MaxPromotionBytes) return false;
        string text;
        try
        {
            text = Cp936.GetString(value);
            if (!Cp936.GetBytes(text).AsSpan().SequenceEqual(value)) return false;
        }
        catch (DecoderFallbackException) { return false; }
        catch (EncoderFallbackException) { return false; }
        foreach (char c in text)
            if (char.IsControl(c) && c != '\n' && c != '\r') return false;
        if (value.Length <= MaxText) { result = value; return true; }
        Span<byte> buf = stackalloc byte[MaxText];
        Cp936.GetEncoder().Convert(text.AsSpan(), buf, false, out _, out int count, out _);
        result = buf[..count].ToArray();
        return count > 0;
    }
}
