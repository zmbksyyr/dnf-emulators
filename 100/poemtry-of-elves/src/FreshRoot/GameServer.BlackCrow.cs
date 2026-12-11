using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 黑鸦之境 (S100 里只有 op 名, 没有玩法实现; 见 blackcrow-s100-behavior-20261207.md).
// 入场没有开始 op (op1851 只有枚举名, 无线格式): 由队长 op16 触发全队入场.
//   周常 521: 强制 4 人, 30 疲劳 + 周入场 +1 (周 3 次), 在队长 op16 时全队一次扣.
//   单人 663: 1 人, 30 疲劳 + 周入场 +1.
//   每日 522-525: 1-4 人, 只走通用 op16 的 1 疲劳, 不占周次数.
// 521-525/663 无服务端房间数据 -> 空图, 无 Boss 结算, op46 到不了;
// GrantBlackCrowLootAsync 已写好但目前到不了 (blocker, 见文件头).
// 周常核心玩法 (3 岔路/APC op1852/商人 op1853/阿斯特罗斯/按阶段翻牌) 与
// op1851/1852/1853/1856/1857 均无 S100 线格式, 需要真客户端抓包, 这里不做.
public sealed partial class GameServer
{
    // 在队长 op16 (RouteSpecialPartyAsync 拦截里) 或单人 op16 (case 16 里)
    // 调用一次: 校验人数/Lv100, 扣费建 run, 全员挂上 SpecialRun* (kind 11).
    // 已有 run 时返回 true (不再重复扣费). 返回 false 表示拒绝入场.
    private async Task<bool> TryStartBlackCrowEntryAsync(Stream stream, GameSession s, uint dungeonId, GameSession[] party)
    {
        if (s.SpecialRunKind == 11 && s.BlackCrow != null)
            return s.BlackCrow.CanEnter(dungeonId);
        if (s.SpecialRunKind != 0 || SpecialPartyKind(s) != 11)
            return false;
        var now = DateTimeOffset.UtcNow;
        bool leader = party.Length > 0 && party[0] == s;
        bool waiting = party.Length > 0 && party.All(p => p.Phase == "Town" && p.Town == s.Town && p.Area == s.Area && p.SpecialRunPartyId == 0 && p.GamePort == s.GamePort);
        bool sizeOk = BlackCrowRun.IsWeeklyDungeon(dungeonId) ? party.Length == 4
            : BlackCrowRun.IsSoloDungeon(dungeonId) ? party.Length == 1
            : party.Length is >= 1 and <= 4;
        if (!leader || !waiting || !sizeOk || party.Any(p => p.Selected == null || p.Selected.Level < 100))
        {
            _log.Write($"DIAG blackcrow-entry-invalid id={s.Selected?.Id} dungeon={dungeonId} leader={leader} waiting={waiting} sizeOk={sizeOk} members={party.Length}");
            return false;
        }
        var rows = _store.StartBlackCrowParty(party.Select(p => p.Selected).ToArray(), dungeonId, now);
        if (rows == null)
        {
            _log.Write($"DIAG blackcrow-entry-no-entry party={s.PartyId} dungeon={dungeonId} members={party.Length}");
            return false;
        }
        var run = new BlackCrowRun(dungeonId, s.SpecialPartyMode, now);
        for (int i = 0; i < party.Length; i++)
        {
            party[i].BlackCrow = run;
            ApplyTicketRow(party[i], rows[i]);
            party[i].SpecialRunPartyId = s.PartyId;
            party[i].SpecialRunKind = 11;
            party[i].SpecialRunMembers = party.Length;
        }
        _log.Write($"DIAG blackcrow-entry-accepted party={s.PartyId} dungeon={dungeonId} members={party.Length} fatigue={(BlackCrowRun.IsChargedDungeon(dungeonId) ? BlackCrowRun.FatigueCost : 1)}");
        return true;
    }

