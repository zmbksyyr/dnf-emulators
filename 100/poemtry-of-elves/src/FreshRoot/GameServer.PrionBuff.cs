using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 100/110 VariousBuff 增益栏图标ID：普利昂追击药水 1330（智慧引导为 1301）。
    private const uint PrionBuffIconId = 1330;

    private async Task PublishPrionBuffAsync(Stream stream, GameSession s, bool force = false)
    {
        int remaining = s.Selected == null ? 0 : CharStore.PrionPotionRemaining(s.Selected, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (!force && remaining == s.PrionBuffShown) return;
        if (remaining > 0)
        {
            await SendAsync(stream, s, 0, 473, Packets.VariousBuff473(PrionBuffIconId, (uint)remaining), "prion-buff473");
            _log.Write($"DIAG prion-buff-icon char={s.Selected?.Id} remaining={remaining} op=473");
        }
        else if (s.PrionBuffShown > 0 || force)
        {
            await SendAsync(stream, s, 0, 474, Packets.VariousBuff474(PrionBuffIconId), "prion-buff474");
            _log.Write($"DIAG prion-buff-icon char={s.Selected?.Id} remaining=0 op=474");
        }
        s.PrionBuffShown = remaining;
    }

    // 普利昂追击药水（490710356 / 490709559 / 490709690 / 490709751）：仅城镇使用，消耗 1 个获得 5 次普利昂出现率翻倍，每日 06:00 重置。
    private async Task UsePrionPotionAsync(Stream stream, GameSession s, ushort slot, byte list, uint instance, uint itemCode, (int Slot, long ItemId, long Count) item)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || s.Selected == null || s.Selected.AccountId != s.Account
            || !CharStore.IsPrionPotionItem(item.ItemId) || (itemCode != 0 && itemCode != item.ItemId))
        {
            _log.Write($"DIAG prion-potion-rejected char={s.Selected?.Id} phase={s.Phase} item={item.ItemId} why=not-town-or-owner");
            await SendAsync(stream, s, 1, 44, Packets.Fail(20), "prion-potion-reject44");
            return;
        }
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var row = _store.ActivatePrionPotion(s.Selected, slot, nowMs / 1000, nowMs, out string why);
        if (row == null)
        {
            _log.Write($"DIAG prion-potion-rejected char={s.Selected.Id} slot={slot} item={item.ItemId} why={why}");
            await SendAsync(stream, s, 1, 44, Packets.Fail(20), "prion-potion-reject44");
            return;
        }
        ApplyTicketRow(s, row);
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack, slot);
        ack.Add(list);
        Wire.PutU32(ack, instance);
        Wire.PutU32(ack, itemCode != 0 ? itemCode : (uint)item.ItemId);
        await SendAsync(stream, s, 1, 44, ack.ToArray(), "use-prion-ok44");
        long remaining = CharStore.GetInventory(row).FirstOrDefault(x => x.ItemId == item.ItemId && x.Slot == slot).Count;
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, remaining > 0 ? item.ItemId : uint.MaxValue, remaining, CharStore.GetUnsealed(row), CharStore.GetDurability(row)), "use-prion-item14");
        await PublishPrionBuffAsync(stream, s, force: true);
        _log.Write($"DIAG prion-potion-use char={row.Id} slot={slot} item={item.ItemId} leftStack={remaining} buff={CharStore.PrionPotionEntries} icon={PrionBuffIconId} reset={CharStore.NextWisdomBuffReset(nowMs / 1000)}");
    }
}
