// Drop / pickup packet bodies. S4 only.
//
// *** ALL LAYOUTS HERE ARE DESIGNED, NOT CAPTURED. ***
// The S4 CSVs name the opcodes (cmd 43 GET_ITEM, noti 40 DROP_ITEM,
// noti 39 GET_ITEM, noti 14 UPDATE_ITEM_LIST) but define no body
// layout, and no capture of any of these packets exists in the
// project (game-19-10/11/12, cap-game24: 0 hits). The layouts below
// follow the project's established conventions (u32 LE ids/counts,
// the same framing as the other S4 packets) and are the smallest
// shape that lets a client identify a ground item, pick it up, and
// refresh its bag. Every handler logs the raw bytes it receives, so
// a real S4 capture can correct these layouts. Do NOT present any
// of these bodies as measured fact.

namespace DnfServer.Game.Items;

public static class DropPackets
{
    // S2C noti 40 DROP_ITEM (ground spawn), 16B, type 0:
    //   [0:4]  groundId u32 LE (server-assigned, per session, from 1)
    //   [4:8]  itemId u32 LE (0 = gold)
    //   [8:12] count u32 LE (gold amount, or 1 for equipment)
    //   [12:14] x u16 LE (0 -- the server tracks no dungeon position
    //           yet, same as StartMap actors carrying no coordinates)
    //   [14:16] y u16 LE (0 -- same)
    public static byte[] DropItem(uint groundId, uint itemId, uint count)
    {
        var body = new byte[16];
        BitConverter.GetBytes(groundId).CopyTo(body, 0);
        BitConverter.GetBytes(itemId).CopyTo(body, 4);
        BitConverter.GetBytes(count).CopyTo(body, 8);
        return body;
    }

    // C2S op43 GET_ITEM (pickup request), 4B: [u32 groundId LE].
    // 4B is not CAST-128 block-aligned (op43 -> cipher index 1,
    // block 8), so the server's cipher passes it through as
    // plaintext -- the same 4B precedent as the quest op31.
    public static bool TryParseGetItem(byte[] body, out uint groundId)
    {
        groundId = 0;
        if (body.Length < 4)
            return false;
        groundId = BitConverter.ToUInt32(body, 0);
        return true;
    }

    // S2C noti 39 GET_ITEM (pickup ack), 12B, type 0:
    //   [0:4]  groundId u32 LE (the picked-up item)
    //   [4:8]  itemId u32 LE (0 = gold)
    //   [8:12] count u32 LE (gold amount, or 1 for equipment)
    public static byte[] GetItemAck(uint groundId, uint itemId, uint count)
    {
        var body = new byte[12];
        BitConverter.GetBytes(groundId).CopyTo(body, 0);
        BitConverter.GetBytes(itemId).CopyTo(body, 4);
        BitConverter.GetBytes(count).CopyTo(body, 8);
        return body;
    }

    // S2C noti 14 UPDATE_ITEM_LIST (inventory refresh), type 0:
    //   [0:4]  gold u32 LE
    //   [4:6]  itemCount u16 LE (non-gold rows only)
    //   per item: [u32 itemId LE][u32 count LE]
    // Sent after every successful pickup so the client can redraw
    // the bag without re-requesting the list.
    public static byte[] UpdateItemList(uint gold, IReadOnlyList<(uint ItemId, uint Count)> items)
    {
        var body = new byte[6 + items.Count * 8];
        BitConverter.GetBytes(gold).CopyTo(body, 0);
        BitConverter.GetBytes((ushort)items.Count).CopyTo(body, 4);
        for (int i = 0; i < items.Count; i++)
        {
            BitConverter.GetBytes(items[i].ItemId).CopyTo(body, 6 + i * 8);
            BitConverter.GetBytes(items[i].Count).CopyTo(body, 6 + i * 8 + 4);
        }
        return body;
    }
}