    // op46 结算 (GrantOculusLootAsync 的模式: 先占奖励配额, 再发物品, 再 op14).
    //   521/663: 周奖励配额 (2/周) + 最终奖励日配额 (1/日) 都允许时, 发
    //     绝望矿石 10319615 x rand(275,292) — 阶段 1 默认值 (17173 2021-03-30
    //     绝望矿石翻牌表); 阶段跟踪无 S100 实现, 只能按阶段 1 发.
    //   522-525: 只记当日翻牌已用, 不发指定物品 (每日翻牌物品未查到).
    // BLOCKER: 521-525/663 无房间数据, Boss 房结算 (SettlementStarted)
    // 永远不触发, op46 直接跳过, 这里目前到不了. 有房间数据后自动生效.
    private async Task<CharRow> GrantBlackCrowLootAsync(Stream stream, GameSession s)
    {
        if (BlackCrowRun.IsDailyDungeon(s.DungeonId))
        {
            var flipped = _store.RecordBlackCrowDailyFlip(s.Selected, s.DungeonId, DateTimeOffset.UtcNow, out bool grantedFlip);
            if (flipped == null)
            {
                _log.Write($"DIAG blackcrow-daily-save-failed id={s.Selected?.Id} dungeon={s.DungeonId}");
                return null;
            }
            _log.Write($"DIAG blackcrow-daily-flip id={s.Selected?.Id} dungeon={s.DungeonId} granted={grantedFlip}");
            return flipped;
        }
        var row = _store.RecordBlackCrowReward(s.Selected, DateTimeOffset.UtcNow, out bool grantedReward);
        if (row == null)
        {
            _log.Write($"DIAG blackcrow-reward-save-failed id={s.Selected?.Id} dungeon={s.DungeonId}");
            return null;
        }
        if (!grantedReward)
        {
            _log.Write($"DIAG blackcrow-reward-quota id={s.Selected?.Id} dungeon={s.DungeonId}");
            return s.Selected;
        }
        var finalRow = _store.RecordBlackCrowFinal(row, DateTimeOffset.UtcNow, out bool grantedFinal);
        if (finalRow == null)
        {
            _log.Write($"DIAG blackcrow-final-save-failed id={s.Selected?.Id} dungeon={s.DungeonId}");
            return null;
        }
        if (!grantedFinal)
        {
            _log.Write($"DIAG blackcrow-final-quota id={s.Selected?.Id} dungeon={s.DungeonId}");
            return s.Selected;
        }
        const long item = 10319615L; // 绝望矿石
        long count = Random.Shared.Next(275, 293); // 阶段 1: 275-292
        var before = CharStore.GetInventory(finalRow);
        var loot = _store.GrantDungeonLoot(finalRow, $"blackcrow-settle:{s.DungeonEnteredAt.UtcTicks}:{s.DungeonId}", new System.Collections.Generic.List<(long, long)> { (item, count) });
        if (loot == null)
        {
            _log.Write($"DIAG blackcrow-reward-full id={s.Selected?.Id} dungeon={s.DungeonId} item={item} count={count}");
            return finalRow;
        }
        ApplyTicketRow(s, loot);
        var next = CharStore.GetInventory(loot).FirstOrDefault(i => i.ItemId == item && !before.Contains(i));
        if (next.ItemId == item)
            await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(next.Slot, next.ItemId, next.Count), "blackcrow-settle-reward14");
        _log.Write($"DIAG blackcrow-settle-reward id={s.Selected?.Id} dungeon={s.DungeonId} item={item} count={count}");
        return loot;
    }

    // op1734 UPGRADE_ITEM_REMODEL (遴选主请求) — 线格式已验证 (B 报告 §A):
    //   9 字节: [0] List (0 背包 / 3 穿戴), [1-2] Slot U16 LE,
    //   [3-6] Item U32 LE (非 0), [7-8] MaterialSlot U16 LE; List==0 时 Slot != MaterialSlot.
    //   失败回 Fail(19) = [0,19,0]; 成功分不爆 27 字节 / 爆 28+N*10 字节.
    // STUB: 只做线格式解析 + 校验, 一律 Fail(19). 原因: 规则表
    // etc/upgrade_remodel.etc 是 PVF 数据 (本仓库 grep "remodel" 0 命中),
    // 且服务端没有装备原始字节存储 (模型只有 (EquipSlot, ItemId),
    // S100 的 raw byte 10/11/19 无处存放). 有表 + 有存储后才能真做.
    private async Task HandleRemodelAsync(Stream stream, GameSession s, byte[] body)
    {
        if (body.Length != 9)
        {
            await SendAsync(stream, s, 1, 1734, Packets.Fail(19), "remodel-length1734");
            _log.Write($"DIAG remodel-request-length id={s.Selected?.Id} len={body.Length}");
            return;
        }
        byte list = body[0];
        ushort slot = BitConverter.ToUInt16(body, 1);
        uint item = BitConverter.ToUInt32(body, 3);
        ushort materialSlot = BitConverter.ToUInt16(body, 7);
        bool shapeOk = list is 0 or 3 && item != 0 && (list != 0 || slot != materialSlot);
        if (!shapeOk)
        {
            await SendAsync(stream, s, 1, 1734, Packets.Fail(19), "remodel-shape1734");
            _log.Write($"DIAG remodel-request-shape id={s.Selected?.Id} list={list} slot={slot} item={item} materialSlot={materialSlot}");
            return;
        }
        await SendAsync(stream, s, 1, 1734, Packets.Fail(19), "remodel-unavailable1734");
        _log.Write($"DIAG remodel-table-missing id={s.Selected?.Id} list={list} slot={slot} item={item} materialSlot={materialSlot} (upgrade_remodel.etc + equipment raw bytes not available)");
    }
}
