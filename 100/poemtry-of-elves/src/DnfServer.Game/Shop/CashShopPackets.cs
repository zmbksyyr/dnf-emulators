// Cash shop packet bodies, S4 only.
//
// Evidence status per builder -- CAPTURED / DECODED / DESIGNED are
// different claims, do not mix them:
//   CeraBalance (noti 53)      -- CAPTURED. Two samples agree: HF char
//     云栖 cera = 99,000,010 (0x05ED8F0A); game-24 char test123 cera = 0.
//     Body 16B: [0]=01, [1:5]=cera u32 LE, rest zeros. Sent during town
//     entry right after noti 23 (game-24 frames 106, 145; HF 2x).
//   PurchaseLimitInfo (noti 706) -- DECODED from two captures (HF 1048B
//     for 4 entries, game-24 528B for 2 entries). Layout:
//       [0]   = 01 (version)
//       [1]   = entry count (u8; 02 game-24, 04 HF)
//       per entry: [u8 nameLen][3 zeros][name GBK]
//                  [56 x i32 (-100)] [28 zeros]
//     56 = the limited-item slots; -100 (0xFFFFFF9C) is the sentinel in
//     every entry of both captures (no limited purchase had been made).
//     The body is zero-padded to a multiple of 8 (HF 1044 -> 1048,
//     game-24 524 -> 528). One entry per character on the account.
//     UNEXPLAINED: the last entry in BOTH captures is named "123"
//     (game-24 Mid is "0", HF Mid is "4214081513", so it is not the
//     account Mid). It is NOT reproduced by this builder -- only real
//     roster characters are listed. Later sends in a session have
//     zeros where the first send has the -100 values (HF: first body
//     has them, later 3 do not; game-24: same), so only the
//     first-send shape is built here.
//     WIRED in step 2: HandleUserInfo appends it to the op8 roster
//     reply (one entry per roster character, real names only).
//     Slot values: the overload taking SlotValues writes the
//     per-character PURCHASED COUNT for each limited slot (slots
//     0..9 = the 10 fashion items, catalog order); -100 stays for
//     never-purchased slots. The count-vs-remaining reading is a
//     GUESS -- no capture of a post-purchase 706 exists; the -100
//     sentinel only proves the "no record" state.
//   ShopList (opcode 876 reply) -- DESIGNED. No list packet exists in
//     the S4 CSVs (catalog is client-side data in the real client).
//     Body: [u32 count LE][per item: u32 itemId LE][u32 priceCera LE]
//           [u8 kind]. Reply echoes the request opcode (876), type 1
//     -- the same echo pattern as the name-check replies (op693/684).
//   CashInventory (noti 316) -- DESIGNED. Body: [u32 count LE]
//     [per purchase: u32 itemId LE][u32 count LE][u32 priceCera LE].
//   Buy request (C2S op64) -- DESIGNED. Body 8B: [u32 itemId LE]
//     [u32 count LE]. 8B is XTEA block-aligned (op64 -> cipher index
//     8), so the real client must send it XTEA-encrypted with the
//     session key; the server decrypts it before the router sees it.

using System.Text;

namespace DnfServer.Game.Shop;

public static class CashShopPackets
{
    // S2C noti 53 CERA, 16B, type 0. CAPTURED (see header).
    public static byte[] CeraBalance(uint cera)
    {
        var body = new byte[16];
        body[0] = 1;
        BitConverter.GetBytes(cera).CopyTo(body, 1);
        return body;
    }

    // S2C noti 706 CASH_SHOP_PURCHASE_LIMIT_INFO. DECODED (see header).
    // One entry per character name, in roster order. The body is
    // zero-padded to a multiple of 8. All slots -100 (never purchased).
    public static byte[] PurchaseLimitInfo(IReadOnlyList<string> characterNames)
        => PurchaseLimitInfo(characterNames
            .Select(n => (n, Enumerable.Repeat(-100, 56).ToArray()))
            .ToList());

    // Same body, with per-character slot values: entries are
    // (character name, 56 slot values). A slot value is -100 when the
    // character never bought that limited item, otherwise the count
    // purchased (see header: count-vs-remaining is a guess).
    // Slots beyond the array length (or beyond the 56) read as -100.
    public static byte[] PurchaseLimitInfo(IReadOnlyList<(string Name, int[] SlotValues)> entries)
    {
        Encoding gbk = Encoding.GetEncoding("GBK");
        var body = new List<byte> { 1, (byte)entries.Count };
        foreach ((string name, int[] slots) in entries)
        {
            byte[] nameBytes = gbk.GetBytes(name);
            body.Add((byte)nameBytes.Length);
            body.Add(0);
            body.Add(0);
            body.Add(0);
            body.AddRange(nameBytes);
            for (int i = 0; i < 56; i++)
                body.AddRange(BitConverter.GetBytes(i < slots.Length ? slots[i] : -100));
            body.AddRange(new byte[28]);
        }
        while (body.Count % 8 != 0)
            body.Add(0);
        return body.ToArray();
    }

    // Shop list reply (opcode 876, type 1). DESIGNED (see header).
    public static byte[] ShopList(IReadOnlyList<CashShopItem> items)
    {
        var body = new byte[4 + items.Count * 9];
        BitConverter.GetBytes((uint)items.Count).CopyTo(body, 0);
        for (int i = 0; i < items.Count; i++)
        {
            int off = 4 + i * 9;
            BitConverter.GetBytes(items[i].ItemId).CopyTo(body, off);
            BitConverter.GetBytes(items[i].PriceCera).CopyTo(body, off + 4);
            body[off + 8] = (byte)items[i].Kind;
        }
        return body;
    }

    // S2C noti 316 CASH_INVENTORY. DESIGNED (see header).
    public static byte[] CashInventory(IReadOnlyList<CashPurchase> purchases)
    {
        var body = new byte[4 + purchases.Count * 12];
        BitConverter.GetBytes((uint)purchases.Count).CopyTo(body, 0);
        for (int i = 0; i < purchases.Count; i++)
        {
            int off = 4 + i * 12;
            BitConverter.GetBytes(purchases[i].ItemId).CopyTo(body, off);
            BitConverter.GetBytes(purchases[i].Count).CopyTo(body, off + 4);
            BitConverter.GetBytes(purchases[i].PriceCera).CopyTo(body, off + 8);
        }
        return body;
    }

    // C2S op64 BUY_CERASHOP_ITEM request, 8B. DESIGNED (see header).
    public static bool TryParseBuy(byte[] body, out uint itemId, out uint count)
    {
        itemId = 0;
        count = 0;
        if (body.Length < 8)
            return false;
        itemId = BitConverter.ToUInt32(body, 0);
        count = BitConverter.ToUInt32(body, 4);
        return true;
    }
}
