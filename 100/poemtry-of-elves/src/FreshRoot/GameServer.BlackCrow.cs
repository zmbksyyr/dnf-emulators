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
// C1857 变换器独立见 GameServer.GearExchange.cs。
public sealed partial class GameServer
{
    // Noti 2002 (0x7D2, DNF_unpacked.exe 0x00874C30, 39 字节): 黑鸦之境运行态同步.
    //   [0] U8 state (0=Idle, 1=Countdown, 2=Active, 5=Ended), [1] U8 subState,
    //   [2..5] U32 reserved, [6..9] U32 remainSeconds, [10..21] 3*U32,
    //   [22..25] U32 totalCoins (mgr+0x60), [26..29] U32 usedCoins (mgr+0x64),
    //   [30..33] U32 result, [34] U8 flag50, [35..38] U32 field54.
    internal static byte[] BuildBlackCrowState2002(byte state, byte subState = 0, uint remainSeconds = 0, uint totalCoins = 0, uint usedCoins = 0, uint rewardStage = 0)
    {
        var b = new byte[39];
        b[0] = state;
        b[1] = subState;
        BitConverter.GetBytes(remainSeconds).CopyTo(b, 6);
        BitConverter.GetBytes(rewardStage).CopyTo(b, 18);
        BitConverter.GetBytes(totalCoins).CopyTo(b, 22);
        BitConverter.GetBytes(usedCoins).CopyTo(b, 26);
        return b;
    }
    internal static byte[] BuildBlackCrowState2002(BlackCrowRun run, byte state = 2)
        => BuildBlackCrowState2002(state, 0, run.RemainingSeconds(DateTimeOffset.UtcNow), run.CoinLimit, run.CoinsUsed, run.RewardStage);

    // C2S op1851 (0x73B, 0 字节, DNF_unpacked.exe 0x0087A1C0 -> 0x0087A355): 歌兰蒂斯“开始黑鸦之境”.
    // 校验人数/等级/疲劳/次数 -> 扣费建 BlackCrowRun -> 回 ACK 1851 [1] + Noti 2002 (Active) -> 全队进图.
    // Only the outer C1851 owns the command semaphore. Drop it after the party
    // gate, then reacquire in the usual order before inspecting any game state.
    private async Task WaitBlackCrowCountdownAsync(GameSession s)
    {
        if (!_testCommandContext.Value || _activeCommand is not { Op: 1851 } command ||
            command.Character != s.Selected.Id)
        {
            await Task.Delay(3000);
            return;
        }
        long started = Environment.TickCount64;
        _activeCommand = null;
        _testCommandContext.Value = false;
        _testCommandGate.Release();
        try { await Task.Delay(3000); }
        finally
        {
            await _testCommandGate.WaitAsync();
            command.PausedMs += Environment.TickCount64 - started;
            _testCommandContext.Value = true;
            _activeCommand = command;
        }
    }

