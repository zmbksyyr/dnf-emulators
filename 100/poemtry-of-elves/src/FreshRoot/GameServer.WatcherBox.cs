#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 凝视之光礼盒（[action type] [add watcher gauge] N）：客户端右键走 C2S 507 action=294。
    // 成功：ACK 507 (8B) -> 通知 14 刷新被消耗槽位 -> 通知 2086 推送最新凝视之光刻度。
    private async Task HandleWatcherBox507Async(Stream stream, GameSession s, ushort slot, uint action)
    {
        if (!CurrentPlayer(s) || s.Selected is not { } before || s.Phase != "Town")
        {
            _log.Write($"DIAG use507-watcher-notown char={s.Selected?.Id} slot={slot} phase={s.Phase}");
            await SendTicket507FailAsync(stream, s, slot, action);
            return;
        }
        var inv = CharStore.GetInventory(before);
        int idx = inv.FindIndex(i => i.Slot == slot && i.Count > 0);
        long itemId = idx >= 0 ? inv[idx].ItemId : 0;
        int amount = WatcherBoxCatalog.Amount(itemId);
        if (amount <= 0)
        {
            _log.Write($"DIAG use507-watcher-baditem char={before.Id} slot={slot} item={itemId}");
            await SendTicket507FailAsync(stream, s, slot, action);
            return;
        }
        var item = inv[idx];
        var st = _store.GetSeason(s.Account!);
        st.Reset(DateTimeOffset.UtcNow);
        int currentLight = st.WatcherGauge.GetValueOrDefault(before.Id);
        if (currentLight > 300000 - amount)
        {
            _log.Write($"DIAG use507-watcher-limit char={before.Id} slot={slot} item={item.ItemId} gauge={currentLight} add={amount}");
            await SendTicket507FailAsync(stream, s, slot, action);
            return;
        }
        st.WatcherGauge[before.Id] = currentLight + amount;
        long remaining = item.Count - 1;
        if (remaining <= 0) inv.RemoveAt(idx); else inv[idx] = (slot, item.ItemId, remaining);
        if (!await CommitSeasonAsync(stream, s, st, inv))
        {
            _log.Write($"DIAG use507-watcher-commit-failed char={before.Id} slot={slot} item={item.ItemId}");
            await SendTicket507FailAsync(stream, s, slot, action);
            return;
        }
        byte[] ack = new byte[8];
        ack[0] = 1;
        BitConverter.GetBytes(slot).CopyTo(ack, 1);
        BitConverter.GetBytes(action).CopyTo(ack, 4);
        await SendAsync(stream, s, 1, 507, ack, "ack-use507-watcher");
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, remaining > 0 ? item.ItemId : uint.MaxValue, remaining, CharStore.GetUnsealed(before), CharStore.GetDurability(before)), "use507-watcher-item14");
        await SendAsync(stream, s, 0, 2086, WatcherInfo(s), "use507-watcher-2086");
        _log.Write($"DIAG use507-watcher-ok id={before.Id} slot={slot} item={item.ItemId} add={amount} gauge={currentLight + amount} remaining={remaining}");
    }
}
