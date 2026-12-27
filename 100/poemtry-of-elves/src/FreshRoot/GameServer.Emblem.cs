using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Worn avatars use the same variable socket and dye blocks as bag avatars.
    // The worn list uses actor slots, while saved sockets and tints use internal slots.
    internal static byte[] WornAvatarDelta(CharRow row, int slot, long itemId)
    {
        var a = CharStore.GetWornAvatars(row).FirstOrDefault(x => x.Slot == slot && x.ItemId == itemId);
        int actor = CharStore.ActorSlotForEquipSlot(slot);
        if (a.ItemId <= 0) return Packets.WornUpdate14(actor, slot, itemId);
        var packet = Packets.UpdateAvatar14(actor, a.ItemId, a.Period, a.PurchasedAt, a.Ability,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(), CharStore.GetWornAvatarSockets(row).GetValueOrDefault(slot));
        if (CharStore.AvatarTints(row).TryGetValue(CharStore.WornTint + slot, out var tint))
            packet = AvatarTintRows.Bag(packet, new Dictionary<int, CharStore.AvatarTint> { [actor] = tint });
        packet[0] = 3;
        return packet;
    }

    private static bool ValidEmblemTail(byte[] body, int offset)
    {
        if (offset == body.Length) return true;
        if (body.Length - offset > 16) return false;
        for (int i = offset; i < body.Length; i++) if (body[i] != 0) return false;
        return true;
    }

    private static byte[] EmblemAccepted(IReadOnlyList<CharStore.EmblemRemaining> rows)
    {
        var list = new List<byte> { 1, (byte)rows.Count };
        foreach (var r in rows.OrderBy(x => x.Slot)) { Wire.PutU16(list, (ushort)r.Slot); Wire.PutU32(list, (uint)Math.Max(0, r.Remaining)); }
        return list.ToArray();
    }

    // 201：时装修饰徽章镶嵌（space=1 时装背包 / space=3 穿戴时装）。
    private async Task HandleAvatarEmblemAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || body.Length < 8)
        { await SendAsync(stream, s, 1, 201, new byte[] { 0, 19, 0 }, "avatar-emblem-bad201"); return; }
        byte space = body[0];
        if (space is not (1 or 3))
        { await SendAsync(stream, s, 1, 201, new byte[] { 0, 19, 0 }, "avatar-emblem-bad201"); return; }
        int targetSlot = BitConverter.ToUInt16(body, 1);
        int count = body[7];
        if (count is < 1 or > 5 || body.Length < 8 + count * 7 || !ValidEmblemTail(body, 8 + count * 7))
        { await SendAsync(stream, s, 1, 201, new byte[] { 0, 19, 0 }, "avatar-emblem-bad201"); return; }
        var rows = new List<(int Slot, long ItemId, int Socket)>();
        for (int i = 0; i < count; i++)
        {
            int at = 8 + i * 7;
            rows.Add((BitConverter.ToUInt16(body, at), 0, body[at + 6]));
        }
        var before = s.Selected;
        var remaining = new List<CharStore.EmblemRemaining>();
        var row = _store.EmbedAvatarEmblems(before, space, targetSlot, rows.ToArray(), remaining, out string why);
        if (row == null)
        {
            _log.Write($"DIAG emblem-avatar-rejected char={before?.Id} space={space} target={targetSlot} why={why}");
            await SendAsync(stream, s, 1, 201, new byte[] { 0, 19, 0 }, "avatar-emblem-rejected201");
            return;
        }
        ApplyTicketRow(s, row);
        // Preserve the active emblem tab. A stacked costume may split into a second slot.
        await SendAsync(stream, s, 1, 201, EmblemAccepted(remaining), "avatar-emblem-ok201");
        if (space == 1)
        {
            var oldSlots = CharStore.GetAvatarInventory(before).Select(x => x.Slot).ToHashSet();
            var locks = CharStore.GetAvatarSortLocks(row);
            var tints = CharStore.AvatarTints(row);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var a in CharStore.GetAvatarInventory(row).Where(x => x.Slot == targetSlot || !oldSlots.Contains(x.Slot)))
            {
                var packet = Packets.UpdateAvatar14(a.Slot, a.ItemId, a.Period, a.PurchasedAt, a.Ability,
                    now, CharStore.GetAvatarBagSocket(row, a.Slot), locks.Contains(a.Slot));
                await SendAsync(stream, s, 0, 14, AvatarTintRows.Bag(packet, tints), "avatar-emblem-target14");
            }
        }
        await SendItemDelta14Async(stream, s, before);
        if (space == 3)
        {
            await SendSelfActorAsync(stream, s, TownUserInfo549For(s), "avatar-emblem-actor2");
            var worn = CharStore.GetWornAvatars(row).Single(x => x.Slot == targetSlot);
            await SendAsync(stream, s, 0, 14, WornAvatarDelta(row, targetSlot, worn.ItemId), "avatar-emblem-worn14");
        }
        _log.Write($"DIAG emblem-avatar-ok char={row.Id} space={space} target={targetSlot} rows={rows.Count}");
    }

    // 202：时装分解。
    private async Task HandleAvatarDisassemblyAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || body.Length != 6)
        {
            _log.Write($"DIAG avatar-disassembly-bad202 char={s.Selected?.Id} phase={s.Phase} length={body.Length}");
            await SendAsync(stream, s, 1, 202, new byte[] { 0, 0, 0 }, "avatar-disassembly-bad202"); return;
        }
        int slot = BitConverter.ToUInt16(body, 0);
        long template = BitConverter.ToUInt32(body, 2);
        var before = s.Selected;
        var grants = new List<(int Slot, long Item, long Count)>();
        var row = _store.DisassembleAvatar(before, slot, template, grants, out string why);
        if (row == null)
        {
            _log.Write($"DIAG emblem-disassembly-rejected char={before?.Id} slot={slot} item={template} why={why}");
            await SendAsync(stream, s, 1, 202, new byte[] { 0, 0, 0 }, "avatar-disassembly-rejected202");
            return;
        }
        ApplyTicketRow(s, row);
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack, (ushort)slot);
        Wire.PutU16(ack, (ushort)grants.Count);
        foreach (var g in grants) { Wire.PutU16(ack, (ushort)g.Slot); Wire.PutU32(ack, (uint)g.Item); Wire.PutU32(ack, (uint)g.Count); }
        await SendAsync(stream, s, 1, 202, ack.ToArray(), "avatar-disassembly-ok202");
        // ACK202 原生按来源槽扣除装扮并更新奖励槽；只补轻量 N14(list=0) 增量，
        // 批量重铸时严禁发 N13 主背包/时装背包全量，否则客户端重建背包导致后续 C202 目标槽位错位。
        await SendItemDelta14Async(stream, s, before);
        _log.Write($"DIAG emblem-disassembly-ok char={row.Id} slot={slot} item={template} rewards={grants.Count}");
    }

    // 206：时装开孔（7421 镶嵌栏开启装置）。
    private async Task HandleAvatarDrillAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || body.Length != 8)
        { await SendAsync(stream, s, 1, 206, new byte[] { 0, 0, 0 }, "avatar-drill-bad206"); return; }
        int avatarSlot = BitConverter.ToUInt16(body, 0);
        long template = BitConverter.ToUInt32(body, 2);
        int sourceSlot = BitConverter.ToUInt16(body, 6);
        var before = s.Selected;
        var row = _store.DrillAvatarSocket(before, avatarSlot, template, sourceSlot, out string why);
        if (row == null)
        {
            _log.Write($"DIAG emblem-drill-rejected char={before?.Id} avatar={avatarSlot} item={template} source={sourceSlot} why={why}");
            await SendAsync(stream, s, 1, 206, new byte[] { 0, 0, 0 }, "avatar-drill-rejected206");
            return;
        }
        ApplyTicketRow(s, row);
        await SendAvatarInventoryAsync(stream, s);
        var ack = new List<byte> { 1 }; Wire.PutU16(ack, (ushort)avatarSlot); Wire.PutU16(ack, (ushort)sourceSlot);
        await SendAsync(stream, s, 1, 206, ack.ToArray(), "avatar-drill-ok206");
        await SendItemMain13Async(stream, s);
        _log.Write($"DIAG emblem-drill-ok char={row.Id} avatar={avatarSlot} item={template} source={sourceSlot}");
    }

    // 256：徽章合成（2..5 个同色徽章）。
    private async Task HandleEmblemCompoundAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || body.Length < 1)
        { await SendAsync(stream, s, 1, 256, new byte[] { 0, 0, 0 }, "emblem-compound-bad256"); return; }
        int count = body[0];
        if (count is < 2 or > 5 || body.Length != 1 + count * 6)
        { await SendAsync(stream, s, 1, 256, new byte[] { 0, 0, 0 }, "emblem-compound-bad256"); return; }
        var rows = new List<(int Slot, long ItemId)>();
        for (int i = 0; i < count; i++)
        {
            int at = 1 + i * 6;
            uint template = BitConverter.ToUInt32(body, at);
            int slot = BitConverter.ToUInt16(body, at + 4);
            if (template == 0 || template == uint.MaxValue || slot < 289 || slot > 360)
            { await SendAsync(stream, s, 1, 256, new byte[] { 0, 0, 0 }, "emblem-compound-bad256"); return; }
            rows.Add((slot, template));
        }
        var before = s.Selected;
        var rewards = new List<(long Item, long Count)>();
        var row = _store.CompoundEmblems(before, rows.ToArray(), rewards, out string why);
        if (row == null)
        {
            _log.Write($"DIAG emblem-compound-rejected char={before?.Id} count={count} why={why}");
            await SendAsync(stream, s, 1, 256, new byte[] { 0, 0, 0 }, "emblem-compound-rejected256");
            return;
        }
        ApplyTicketRow(s, row);
        var ack = new List<byte> { 1, (byte)rewards.Count };
        foreach (var r in rewards) { Wire.PutU32(ack, (uint)r.Item); Wire.PutU32(ack, (uint)r.Count); }
        await SendAsync(stream, s, 1, 256, ack.ToArray(), "emblem-compound-ok256");
        // 与 110 一致：合成成功只发轻量 N14(list=0) 增量（同槽换模板先删后写），不发全量 N13。
        await SendItemDelta14Async(stream, s, before);
        _log.Write($"DIAG emblem-compound-ok char={row.Id} inputs={count} rewards=[{string.Join(",", rewards.Select(r => $"{r.Item}x{r.Count}"))}]");
    }

    // 主背包 N14(list=0) 增量：新增/叠加/消耗/同槽换模板（先删后写）。
    // 仅用于 202/256 这类批量操作的轻量同步，避免全量 N13 重建背包。
    private async Task SendItemDelta14Async(Stream stream, GameSession s, CharRow before)
    {
        var oldRows = CharStore.GetInventory(before).ToDictionary(i => i.Slot);
        var newRows = CharStore.GetInventory(s.Selected).ToDictionary(i => i.Slot);
        var deletedFirst = new List<int>();
        var updates = new List<(int Slot, long ItemId, long Count)>();
        foreach (var (slot, next) in newRows.OrderBy(kv => kv.Key))
        {
            if (oldRows.TryGetValue(slot, out var prior))
            {
                if (prior.ItemId == next.ItemId && prior.Count == next.Count) continue;
                if (prior.ItemId != next.ItemId) deletedFirst.Add(slot);
            }
            updates.Add((slot, next.ItemId, next.Count));
        }
        var removed = oldRows.Keys.Where(slot => !newRows.ContainsKey(slot)).OrderBy(slot => slot).ToList();
        foreach (int slot in deletedFirst)
            await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, uint.MaxValue, 0), "emblem-item14-delete");
        foreach (var (slot, item, count) in updates)
            await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, item, count), "emblem-item14-delta");
        foreach (int slot in removed)
            await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, uint.MaxValue, 0), "emblem-item14-remove");
    }

    // 1788：璀璨徽章升级（徽章升级券 490706394 + 同系材料徽章）。
    private async Task HandleEmblemUpgradeAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || body.Length is not (29 or 32))
        { await SendAsync(stream, s, 1, 1788, new byte[] { 0, 4, 0 }, "emblem-upgrade-bad1788"); return; }
        int targetSlot = BitConverter.ToInt32(body, 13), socket = BitConverter.ToInt32(body, 17);
        int materialSlot = BitConverter.ToInt32(body, 21), ticketSlot = BitConverter.ToInt32(body, 25);
        if (socket is < 0 or > 1 || targetSlot < 0 || materialSlot < 0 || ticketSlot < 0)
        { await SendAsync(stream, s, 1, 1788, new byte[] { 0, 4, 0 }, "emblem-upgrade-bad1788"); return; }
        var before = s.Selected;
        var row = _store.UpgradeEmbeddedEmblem(before, targetSlot, socket, materialSlot, ticketSlot, out string why);
        if (row == null)
        {
            _log.Write($"DIAG emblem-upgrade-rejected char={before?.Id} target={targetSlot} socket={socket} material={materialSlot} ticket={ticketSlot} why={why}");
            await SendAsync(stream, s, 1, 1788, new byte[] { 0, 4, 0 }, "emblem-upgrade-rejected1788");
            return;
        }
        ApplyTicketRow(s, row);
        await SendCraftChangesAsync(stream, s, before);
        await SendItemMain13Async(stream, s);
        var ack = new byte[9]; ack[0] = 1; BitConverter.GetBytes(targetSlot).CopyTo(ack, 5);
        await SendAsync(stream, s, 1, 1788, ack, "emblem-upgrade-ok1788");
        _log.Write($"DIAG emblem-upgrade-ok char={row.Id} target={targetSlot} socket={socket} material={materialSlot}");
    }

    // 907：装备徽章镶嵌（背包内装备，已开孔）。
    private async Task HandleEquipmentEmblemEmbedAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || body.Length < 7)
        { await SendAsync(stream, s, 1, 907, new byte[] { 0, 19, 0 }, "equipment-emblem-bad907"); return; }
        int targetSlot = BitConverter.ToUInt16(body, 0);
        int count = body[6];
        if (count is < 1 or > 2 || body.Length < 7 + count * 7 || !ValidEmblemTail(body, 7 + count * 7))
        { await SendAsync(stream, s, 1, 907, new byte[] { 0, 19, 0 }, "equipment-emblem-bad907"); return; }
        var rows = new List<(int Slot, long ItemId, int Socket)>();
        for (int i = 0; i < count; i++)
        {
            int at = 7 + i * 7;
            rows.Add((BitConverter.ToUInt16(body, at), 0, body[at + 6]));
        }
        var before = s.Selected;
        var remaining = new List<CharStore.EmblemRemaining>();
        var row = _store.EmbedEquipmentEmblems(before, targetSlot, rows.ToArray(), remaining, out string why);
        if (row == null)
        {
            _log.Write($"DIAG emblem-equipment-rejected char={before?.Id} target={targetSlot} why={why}");
            await SendAsync(stream, s, 1, 907, new byte[] { 0, 19, 0 }, "equipment-emblem-rejected907");
            return;
        }
        ApplyTicketRow(s, row);
        // A full inventory reload resets the active emblem tab. The target changes
        // sockets without changing count, so include it separately from stack deltas.
        await SendAsync(stream, s, 1, 907, EmblemAccepted(remaining), "equipment-emblem-ok907");
        var target = CharStore.GetInventory(row).Single(i => i.Slot == targetSlot);
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(targetSlot, target.ItemId, target.Count,
            CharStore.GetUnsealed(row), CharStore.GetDurability(row), CharStore.GetItemEnchant(row)), "equipment-emblem-target14");
        await SendItemDelta14Async(stream, s, before);
        _log.Write($"DIAG emblem-equipment-ok char={row.Id} target={targetSlot} rows={rows.Count}");
    }

    // 908：装备开孔。
    private async Task HandleEquipmentSocketOpenAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || body.Length < 8 || !ValidEmblemTail(body, 8))
        { await SendAsync(stream, s, 1, 908, new byte[] { 0, 19, 0 }, "equipment-socket-bad908"); return; }
        int targetSlot = BitConverter.ToUInt16(body, 0);
        int materialSlot = BitConverter.ToUInt16(body, 6);
        var before = s.Selected;
        var device = CharStore.GetInventory(before).FirstOrDefault(i => i.Slot == materialSlot);
        var remaining = new List<CharStore.EmblemRemaining>();
        var row = _store.OpenEquipmentSocket(before, targetSlot, materialSlot, remaining, out string why);
        if (row == null)
        {
            _log.Write($"DIAG emblem-socket-rejected char={before?.Id} target={targetSlot} material={materialSlot} device={device.ItemId} count={device.Count} why={why}");
            await SendAsync(stream, s, 1, 908, new byte[] { 0, 19, 0 }, "equipment-socket-rejected908");
            return;
        }
        ApplyTicketRow(s, row);
        await SendItemMain13Async(stream, s);
        await SendAsync(stream, s, 1, 908, EmblemAccepted(remaining), "equipment-socket-ok908");
        await SendItemMain13Async(stream, s);
        _log.Write($"DIAG emblem-socket-ok char={row.Id} target={targetSlot} material={materialSlot} device={device.ItemId} left={remaining[0].Remaining}");
    }
}
