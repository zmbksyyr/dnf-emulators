namespace Citris60.Server;

/// <summary>
/// s209：66 号活动「骑士源助力活动」引擎（原「成长礼包」改版）。
///
/// 状态机（每次 MaintenanceLoop 一秒 tick 一次，全部状态以 dnf_knight_duel 表为准，可随时重启恢复）：
///   idle     : 未启用 / 时段或频道不合法 → 购物门禁关闭、击杀不计数、活动 66 横幅不生效
///   waiting  : now &lt; start_time → 等开窗
///   running  : start ≤ now &lt; end-60 → 初始化本轮（round_id = start_time）、全服播报开场、
///              开放购买（游侠凯莉商店 8 枚币，50,000 金币，单角色上限 999）、统计据点频道击杀、
///              每 10 分钟（短场次自适应）测算排名与胜率并全服播报
///   stopped  : end-60 ≤ now &lt; end → 快照持币数 + 停售（购买被 CommerceHandlers 拒绝）+ 播报
///   drawn    : now ≥ end → 按击杀排名算胜率 → 加权抽获胜骑士 → 邮件发奖（每枚 6×47,500 = 285,000 金币）
///              → 删除全部骑士币 → 通知在线角色刷新背包 → 全服播报结果
/// </summary>
public sealed partial class GameServices
{
    private sealed class KnightDuelCache
    {
        public bool Selling;
        public long RoundId;
        public long StartTime;
        public long StopAt;
        public long EndTime;
        /// <summary>频道 → 骑士序号 + 1（0 = 非据点频道）。</summary>
        public byte[] ChannelKnight = new byte[256];
    }

    private readonly object _knightMutex = new();
    private readonly Random _knightRandom = new();
    private volatile KnightDuelCache _knightCache = new();
    private long _knightLastErrorTick;

    private static KnightDuelCache BuildKnightCache(KnightDuelState state, bool selling)
    {
        var cache = new KnightDuelCache
        {
            Selling = selling,
            RoundId = state.StartTime,
            StartTime = state.StartTime,
            StopAt = state.EndTime - KnightDuelRules.SnapshotLeadSeconds,
            EndTime = state.EndTime,
        };
        for (int i = 0; i < state.Channels.Length; i++)
        {
            int ch = state.Channels[i];
            if (ch >= 1 && ch <= 255)
                cache.ChannelKnight[ch] = (byte)(i / 2 + 1);
        }
        return cache;
    }

    // ---------------- 会话层调用入口 ----------------

