// A guild (公会), S4 only, step 1: create + join + member list.
// Persistence lives in GuildStore (Infrastructure); this file holds
// the record, the grade constants, and the packet builders/parsers.
//
// Design source: the S4 CSV opcode names ONLY.
//   C2S: cmd 67 GUILD_MEMER_LIST, cmd 74 GUILD_INFO,
//        cmd 140 GUILD_ALL_MEMBER_LIST, cmd 153 REQ_GUILD_SECEDE,
//        cmd 156 CHECK_GUILD_NAME_DOUBLE,
//        cmd 158 OPEN_GUILD_CREATE_WINDOW,
//        cmd 348 REQUEST_JOIN_GUILD, cmd 740 REQUEST_GUILD_CREATE_PERMIT.
//   S2C: noti 58 GUILD_ENTER, noti 59 GUILD_SECEDE, noti 61 GUILD_DISMISS,
//        noti 70 GUILD_INFO, noti 71 GUILD_CREATE,
//        noti 127 GUILD_MEMBER_INFO.
// The CSV names the opcodes but defines NO body layouts, the S4
// protocol doc has no guild section, and no capture carries a guild
// packet -- except ONE measured fact: game-24 recv-0021 is C2S op140
// with a 4-byte all-zero body, sent once at town entry (after CERA
// op63, before TownReady op120). The 11-16 server sent no guild reply
// to it (test123 had no guild), so the reply side is unproven too.
// Every body layout in GuildPackets is therefore a first-principles
// design, UNVERIFIED against the real S4 client -- a real-client test
// must confirm the client renders noti 70/127 and accepts the
// create/join flow. No 37.8 source was consulted for this design.
//
// Create flow (step 1): there is NO plain CREATE_GUILD C2S opcode in
// the CSV. The closest fit is cmd 740 REQUEST_GUILD_CREATE_PERMIT
// (the client asks the server to create the guild, carrying the name)
// + cmd 156 CHECK_GUILD_NAME_DOUBLE (name check first, same pattern
// as the character name check). The server answers with noti 71
// GUILD_CREATE (result) + noti 70 GUILD_INFO.
// Join flow (step 1): cmd 348 REQUEST_JOIN_GUILD carries the guild id
// and joins DIRECTLY (auto-approve). The real DNF join is an apply
// (348) + master approve (cmd 350 APPROVE_JOIN_GUILD) / deny (351);
// the invite flow is cmd 151 CALL_GUILD_INVITE + cmd 152
// REPLY_GUILD_INVITE. Both are step 2 -- the approval/invite
// round-trips are not wired yet.
// Member list: the client asks with cmd 140 at town entry (measured)
// or cmd 67; the server answers noti 127 + noti 70. A guildless
// character gets NO reply (matches game-24: the 11-16 server sent
// nothing for op140).
// Leave (cmd 153) is included in step 1 so a test character can leave
// a guild (and re-create); when the MASTER leaves, the guild is
// disbanded. Guild chat (noti 62) and guild war are later steps.

namespace DnfServer.Game.Guild;

public sealed record Guild(int Id, string Name, int MasterCharacterId, int Level);

public static class GuildGrades
{
    public const byte Master = 0;
    public const byte Member = 1;
    // Sub-master (副会长) is a later step; cmd 126 SET_SUB_GUILD_MASTER
    // is not wired yet.
}

public static class GuildRules
{
    public const int MaxMembers = 100; // placeholder (task brief); real cap from PVF later
    public const int MinNameBytes = 2;
    public const int MaxNameBytes = 18; // same bound as character names (step 1)
}

public static class GuildPackets
{
    private static readonly System.Text.Encoding Gbk = System.Text.Encoding.GetEncoding("GBK");

