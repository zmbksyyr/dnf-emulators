// S4 character creation (C2S op5 CREATE_CHARACTER + name check
// op693 / op684). S4 ONLY -- 37.8 has no create flow in this
// rewrite (its op5 is not wired).
//
// Wire format (protocol facts, field order/lengths only -- the code
// here is written from scratch):
//   op5 body, after S4 decrypt (Skipjack, cipher index 5, 8-byte
//   blocks), is:
//     [0]        u8  job (0-15; 16+ rejected -- "16-job UI")
//     [1:5]      u32 LE name length in bytes (2-18)
//     [5:5+n]    name bytes (GBK/CP936)
//     [5+n:5+n+12] 12-byte tail: tail[6]=0xFF, tail[8]=SelectedGrow,
//       all other tail bytes 0; jobs 9/10 require tail[8]==0.
//     Unpadded length = 17 + nameLen; the decrypted body may carry
//     zero padding to the 8-byte Skipjack boundary.
//   Source: Codex S4 tree Client100CreateRequest.Parse +
//   Client100CreateRequestSelfTest (the test vectors there prove
//   the layout: job 0-15 preserve SelectedGrow, "测试A1" = 6 bytes,
//   unpadded 23B for a 6-byte name, tail[6]=0xFF, tail[8]=grow).
//   Name-check body (op693 / op684):
//     [0:4] u32 LE name length + name bytes, zero padding
//     (16-byte wrapper). Same 2-18 byte name rule.
//   Name-check reply opcode echoes the request opcode (693 -> 693,
//   684 -> 684). The two request opcodes disagree between sources:
//   the S4 CSV says cmd 693 = CHECK_DOUBLE_CHARACTER_NAME, while
//   the Codex S4 tree handles the check on 684 (and 692 for the
//   37.8 client, observed in a real 37.8 capture). Both are
//   accepted here; a real S4 client test will settle which one
//   the S4 client actually sends.
// Replies (same sources):
//   op5 success: (7+n)B [1][charId u16 LE][nameLen u32 LE][name bytes]
//     (13B for a 6-byte name).
//   op5 failure: 3B [0][code u16 LE]; duplicate=18, full=4,
//     invalid=159.
//   name-check success: 1B {1}; failure: 3B [0][code u16 LE];
//     duplicate=20, invalid=159.
// Name rules (from the 37.8 NameInputValidator, structural part
// only): 2-18 raw bytes, strict GBK decode (no fallback), no NUL
// or control characters. The slang / special-character lists are
// PVF data and are NOT replicated here.

using System.Text;

namespace DnfServer.Game.Characters;

public static class CreateCharacter
{
    // S4 job ids: 0-15 ("16-job UI" -- S4 has new jobs; 37.8 only
    // allows 0-13, but this file is S4-only).
    public const byte MaxJobId = 15;

    public const int MinNameBytes = 2;
    public const int MaxNameBytes = 18;

    // Character slots per account (same default as the 37.8
    // CharacterSlotPolicy.DefaultSlotLimit).
    public const int MaxCharactersPerAccount = 17;

    // op5 failure codes (Codex S4 handshake handler mapping).
    public const ushort FailureDuplicateName = 18;
    public const ushort FailureFull = 4;
    public const ushort FailureInvalid = 159;

    // Name-check failure codes (Codex S4 handler mapping).
    public const ushort NameCheckDuplicateName = 20;
    public const ushort NameCheckInvalid = 159;

    // Starter equipment for a new character (same 6 rows the
    // auto-created default character uses; verified against the
    // 37.8 roster). Appearance rows are EMPTY -- no fashion.
    public static readonly (int Slot, long ItemId)[] StarterEquipment =
    {
        (12, 101010912), (14, 10400), (15, 14400),
        (16, 12400), (17, 18400), (18, 16400),
    };

    public sealed record CreateRequest(byte Job, byte SelectedGrow, byte[] NameBytes, string Name);

