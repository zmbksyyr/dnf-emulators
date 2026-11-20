// Enhancement (reinforcement) + amplification packet bodies,
// S4 only.
//
// *** ALL LAYOUTS HERE ARE DESIGNED, NOT CAPTURED. ***
// The S4 CSVs name the opcodes (cmd 80 UPGRADE_ITEM, cmd 205
// INVEST_ITEM_AMPLIFY_OPTION) but define no body layout, and no
// capture of an op80 or op205 packet exists in the project
// (game-19-10/11/12, cap-game24: 0 hits). The layouts below follow
// the project's established conventions (u32 LE ids/counts, the
// same framing as the other S4 packets) and are the smallest shape
// that lets a client name an item, learn the result, and refresh
// its bag. Every handler logs the raw bytes it receives, so a real
// S4 capture can correct these layouts. Do NOT present any of
// these bodies as measured fact.
//
// Encryption note: op80 -> cipher index 80 % 14 = 10 (XOR word32,
// 4-byte blocks). A 4-byte C2S body IS block-aligned, so the server
// XOR-decrypts it on receipt -- the client (and the test) must send
// the body XORed with the session key word (key material [258:262]
// LE u32), exactly like op29 BUY_SKILL must be CAST-128 encrypted.
// A body whose length is NOT a multiple of 4 passes through as
// plaintext (the cipher's passthrough rule), so the parser below
// accepts any length >= 4 and reads the item id from [0:4].
// op205 -> cipher index 205 % 14 = 9, which has NO algorithm
// assigned (S4Cipher: indices 9, 11, 13 are unassigned), so an
// op205 body always arrives as plaintext -- no encryption needed
// for the amplify request. op562 -> cipher index 2 (RC6, 16-byte
// blocks); its body layout is undefined in every source checked
// (CSV, Protocol.md, Protobuf.json -- the JSON lists only 58
// names, no fields), so cmd 562 REQUEST_INSTANT_REINFORCE stays
// unwired (log-only in the router) until a real capture shows what
// the client sends.
//
// Reply: same-opcode ack (the op29 BUY_SKILL precedent) on opcode
// 80 / 205, plus noti 14 UPDATE_ITEM_LIST so the bag redraws with
// the deducted gold (and without a shattered item). There is no
// UPGRADE_ITEM / AMPLIFY noti in the S4 noti CSV; noti 513
// UPGRADE_ROOM_UPGRADE_ITEM_STATE belongs to the upgrade room (cmd
// 577-592), not to Kelly reinforcement, so it is not sent here.
// noti 1075 UPGRADE_FAIL_ITEM_RETURN exists in the noti CSV but
// its context is unknown (no capture, no doc text), so it is NOT
// sent on a break either -- the op80 result code ResultBroken is
// the break signal in this step.

namespace DnfServer.Game.Items;

public static class EnhancementPackets
{
    // C2S op80 UPGRADE_ITEM request: [u32 itemId LE], any length >= 4
    // (extra bytes -- e.g. a material item id or protection flag the
    // real client may send -- are ignored for now and logged by the
    // router's packet log).
    public static bool TryParseUpgradeItem(byte[] body, out uint itemId)
    {
        itemId = 0;
        if (body.Length < 4)
            return false;
        itemId = BitConverter.ToUInt32(body, 0);
        return true;
    }

    // C2S op205 INVEST_ITEM_AMPLIFY_OPTION request: [u32 itemId LE],
    // any length >= 4 -- same designed shape as op80 (the CSV names
    // the opcode but defines no layout). op205 arrives as plaintext
    // (cipher index 9 has no algorithm), so no encryption step is
    // needed on the client side.
    public static bool TryParseAmplify(byte[] body, out uint itemId) =>
        TryParseUpgradeItem(body, out itemId);

    // Result codes (result byte [0]).
    public const byte ResultFail = 0;     // rolled failure
    public const byte ResultSuccess = 1;  // level increased by 1
    public const byte ResultRejected = 2; // validation failure, no attempt made
    public const byte ResultBroken = 3;   // item shattered (reinforce failure at target +11..+15)

    // Rejection reasons (reason byte [2], only meaningful when
    // result == ResultRejected).
    public const byte ReasonNone = 0;
    public const byte ReasonNotOwned = 1;      // character does not own the item
    public const byte ReasonNoGold = 2;        // not enough gold for the fee
    public const byte ReasonMaxLevel = 3;      // already at max level
    public const byte ReasonAlreadyReinforced = 4; // item already reinforced, cannot amplify
    public const byte ReasonAlreadyAmplified = 5;  // item already amplified, cannot reinforce

    // S2C op80 UPGRADE_ITEM / op205 INVEST_ITEM_AMPLIFY_OPTION
    // result, 16B, type 0 (both acks share this designed layout):
    //   [0]    result u8 (0 fail / 1 success / 2 rejected / 3 broken)
    //   [1]    newLevel u8 (enhancement level after the attempt;
    //          0 when the item broke, unchanged on failure below +7
    //          and on rejection)
    //   [2]    reason u8 (rejection reason, 0 otherwise)
    //   [3]    reserved 0
    //   [4:8]  itemId u32 LE
    //   [8:12] goldAfter u32 LE (gold left after the fee; unchanged
    //          on rejection -- the fee is only charged on an attempt)
    //   [12:16] reserved 0
    public static byte[] Result(byte result, byte newLevel, byte reason, uint itemId, uint goldAfter)
    {
        var body = new byte[16];
        body[0] = result;
        body[1] = newLevel;
        body[2] = reason;
        BitConverter.GetBytes(itemId).CopyTo(body, 4);
        BitConverter.GetBytes(goldAfter).CopyTo(body, 8);
        return body;
    }
}
