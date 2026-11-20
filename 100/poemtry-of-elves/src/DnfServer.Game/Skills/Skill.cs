// S4 skill system (first step): skill catalog, BUY_SKILL (cmd 29)
// request parse, and the BUY_SKILL ack builder. S4 only.
//
// Wire facts (NOT guesses):
// - BUY_SKILL = cmd 29 (S4 CSV). Request layout from the Codex S4
//   rewrite's Client100BuySkillRequest parser (clean rewrite of the
//   37.8/S4 wire format; the 37.8 and S4 clients share the skill
//   system -- same skill index space, same request shape):
//     [0]    page, 0 or 1
//     [1]    entry count, 1..255
//     [2+4i] one 4-byte entry per skill: u16 LE skill id,
//            refund flag byte (0/1), level-operand byte
//     [2+4n] context byte (0, 1 or 3), last byte of the business body
//   Business length = 3 + 4*count. When <= 400, a 4-byte folded-MD5
//   trailer follows and must match the folded MD5 of the business
//   body; the total may be zero-padded to a multiple of 8.
// - BUY_SKILL ack (S2C op29) from Codex BuySkillAckBuilder:
//   success: [0]=1, [1]=page, [2:4]=remainSp u16, [4:6]=remainTp u16,
//     [6]=entry count, per entry: slot byte, skillId u16, level byte,
//     hasCmd byte (0 = no command bytes; we always send 0).
//   failure: [0]=0, [1]=errorCode. Error codes are OURS (no capture
//     defines them): 1 = unknown/invalid skill, 2 = not enough SP,
//     3 = level/prerequisite not met.
// - USE_SKILL = cmd 38 (S4 CSV), 15B: [1:3]=skill id u16 (5 samples
//   in game-19-10: ids 25/4/11/25/14). No S2C reply follows op38 in
//   the capture; the server's only visible combat effect is noti 38
//   DIE_MONSTER (172B, builder in MovementPackets) when a monster dies.
//
// Skill data (PLACEHOLDERS, documented, not PVF facts):
// - Skill ids 4/11/14/25 are the real ids the tutorial client sent
//   in game-19-10 op38 (job 0, Male Slayer). Their names live in the
//   client's PVF .skl files; the server never needs names, so the
//   catalog carries none -- only the numbers combat needs.
// - SP cost, MP cost, damage and cooldown are server-side stand-ins
//   (no PVF on this VM to read the real .skl values). They are
//   deliberately simple (Lv.1 skills, one-shot-ish on 100-HP
//   tutorial monsters) and must be calibrated against PVF data
//   before any real balance claim is made.
// - SP total: Lv.1 = 100 (fixed, per the brief). Higher levels use
//   100 + 50*(level-1); also a placeholder.

using System.Security.Cryptography;

namespace DnfServer.Game.Skills;

public sealed record SkillDefinition(
    ushort Id,
    byte Job,
    int RequiredLevel,
    int MaxLevel,
    int SpCostPerLevel,
    int MpCost,
    int BaseDamage,
    TimeSpan Cooldown);

public static class SkillCatalog
{
    // Job 0 (Male Slayer) Lv.1 skills, ids observed in game-19-10 op38.
    private static readonly IReadOnlyList<SkillDefinition> Skills = new[]
    {
        new SkillDefinition(4, 0, 1, 10, 10, 10, 60, TimeSpan.FromSeconds(1)),
        new SkillDefinition(11, 0, 1, 10, 15, 15, 80, TimeSpan.FromSeconds(2)),
        new SkillDefinition(14, 0, 1, 10, 15, 15, 80, TimeSpan.FromSeconds(2)),
        new SkillDefinition(25, 0, 1, 10, 20, 20, 120, TimeSpan.FromSeconds(3)),
    };

    public static SkillDefinition? Get(byte job, ushort skillId)
        => Skills.FirstOrDefault(s => s.Job == job && s.Id == skillId);

    // Total SP a character of this level has to spend. Lv.1 = 100.
    public static int TotalSpForLevel(int level)
        => 100 + Math.Max(0, level - 1) * 50;

