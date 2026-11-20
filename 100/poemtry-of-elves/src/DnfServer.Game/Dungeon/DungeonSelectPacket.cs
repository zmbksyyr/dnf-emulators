// S2C op27 dungeon selection info: the reply to C2S op15
// (ENTER_SELECT_DUNGEON). The client needs it before it will send
// op16 (SELECT_DUNGEON).
// Field order and lengths from the entry builder's
// A(Client100EnterSelectionBody):
//   OpaqueA u32, OpaqueB u32, ListA (count u8 + u16s),
//   OpaqueC u32, ListB (count u8 + u16s), ListC, ListD,
//   UnsupportedPeerGroupCount u8, OpaqueD u32, OpaqueE u16,
//   OpaqueF u16, OpaqueG u32, ConditionalFlag u8,
//   (if nonzero: count u8 + rows of u32+u16+u16),
//   OpaqueH u8, OpaqueI u32, OpaqueJ u32, OpaqueK u32,
//   OpaqueL u16, ListG (count u8 + u32s), ListH (count u8 + u16s),
//   trailing byte u8.
// Body calibrated against the real capture (game-19-10):
//   send-0085 (session 4473b9b6) and send-0079 (session 84c676a7),
//   both after C2S op15 area id 7111, byte-identical, 48 bytes:
//   00000000000000000000000000000000000000000001000100000000
//   000000000000000000000000000000000100000000
// Nonzero bytes: [21]=01 (OpaqueE u16 = 1), [23]=01 (OpaqueF u16 = 1),
// [43]=01 (OpaqueL u16 = 1). Everything else is 0, including the
// trailing byte [47]. All opaque u32s and all lists are 0/empty in
// this capture; only area 7111 was observed, so whether any of them
// vary by area/dungeon is still unknown (待真机校准).

using DnfServer.Protocol;

namespace DnfServer.Game.Dungeon;

public static class DungeonSelectPacket
{
    // Real-capture selection body length, in bytes (game-19-10).
    public const int MinimalLength = 48;

    public static byte[] Build()
    {
        var w = new PacketWriter();
        w.U32(0); // OpaqueA — 0 in capture, 待真机校准
        w.U32(0); // OpaqueB — 0 in capture, 待真机校准
        w.U8(0);  // ListA count (0 rows)
        w.U32(0); // OpaqueC — 0 in capture, 待真机校准
        w.U8(0);  // ListB count (0 rows)
        w.U8(0);  // ListC count (0 rows)
        w.U8(0);  // ListD count (0 rows)
        w.U8(0);  // UnsupportedPeerGroupCount
        w.U32(0); // OpaqueD — 0 in capture, 待真机校准
        w.U16(1); // OpaqueE — 1 in capture
        w.U16(1); // OpaqueF — 1 in capture
        w.U32(0); // OpaqueG — 0 in capture, 待真机校准
        w.U8(0);  // ConditionalFlag (0 = no conditional rows)
        w.U8(0);  // OpaqueH
        w.U32(0); // OpaqueI — 0 in capture, 待真机校准
        w.U32(0); // OpaqueJ — 0 in capture, 待真机校准
        w.U32(0); // OpaqueK — 0 in capture, 待真机校准
        w.U16(1); // OpaqueL — 1 in capture
        w.U8(0);  // ListG count (0 rows)
        w.U8(0);  // ListH count (0 rows)
        w.U8(0);  // Trailing byte — 0 in capture, purpose unknown
        byte[] body = w.ToArray();
        if (body.Length != MinimalLength)
            throw new InvalidOperationException($"DungeonSelectPacket minimal body is {body.Length}B, expected {MinimalLength}B.");
        return body;
    }
}