    // Guild name rules (same as character names, step 1): 2-18 raw
    // bytes, strict GBK, no NUL/control characters.
    public static bool IsValidName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        byte[] raw = Gbk.GetBytes(name);
        if (raw.Length < GuildRules.MinNameBytes || raw.Length > GuildRules.MaxNameBytes)
            return false;
        foreach (byte b in raw)
            if (b == 0 || b < 0x20)
                return false;
        // Strict round-trip: reject names that do not survive GBK encode/decode.
        return Gbk.GetString(raw) == name;
    }

    // Parse a name body: [u32 nameLen LE][name GBK]. Extra trailing
    // bytes (padding) are ignored. False when the length is out of
    // range or the body is too short.
    public static bool TryParseNameBody(byte[] body, out string name)
    {
        name = "";
        if (body.Length < 4)
            return false;
        int len = BitConverter.ToInt32(body, 0);
        if (len < GuildRules.MinNameBytes || len > GuildRules.MaxNameBytes || 4 + len > body.Length)
            return false;
        try
        {
            name = Gbk.GetString(body, 4, len);
        }
        catch
        {
            return false;
        }
        return name.Length > 0;
    }

    // Parse a guild-id body: [u32 guildId LE] at [0:4]. Extra trailing
    // bytes are ignored.
    public static bool TryParseGuildId(byte[] body, out int guildId)
    {
        guildId = 0;
        if (body.Length < 4)
            return false;
        guildId = BitConverter.ToInt32(body, 0);
        return guildId > 0;
    }

    // Name-check reply (cmd 156, echoes the request opcode): success
    // 1B {1}; failure 3B [0][code u16 LE] (duplicate=20, invalid=159
    // -- the same codes as the character name check).
    public const ushort NameCheckDuplicate = 20;
    public const ushort NameCheckInvalid = 159;

    public static byte[] BuildNameCheckSuccess() => new byte[1] { 1 };

    public static byte[] BuildNameCheckFailure(ushort code)
    {
        byte[] body = new byte[3];
        body[0] = 0;
        BitConverter.TryWriteBytes(body.AsSpan(1, 2), code);
        return body;
    }

    // noti 71 GUILD_CREATE (creation result):
    //   [u8 result: 1=ok, 0=fail][u32 guildId LE (0 on fail)]
    //   [u8 reason: 0 ok, 1 invalid name, 2 duplicate name,
    //    3 already in a guild, 4 no character selected]
    public const byte CreateOk = 0;
    public const byte CreateInvalidName = 1;
    public const byte CreateDuplicateName = 2;
    public const byte CreateAlreadyInGuild = 3;
    public const byte CreateNoCharacter = 4;

    public static byte[] GuildCreateResult(bool ok, int guildId, byte reason)
    {
        byte[] body = new byte[6];
        body[0] = (byte)(ok ? 1 : 0);
        BitConverter.TryWriteBytes(body.AsSpan(1, 4), guildId);
        body[5] = reason;
        return body;
    }

    // noti 70 GUILD_INFO (guild info push):
    //   [u32 guildId LE][u32 nameLen LE][name GBK]
    //   [u32 masterCharId LE][u32 masterNameLen LE][masterName GBK]
    //   [u32 level LE][u32 memberCount LE]
    public static byte[] GuildInfo(Guild guild, string masterName, int memberCount)
    {
        byte[] name = Gbk.GetBytes(guild.Name);
        byte[] master = Gbk.GetBytes(masterName);
        using var ms = new MemoryStream();
        ms.Write(BitConverter.GetBytes(guild.Id));
        ms.Write(BitConverter.GetBytes(name.Length));
        ms.Write(name);
        ms.Write(BitConverter.GetBytes(guild.MasterCharacterId));
        ms.Write(BitConverter.GetBytes(master.Length));
        ms.Write(master);
        ms.Write(BitConverter.GetBytes(guild.Level));
        ms.Write(BitConverter.GetBytes(memberCount));
        return ms.ToArray();
    }

    // noti 127 GUILD_MEMBER_INFO (member list):
    //   [u8 count]
    //   per member (master first, then join order):
    //   [u32 charId LE][u8 level][u8 job][u8 grow]
    //   [u32 nameLen LE][name GBK][u8 grade: 0 master, 1 member]
    public static byte[] GuildMemberInfo(IReadOnlyList<(int CharacterId, byte Level, byte Job, byte GrowType, string Name, byte Grade)> members)
    {
        using var ms = new MemoryStream();
        ms.WriteByte((byte)members.Count);
        foreach (var m in members)
        {
            byte[] name = Gbk.GetBytes(m.Name);
            ms.Write(BitConverter.GetBytes(m.CharacterId));
            ms.WriteByte(m.Level);
            ms.WriteByte(m.Job);
            ms.WriteByte(m.GrowType);
            ms.Write(BitConverter.GetBytes(name.Length));
            ms.Write(name);
            ms.WriteByte(m.Grade);
        }
        return ms.ToArray();
    }

    // noti 58 GUILD_ENTER (joined a guild):
    //   [u32 guildId LE][u32 nameLen LE][name GBK]
    public static byte[] GuildEnter(Guild guild)
    {
        byte[] name = Gbk.GetBytes(guild.Name);
        using var ms = new MemoryStream();
        ms.Write(BitConverter.GetBytes(guild.Id));
        ms.Write(BitConverter.GetBytes(name.Length));
        ms.Write(name);
        return ms.ToArray();
    }

    // noti 59 GUILD_SECEDE (left a guild): 1B {1}.
    public static byte[] GuildSecede() => new byte[1] { 1 };

    // noti 61 GUILD_DISMISS (guild disbanded): [u32 guildId LE].
    public static byte[] GuildDismiss(int guildId) => BitConverter.GetBytes(guildId);
}
