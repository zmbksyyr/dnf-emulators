using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static readonly Encoding CrystalNoticeEncoding = CreateCrystalNoticeEncoding();
    private static Encoding CreateCrystalNoticeEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    // N488 服务器公告：U8(0) + U32(len) + GBK 文本（110 LocalServerNoticePackets.Announcement）。
    private static byte[] CrystalNotice488(string text)
    {
        var bytes = CrystalNoticeEncoding.GetBytes(text);
        if (bytes.Length > 512) bytes = bytes.AsSpan(0, 512).ToArray();
        var w = new List<byte> { 0 };
        Wire.PutU32(w, (uint)bytes.Length);
        w.AddRange(bytes);
        return w.ToArray();
    }

    // C527 晶之契约晶块选择：2B = 来源(0/1) + 选择(0..5 / 0xFF)；ACK527 [1, origin, selection] 或 Rejected(0)+N488。
    // 切换选择需要晶之契约生效且所选晶块持有 > 0；0xFF 始终允许清除；重复下发同值按 Replay 接受（110 LocalCrystalContractRules）。
    private async Task HandleCrystalSelectionAsync(Stream stream, GameSession s, byte[] body)
    {
        async Task Reject(string? notice, string reason)
        {
            await SendAsync(stream, s, 1, 527, new byte[] { 0, 0, 0 }, "crystal-select-reject527");
            if (notice != null) await SendAsync(stream, s, 0, 488, CrystalNotice488(notice), "crystal-select-notice488");
            _log.Write($"DIAG crystal-select-rejected char={s.Selected?.Id} reason={reason} body={Convert.ToHexString(body)}");
        }
        if (!CurrentPlayer(s) || s.Selected == null || s.Account == null || body.Length != 2 || body[0] > 1 || !CrystalContract.ValidSelection(body[1]))
        { await Reject(null, "bad-request"); return; }
        byte origin = body[0], selection = body[1];
        byte current = CharStore.GetCrystalSelection(s.Selected);
        if (selection != current && selection != CrystalContract.None)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var deadlines = GetPremiumDeadlines(s);
            if (!deadlines.TryGetValue(PremiumContracts.CrystalType, out long until) || until <= now)
            { await Reject("晶之契约未生效，无法更改晶块选择。", "inactive"); return; }
            if (!CharStore.HasCrystal(s.Selected, selection))
            { await Reject("所选晶块数量不足，无法更改选择。", "no-crystal"); return; }
        }
        if (selection != current)
        {
            var saved = _store.SetCrystalSelection(s.Selected, selection);
            if (saved == null) { await Reject("晶之契约选择保存失败，请稍后重试。", "persist"); return; }
            ApplyTicketRow(s, saved);
        }
        s.CrystalCycleScene = null;
        s.CrystalCycleStartedAt = default;
        await SendAsync(stream, s, 1, 527, new byte[] { 1, origin, selection }, "crystal-select-ack527");
        _log.Write($"DIAG crystal-select-ok char={s.Selected?.Id} origin={origin} selection={selection} previous={current}");
    }

    // 晶之契约周期消耗（110 LocalCrystalCycleRules）：PVE 副本内每 30 秒扣 1 个所选晶块，不做补扣。
    // 进入副本/切换场景或选择后重新计满 30 秒；扣到 0 后下发 N66(type97=0) 与 N889(FF) 停用 UI。
    private async Task MaybeCrystalCycleAsync(Stream stream, GameSession s, DateTimeOffset nowUtc)
    {
        if (s.Selected == null || s.Account == null || s.Phase != "Dungeon" || IsDuelChannel(s))
        { s.CrystalCycleScene = null; return; }
        long now = nowUtc.ToUnixTimeSeconds();
        var deadlines = s.PremiumDeadlines ?? GetPremiumDeadlines(s);
        if (!deadlines.TryGetValue(PremiumContracts.CrystalType, out long until) || until <= now)
        { s.CrystalCycleScene = null; return; }
        byte selection = CharStore.GetCrystalSelection(s.Selected);
        if (selection == CrystalContract.None || !CrystalContract.ValidSelection(selection) || !CharStore.HasCrystal(s.Selected, selection))
        { s.CrystalCycleScene = null; return; }
        string scene = $"{s.Selected.Id}:{s.DungeonId}:{s.DungeonEnteredAt.UtcTicks}:{selection}:{until}";
        if (s.CrystalCycleScene != scene)
        {
            s.CrystalCycleScene = scene;
            s.CrystalCycleStartedAt = nowUtc;
            return;
        }
        if (nowUtc - s.CrystalCycleStartedAt < TimeSpan.FromSeconds(CrystalContract.IntervalSeconds)) return;
        long item = CrystalContract.Crystals[selection];
        var saved = _store.ConsumeCrystal(s.Selected, item);
        if (saved == null) { s.CrystalCycleScene = null; return; }
        ApplyTicketRow(s, saved);
        s.CrystalCycleScene = null;
        s.CrystalCycleStartedAt = default;
        long left = CharStore.GetInventory(saved).Where(i => i.ItemId == item).Sum(i => i.Count);
        await SendAsync(stream, s, 0, 13,
            Packets.ItemMain13((uint)Math.Max(0, CharStore.GetGold(saved)), CharStore.GetInventory(saved),
                (ushort)CharStore.GetExpansionExtraSlots(saved), CharStore.GetUnsealed(saved),
                CharStore.GetDurability(saved), CharStore.GetItemEnchant(saved), CharStore.GetBagSortLocks(saved)),
            "crystal-cycle-bag13");
        await SyncCommonInventoryAsync(stream, s);
        _log.Write($"DIAG crystal-cycle-consumed char={saved.Id} selection={selection} item={item} left={left}");
        if (left <= 0)
        {
            var off = new List<byte> { 2, 0, PremiumContracts.CrystalType };
            off.AddRange(BitConverter.GetBytes(0UL));
            await SendAsync(stream, s, 0, 66, off.ToArray(), "crystal-cycle-depleted66");
            await SendAsync(stream, s, 0, 889, new byte[] { 0, CrystalContract.None }, "crystal-cycle-depleted889");
        }
    }
}
