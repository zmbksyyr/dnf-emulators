// Wire formats for S4 party packets. FIRST-PRINCIPLES designs --
// the S4 CSV names the opcodes but defines no body layouts, the S4
// protocol doc has no party section, and no capture carries a party
// packet. A real S4 client test must confirm these layouts; until
// then, treat every byte offset here as provisional. (Noti 153
// PARTY_MEMBER_REALTIME_INFO is deliberately NOT sent: noti 9
// PARTY_INFO carries the member sync.)

using System.Text;
using DnfServer.Game;

namespace DnfServer.Game.Party;

public static class PartyPackets
{
    // noti 9 PARTY_INFO (member list / party panel):
    //   [u8 memberCount]
    //   per member (join order, leader first):
    //   [u32 characterId LE][u8 level][u8 job][u8 growType]
    //   [u32 nameLen LE][name GBK]
    public static byte[] PartyInfo(IReadOnlyList<GameSession> members)
    {
        using var ms = new MemoryStream();
        ms.WriteByte((byte)members.Count);
        foreach (GameSession m in members)
        {
            Character? c = m.SelectedCharacter;
            if (c == null)
                continue;
            byte[] name = Encoding.GetEncoding("GBK").GetBytes(c.Name);
            ms.Write(BitConverter.GetBytes(c.Id));
            ms.WriteByte(c.Level);
            ms.WriteByte(c.Job);
            ms.WriteByte(c.GrowType);
            ms.Write(BitConverter.GetBytes(name.Length));
            ms.Write(name);
        }
        return ms.ToArray();
    }

    // Empty party panel (member count 0): sent to a player who just
    // left or was kicked, so their client clears the party panel.
    public static byte[] EmptyPartyInfo() => new byte[1] { 0 };

    // noti 658 ENTRY_PARTY_WAIT (to the invitee):
    //   [u32 leaderCharacterId LE][u32 nameLen LE][leader name GBK]
    public static byte[] EntryPartyWait(GameSession leader)
    {
        Character? c = leader.SelectedCharacter;
        byte[] name = c == null ? Array.Empty<byte>() : Encoding.GetEncoding("GBK").GetBytes(c.Name);
        using var ms = new MemoryStream();
        ms.Write(BitConverter.GetBytes(c?.Id ?? 0));
        ms.Write(BitConverter.GetBytes(name.Length));
        ms.Write(name);
        return ms.ToArray();
    }

    // noti 659 ENTRY_INTO_PARTY_FINISH (broadcast when someone joins):
    //   [u32 joinedCharacterId LE]
    public static byte[] EntryIntoPartyFinish(int joinedCharacterId)
        => BitConverter.GetBytes(joinedCharacterId);

    // Parse a cmd 706 / cmd 14 target: [u32 characterId LE] at [0:4].
    // Extra trailing bytes (padding) are ignored.
    public static bool TryParseTargetCharacterId(byte[] body, out int characterId)
    {
        characterId = 0;
        if (body.Length < 4)
            return false;
        characterId = BitConverter.ToInt32(body, 0);
        return characterId > 0;
    }

    // Fallback target parse: [u32 nameLen LE][name GBK]. Used only when
    // the character-id lookup fails and the body is longer than 4
    // bytes (a 4-byte body cannot be a name body). Note the ambiguity:
    // a name body's first 4 bytes are its length, which is also a
    // plausible small character id -- the id lookup runs first, so a
    // name body is only tried when no member has that id.
    public static bool TryParseTargetName(byte[] body, out string name)
    {
        name = "";
        if (body.Length < 4)
            return false;
        int len = BitConverter.ToInt32(body, 0);
        if (len <= 0 || len > 18 || 4 + len > body.Length)
            return false;
        name = Encoding.GetEncoding("GBK").GetString(body, 4, len);
        return name.Length > 0;
    }
}
