// Room interaction after StartMap (op29), measured from game-19-10.
// CORRECTION to the usual assumption: op143/op37/op30 are NOT C2S
// packets the client sends after StartMap. The capture shows:
//   * S2C op143 (16B, type 1, body 01 + 15 zeros) -- once per room,
//     right after StartMap (idx 84/90/96).
//   * S2C op37  (16B, type 1, body 01 + 15 zeros) -- once per room
//     (idx 85/90/91/96). S4 CSV: noti 37 = EXP; the 16B form is EXP
//     with value 0 (a 96B variant at idx 94/101 carries the exp value
//     as u32 at [1:5]: 88 / 22).
//   * S2C op30  (16B, type 0, all zeros) -- once per room
//     (idx 86/91/92/97). S4 CSV: noti 30 = FINISH_LOADING.
//   The room order is op143 -> op37 -> op30 (rooms 1-2; room 3 swaps
//   the first two, so the order is a per-room burst, not a strict law).
//   The client paces the server with sync packets -- C2S op1270
//   (DPROTO_CALLBACK, 0B, 59x) and C2S op1715 (17B, 59x) -- and the
//   server answers each sync with the next queued room notice.
//   C2S op1930 (variable 96-212B, movement/state) gets NO reply in
//   the real capture (17 op1930s in session 9fea80c7 -> 0 S2C op38;
//   S4 CSV: noti 38 is DIE_MONSTER, not a movement echo), so it does
//   NOT drain the queue here; the queue drains on op1270/op1715
//   alone, which the client sends continuously anyway.
// The C2S packets that DO exist for these numbers (town phase):
//   * C2S op143 (6B): 00 <flag> 00 00 00 01, flag = 0x1e (30) / 0x24
//     (36) at idx 28/33/38. S4 CSV cmd 143 = CHANGE_TUTORIAL_FLAG.
//     No attributable S2C reply: log only.
//   * C2S op37 (8B, all zeros): FINISH_LOADING, idx 32/39/42/48.
//     No attributable S2C reply in 37.8: log only. (S4's op37 ->
//     noti 124 is a separate, town-phase mapping and is kept.)
//   * C2S op30: never observed in game-19-10 (S4 CSV cmd 30 =
//     INCREASE_STATUS). Log only if it ever arrives.

using DnfServer.Protocol;

namespace DnfServer.Game.Dungeon;

public static class RoomInteractionPackets
{
    // S2C op143, type 1, 16B: [0]=01, rest zeros (game-19-10 idx 84).
    public static byte[] DungeonProgress()
    {
        var body = new byte[16];
        body[0] = 1;
        return body;
    }

    // S2C op37, type 1, 16B: [0]=01, rest zeros (game-19-10 idx 85).
    // Minimal EXP notice (exp value 0); the 96B variant with a real
    // exp value is ExpGain below.
    public static byte[] Exp()
    {
        var body = new byte[16];
        body[0] = 1;
        return body;
    }

    // S2C op37 EXP gain, type 0, 96B: [0]=01, [1:5]=gained exp u32 LE,
    // rest zeros. Verified from game-19-10: send-0094 (exp 88) and
    // send-0101 (exp 22) -- each follows a DIE_MONSTER (op38) in the
    // same room, one EXP packet per kill. Type 0 (the 16B room notice
    // above is type 1).
    public static byte[] ExpGain(uint gained)
    {
        var body = new byte[96];
        body[0] = 1;
        BitConverter.GetBytes(gained).CopyTo(body, 1);
        return body;
    }

    // S2C op30, type 0, 16B: all zeros (game-19-10 idx 86).
    public static byte[] FinishLoadingNoti()
    {
        return new byte[16];
    }

    // The per-room notice queue, sent one per client sync packet
    // (op1270 / op1715) after StartMap. Order: op143, op37, op30.
    public static IReadOnlyList<GameReply> RoomSequence(ushort op143, ushort op37, ushort op30)
    {
        return new[]
        {
            new GameReply(op143, 1, DungeonProgress()),
            new GameReply(op37, 1, Exp()),
            new GameReply(op30, 0, FinishLoadingNoti()),
        };
    }

    // S2C op45, type 1, 16B: [0]=01, rest zeros (game-19-10
    // send-0094). Sent right before the next room's StartMap when
    // the client moves rooms (C2S op45). 37.8 only -- S4 noti 45
    // is START_PVP, so S4 sends no op45 ack.
    public static byte[] MoveMapNotice()
    {
        var body = new byte[16];
        body[0] = 1;
        return body;
    }

    // Per-room notice queue, by room. game-19-10: room 1 (0,0) gets
    // op143+op37+op30 (send-0090/0091/0092); room 2 (1,0) gets
    // op37+op30 only (send-0096/0097, no op143). op143 is a
    // first-room/tutorial notice, not a per-room one.
    public static IReadOnlyList<GameReply> RoomSequenceForRoom(byte gridX, byte gridY, ushort op143, ushort op37, ushort op30)
    {
        if (gridX == 0 && gridY == 0)
            return RoomSequence(op143, op37, op30);
        return new[]
        {
            new GameReply(op37, 1, Exp()),
            new GameReply(op30, 0, FinishLoadingNoti()),
        };
    }
}