    private async Task StartBlackCrowAsync(Stream stream, GameSession s, string remote, byte[] body)
    {
        await _partyGate.WaitAsync();
        try
        {
            if (body.Length != 0 || s.Selected == null || s.Account == null || SpecialPartyKind(s) != 11)
            {
                await SendAsync(stream, s, 1, 1851, Packets.Fail(20), "blackcrow-start-invalid1851");
                _log.Write($"DIAG blackcrow-start-invalid id={s.Selected?.Id} len={body.Length} kind={SpecialPartyKind(s)} town={s.Town}/{s.Area}");
                return;
            }
            if (s.BlackCrow != null && s.SpecialRunKind == 11)
            {
                if (!s.SettlementStarted)
                {
                    await SendAsync(stream, s, 1, 1851, new byte[] { 1 }, "blackcrow-start-replay1851");
                    if (s.BlackCrow.CountingDown) return;
                    var liveParty = SpecialMembers(s).Where(p => p.Phase == "Town" && p.SpecialRunKind == 11 && p.BlackCrow != null).ToArray();
                    var active2002 = BuildBlackCrowState2002(s.BlackCrow, 2);
                    var select = new byte[25];
                    BitConverter.GetBytes(s.BlackCrow.EntryDungeon).CopyTo(select, 0);
                    select[4] = 0;
                    foreach (var p in liveParty)
                    {
                        await SendAsync(p.Stream, p, 0, 2002, active2002, "blackcrow-state2002-resume");
                        await SendAsync(p.Stream, p, 0, 27, new byte[47], "blackcrow-resume-selector27");
                        await SpecialDispatchAsync(p, remote, 16, select);
                    }
                    _log.Write($"DIAG blackcrow-resumed party={s.PartyId} entry={s.BlackCrow.EntryDungeon} lastMap={s.BlackCrow.LastMapId} members={liveParty.Length}");
                    return;
                }
                s.BlackCrow = null;
                s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0;
            }
            if (s.PartyId == 0)
            {
                s.SpecialPartyMode = 6; // 单人模式
                s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
                _parties.SetCapacity(s.PartyId, 1);
                _log.Write($"DIAG blackcrow-start-solo-party id={s.Selected.Id} party={s.PartyId} mode=6");
            }
            uint entry = s.SpecialPartyMode switch
            {
                0 => BlackCrowRun.Weekly,
                2 => BlackCrowRun.Guide,
                5 => BlackCrowRun.Squad,
                6 => BlackCrowRun.Solo,
                _ => 0u
            };
            var party = SpecialMembers(s);
            if (entry == 0 || SpecialDungeons.Find(entry) == null || party.Length == 0)
            {
                await SendAsync(stream, s, 1, 1851, Packets.Fail(20), "blackcrow-start-mode1851");
                _log.Write($"DIAG blackcrow-start-badmode id={s.Selected.Id} mode={s.SpecialPartyMode} entry={entry} members={party.Length}");
                return;
            }
            if (!await TryStartBlackCrowEntryAsync(stream, s, entry, party))
            {
                await SendAsync(stream, s, 1, 1851, Packets.Fail(22), "blackcrow-start-denied1851");
                return;
            }
            await SendAsync(stream, s, 1, 1851, new byte[] { 1 }, "blackcrow-start-accepted1851");
            // 3 秒倒计时 (Noti 2002 state=1 Countdown, remainSeconds=3), 倒计时结束再切 Active 并进图.
            var countdown2002 = BuildBlackCrowState2002(1, 0, 3, s.BlackCrow?.CoinLimit ?? 12u, s.BlackCrow?.CoinsUsed ?? 0u);
            foreach (var p in party)
            {
                await SendAsync(p.Stream, p, 0, 2002, countdown2002, "blackcrow-state2002-countdown");
                await SendToSessionAsync(p, 0, 9, NativePartyInfo(p, refresh: true), "blackcrow-start-party9");
            }
            var pending = s.BlackCrow!;
            var partyId = s.PartyId;
            pending.CountingDown = true;
            _partyGate.Release();
            bool reacquired = false;
            try
            {
                await WaitBlackCrowCountdownAsync(s);
                await _partyGate.WaitAsync();
                reacquired = true;
                pending.CountingDown = false;
                var liveParty = SpecialMembers(s);
                if (s.PartyId != partyId || !liveParty.SequenceEqual(party) ||
                    liveParty.Any(p => p.TakenOver || p.Phase != "Town" || p.Town != 85 ||
                        p.SpecialRunPartyId != partyId || p.SpecialRunKind != 11 || !ReferenceEquals(p.BlackCrow, pending)))
                {
                    _log.Write($"DIAG blackcrow-countdown-changed party={partyId} entry={entry}");
                    return;
                }
                var active2002 = BuildBlackCrowState2002(pending, 2);
                var select = new byte[25];
                BitConverter.GetBytes(entry).CopyTo(select, 0);
                select[4] = 0;
                foreach (var p in liveParty)
                {
                    await SendAsync(p.Stream, p, 0, 2002, active2002, "blackcrow-state2002-active");
                    await SendAsync(p.Stream, p, 0, 27, new byte[47], "blackcrow-start-selector27");
                    await SpecialDispatchAsync(p, remote, 16, select);
                }
                _log.Write($"DIAG blackcrow-start-entered party={s.PartyId} mode={s.SpecialPartyMode} entry={entry} members={liveParty.Length}");
            }
            finally
            {
                if (!reacquired) await _partyGate.WaitAsync();
                pending.CountingDown = false;
            }
        }
        finally
        {
            _partyGate.Release();
        }
    }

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
        bool waiting = party.Length > 0 && party.All(p => p.Phase == "Town" && p.Town == 85 && p.Area is 0 or 1 or 2 && p.SpecialRunPartyId == 0 && p.GamePort == s.GamePort);
        bool sizeOk = BlackCrowRun.IsWeeklyDungeon(dungeonId) ? party.Length is >= 2 and <= 4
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
            party[i].BlackCrowRewards = Array.Empty<(uint, uint)>();
            ApplyTicketRow(party[i], rows[i]);
            party[i].SpecialRunPartyId = s.PartyId;
            party[i].SpecialRunKind = 11;
            party[i].SpecialRunMembers = party.Length;
        }
        _log.Write($"DIAG blackcrow-entry-accepted party={s.PartyId} dungeon={dungeonId} members={party.Length} fatigue={(BlackCrowRun.IsChargedDungeon(dungeonId) ? BlackCrowRun.FatigueCost : 1)}");
        if (BlackCrowRun.IsChargedDungeon(dungeonId))
            foreach (var p in party) await BattlePassFactAsync(p.Stream, p, 3, BlackCrowRun.FatigueCost);
        foreach (var p in party) await SendDungeonCountsAsync(p.Stream, p);
        return true;
    }

    // Script.pvf etc/compoundblackpurgatory.etc [result item]: Lv100 可交易堕落的遗影史诗装备 (135件)
    private static readonly long[] FallenLegacyEquips =
    {
        100051047, 100100934, 100250886, 100100938, 100051051, 100150886, 100200859, 100250890, 100100939, 100051052, 100150887, 100200860, 100250891, 100100940, 100051053, 100150888, 100200861, 100250892,
        100060917, 100110889, 100260861, 100110895, 100160813, 100260867, 100060923, 100210837, 100110896, 100160814, 100260868, 100060924, 100210838, 100110897, 100160815, 100260869, 100060925, 100210839,
        100070846, 100270787, 100120824, 100170785, 100220785, 100270795, 100070854, 100120832, 100170786, 100220786, 100270796, 100070855, 100120833, 100170787, 100220787, 100270797, 100070856, 100120834,
        100140658, 100190608, 100240613, 100290641, 100090677, 100140659, 100190609, 100240614, 100290642, 100090678, 100140660, 100190610, 100240615, 100290643, 100090679,
        100080875, 100130841, 100280794, 100230799, 100130851, 100280804, 100080885, 100180797, 100230800, 100130852, 100280805, 100080886, 100180798, 100230801, 100130853, 100280806, 100080887, 100180799,
        100301451, 100313164, 100323050, 100301452, 100313165, 100323051, 100301453, 100313166, 100323052, 100301454, 100313167, 100323053, 100301455, 100313168, 100323054, 100301456, 100313169, 100323055, 100301457, 100313170, 100323056, 100301458, 100313171, 100323057,
        100345576, 100353718, 100390632, 100345577, 100353719, 100390633, 100345578, 100353720, 100390634, 100345579, 100353721, 100390635, 100345580, 100353722, 100390636, 100345581, 100353723, 100390637, 100345582, 100353724, 100390638, 100345583, 100353725, 100390639,
    };

    // 堕落的遗影设计图 (Script.pvf: 10319637 + 10319810..10319943)
    private static uint RollFallenLegacyRecipe()
    {
        int idx = Random.Shared.Next(135);
        return idx == 0 ? 10319637u : (uint)(10319809 + idx);
    }

    // 黑鸦之境 Boss 死亡地面掉落 (官网 a20210325version/page1.html + page2.html):
    //   每日 4 图 (522-525): 绝望矿石 2~4 (普通) / 3~5 (冒险) + 小概率恐怖之瞳
    //   周常/引导/小队/单人 (521/526/527/2663): 绝望矿石 10~15 + 概率恐怖之瞳 +
    //     领主概率掉落 Lv100 智慧的引导史诗 / Lv100 神话 / Lv100 可交易堕落的遗影史诗装备 (与奖励阶段无关)
    private async Task<bool> SendBlackCrowBossDropsAsync(Stream stream, GameSession s, ushort actor)
    {
        if ((s.SpecialRunKind != 11 && !BlackCrowRun.IsDailyDungeon(s.DungeonId)) || !BlackCrowRun.IsBlackCrowDungeon(s.DungeonId) || !Packets.IsRoomBossActor(s.MapId, actor))
            return false;
        var rewards = new System.Collections.Generic.List<(long Item, long Count)>();
        if (BlackCrowRun.IsDailyDungeon(s.DungeonId))
        {
            long ore = s.DungeonDifficulty >= 1 ? Random.Shared.Next(3, 6) : Random.Shared.Next(2, 5);
            rewards.Add((10319615L, ore)); // 绝望矿石
            if (Random.Shared.Next(100) < (s.DungeonDifficulty >= 1 ? 5 : 3))
                rewards.Add((10319635L, 1L)); // 恐怖之瞳
        }
        else
        {
            rewards.Add((10319615L, Random.Shared.Next(10, 16))); // 绝望矿石
            if (Random.Shared.Next(100) < 10)
                rewards.Add((10319635L, 1L)); // 恐怖之瞳
            int dropRoll = Random.Shared.Next(1000);
            if (dropRoll < 20) // 2% Lv100 智慧的引导神话装备
                rewards.Add((DungeonRewards.RollWisdomEquipment(mythic: true), 1L));
            else if (dropRoll < 70) // 5% Lv100 可交易堕落的遗影史诗装备
                rewards.Add((FallenLegacyEquips[Random.Shared.Next(FallenLegacyEquips.Length)], 1L));
            else if (dropRoll < 220) // 15% Lv100 智慧的引导史诗装备
                rewards.Add((DungeonRewards.RollWisdomEquipment(mythic: false), 1L));
        }
        var drops = new System.Collections.Generic.List<DungeonGroundDrop>();
        ushort scene = (ushort)(1000 + s.GroundDrops.Count);
        foreach (var item in rewards)
        {
            uint key = (uint)(70000 + scene);
            var drop = new DungeonGroundDrop(key, scene++, item.Item, item.Count, s.MapId);
            s.GroundDrops[key] = drop;
            drops.Add(drop);
        }
        await SendAsync(stream, s, 0, 38, GroundDeathWithPot(s,actor, 0, drops), "blackcrow-boss-ground38");
        _log.Write($"DIAG blackcrow-boss-ground char={s.Selected?.Id} dungeon={s.DungeonId} map={s.MapId} actor={actor} rows={drops.Count}");
        return true;
    }

    // op46 结算 (官网 a20210325version/page2.html + Script.pvf etc/dungeonspecialreward.etc):
    //   周常 521 / 单人 2663 / 引导 526 / 小队 527: 占周奖励配额 (1/周) + 最终奖励日配额 (1/日),
    //     生成真实翻牌奖励池存入 s.BlackCrowRewards (绝望矿石 10319615 + 浓烈的绝望矿石 490023247
    //     + 概率暴击双倍 / 恐怖之瞳 10319635 / 黑鸦怪物卡片), 保留玩家手动翻牌 (op71) 领取!
    //   每日 4 图 522-525: 每图每日 1 次特殊翻牌 (绝望矿石 + 浓烈的绝望矿石 + 概率恐怖之瞳),
    //     同样走手动翻牌领取; 超过 1 次后走普通装备翻牌.
    private async Task<CharRow> GrantBlackCrowLootAsync(Stream stream, GameSession s)
    {
        s.BlackCrowRewards = Array.Empty<(uint, uint)>();
        uint[] bcCards = { 10319782u, 10319784u, 10319786u, 10319788u, 10319790u, 10319792u, 10319794u, 10319796u, 10319798u, 10319800u };
        if (BlackCrowRun.IsDailyDungeon(s.DungeonId))
        {
            var flipped = _store.RecordBlackCrowDailyFlip(s.Selected, s.DungeonId, DateTimeOffset.UtcNow, out bool grantedFlip);
            if (flipped == null)
            {
                _log.Write($"DIAG blackcrow-daily-save-failed id={s.Selected?.Id} dungeon={s.DungeonId}");
                return null;
            }
            if (grantedFlip)
            {
                bool adv = s.DungeonDifficulty >= 1;
                uint ore = adv ? (uint)Random.Shared.Next(8, 10) : (uint)Random.Shared.Next(6, 9);
                uint dense = adv ? (uint)Random.Shared.Next(8, 10) : (uint)Random.Shared.Next(6, 9);
                var list = new System.Collections.Generic.List<(uint Item, uint Count)> { (10319615u, ore), (490023247u, dense) };
                if (Random.Shared.Next(100) < (adv ? 9 : 7))
                    list.Add((10319635u, 1u)); // 恐怖之瞳
                s.BlackCrowRewards = list.ToArray();
                s.CardEquipment = 0;
                s.FreeCardClaimed = false;
            }
            ApplyTicketRow(s, flipped);
            _log.Write($"DIAG blackcrow-daily-flip id={s.Selected?.Id} dungeon={s.DungeonId} granted={grantedFlip} items=[{string.Join(",", s.BlackCrowRewards.Select(r => $"{r.Item}x{r.Count}"))}]");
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
            s.FreeCardClaimed = true;
            s.CardEquipment = 0;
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
            s.FreeCardClaimed = true;
            s.CardEquipment = 0;
            _log.Write($"DIAG blackcrow-final-quota id={s.Selected?.Id} dungeon={s.DungeonId}");
            return s.Selected;
        }
        var rewards = new System.Collections.Generic.List<(uint Item, uint Count)>();
        int roll = Random.Shared.Next(10000);
        if (s.DungeonId == BlackCrowRun.Guide)
        {
            uint ore = (uint)Random.Shared.Next(82, 88);
            uint dense = (uint)Random.Shared.Next(82, 89);
            if (roll < 500) { ore *= 2; dense *= 2; } // 5% 双倍
            rewards.Add((10319615u, ore));
            rewards.Add((490023247u, dense));
            if (roll >= 500 && roll < 1892) rewards.Add((10319635u, 1u)); // 13.92% 恐怖之瞳
            else if (roll >= 1892 && roll < 2132) rewards.Add((bcCards[Random.Shared.Next(bcCards.Length)], 1u)); // 2.4% 卡片
        }
        else if (s.DungeonId == BlackCrowRun.Squad)
        {
            uint ore = (uint)Random.Shared.Next(110, 118);
            uint dense = (uint)Random.Shared.Next(110, 118);
            if (roll < 500) { ore *= 2; dense *= 2; } // 5% 双倍
            rewards.Add((10319615u, ore));
            rewards.Add((490023247u, dense));
            if (roll >= 500 && roll < 2356) rewards.Add((10319635u, 1u)); // 18.56% 恐怖之瞳
            else if (roll >= 2356 && roll < 2676) rewards.Add((bcCards[Random.Shared.Next(bcCards.Length)], 1u)); // 3.2% 卡片
        }
        else // Weekly 521 & Solo 2663 — 严格对齐官网 a20210325version/page1.html 与 Script.pvf 1~4 阶段翻牌表
        {
            uint stage = Math.Min(3u, s.BlackCrow?.RewardStage ?? 0u);
            bool noInvasion = s.BlackCrow?.InvasionTriggered != true;
            var (minOre, maxOre, dblMin, dblMax, eyeChance) = stage switch
            {
                0u => (275, 293, 551, 586, 2320), // 阶段1: 275~292 (5%双倍 551~585), 恐怖之瞳 23.2%, 卡片 3%, 设计图 1%
                1u => (385, 410, 770, 818, 3250), // 阶段2: 385~409 (5%双倍 770~817), 恐怖之瞳 32.5%, 卡片 3%, 设计图 1%
                2u => (412, 439, 825, 877, 3480), // 阶段3: 412~438 (5%双倍 825~876), 恐怖之瞳 34.8%, 卡片 3%, 设计图 1%
                _  => (440, 469, 880, 936, 3700), // 阶段4: 440~468 (5%双倍 880~935), 恐怖之瞳 37.0%, 卡片 3%, 设计图 1%, 无闯入+3%光环礼盒
            };
            if (roll < 500) // 5% 暴击双倍绝望矿石
            {
                uint dbl = (uint)Random.Shared.Next(dblMin, dblMax);
                rewards.Add((10319615u, dbl));
            }
            else
            {
                uint ore = (uint)Random.Shared.Next(minOre, maxOre);
                rewards.Add((10319615u, ore));
                if (roll < 500 + eyeChance)
                    rewards.Add((10319635u, 1u)); // 恐怖之瞳
                else if (roll < 500 + eyeChance + 300)
                    rewards.Add((bcCards[Random.Shared.Next(bcCards.Length)], 1u)); // 黑鸦怪物卡片 (3%)
                else if (roll < 500 + eyeChance + 400)
                    rewards.Add((RollFallenLegacyRecipe(), 1u)); // 堕落的遗影设计图 (1%)
                else if (stage == 3u && noInvasion && roll < 500 + eyeChance + 700)
                    rewards.Add((490023517u, 1u)); // 4阶段无闯入炫耀性光环礼盒 (3%)
            }
            _log.Write($"DIAG blackcrow-stage-loot id={s.Selected?.Id} stage={stage + 1} noInvasion={noInvasion} items=[{string.Join(",", rewards.Select(r => $"{r.Item}x{r.Count}"))}]");
        }
        s.BlackCrowRewards = rewards.ToArray();
        s.CardEquipment = 0;
        s.FreeCardClaimed = false; // 保持玩家手动翻牌!
        ApplyTicketRow(s, finalRow);
        await SendDungeonCountsAsync(stream, s);
        _log.Write($"DIAG blackcrow-settle-prepared id={s.Selected?.Id} dungeon={s.DungeonId} items=[{string.Join(",", s.BlackCrowRewards.Select(r => $"{r.Item}x{r.Count}"))}]");
        return finalRow;
    }

    // op1734 UPGRADE_ITEM_REMODEL (遴选主请求) — 线格式已验证 (B 报告 §A):
    //   9 字节: [0] List (0 背包 / 3 穿戴), [1-2] Slot U16 LE,
    //   [3-6] Item U32 LE (非 0), [7-8] MaterialSlot U16 LE; List==0 时 Slot != MaterialSlot.
    //   失败回 Fail(19) = [0,19,0]; 成功分不爆 27 字节 / 爆 28+N*10 字节.
    private async Task ActivityFeedbackAsync(Stream stream,GameSession s,string message) =>
        await SendAsync(stream,s,0,488,CrystalNotice488(message),"gear-feedback");
    private bool AtKiri(GameSession s,CharRow row) =>
        s.Phase=="Town" && s.Town==39 && s.Area==0 &&
        s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s) &&
        row.Level>=17 && QuestCatalog.EffectiveCompleted(row).Contains(3156u) &&
        Math.Abs((long)s.X-2701)<=180 && Math.Abs((long)s.Y-156)<=100;
    private async Task HandleRemodelAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        string reason="请在赫顿玛尔凯丽处选择可改造的装备。";
        if (body.Length!=9 || before==null || !CurrentPlayer(s) || !AtKiri(s,before))
        {
            await SendAsync(stream,s,1,1734,Packets.Fail(19),"remodel-location1734");
            if (before!=null) await ActivityFeedbackAsync(stream,s,reason);
            return;
        }
        byte list=body[0];
        ushort slot=BitConverter.ToUInt16(body,1);
        uint item=BitConverter.ToUInt32(body,3);
        ushort material=BitConverter.ToUInt16(body,7);
        var last=s.LastRemodel;
        if (last.Until>Environment.TickCount64 && last.Character==before.Id && last.List==list &&
            last.Slot==slot && last.Item==item && last.Material==material)
        {
            await SendAsync(stream,s,1,1734,Packets.Fail(19),"remodel-repeat1734");
            return;
        }
        CharStore.CraftOutcome result;
        try
        {
            result=_store.RemodelProduct(before,list,slot,item,material,out reason);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException or
                                   OverflowException or FormatException)
        {
            result=null;
            reason="装备数据有变化，请重新放入。";
        }
        if (result==null)
        {
            await SendAsync(stream,s,1,1734,Packets.Fail(19),"remodel-denied1734");
            await ActivityFeedbackAsync(stream,s,reason+" 未扣除材料和金币。");
            return;
        }
        s.PendingChangeAbility=null;
        ApplyTicketRow(s,result.Row);
        var ack=new System.Collections.Generic.List<byte>{1,2};
        Wire.PutU16(ack,material);
        Wire.PutU32(ack,(uint)result.Remaining);
        Wire.PutU16(ack,ushort.MaxValue);
        ack.Add(0);
        ack.Add(result.Previous);
        ack.Add(result.Result);
        ack.Add((byte)result.State.Upgrade);
        ack.Add(list);
        Wire.PutU16(ack,slot);
        Wire.PutU16(ack,ushort.MaxValue);
        if (result.Result==3)
        {
            ack.Add((byte)result.Returns.Count);
            foreach (var grant in result.Returns)
            {
                Wire.PutU16(ack,grant.Slot);
                Wire.PutU32(ack,grant.Item);
                Wire.PutU32(ack,grant.Count);
            }
        }
        Wire.PutU16(ack,ushort.MaxValue);
        Wire.PutU32(ack,0);
        ack.AddRange(new byte[2]);
        await SendAsync(stream,s,1,1734,ack.ToArray(),"remodel1734");
        await SendCraftChangesAsync(stream,s,before);
        if (list==3)
        {
            if (result.Result!=3)
                await SendAsync(stream,s,0,14,Packets.WornUpdate14(slot,CharStore.InternalSlotForActorSlot(slot),item,
                    CharStore.GetUnsealed(result.Row),CharStore.GetDurability(result.Row)),"remodel-worn14");
            await SendAsync(stream,s,0,2,TownUserInfo549For(s),"remodel-worn2");
        }
        await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(s.Selected)),"remodel-gold14");
        // Commands are dispatched serially. Start the repeat guard after the
        // last write so a slow inventory refresh cannot admit a queued click.
        s.LastRemodel=(before.Id,list,slot,item,material,Environment.TickCount64+900);
    }
}
