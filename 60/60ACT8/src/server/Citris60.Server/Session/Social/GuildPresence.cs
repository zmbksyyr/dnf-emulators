using System.Text;

namespace Citris60.Server;

/// <summary>
/// 社交会话层内部连接存活检查与客户端文本编解码辅助。
/// </summary>
internal static class SocialSessionHelpers
{
    public static bool IsAlive(TownPresence.Connection? connection) =>
        connection is not null && !connection.IsClosed;

    public static bool ValidPaddedSize(ReadOnlySpan<byte> body, int used) =>
        used >= 0 &&
        body.Length >= used &&
        (body.Length == used || body.Length == ((used + 15) & ~15)) &&
        ItemScriptSectionHelpers.AllZero(body[used..]);

    public static byte[] EncodeWireBytes(string? text, int limit)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        if (ClientText.EncodeClientText(text, limit, out byte[] encoded))
            return encoded;

        bool allLatin1 = true;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] > 0xFF)
            {
                allLatin1 = false;
                break;
            }
        }

        if (allLatin1 && text.Length < limit)
            return Encoding.Latin1.GetBytes(text);

        return Encoding.UTF8.GetBytes(text);
    }

    public static bool ResolveClientName(string? input, int limit, out string lookupName, out byte[] wireBytes)
    {
        lookupName = string.Empty;
        wireBytes = [];
        if (string.IsNullOrEmpty(input) || input.Contains('\0'))
            return false;

        bool allLatin1 = true;
        bool hasHighByte = false;
        for (int i = 0; i < input.Length; i++)
        {
            if (input[i] > 0xFF)
            {
                allLatin1 = false;
                break;
            }
            if (input[i] >= 0x80)
                hasHighByte = true;
        }

        if (allLatin1 && hasHighByte && input.Length < limit)
        {
            byte[] raw = Encoding.Latin1.GetBytes(input);
            if (ClientText.DecodeClientText(raw, out string decoded) && !string.IsNullOrEmpty(decoded))
            {
                lookupName = decoded;
                wireBytes = raw;
                return true;
            }
        }

        string clean = input;
        while (clean.Length > 0 && clean[0] == '\uFEFF')
            clean = clean[1..];

        if (clean.Length == 0)
            return false;

        if (ClientText.EncodeClientText(clean, limit, out byte[] encoded) && encoded.Length > 0)
        {
            lookupName = clean;
            wireBytes = encoded;
            return true;
        }

        return false;
    }

    public static TownPresence.Connection? FindOnlineByName(TownPresence town, string lookupName, string rawInput)
    {
        if (!string.IsNullOrEmpty(lookupName))
        {
            var found = town.FindOnlineName(lookupName);
            if (found is not null)
                return found;
        }

        if (!string.IsNullOrEmpty(rawInput) && !string.Equals(lookupName, rawInput, StringComparison.Ordinal))
            return town.FindOnlineName(rawInput);

        return null;
    }

    public static bool NamesMatch(string? stateName, string lookupName, string rawInput) =>
        !string.IsNullOrEmpty(stateName) &&
        (string.Equals(stateName, lookupName, StringComparison.Ordinal) ||
         string.Equals(stateName, rawInput, StringComparison.Ordinal));
}

/// <summary>
/// 公会成员上下线广播通知辅助（对应 C++ session/guild_presence.h NotifyGuildPresence）。
/// </summary>
public static class GuildPresence
{
    public static bool NotifyGuildPresence(GameServices services, TownPresence.Connection? player, bool online)
    {
        if (!services.Town.Snapshot(player, out TownPresenceState owner, false))
            return true;

        var members = new List<long>();
        if (!services.Characters.GuildMembers(owner.CharacterId, members))
            return false;

        members.RemoveAll(id => id == owner.CharacterId);

        // Citris notification 64: U8 online, U8 channel, U32 byte length, client name.
        byte[] nameBytes = SocialSessionHelpers.EncodeWireBytes(owner.Name, 30);
        var body = new ByteBuffer(6 + nameBytes.Length);
        body.U8(online ? (byte)1 : (byte)0);
        body.U8(owner.Channel);
        body.WireString(nameBytes);

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = 64,
            Body = body.Raw(),
        };
        services.Town.SendToCharacters(members, notice);
        return true;
    }
}