    // Parse an S4 C2S op5 CREATE_CHARACTER body (already decrypted
    // by the S4 router). Returns false with a reason when the body
    // does not match the wire layout.
    public static bool TryParseCreate(byte[] body, out CreateRequest? request, out string failure)
    {
        request = null;
        failure = "";
        if (body == null || body.Length < 17)
        {
            failure = "short";
            return false;
        }
        byte job = body[0];
        if (job > MaxJobId)
        {
            failure = "job-range";
            return false;
        }
        int nameLen = BitConverter.ToInt32(body, 1);
        if (nameLen < MinNameBytes || nameLen > MaxNameBytes)
        {
            failure = "name-length";
            return false;
        }
        int unpadded = 17 + nameLen;
        if (body.Length < unpadded)
        {
            failure = "short";
            return false;
        }
        // Zero padding past the unpadded length (Skipjack boundary).
        for (int i = unpadded; i < body.Length; i++)
        {
            if (body[i] != 0)
            {
                failure = "nonzero-padding";
                return false;
            }
        }
        // 12-byte tail at [5+nameLen .. 5+nameLen+12).
        ReadOnlySpan<byte> tail = body.AsSpan(5 + nameLen, 12);
        for (int i = 0; i < 12; i++)
        {
            if (i == 8)
                continue;
            byte expected = i == 6 ? (byte)0xFF : (byte)0;
            if (tail[i] != expected)
            {
                failure = "tail-layout";
                return false;
            }
        }
        byte selectedGrow = tail[8];
        if ((job == 9 || job == 10) && selectedGrow != 0)
        {
            failure = "job9-10-grow";
            return false;
        }
        byte[] nameBytes = body.AsSpan(5, nameLen).ToArray();
        if (!TryValidateName(nameBytes, out string name, out string nameFailure))
        {
            failure = nameFailure;
            return false;
        }
        request = new CreateRequest(job, selectedGrow, nameBytes, name);
        return true;
    }

    // Parse an S4 name-check body (op693 / op684, already decrypted):
    // [0:4] u32 LE name length + name bytes, zero padding.
    public static bool TryParseNameCheck(byte[] body, out byte[]? nameBytes, out string failure)
    {
        nameBytes = null;
        failure = "";
        if (body == null || body.Length < 4)
        {
            failure = "short";
            return false;
        }
        int nameLen = BitConverter.ToInt32(body, 0);
        if (nameLen < MinNameBytes || nameLen > MaxNameBytes)
        {
            failure = "name-length";
            return false;
        }
        if (body.Length < 4 + nameLen)
        {
            failure = "short";
            return false;
        }
        for (int i = 4 + nameLen; i < body.Length; i++)
        {
            if (body[i] != 0)
            {
                failure = "nonzero-padding";
                return false;
            }
        }
        byte[] bytes = body.AsSpan(4, nameLen).ToArray();
        if (!TryValidateName(bytes, out _, out string nameFailure))
        {
            failure = nameFailure;
            return false;
        }
        nameBytes = bytes;
        return true;
    }

    // Structural name validation: 2-18 raw bytes, strict GBK decode
    // (no fallback -- invalid sequences fail), no NUL or control
    // characters, not blank. The slang / special-character lists
    // are PVF data and are not checked here.
    public static bool TryValidateName(byte[] nameBytes, out string name, out string failure)
    {
        name = "";
        failure = "";
        if (nameBytes == null || nameBytes.Length < MinNameBytes || nameBytes.Length > MaxNameBytes)
        {
            failure = "name-length";
            return false;
        }
        foreach (byte b in nameBytes)
        {
            if (b == 0)
            {
                failure = "nul-byte";
                return false;
            }
        }
        Encoding gbk;
        try
        {
            gbk = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
        catch
        {
            gbk = Encoding.GetEncoding("GBK");
        }
        string text;
        try
        {
            text = gbk.GetString(nameBytes);
        }
        catch
        {
            failure = "invalid-encoding";
            return false;
        }
        foreach (char c in text)
        {
            if (char.IsControl(c))
            {
                failure = "control-char";
                return false;
            }
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            failure = "blank";
            return false;
        }
        name = text;
        return true;
    }

    // op5 success ack: 13B for a 6-byte name --
    // [0]=1, [1:3]=charId u16 LE, [3:7]=nameLen u32 LE, [7:]=name.
    public static byte[] BuildCreateSuccess(ushort characterId, byte[] nameBytes)
    {
        var body = new byte[7 + nameBytes.Length];
        body[0] = 1;
        BitConverter.GetBytes(characterId).CopyTo(body, 1);
        BitConverter.GetBytes(nameBytes.Length).CopyTo(body, 3);
        nameBytes.CopyTo(body, 7);
        return body;
    }

    // op5 failure: 3B [0][code u16 LE].
    public static byte[] BuildCreateFailure(ushort code)
    {
        var body = new byte[3];
        body[0] = 0;
        BitConverter.GetBytes(code).CopyTo(body, 1);
        return body;
    }

    // Name-check success: 1B {1}.
    public static byte[] BuildNameCheckSuccess() => new byte[1] { 1 };

    // Name-check failure: 3B [0][code u16 LE].
    public static byte[] BuildNameCheckFailure(ushort code)
    {
        var body = new byte[3];
        body[0] = 0;
        BitConverter.GetBytes(code).CopyTo(body, 1);
        return body;
    }
}