    /// <summary>
    /// 商店购买门禁（CommerceHandlers.Handle_BUY_ITEM）：仅对 8 枚骑士币生效。
    /// 通过条件：活动启用 + 时段/频道合法 + 当前处于销售窗口 [start, end-60) + 该角色持币数 + 本次数量 ≤ 999。
    /// </summary>
    public bool KnightDuelCanBuy(long characterId, uint itemKey, uint quantity, out string reason)
    {
        reason = string.Empty;
        if (KnightDuelRules.KnightIndexOf(itemKey) < 0)
            return true;
        if (characterId <= 0 || quantity == 0)
        {
            reason = "invalid_request";
            return false;
        }

        if (!_characters.ReadKnightDuelState(out KnightDuelState state) || !state.Enabled || !state.WindowValid)
        {
            reason = "inactive";
            return false;
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (now < state.StartTime)
        {
            reason = "not_started";
            return false;
        }
        if (now >= state.EndTime)
        {
            reason = "ended";
            return false;
        }
        if (now >= state.EndTime - KnightDuelRules.SnapshotLeadSeconds)
        {
            reason = "sale_stopped";
            return false;
        }

        if (!_characters.KnightDuelCoinCountForCharacter(characterId, out int held))
        {
            reason = "db_error";
            return false;
        }
        if ((long)held + quantity > KnightDuelRules.MaxHoldPerCharacter)
        {
            reason = "hold_limit";
            return false;
        }
        return true;
    }

    /// <summary>
    /// 战斗击杀钩子（CombatHandler.processMonsterDeath，仅在 DIE_MONSTER 通知成功下发后调用）：
    /// 销售窗口内、击杀发生在该骑士的据点频道时，给「当前频道对应骑士」计 1 次击杀（不按怪物等级加权；深渊 APC 同样计入）。
    /// </summary>
    public void NotifyKnightDuelKill(long characterId, byte channelId, long now)
    {
        KnightDuelCache cache = _knightCache;
        if (!cache.Selling || characterId <= 0)
            return;
        if (now < cache.StartTime || now >= cache.StopAt)
            return;

        byte tag = cache.ChannelKnight[channelId];
        if (tag == 0)
            return;

        int knightIdx = tag - 1;
        long hourBucket = now / 3600;
        if (!_characters.KnightDuelAddKill(cache.RoundId, characterId, knightIdx, hourBucket))
            ThrottledKnightLog($"add kill failed round={cache.RoundId} char={characterId} knight={knightIdx} channel={channelId}");
    }

    // ---------------- 引擎 tick ----------------

    /// <summary>由 MaintenanceLoop 每秒调用一次。</summary>
    public void TickKnightDuel(long now)
    {
        lock (_knightMutex)
        {
            try
            {
                TickKnightDuelLocked(now);
            }
            catch (Exception ex)
            {
                ThrottledKnightLog($"tick failed: {ex.Message}");
            }
        }
    }

    private void TickKnightDuelLocked(long now)
    {
        if (!_characters.ReadKnightDuelState(out KnightDuelState st))
            return;

        if (!st.Enabled || !st.WindowValid || now < st.StartTime)
        {
            _knightCache = new KnightDuelCache();
            return;
        }

        long roundId = st.StartTime;
        long stopAt = st.EndTime - KnightDuelRules.SnapshotLeadSeconds;

        // ① 开窗初始化本轮（round_id = start_time；GM 改时段 → 新 round 自动重新初始化）
        if (st.RoundId != roundId)
        {
            if (!_characters.KnightDuelInitializeRound(roundId, st.StartTime, st.EndTime, now))
            {
                ThrottledKnightLog($"round init failed round={roundId}");
                return;
            }
            st.RoundId = roundId;
            st.SnapshotAt = 0;
            st.LastBroadcastAt = 0;
            st.Winner = -1;
            st.DrawnAt = 0;
            _characters.KnightDuelSetLastBroadcast(roundId, now);
            st.LastBroadcastAt = now;
            BroadcastKnightOpening(st);
            DnfLog.Info(
                "knight",
                $"round opened round={roundId} start={st.StartTime} end={st.EndTime} stop_at={stopAt} " +
                $"channels=[{string.Join(",", st.Channels)}] coins={KnightDuelRules.RewardGoldPerCoin}/coin");
        }

        // ② 销售 + 计杀 + 周期播报窗口
        if (now < stopAt)
        {
            _knightCache = BuildKnightCache(st, selling: true);
            long span = stopAt - st.StartTime;
            long interval = KnightDuelRules.BroadcastInterval(span);
            if (st.LastBroadcastAt == 0 || now - st.LastBroadcastAt >= interval)
            {
                _characters.KnightDuelSetLastBroadcast(roundId, now);
                st.LastBroadcastAt = now;
                BroadcastKnightStandings(st, now, "当前胜率排行");
            }
            return;
        }

        // ③ 停售：击杀不再计入
        _knightCache = new KnightDuelCache();

        if (st.SnapshotAt == 0)
        {
            if (!_characters.KnightDuelSnapshot(roundId, now, out int holders, out int coins, out int[] killsAtSnap))
            {
                ThrottledKnightLog($"snapshot failed round={roundId}");
                return;
            }
            st.SnapshotAt = now;
            BroadcastKnightSnapshot(st, holders, coins);
            DnfLog.Info(
                "knight",
                $"snapshot round={roundId} at={now} holders={holders} coins={coins} " +
                $"kills=[{string.Join(",", killsAtSnap)}] rates=[{string.Join(",", KnightDuelRules.ComputeRates(killsAtSnap))}]");
        }

        // ④ 到点开奖
        if (now < st.EndTime || st.DrawnAt != 0)
            return;

        if (!_characters.KnightDuelReadKills(roundId, out int[] kills))
        {
            ThrottledKnightLog($"read kills failed round={roundId}");
            return;
        }
        int[] rates = KnightDuelRules.ComputeRates(kills);
        int winner = KnightDuelRules.DrawWinner(_knightRandom, rates);
        if (!_characters.KnightDuelDraw(roundId, now, winner, rates, kills, out KnightDuelDrawResult draw))
        {
            ThrottledKnightLog($"draw failed round={roundId} winner={winner}");
            return;
        }

        st.Winner = winner;
        st.DrawnAt = now;
        SyncKnightDuelRemovedSlots(draw);
        BroadcastKnightResult(draw, rates, kills);
        DnfLog.Info(
            "knight",
            $"drawn round={roundId} at={now} winner={winner}({KnightDuelRules.CoinNames[winner]}) " +
            $"rates=[{string.Join(",", rates)}] kills=[{string.Join(",", kills)}] " +
            $"paid_holders={draw.PaidHolders} paid_coins={draw.PaidCoins} gold={draw.GoldPaid} removed_slots={draw.RemovedSlots.Count}");
    }

    // ---------------- 广播 ----------------

    private void ThrottledKnightLog(string message)
    {
        long tick = Environment.TickCount64;
        if (tick - _knightLastErrorTick < 10_000)
            return;
        _knightLastErrorTick = tick;
        DnfLog.Warn("knight", message);
    }

    private static string FmtKnightClock(long unixSeconds) =>
        DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime().ToString("HH:mm");

    /// <summary>把「标题 + 条目」按 CP936 字节数切条后逐条发全服 GM 喇叭。</summary>
    private void BroadcastKnightLines(string header, string continuedHeader, IReadOnlyList<string> lines)
    {
        foreach (string message in KnightDuelRules.SplitBroadcastLines(header, continuedHeader, lines))
            BroadcastKnightMegaphone(message);
    }

    private void BroadcastKnightMegaphone(string text)
    {
        byte[] textBytes = SocialSessionHelpers.EncodeWireBytes(text, 256);
        if (textBytes.Length == 0)
            return;
        byte[] nameBytes = SocialSessionHelpers.EncodeWireBytes(KnightDuelRules.BroadcastSenderName, 30);
        var body = new ByteBuffer(12 + nameBytes.Length + textBytes.Length);
        body.U8(KnightDuelRules.MegaphoneType);
        body.U8(0);
        body.U16(0);
        body.WireString(nameBytes);
        body.WireString(textBytes);

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.MEGAPHONE,
            Body = body.Raw(),
        };
        Town.BroadcastOnline(notice, -1);
    }

