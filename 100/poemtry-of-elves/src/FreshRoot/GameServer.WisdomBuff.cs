using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 100/110 通用 VariousBuff 增益栏图标：473 写入/更新，474 移除。
    private const uint WisdomBuffIconId = 1301;

    private async Task PublishWisdomBuffAsync(Stream stream, GameSession s, bool force = false)
    {
        int remaining = s.Selected == null ? 0 : CharStore.WisdomBuffRemaining(s.Selected, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (!force && remaining == s.WisdomBuffShown) return;
        if (remaining > 0)
        {
            await SendAsync(stream, s, 0, 473, Packets.VariousBuff473(WisdomBuffIconId, (uint)remaining), "wisdom-buff473");
            _log.Write($"DIAG wisdom-buff-icon char={s.Selected?.Id} remaining={remaining} op=473");
        }
        else if (s.WisdomBuffShown > 0 || force)
        {
            await SendAsync(stream, s, 0, 474, Packets.VariousBuff474(WisdomBuffIconId), "wisdom-buff474");
            _log.Write($"DIAG wisdom-buff-icon char={s.Selected?.Id} remaining=0 op=474");
        }
        s.WisdomBuffShown = remaining;
    }

    // 智慧的引导Buff药剂（490708540）：仅在城镇使用，消耗 1 个获得 5 次增益。
    private async Task UseWisdomBuffAsync(Stream stream, GameSession s, ushort slot, byte list, uint instance, uint itemCode, (int Slot, long ItemId, long Count) item)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || s.Selected == null || s.Selected.AccountId != s.Account
            || (itemCode != 0 && itemCode != CharStore.WisdomBuffPotionItem))
        {
            _log.Write($"DIAG wisdom-buff-rejected char={s.Selected?.Id} phase={s.Phase} item={item.ItemId} why=not-town-or-owner");
            await SendAsync(stream, s, 1, 44, Packets.Fail(20), "wisdom-buff-reject44");
            return;
        }
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long nowUnix = nowMs / 1000;
        var row = _store.ActivateWisdomBuff(s.Selected, slot, nowUnix, nowMs, out string why);
        if (row == null)
        {
            _log.Write($"DIAG wisdom-buff-rejected char={s.Selected.Id} slot={slot} item={item.ItemId} why={why}");
            await SendAsync(stream, s, 1, 44, Packets.Fail(20), "wisdom-buff-reject44");
            return;
        }
        ApplyTicketRow(s, row);
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack, slot);
        ack.Add(list);
        Wire.PutU32(ack, instance);
        Wire.PutU32(ack, itemCode != 0 ? itemCode : (uint)item.ItemId);
        await SendAsync(stream, s, 1, 44, ack.ToArray(), "use-wisdom-ok44");
        long remaining = CharStore.GetInventory(row).FirstOrDefault(x => x.ItemId == item.ItemId && x.Slot == slot).Count;
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, remaining > 0 ? item.ItemId : uint.MaxValue, remaining, CharStore.GetUnsealed(row), CharStore.GetDurability(row)), "use-wisdom-item14");
        await PublishWisdomBuffAsync(stream, s, force: true);
        _log.Write($"DIAG wisdom-buff-use char={row.Id} slot={slot} item={item.ItemId} leftStack={remaining} buff=5 reset={CharStore.NextWisdomBuffReset(nowUnix)}");
    }
}