    // One parsed BUY_SKILL entry: skill id, refund flag, level operand
    // (a DELTA: buying adds the operand to the current level, refunding
    // subtracts it -- Codex BuySkillService: num = level +/- operand).
    public sealed record BuyEntry(ushort SkillId, byte IsRefund, byte LevelOperand);

    public sealed record BuySkillRequest(byte Page, IReadOnlyList<BuyEntry> Entries, byte Context);

    // Parse a BUY_SKILL body. Returns false (no throw) on any malformed
    // input; the router then logs and ignores the packet. The folded-MD5
    // trailer is verified when present (business <= 400 always carries
    // one); a mismatch fails the parse.
    public static bool TryParseBuySkill(byte[] body, out BuySkillRequest? request)
    {
        request = null;
        if (body.Length < 8 || body[0] > 1 || body[1] == 0)
            return false;
        int count = body[1];
        int businessLength = 3 + 4 * count;
        int checksumLength = businessLength <= 400 ? 4 : 0;
        int unpaddedLength = businessLength + checksumLength;
        int paddedLength = (unpaddedLength + 7) / 8 * 8;
        if (body.Length != paddedLength && body.Length != unpaddedLength)
            return false;
        for (int i = unpaddedLength; i < body.Length; i++)
            if (body[i] != 0)
                return false;
        if (checksumLength != 0
            && BitConverter.ToUInt32(body, businessLength) != FoldedMd5(body.AsSpan(0, businessLength)))
            return false;
        byte context = body[businessLength - 1];
        if (context > 1 && context != 3)
            return false;
        var entries = new List<BuyEntry>(count);
        var seen = new HashSet<ushort>();
        for (int i = 0; i < count; i++)
        {
            int off = 2 + 4 * i;
            ushort skillId = BitConverter.ToUInt16(body, off);
            byte refund = body[off + 2];
            if (skillId >= 512 || refund > 1 || !seen.Add(skillId))
                return false;
            entries.Add(new BuyEntry(skillId, refund, body[off + 3]));
        }
        request = new BuySkillRequest(body[0], entries, context);
        return true;
    }

    // Folded MD5 (Codex Client100FoldedMd5.Compute): MD5 of the business
    // body, folded to 4 bytes with fixed XOR masks. The Python test
    // client computes the same value when building BUY_SKILL bodies.
    public static uint FoldedMd5(ReadOnlySpan<byte> businessBody)
    {
        Span<byte> digest = stackalloc byte[16];
        MD5.HashData(businessBody, digest);
        byte b0 = (byte)(digest[0] ^ digest[10] ^ digest[8] ^ digest[13] ^ 0x81);
        byte b1 = (byte)(digest[1] ^ digest[9] ^ digest[5] ^ digest[12] ^ 0x78);
        byte b2 = (byte)(digest[2] ^ digest[6] ^ digest[4] ^ digest[14] ^ 0x1A);
        byte b3 = (byte)(digest[3] ^ digest[11] ^ digest[7] ^ digest[15] ^ 0xBF);
        return (uint)(b0 | (b1 << 8) | (b2 << 16) | (b3 << 24));
    }

    // BUY_SKILL ack (S2C op29), Codex BuySkillAckBuilder shape.
    // Slot is 0 for every entry: this server assigns no quickslots yet.
    public static byte[] BuildBuySkillAck(byte page, ushort remainSp, ushort remainTp,
        IReadOnlyList<(ushort SkillId, byte Level)> entries)
    {
        var body = new List<byte> { 1, page };
        body.AddRange(BitConverter.GetBytes(remainSp));
        body.AddRange(BitConverter.GetBytes(remainTp));
        body.Add((byte)entries.Count);
        foreach (var (skillId, level) in entries)
        {
            body.Add(0); // slot
            body.AddRange(BitConverter.GetBytes(skillId));
            body.Add(level);
            body.Add(0); // hasCmd = 0, no command bytes
        }
        return body.ToArray();
    }

    public static byte[] BuildBuySkillError(byte errorCode)
        => new byte[] { 0, errorCode };
}