    private static List<string> BuildKnightRankLines(int[] kills, int[] rates)
    {
        int n = KnightDuelRules.KnightCount;
        int[] order = new int[n];
        for (int i = 0; i < n; i++)
            order[i] = i;
        Array.Sort(order, (a, b) =>
        {
            int cmp = kills[b].CompareTo(kills[a]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        var lines = new List<string>(n);
        for (int rank = 0; rank < n; rank++)
        {
            int idx = order[rank];
            lines.Add($"{rank + 1}.{KnightDuelRules.CoinNames[idx]} {KnightDuelRules.FormatRate(rates[idx])}({kills[idx]}杀)");
        }
        return lines;
    }

    private void BroadcastKnightOpening(KnightDuelState st)
    {
        string header =
            $"【骑士源助力】活动开启！{FmtKnightClock(st.StartTime)}~{FmtKnightClock(st.EndTime - KnightDuelRules.SnapshotLeadSeconds)} 可在游侠凯莉商店购买骑士币" +
            $"(每枚50,000金币，购买后不可交易)，{FmtKnightClock(st.EndTime - KnightDuelRules.SnapshotLeadSeconds)} 停售，{FmtKnightClock(st.EndTime)} 开奖，快来为你支持的骑士助威！";
        BroadcastKnightLines(header, "【骑士源助力】活动开启(续) ", [$"前4名骑士随据点频道击杀提升胜率，后4名下降，胜率区间10%~20%，每枚获胜骑士币奖励{KnightDuelRules.RewardGoldPerCoin}金币。"]);
        _characters.KnightDuelReadKills(st.RoundId, out int[] kills);
        int[] rates = KnightDuelRules.ComputeRates(kills);
        BroadcastKnightLines("【骑士源助力】当前胜率排行", "【骑士源助力】当前胜率排行(续)", BuildKnightRankLines(kills, rates));
    }

    private void BroadcastKnightStandings(KnightDuelState st, long now, string title)
    {
        if (!_characters.KnightDuelReadKills(st.RoundId, out int[] kills))
            return;
        int[] rates = KnightDuelRules.ComputeRates(kills);
        long stopAt = st.EndTime - KnightDuelRules.SnapshotLeadSeconds;
        long remainMinutes = Math.Max(0, (stopAt - now + 59) / 60);
        BroadcastKnightLines(
            $"【骑士源助力】{FmtKnightClock(now)} {title}(剩{remainMinutes}分钟)",
            $"【骑士源助力】{FmtKnightClock(now)} {title}(续)",
            BuildKnightRankLines(kills, rates));
    }

    private void BroadcastKnightSnapshot(KnightDuelState st, int holders, int coins)
    {
        string text = holders > 0
            ? $"【骑士源助力】骑士币已停售！已登记 {holders} 名勇士持有的 {coins} 枚骑士币，{FmtKnightClock(st.EndTime)} 开奖，奖励将按快照通过邮件发放。"
            : $"【骑士源助力】骑士币已停售！本轮无人持有骑士币，{FmtKnightClock(st.EndTime)} 照常开奖。";
        BroadcastKnightMegaphone(text);
    }

    private void BroadcastKnightResult(KnightDuelDrawResult draw, int[] rates, int[] kills)
    {
        string header =
            $"【骑士源助力】开奖结果：{KnightDuelRules.CoinNames[draw.Winner]} 获胜！胜率{KnightDuelRules.FormatRate(rates[draw.Winner])}，击杀{kills[draw.Winner]}";
        var lines = new List<string>(3);
        if (draw.PaidHolders > 0)
            lines.Add($"按快照持币数每枚发放{KnightDuelRules.RewardGoldPerCoin}金币：共{draw.PaidHolders}名勇士{draw.PaidCoins}枚，合计{draw.GoldPaid}金币，已通过邮件发放。");
        else
            lines.Add("本轮无人持有获胜骑士币，未发放奖励。");
        lines.Add("未获胜骑士的骑士币已统一清除，不做补偿。");
        BroadcastKnightLines(header, "【骑士源助力】开奖结果(续)", lines);
    }

    // ---------------- 在线背包同步 ----------------

    /// <summary>开奖删币后，把被删掉的骑士币槽位同步给在线角色（UPDATE_ITEM_LIST，ItemKey=uint.MaxValue 表示清空该格）。</summary>
    private void SyncKnightDuelRemovedSlots(KnightDuelDrawResult draw)
    {
        if (draw.RemovedSlots.Count == 0)
            return;

        var byCharacter = new Dictionary<long, List<CharacterItem>>();
        foreach (var (characterId, space, slot) in draw.RemovedSlots)
        {
            if (space != 0 && space != 7)
                continue; // 只同步普通背包 / 快捷栏位面
            if (!byCharacter.TryGetValue(characterId, out List<CharacterItem>? list))
                byCharacter[characterId] = list = [];
            list.Add(new CharacterItem
            {
                Space = (byte)space,
                SlotIndex = (uint)slot,
                ItemKey = uint.MaxValue,
                ItemCount = 0,
            });
        }

        foreach (var (characterId, list) in byCharacter)
        {
            foreach (byte space in new byte[] { 0, 7 })
            {
                var items = list.FindAll(i => i.Space == space);
                if (items.Count == 0)
                    continue;
                byte[] body = InventoryPackets.BuildInventorySync(space, items);
                if (body.Length == 0)
                    continue;
                var notice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = body,
                };
                Town.SendToCharacters([characterId], notice);
            }
        }
    }
}