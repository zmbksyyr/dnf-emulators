using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // NOTI 344 (110CN TITLE_BOOK_LIST): five categories (0 general .. 4 event) for
    // the current character, one packet per category. isOtherUser=0/peerId=0 selects
    // the own title-book array.
    private async Task SendTitleBookAsync(Stream stream, GameSession s, string reason)
    {
        if (s.Selected == null) return;
        var row = _store.FindCharacter(s.Selected.Id) ?? s.Selected;
        var book = CharStore.GetTitleBook(row);
        var craft = CharStore.GetCraftState(row);
        for (int category = 0; category < TitleBookCatalog.Categories.Length; category++)
        {
            var rows = book.Where(e => e.Category == category).OrderBy(e => e.Index)
                .Select(e => BuildTitleBookWireRow(e, craft)).ToList();
            await SendAsync(stream, s, 0, 344, Packets.TitleBook344((uint)category, rows), reason + "-cat" + category);
        }
    }

    private static Packets.TitleBookWireRow BuildTitleBookWireRow(CharStore.TitleBookEntry e, Dictionary<int, CharStore.CraftState> craft)
    {
        craft.TryGetValue(CharStore.TitleCraftSlot(e.Category, e.Index), out var c);
        if (c?.Item != e.ItemId) c = null;
        byte upgradeAndAmp = 0;
        ushort ampValue = 0;
        ushort titleTable = 0, titleOption = 0;
        uint quality = 0, enchantCard = 0;
        if (c != null)
        {
            // Same packing as the client wire row: reinforcement (0..31) in bits
            // 0..4, visible amplification type (0..7) in bits 5..7.
            byte ampType = c.Type is >= 1 and <= 4 ? (byte)c.Type : (byte)0;
            upgradeAndAmp = (byte)((c.Upgrade & 0x1F) | ((ampType & 0x07) << 5));
            ampValue = (ushort)Math.Clamp(c.Type >= 128 ? 0 : c.Value, 0, ushort.MaxValue);
            quality = c.Quality;
            enchantCard = c.EnchantCard;
            if (c.TitleTable != 0 && c.TitleOption != 0) { titleTable = c.TitleTable; titleOption = c.TitleOption; }
        }
        int maxDur = RepairCatalog.MaxDurability((int)e.ItemId);
        ushort durability = (ushort)Math.Clamp(maxDur <= 0 ? 0 : maxDur, 0, ushort.MaxValue);
        return new Packets.TitleBookWireRow(
            Slot: (ushort)Math.Clamp(e.Index, 0, ushort.MaxValue),
            ItemId: (uint)Math.Clamp(e.ItemId, 0L, uint.MaxValue),
            QualitySeed: quality,
            UpgradeAndAmp: upgradeAndAmp,
            Durability: durability,
            SealFlag: 0,
            EnchantCardId: enchantCard,
            AmpValue: ampValue,
            TitleTable: titleTable,
            TitleOption: titleOption,
            ExpireTime: uint.MaxValue);
    }

    private async Task SendTitleBookFailAsync(Stream stream, GameSession s, uint op, ushort error, int list, int category, string reason)
    {
        // Failure ACK 11B: 0:u8, error:u16, list:i32, category:i32.
        var ack = new byte[11];
        ack[0] = 0;
        BitConverter.GetBytes(error).CopyTo(ack, 1);
        BitConverter.GetBytes(list).CopyTo(ack, 3);
        BitConverter.GetBytes(category).CopyTo(ack, 7);
        await SendAsync(stream, s, 1, (ushort)op, ack, reason);
    }

    private async Task SendTitleBookOkAsync(Stream stream, GameSession s, uint op, int list, int slot, int category, int index, string reason)
    {
        // Success ACK 17B: 1:u8, list:i32, slot:i32, category:i32, index:i32.
        var ack = new byte[17];
        ack[0] = 1;
        BitConverter.GetBytes(list).CopyTo(ack, 1);
        BitConverter.GetBytes(slot).CopyTo(ack, 5);
        BitConverter.GetBytes(category).CopyTo(ack, 9);
        BitConverter.GetBytes(index).CopyTo(ack, 13);
        await SendAsync(stream, s, 1, (ushort)op, ack, reason);
    }

    // C2S 404 TITLE_BOOK_PUT / 405 TITLE_BOOK_GET (20B): five little-endian i32
    // [containerType][slot][itemId][category][bookSlot]. PUT: containerType 0 =
    // ordinary bag, 3 = worn (slot 13 is the title slot, internal equip slot 17).
    // GET: containerType 0 = withdraw into the bag (slot 9..64; out-of-range
    // requests resolve to the first free slot), 3 or 0x11 = direct wear to the
    // title slot (resolved slot 13). Slot layout and item admission come from
    // etc/titlebook.etc (TitleBookCatalog). Quest-owned titles (QuestId > 0) can
    // only be worn (GET), never put back in the bag; free display slots (event
    // 10..99) can be retrieved. ACK 404/405: 17B success = [1][container][slot]
    // [category][bookSlot], 11B failure = [0][u16 err][container][category].
    private async Task HandleTitleBookOpAsync(Stream stream, GameSession s, uint op, byte[] body)
    {
        bool put = op == 404;
        string verb = put ? "put" : "get";
        if (!CurrentPlayer(s) || s.Selected == null || s.Account == null)
        {
            _log.Write($"DIAG titlebook-unauth op={op}");
            return;
        }
        if (body.Length != 20)
        {
            _log.Write($"DIAG titlebook-badlen op={op} len={body.Length}");
            await SendTitleBookFailAsync(stream, s, op, 2, 0, 0, $"titlebook-{verb}-badlen");
            return;
        }
        int container = BitConverter.ToInt32(body, 0);
        int slotReq = BitConverter.ToInt32(body, 4);
        int itemId = BitConverter.ToInt32(body, 8);
        int category = BitConverter.ToInt32(body, 12);
        int index = BitConverter.ToInt32(body, 16);
        async Task Fail(ushort err, string why)
        {
            _log.Write($"DIAG titlebook-{verb}-fail char={s.Selected?.Id} op={op} err={err} why={why} type={container} slot={slotReq} item={itemId} cat={category} idx={index}");
            await SendTitleBookFailAsync(stream, s, op, err, container, category, $"titlebook-{verb}-fail");
        }
        if (slotReq is < 0 or > short.MaxValue || category is < 0 or > 4)
        { await Fail(2, "shape"); return; }
        if (put ? container is not (0 or 3) : container is not (0 or 3 or 17))
        { await Fail(2, "container"); return; }
        if (itemId <= 0 || !TitleBookCatalog.Fits(category, index, itemId))
        { await Fail(2, "slot"); return; }
        var row = _store.FindCharacter(s.Selected.Id);
        if (row == null || row.AccountId != s.Account) { await Fail(2, "char"); return; }
        var book = CharStore.GetTitleBook(row);
        var inv = CharStore.GetInventory(row);
        var equipment = CharStore.GetEquipment(row).ToList();
        const int TitleEquipSlot = 17; // actor slot 13 = title, internal slot 17
        int displacedBag = -1;
        int bookPos = book.FindIndex(e => e.Category == category && e.Index == index);
        int wornPos = equipment.FindIndex(e => e.EquipSlot == TitleEquipSlot);
        bool wornChanged = false, bagChanged = false;
        int resolvedSlot = slotReq;
        if (put)
        {
            // PUT container 0: move one title from the bag into its book slot.
            // PUT container 3: move the worn title (slot 13) into the book.
            // An occupied target swaps the previous book title back to the source.
            if (bookPos >= 0 && book[bookPos].ItemId == itemId) { await Fail(2, "already"); return; }
            if (container == 0)
            {
                int src = inv.FindIndex(i => i.Slot == slotReq && i.ItemId == itemId && i.Count > 0);
                if (src < 0) { await Fail(2, "nosource"); return; }
                if (inv[src].Count != 1) { await Fail(2, "stack"); return; }
                inv.RemoveAt(src);
                if (bookPos >= 0)
                {
                    // Swap displaced title back to the source bag slot.
                    inv.Add((slotReq, book[bookPos].ItemId, 1));
                    book.RemoveAt(bookPos);
                }
                bagChanged = true;
            }
            else
            {
                if (slotReq != 13) { await Fail(2, "wornslot"); return; }
                if (wornPos < 0 || equipment[wornPos].ItemId != (uint)itemId) { await Fail(2, "worn"); return; }
                equipment.RemoveAt(wornPos);
                if (bookPos >= 0)
                {
                    equipment.Add((TitleEquipSlot, (uint)book[bookPos].ItemId));
                    book.RemoveAt(bookPos);
                }
                wornChanged = true;
            }
            book.Add(new CharStore.TitleBookEntry(category, index, itemId));
        }
        else
        {
            if (bookPos < 0 || book[bookPos].ItemId != itemId) { await Fail(2, "missing"); return; }
            if (container != 0)
            {
                // Direct wear from the book: equipped title goes to the first
                // free bag equipment slot (9..64), like the reference server.
                if (CharStore.WornSlotForEquipment(itemId) != TitleEquipSlot) { await Fail(2, "nottitle"); return; }
                int need = EquipmentMetadata.WearLevel(itemId);
                if (need > 0 && row.Level < need) { await Fail(6, "level"); return; }
                if (wornPos >= 0 && equipment[wornPos].ItemId > 0)
                {
                    var used = inv.Select(i => i.Slot).ToHashSet();
                    int freeBag = CharStore.FirstFreeSlot(used, 9, 64);
                    if (freeBag < 0) { await Fail(11, "bagfull"); return; }
                    displacedBag = freeBag;
                    inv.Add((freeBag, equipment[wornPos].ItemId, 1));
                    equipment.RemoveAt(wornPos);
                    bagChanged = true;
                }
                else if (wornPos >= 0) equipment.RemoveAt(wornPos);
                equipment.Add((TitleEquipSlot, (uint)itemId));
                book.RemoveAt(bookPos);
                wornChanged = true;
                resolvedSlot = 13;
            }
            else
            {
                // Retrieve from the book back into the bag. A requested slot
                // outside the equipment range resolves to the first free slot;
                // an occupied requested slot is rejected.
                if (TitleBookCatalog.HasQuest(category, index)) { await Fail(5, "questtitle"); return; }
                int dst = slotReq;
                if (dst is >= 9 and <= 64)
                {
                    if (inv.Any(i => i.Slot == dst)) { await Fail(11, "occupied"); return; }
                }
                else
                {
                    dst = CharStore.FirstFreeSlot(inv.Select(i => i.Slot).ToHashSet(), 9, 64);
                    if (dst < 0) { await Fail(11, "bagfull"); return; }
                }
                inv.Add((dst, itemId, 1));
                book.RemoveAt(bookPos);
                bagChanged = true;
                resolvedSlot = dst;
            }
        }
        int bookKey = CharStore.TitleCraftSlot(category,index);
        int otherKey = container == 0 ? (put ? slotReq : resolvedSlot) : 65536 + TitleEquipSlot;
        var saved = _store.CommitTitleBook(row, book, inv, equipment, put && container == 0 ? slotReq : -1,
            put ? otherKey : bookKey, put ? bookKey : otherKey, displacedBag);
        if (saved == null) { await Fail(2, "persist"); return; }
        ApplyTicketRow(s, saved);
        await SendTitleBookOkAsync(stream, s, op, container, resolvedSlot, category, index, $"titlebook-{verb}-ack");
        // Projection order: ACK first (the native consumer moves the existing
        // title object), then bag/appearance projections. The native client
        // updates its local title book from the ACK and does not need a 344
        // refresh here; 344 is republished on select and town entry.
        if (bagChanged)
        {
            uint gold = (uint)Math.Max(0, CharStore.GetGold(saved));
            var nowInv = CharStore.GetInventory(saved);
            byte[] bag = s.Phase == "Town"
                ? Packets.ItemMain13Town(gold, nowInv, (ushort)CharStore.GetExpansionExtraSlots(saved), CharStore.GetUnsealed(saved), CharStore.GetDurability(saved), CharStore.GetItemEnchant(saved), CharStore.GetBagSortLocks(saved))
                : Packets.ItemMain13(gold, nowInv, (ushort)CharStore.GetExpansionExtraSlots(saved), CharStore.GetUnsealed(saved), CharStore.GetDurability(saved), CharStore.GetItemEnchant(saved), CharStore.GetBagSortLocks(saved));
            await SendAsync(stream, s, 0, 13, bag, $"titlebook-{verb}-bag13");
        }
        if (wornChanged)
        {
            var wornNow = CharStore.GetEquipment(saved).FirstOrDefault(e => e.EquipSlot == TitleEquipSlot);
            byte[] worn14 = wornNow.ItemId > 0
                ? Packets.WornUpdate14(13, TitleEquipSlot, wornNow.ItemId, CharStore.GetUnsealed(saved), CharStore.GetDurability(saved), CharStore.GetCraftState(saved))
                : Packets.WornUpdate14(13, TitleEquipSlot, 0, null);
            await SendAsync(stream, s, 0, 14, worn14, $"titlebook-{verb}-worn14");
            if (s.Phase == "Town")
                await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), $"titlebook-{verb}-town-avatar-summary637");
            await RestoreAppearanceAsync(stream, s);
            byte[] info549 = s.Phase == "Town" ? TownUserInfo549For(s) : DungeonUserInfo549For(s);
            await SendSelfActorAsync(stream, s, info549, $"titlebook-{verb}-userinfo549");
        }
        _log.Write($"DIAG titlebook-{verb}-ok char={s.Selected?.Id} type={container} slot={slotReq} resolved={resolvedSlot} item={itemId} cat={category} idx={index} titles={book.Count} bag={inv.Count} worn={(wornChanged ? 1 : 0)}");
    }
}
