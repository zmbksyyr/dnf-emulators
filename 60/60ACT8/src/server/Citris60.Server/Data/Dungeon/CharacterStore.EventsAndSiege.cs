using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 怪物攻城（保卫村庄）战果结算、幽灵惩罚、反击战门票与全局运营活动状态存储分片
/// （对应 C++ data/event_store.cpp、data/event_snapshot.h、data/fatigue_event.h）。
/// </summary>
public sealed partial class CharacterStore
{
    internal bool EnsureVillageSiegeSchemaLocked()
    {
        if (_schemasReady)
            return _db is not null;

        return _db is not null && Exec(
            "CREATE TABLE IF NOT EXISTS character_village_siege_result(" +
            "character_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
            "fight TEXT NOT NULL,victory INTEGER NOT NULL CHECK(victory IN(0,1))," +
            "PRIMARY KEY(character_id,fight));" +
            "CREATE TABLE IF NOT EXISTS character_village_siege_ghost(" +
            "character_id INTEGER PRIMARY KEY REFERENCES characters(character_id) ON DELETE CASCADE," +
            "expires_at INTEGER NOT NULL);");
    }

    /// <summary>
    /// 读取角色怪物攻城战败后的城镇幽灵状态到期时间戳（秒，无记录时输出 0 并返回 true）。
    /// </summary>
    public bool ReadVillageSiegeGhost(long character, out long until)
    {
        until = 0;
        lock (_mutex)
        {
            if (!EnsureVillageSiegeSchemaLocked())
                return false;

            using var row = Prepare("SELECT expires_at FROM character_village_siege_ghost WHERE character_id=?1;");
            if (!row.IsValid)
                return false;

            row.BindInt64(1, character);
            int status = row.Step();
            if (status == raw.SQLITE_ROW)
            {
                until = row.ColInt64(0);
                return true;
            }
            return status == raw.SQLITE_DONE;
        }
    }

    /// <summary>
    /// 计算给定秒时间戳所属的怪物攻城奖励重置周期起点时间戳。
    /// </summary>
    public long VillageSiegePeriod(long now)
    {
        lock (_mutex)
            return VillageSiegeRewardClock.Start(now, _siegeRewardAnchor);
    }

    /// <summary>
    /// 幂等结算单场怪物攻城遭遇战（战败赋予 30 秒幽灵状态；胜利推进 30 分钟连胜计数、阶梯奖励、反击次数与士气高涨 Buff）。
    /// </summary>
    public bool SettleVillageSiege(
        long character,
        string fight,
        bool victory,
        long now,
        IReadOnlyDictionary<uint, QuestItemGrant> rewards,
        List<CharacterItem> delivered)
    {
        if (delivered is null)
            return false;
        delivered.Clear();

        if (character <= 0 || string.IsNullOrEmpty(fight) || now < 0 || rewards is null)
            return false;

        lock (_mutex)
        {
            if (!EnsureVillageSiegeSchemaLocked())
                return false;

            using var sp = Savepoint("siege_reward");
            if (!sp.Ok)
                return false;

            using (var receipt = Prepare("INSERT OR IGNORE INTO character_village_siege_result VALUES(?1,?2,?3);"))
            {
                if (!receipt.IsValid)
                    return false;
                receipt.BindInt64(1, character);
                receipt.BindText(2, fight);
                receipt.BindInt(3, victory ? 1 : 0);
                if (!receipt.StepDone())
                    return false;
                if (Changes() == 0)
                    return sp.Release();
            }

            var stored = new List<CharacterItem>();
            if (!victory)
            {
                using var ghost = Prepare(
                    "INSERT INTO character_village_siege_ghost VALUES(?1,?2) " +
                    "ON CONFLICT(character_id) DO UPDATE SET expires_at=MAX(expires_at,excluded.expires_at);");
                if (!ghost.IsValid)
                    return false;
                ghost.BindInt64(1, character);
                ghost.BindInt64(2, now + 30);
                if (!ghost.StepDone())
                    return false;
            }
            else
            {
                long cycle = VillageSiegeRewardClock.Start(now, _siegeRewardAnchor);
                long started = now;
                uint wins = 0;
                uint entries = 0;
                ulong claimed = 0;
                bool morale = false;

                using (var row = Prepare(
                    "SELECT started,wins,entries,claimed FROM character_village_siege_period WHERE character_id=?1 AND cycle_start=?2;"))
                {
                    if (!row.IsValid)
                        return false;
                    row.BindInt64(1, character);
                    row.BindInt64(2, cycle);
                    int status = row.Step();
                    if (status == raw.SQLITE_ROW)
                    {
                        started = row.ColInt64(0);
                        wins = (uint)row.ColInt(1);
                        entries = (uint)row.ColInt(2);
                        claimed = unchecked((ulong)row.ColInt64(3));
                    }
                    else if (status != raw.SQLITE_DONE)
                    {
                        return false;
                    }
                }

                if (now < started || now - started >= 1800)
                {
                    started = now;
                    wins = 0;
                }
                if (wins < uint.MaxValue)
                    wins++;

                foreach (VillageSiegeMilestone milestone in VillageSiegeRewardClock.Milestones)
                {
                    if (milestone.Wins != wins)
                        continue;

                    ulong bit = 1UL << (int)milestone.Wins;
                    if ((claimed & bit) != 0)
                        continue;
                    claimed |= bit;

                    if (milestone.Wins == 1)
                        morale = true;

                    entries = Math.Min(3u, entries + milestone.Entries);
                    if (milestone.Item == 0)
                        continue;

                    if (!rewards.TryGetValue(milestone.Item, out QuestItemGrant? grant) || grant is null)
                        return false;

                    CharacterItem item = grant.Item.Clone();
                    item.ItemCount = milestone.Count;
                    var itemStored = new List<CharacterItem>();
                    StoreItemResult result = StoreItemSplitLocked(
                        character,
                        item,
                        grant.Begin,
                        grant.End,
                        grant.Stackable,
                        grant.StackLimit,
                        itemStored,
                        grant.ExtraStackBegin,
                        grant.ExtraStackEnd);

                    if (result == StoreItemResult.Full)
                    {
                        var mail = new MailAttachment
                        {
                            Item = item,
                            Sender = "Village Defense",
                            Subject = "Village defense reward",
                        };
                        if (!CreateSystemMail(character, "siege:" + fight, mail))
                            return false;
                    }
                    else if (result != StoreItemResult.Ok)
                    {
                        return false;
                    }
                    else
                    {
                        stored.AddRange(itemStored);
                    }
                }

                using (var save = Prepare(
                    "INSERT INTO character_village_siege_period(character_id,started,wins,entries,cycle_start,claimed) " +
                    "VALUES(?1,?2,?3,?4,?5,?6) ON CONFLICT(character_id,cycle_start) " +
                    "DO UPDATE SET started=excluded.started,wins=excluded.wins,entries=excluded.entries,claimed=excluded.claimed;"))
                {
                    if (!save.IsValid)
                        return false;
                    save.BindInt64(1, character);
                    save.BindInt64(2, started);
                    save.BindInt64(3, wins);
                    save.BindInt64(4, entries);
                    save.BindInt64(5, cycle);
                    save.BindInt64(6, unchecked((long)claimed));
                    if (!save.StepDone())
                        return false;
                }

                if (morale)
                {
                    using var buff = Prepare(
                        "INSERT INTO character_timed_items VALUES(?1,7745,1,7745,?2) " +
                        "ON CONFLICT(character_id,item_id,kind) DO UPDATE SET expires_at=MAX(expires_at,excluded.expires_at);");
                    if (!buff.IsValid)
                        return false;
                    buff.BindInt64(1, character);
                    buff.BindInt64(2, now + VillageSiegeRewardClock.BuffDuration);
                    if (!buff.StepDone())
                        return false;
                }
            }

            if (!sp.Release())
                return false;

            delivered.AddRange(stored);
            return true;
        }
    }

    /// <summary>
    /// 幂等结算单场怪物攻城遭遇战（out List 重载）。
    /// </summary>
    public bool SettleVillageSiege(
        long character,
        string fight,
        bool victory,
        long now,
        IReadOnlyDictionary<uint, QuestItemGrant> rewards,
        out List<CharacterItem> delivered)
    {
        delivered = [];
        return SettleVillageSiege(character, fight, victory, now, rewards, delivered);
    }

    /// <summary>
    /// 读取角色当前周期内的怪物攻城有效胜场与剩余追击战入场次数。
    /// </summary>
    public bool ReadVillageSiegeProgress(long character, long now, out uint wins, out uint entries)
    {
        wins = 0;
        entries = 0;
        if (character <= 0 || now < 0)
            return false;

        lock (_mutex)
        {
            if (!EnsureVillageSiegeSchemaLocked())
                return false;

            using var row = Prepare(
                "SELECT started,wins,entries FROM character_village_siege_period WHERE character_id=?1 AND cycle_start=?2;");
            if (!row.IsValid)
                return false;

            row.BindInt64(1, character);
            row.BindInt64(2, VillageSiegeRewardClock.Start(now, _siegeRewardAnchor));
            int status = row.Step();
            if (status == raw.SQLITE_DONE)
                return true;
            if (status != raw.SQLITE_ROW)
                return false;

            long started = row.ColInt64(0);
            if (now >= started && now - started < 1800)
                wins = row.ColUInt(1);
            entries = row.ColUInt(2);
            return true;
        }
    }

    /// <summary>
    /// 记录单场怪物攻城遭遇战结果回执。
    /// </summary>
    public bool RecordVillageSiegeResult(long character, string fight, bool victory)
    {
        if (character <= 0 || string.IsNullOrEmpty(fight))
            return false;

        lock (_mutex)
        {
            if (!EnsureVillageSiegeSchemaLocked())
                return false;

            using var insert = Prepare("INSERT OR IGNORE INTO character_village_siege_result VALUES(?1,?2,?3);");
            if (!insert.IsValid)
                return false;

            insert.BindInt64(1, character);
            insert.BindText(2, fight);
            insert.BindInt(3, victory ? 1 : 0);
            return insert.StepDone();
        }
    }

    /// <summary>
    /// 读取角色累计怪物攻城总胜场数。
    /// </summary>
    public bool VillageSiegeVictories(long character, out uint victories)
    {
        victories = 0;
        lock (_mutex)
        {
            if (!EnsureVillageSiegeSchemaLocked())
                return false;

            using var read = Prepare("SELECT COALESCE(SUM(victory),0) FROM character_village_siege_result WHERE character_id=?1;");
            if (!read.IsValid)
                return false;

            read.BindInt64(1, character);
            if (!read.StepRow())
                return false;

            victories = (uint)Math.Min(read.ColInt64(0), (long)uint.MaxValue);
            return true;
        }
    }

    /// <summary>
    /// 查询当前时刻是否开启无限疲劳运营活动（event_type = 1）。
    /// </summary>
    public bool ReadUnlimitedFatigue(out bool active)
    {
        active = false;
        lock (_mutex)
            return _db is not null && ReadUnlimitedFatigueEventCore(out active);
    }

    /// <summary>
    /// 查询指定角色当前是否处于无限疲劳状态：全局运营活动（event_type = 1）或角色级挑战者礼品（item 29）生效中。
    /// </summary>
    public bool ReadUnlimitedFatigue(long characterId, out bool active)
    {
        active = false;
        lock (_mutex)
        {
            if (_db is null)
                return false;
            if (!ReadUnlimitedFatigueEventCore(out active))
                return false;
            if (!active && characterId > 0)
            {
                using var query = Prepare(
                    "SELECT 1 FROM character_timed_items WHERE character_id=?1 AND item_id=29 AND kind=1 AND expires_at>?2 LIMIT 1;");
                if (!query.IsValid)
                    return false;
                query.BindInt64(1, characterId);
                query.BindInt64(2, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                int status = query.Step();
                if (status == raw.SQLITE_ROW)
                {
                    active = true;
                    if (!query.StepDone())
                        return false;
                }
                else if (status != raw.SQLITE_DONE)
                    return false;
            }
            return true;
        }
    }

    /// <summary>
    /// 读取指定时刻生效的运营活动快照。
    /// </summary>
    public bool ReadEvents(long now, EventRuntime snapshot)
    {
        if (snapshot is null)
            return false;
        lock (_mutex)
            return ReadEventRuntimeCore(now, snapshot);
    }

    /// <summary>
    /// 读取指定时刻生效的运营活动快照（out 重载）。
    /// </summary>
    public bool ReadEvents(long now, out EventRuntime snapshot)
    {
        snapshot = new EventRuntime();
        return ReadEvents(now, snapshot);
    }

    /// <summary>
    /// s231：读取指定活动在 dnf_event_log 里的 start_time（WebGM 每次「保存并启用」都会把它刷成 now-5）；无记录或读库失败返回 0。
    /// 供 GameServices.RefreshEventsLocked 判断「GM 又保存了一次活动 60」→ 清空全服管家巅峰模式 模块4 强化成功率。
    /// </summary>
    public long ReadEventStartStamp(int eventType)
    {
        if (eventType < 1) return 0;
        lock (_mutex)
        {
            if (_db is null) return 0;
            using var rows = Prepare("SELECT start_time FROM dnf_event_log WHERE event_type=?1 LIMIT 1;");
            if (!rows.IsValid) return 0;
            rows.BindInt64(1, eventType);
            if (rows.Step() != raw.SQLITE_ROW) return 0;
            return rows.ColInt64(0);
        }
    }

    /// <summary>
    /// 读取指定时刻面向客户端通告的生效运营活动列表。
    /// </summary>
    public bool ReadActiveEvents(long now, List<EventState> events)
    {
        if (events is null)
            return false;
        events.Clear();

        var snapshot = new EventRuntime();
        if (!ReadEvents(now, snapshot))
            return false;

        events.AddRange(snapshot.Active);
        return true;
    }

    /// <summary>
    /// 读取指定时刻面向客户端通告的生效运营活动列表（out List 重载）。
    /// </summary>
    public bool ReadActiveEvents(long now, out List<EventState> events)
    {
        events = [];
        return ReadActiveEvents(now, events);
    }

    /// <summary>
    /// s211：读取活动 64「副本夺宝」/ 65「深渊燃魂」的六品质装备爆率（dnf_event_quality_rates，slot 0..5 = 普通/高级/稀有/神器/史诗/勇者，单位万分比 0..10000）。
    /// 返回 false = 读库失败；rates = null = 未配置或六档不合法（不覆盖 PVF 原表）。
    /// </summary>
    public bool ReadEventQualityRates(int eventType, out int[]? rates)
    {
        rates = null;
        if (!EventQualityRateRules.IsQualityRateEvent(eventType))
            return true;
        lock (_mutex)
            return ReadEventQualityRatesLocked(eventType, out rates);
    }

    private bool ReadEventQualityRatesLocked(int eventType, out int[]? rates)
    {
        rates = null;
        if (_db is null)
            return false;
        using var rows = Prepare("SELECT slot,rate FROM dnf_event_quality_rates WHERE event_type=?1 ORDER BY slot;");
        if (!rows.IsValid)
            return false;
        rows.BindInt64(1, eventType);
        var arr = new int[EventQualityRateRules.QualityCount];
        var seen = new bool[EventQualityRateRules.QualityCount];
        int status;
        while ((status = rows.Step()) == raw.SQLITE_ROW)
        {
            long slot = rows.ColInt64(0);
            long rate = rows.ColInt64(1);
            if (slot < 0 || slot >= EventQualityRateRules.QualityCount)
                continue;
            arr[slot] = (int)Math.Clamp(rate, 0, EventQualityRateRules.TotalBp);
            seen[slot] = true;
        }
        if (status != raw.SQLITE_DONE)
            return false;
        for (int i = 0; i < seen.Length; i++)
            if (!seen[i]) return true; // 没配齐 6 档 → 视为未配置
        if (EventQualityRateRules.ValidRates(arr))
            rates = arr;
        return true;
    }

    /// <summary>
    /// 写入或更新单条运营活动配置（写入前通过 <see cref="EventStateHelpers.BuildEventState"/> 校验协议合法性）。
    /// </summary>
    public bool SetEventState(EventState ev, long start, long end)
    {
        if (start < 0 || end < 0 || !EventStateHelpers.BuildEventState([ev], out _))
            return false;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var update = Prepare(
                "INSERT INTO dnf_event_log(event_type,parameter1,parameter2,start_time,end_time) " +
                "VALUES(?1,?2,?3,?4,?5) ON CONFLICT(event_type) DO UPDATE SET parameter1=excluded.parameter1," +
                "parameter2=excluded.parameter2,start_time=excluded.start_time,end_time=excluded.end_time;");
            if (!update.IsValid)
                return false;

            update.BindInt(1, ev.Id);
            update.BindInt(2, ev.Parameter1);
            update.BindInt(3, ev.Parameter2);
            update.BindInt64(4, start);
            update.BindInt64(5, end);
            return update.StepDone();
        }
    }

    private bool ReadUnlimitedFatigueEventCore(out bool active)
    {
        active = false;
        var runtime = new EventRuntime();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!ReadEventRuntimeCore(now, runtime))
            return false;

        active = runtime.Effects.UnlimitedFatigue;
        return true;
    }

    private bool ReadEventRuntimeCore(long now, EventRuntime result)
    {
        if (_db is null || now < 0 || result is null)
            return false;

        using var rows = Prepare(
            "SELECT event_type,parameter1,parameter2 FROM dnf_event_log " +
            "WHERE start_time<=?1 AND end_time=0 ORDER BY event_type;");
        if (!rows.IsValid)
            return false;

        rows.BindInt64(1, now);
        var records = new List<EventState>();
        int status;
        while ((status = rows.Step()) == raw.SQLITE_ROW)
        {
            long id = rows.ColInt64(0);
            long p1 = rows.ColInt64(1);
            long p2 = rows.ColInt64(2);
            // s202：id=13「点券狂欢活动」每日点券参数上限 9999999（其余活动仍为 ushort 上限 65535）
            long p1Limit = id == 13 ? EventCeraPartyRules.MaxDailyCera : ushort.MaxValue;
            if (id < 1 || id > ushort.MaxValue || p1 < -1 || p1 > p1Limit || p2 < 0 || p2 > ushort.MaxValue)
                return false;

            records.Add(new EventState((ushort)id, (int)p1, (ushort)p2));
        }

        if (status != raw.SQLITE_DONE)
            return false;

        // s177：活动总开关门禁 —— 总开关关闭 / 未到时段 / 时段已结束，dnf_event_log 里的勾选一律不生效（时段过期自动回关写库）。
        ReadEventMasterLocked(now, out EventMasterState master);
        // s208：叠加「活动单独时间段」门禁（dnf_event_windows，如 id=12 土罐改版）：设了独立时段的活动只看自己的时段，不受总开关影响。
        GateEventRecordsLocked(now, records, master.ActiveAt(now));
#if !VANILLA
        // s209：66 号活动「骑士源助力活动」（原「成长礼包」）—— 不再走 dnf_event_log 勾选，改由 dnf_knight_duel 独立驱动：
        // 先剔除旧记录，再在本轮时段 [start, end) 内按 id 升序插回 EventState(66)（仅用于客户端活动横幅 noti 120）。
        records.RemoveAll(r => r.Id == 66);
        if (ReadKnightDuelWindowActiveLocked(now))
        {
            var knightRecord = new EventState(66, 0, 0);
            int insertAt = records.FindIndex(r => r.Id > 66);
            if (insertAt < 0)
                records.Add(knightRecord);
            else
                records.Insert(insertAt, knightRecord);
        }
#endif
        // s195：id=5 新建角色赠送物品自选清单（dnf_event_gift_items，最多 3 种；无记录时走旧默认）。
        List<EventGiftItem>? newCharGift = records.Exists(r => r.Id == 5) ? ReadNewCharGiftItemsLocked() : null;
        // s196：id=6 引导频道 —— GM 指定的频道列表（dnf_event_channels，1 个或多个；无记录时沿用旧规则 Lv ≤ 18 全频道）。
        List<byte>? guideChannels = records.Exists(r => r.Id == 6) ? ReadEventChannelItemsLocked(6) : null;
        // s199：id=12 土罐改版 —— GM 填写的道具名称关键词清单（dnf_event_pot_keywords，1~16 个；名称包含任一关键词的随机开启类消耗品生效）。
        List<string>? potKeywords = records.Exists(r => r.Id == 12) ? ReadEventPotKeywordsLocked(12) : null;
        // s197 兼容：id=12 土罐改版 —— 旧版按物品 ID 配置的罐类清单（dnf_event_pot_items；WebGM 迁移成关键词后为空）。
        List<ushort>? potItems = records.Exists(r => r.Id == 12) ? ReadEventPotItemsLocked(12) : null;
        // s238：活动 60 / 59 的「免金币免材料」复选框（dnf_event_free_flags）：只有活动在生效快照内且标志=1 才生效
        bool enhFree = records.Exists(r => r.Id == EventEnhanceRateRules.EventId) && ReadEventFreeFlagLocked(EventEnhanceRateRules.EventId);
        bool compFree = records.Exists(r => r.Id == EventComposeRateRules.EventId) && ReadEventFreeFlagLocked(EventComposeRateRules.EventId);
        // s244：活动 58「105度的宝库」—— 频道/地区/物品/怪物条件（dnf_event_vault，概率来自活动参数）
        EventVaultConfig? vaultCfg = records.Exists(r => r.Id == EventVaultRules.EventId) ? ReadEventVaultConfigLocked() : null;
#if !VANILLA
        // s252：活动 67「天界的神力」—— 14 项角色面板属性赋能 + 每项可生效频道（dnf_event_god_stats；仅当 67 在生效快照内才读取）
        // 生效即传非 null 配置（未保存任何数值时传全 0 配置），让 EventGodStatsRules.IsActive = true 以锁定内辅管家上帝模式属性。
        EventGodConfig? godCfg = records.Exists(r => r.Id == EventGodConfig.EventId) ? (ReadEventGodStatsLocked() ?? new EventGodConfig()) : null;
#endif
        // s253：活动 29「累计在线有奖活动」—— 六套奖励（dnf_event_online_rewards，slot 1..6；仅当 29 在生效快照内才读取）
        List<EventOnlineReward>? onlineRewards = records.Exists(r => r.Id == 29) ? ReadOnlineRewardItemsLocked() : null;
        // s254：活动 30「升级成长有礼活动」—— 职业过滤 / 6 组升至等级奖励 / 每升 N 级 / 初次转职 / 一次觉醒（仅当 30 在生效快照内才读取）
        EventGrowthConfig? growthCfg = records.Exists(r => r.Id == EventGrowthRewardRules.EventId) ? ReadEventGrowthConfigLocked() : null;
        // s255：活动 57「消费陷阱与拍卖行的保护费」—— 拍卖行押金/手续费、商城中售商品折扣或上涨（仅当 57 在生效快照内才读取）
        EventProtectionFeeConfig? protectionCfg = records.Exists(r => r.Id == EventProtectionFeeRules.EventId) ? ReadEventProtectionFeeConfigLocked() : null;
        // s256：活动 16「一个人怕孤单」—— 组队累计通关配置（仅当 16 在生效快照内才读取）
        EventPartyClearConfig? partyClearCfg = records.Exists(r => r.Id == EventPartyClearRules.EventId) ? ReadEventPartyClearConfigLocked() : null;
        // s257：活动 24「师徒情深与恩断义绝」—— 形成师徒奖励 / 解除师徒双方各付金币（仅当 24 在生效快照内才读取）
        EventMentorConfig? mentorBondCfg = records.Exists(r => r.Id == EventMentorRules.EventId) ? ReadEventMentorConfigLocked() : null;
        // s258：活动 29「层层阻力，寸步难行」—— 黑名单 7 项属性减益 + 商城/交易手续费（仅当 29 在生效快照内才读取）
        EventStubbornConfig? stubbornCfg = records.Exists(r => r.Id == EventStubbornRules.EventId) ? ReadEventStubbornConfigLocked() : null;
        // s258：活动 43「暗夜使者升级活动 / 越战越勇」—— 每升 N 级金币/点券/随机装备（仅当 43 在生效快照内才读取）
        EventThiefLevelConfig? thiefLevelCfg = records.Exists(r => r.Id == EventThiefLevelRules.EventId) ? ReadEventThiefLevelConfigLocked() : null;
        // s259：活动 69「谁是幸运儿？」—— 每隔 N 分钟抽全服在线幸运儿发金币/点券（仅当 69 在生效快照内才读取）
        EventLuckyConfig? luckyCfg = records.Exists(r => r.Id == EventLuckyRules.EventId) ? ReadEventLuckyConfigLocked() : null;
        // s259：活动 70「来自阿拉德的先辈们」—— 每隔 N 分钟给全服在线玩家发 APC 人偶（仅当 70 在生效快照内才读取）
        EventApcDollConfig? apcDollCfg = records.Exists(r => r.Id == EventApcDollRules.EventId) ? ReadEventApcDollConfigLocked() : null;
        // s260：活动 71「COS装扮狂欢节」—— 累计在线 N 分钟随机发 K 种 COS 消耗品（仅当 71 在生效快照内才读取）
        EventCosPartyConfig? cosPartyCfg = records.Exists(r => r.Id == EventCosPartyRules.EventId) ? ReadEventCosPartyConfigLocked() : null;
        // s260：活动 72「五罐朝贺」—— 每消耗 N 疲劳值发五色袖珍罐各 K 个（仅当 72 在生效快照内才读取）
        EventFivePotsConfig? fivePotsCfg = records.Exists(r => r.Id == EventFivePotsRules.EventId) ? ReadEventFivePotsConfigLocked() : null;
        // s264：活动 52「炽星魔盒的挑衅」—— 每消耗 N 个魔锤获得 K 个炽星魔盒（仅当 52 在生效快照内才读取）
        EventAmazingBoxConfig? amazingBoxCfg = records.Exists(r => r.Id == EventAmazingBoxRules.EventId) ? ReadEventAmazingBoxConfigLocked() : null;
        // s261：活动 73「勤劳的你」—— 累计完成指定类型任务 N 个发金币+点券（仅当 73 在生效快照内才读取）
        EventDiligentConfig? diligentCfg = records.Exists(r => r.Id == EventDiligentRules.EventId) ? ReadEventDiligentConfigLocked() : null;
        EventSeriaCareConfig? seriaCareCfg = records.Exists(r => r.Id == EventSeriaCareRules.EventId) ? ReadEventSeriaCareConfigLocked() : null;
        EventPowerCardsConfig? powerCardsCfg = records.Exists(r => r.Id == EventPowerCardsRules.EventId) ? ReadEventPowerCardsConfigLocked() : null;
        EventDressUpConfig? dressUpCfg = records.Exists(r => r.Id == EventDressUpRules.EventId) ? ReadEventDressUpConfigLocked() : null;
        bool ok = result.Replace(records, newCharGift, guideChannels, potKeywords, potItems, enhFree, compFree, vaultCfg, onlineRewards, growthCfg, protectionCfg, partyClearCfg, mentorBondCfg, stubbornCfg, thiefLevelCfg, luckyCfg, apcDollCfg, cosPartyCfg, fivePotsCfg, amazingBoxCfg, diligentCfg, seriaCareCfg, powerCardsCfg, dressUpCfg);
        if (!ok)
            return false;

        // s315-A：16#「一个人怕孤单」/ 24#「师徒情深与恩断义绝」/ 29#「层层阻力，寸步难行」的运行态静态 Current 只在这里（完整快照读库）统一 Apply：
        // 没出现在生效快照/时段外 → 传 null 清空（保持原语义）；EventRuntime.Replace 本身不再做全局 Apply，
        // 以免「疲劳等局部快照」走 Replace 时把全服 Current 误清空（s315-A：师徒接受当场漏发奖励 / 组队通关偶发不计数）。
        EventPartyClearRules.Apply(result.Effects.PartyClear);
        EventMentorRules.Apply(result.Effects.MentorBond);
        EventStubbornRules.Apply(result.Effects.StubbornLayers);

#if !VANILLA
        // s252：把活动 67「天界的神力」配置同步给运行态规则（活动未勾选/未到时段/无配置 → null 清空，在线角色由 syncEvents 版本号变化触发重发面板）。
        if (EventGodStatsRules.Apply(godCfg) && godCfg is not null && godCfg.HasAnyValue)
            DnfLog.Info("event", $"divine power config applied revision={EventGodStatsRules.Revision} {EventGodStatsRules.FormatSummary(godCfg)}");
#endif

        // s211：活动 64「副本夺宝」/ 65「深渊燃魂」六品质装备爆率 —— 随活动快照一起读库并刷新静态覆盖阈值（未勾选 / 未配齐 / 合计≠100% → null 不覆盖）。
        uint[]? quality64 = null, quality65 = null;
        if (records.Exists(r => r.Id == EventQualityRateRules.EventNormalDrops) &&
            ReadEventQualityRatesLocked(EventQualityRateRules.EventNormalDrops, out int[]? rates64))
            quality64 = EventQualityRateRules.BuildThresholds(rates64);
        if (records.Exists(r => r.Id == EventQualityRateRules.EventHellDrops) &&
            ReadEventQualityRatesLocked(EventQualityRateRules.EventHellDrops, out int[]? rates65))
            quality65 = EventQualityRateRules.BuildThresholds(rates65);
        EventQualityRateRules.Apply(quality64, quality65);
        return true;
    }

    /// <summary>s199：读取 id=12 土罐改版 GM 填写的道具名称关键词（dnf_event_pot_keywords，按 slot 升序，最多 16 个）。</summary>
    private List<string> ReadEventPotKeywordsLocked(int eventType)
    {
        var keywords = new List<string>();
        if (_db is null || eventType < 1 || eventType > ushort.MaxValue)
            return keywords;

        using var rows = Prepare("SELECT keyword FROM dnf_event_pot_keywords WHERE event_type=?1 ORDER BY slot LIMIT 16;");
        if (!rows.IsValid)
            return keywords;

        rows.BindInt64(1, eventType);
        int status;
        while ((status = rows.Step()) == raw.SQLITE_ROW)
        {
            string keyword = EventPotKeywordRules.NormalizeKeyword(rows.ColText(0));
            if (keyword.Length > 0 && !keywords.Exists(k => string.Equals(k, keyword, StringComparison.Ordinal)))
                keywords.Add(keyword);
        }
        return keywords;
    }

    /// <summary>s253：读取活动 29「累计在线有奖活动」六套奖励（dnf_event_online_rewards，slot 1..6，按 slot 升序）。</summary>
    private List<EventOnlineReward> ReadOnlineRewardItemsLocked()
    {
        var rewards = new List<EventOnlineReward>();
        if (_db is null)
            return rewards;

        using var rows = Prepare("SELECT slot,item_id,item_count FROM dnf_event_online_rewards WHERE event_type=29 ORDER BY slot LIMIT 6;");
        if (!rows.IsValid)
            return rewards;

        int status;
        while ((status = rows.Step()) == raw.SQLITE_ROW)
        {
            int slot = (int)rows.ColInt64(0);
            ushort itemId = (ushort)Math.Clamp(rows.ColInt64(1), 0, ushort.MaxValue);
            ushort count = (ushort)Math.Clamp(rows.ColInt64(2), 0, ushort.MaxValue);
            if (slot < 1 || slot > 6 || itemId == 0 || count == 0)
                continue;
            if (rewards.Exists(r => r.Slot == slot))
                continue;
            rewards.Add(new EventOnlineReward(slot, itemId, count));
        }
        return rewards;
    }

    /// <summary>s254：读取活动 30「升级成长有礼活动」配置（dnf_event_growth + dnf_event_growth_milestones）。缺省/表不存在时返回空配置（不生效）。</summary>
    private EventGrowthConfig ReadEventGrowthConfigLocked()
    {
        var cfg = new EventGrowthConfig();
        if (_db is null)
            return cfg;

        using (var head = Prepare(
                   "SELECT classes,recurring_step,recurring_item_id,recurring_item_count," +
                   "jobchange_item_id,jobchange_item_count,awaken_item_id,awaken_item_count " +
                   "FROM dnf_event_growth WHERE event_type=30 LIMIT 1;"))
        {
            if (head.IsValid && head.Step() == raw.SQLITE_ROW)
            {
                cfg.Classes = EventGrowthRewardRules.SplitTokens(head.ColText(0));
                cfg.RecurringStep = (int)Math.Clamp(head.ColInt64(1), 0, EventGrowthRewardRules.MaxLevel);
                cfg.RecurringItemId = (ushort)Math.Clamp(head.ColInt64(2), 0, ushort.MaxValue);
                cfg.RecurringItemCount = (ushort)Math.Clamp(head.ColInt64(3), 0, ushort.MaxValue);
                cfg.JobChangeItemId = (ushort)Math.Clamp(head.ColInt64(4), 0, ushort.MaxValue);
                cfg.JobChangeItemCount = (ushort)Math.Clamp(head.ColInt64(5), 0, ushort.MaxValue);
                cfg.AwakenItemId = (ushort)Math.Clamp(head.ColInt64(6), 0, ushort.MaxValue);
                cfg.AwakenItemCount = (ushort)Math.Clamp(head.ColInt64(7), 0, ushort.MaxValue);
            }
        }

        using (var rows = Prepare("SELECT slot,level,item_id,item_count FROM dnf_event_growth_milestones WHERE event_type=30 ORDER BY slot LIMIT 6;"))
        {
            if (rows.IsValid)
            {
                int status;
                while ((status = rows.Step()) == raw.SQLITE_ROW)
                {
                    int slot = (int)rows.ColInt64(0);
                    int level = (int)Math.Clamp(rows.ColInt64(1), 0, EventGrowthRewardRules.MaxLevel);
                    ushort itemId = (ushort)Math.Clamp(rows.ColInt64(2), 0, ushort.MaxValue);
                    ushort count = (ushort)Math.Clamp(rows.ColInt64(3), 0, ushort.MaxValue);
                    if (slot < 1 || slot > EventGrowthRewardRules.MaxMilestones)
                        continue;
                    if (cfg.Milestones.Exists(m => m.Slot == slot))
                        continue;
                    cfg.Milestones.Add(new EventGrowthMilestone(slot, level, itemId, count));
                }
            }
        }
        cfg.Milestones.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        return cfg;
    }

    /// <summary>s255：读取活动 57「消费陷阱与拍卖行的保护费」配置（dnf_event_protection_fee；缺省/表不存在返回全默认配置）。</summary>
    private EventProtectionFeeConfig ReadEventProtectionFeeConfigLocked()
    {
        var cfg = new EventProtectionFeeConfig();
        if (_db is null)
            return cfg;

        using var rows = Prepare(
            "SELECT deposit_gold,fee_percent,mall_mode,mall_discount_tenths,mall_increase_percent " +
            "FROM dnf_event_protection_fee WHERE event_type=57 LIMIT 1;");
        if (!rows.IsValid || rows.Step() != raw.SQLITE_ROW)
            return cfg;

        int deposit = (int)Math.Clamp(rows.ColInt64(0), -1, EventProtectionFeeConfig.MaxDepositGold);
        int fee = (int)Math.Clamp(rows.ColInt64(1), -1, EventProtectionFeeConfig.MaxFeePercent);
        int mode = (int)Math.Clamp(rows.ColInt64(2), 0, 2);
        int tenths = (int)Math.Clamp(rows.ColInt64(3), 0, EventProtectionFeeConfig.MaxDiscountTenths);
        int increase = (int)Math.Clamp(rows.ColInt64(4), -1, EventProtectionFeeConfig.MaxIncreasePercent);
        cfg.DepositGold = deposit;
        cfg.FeePercent = fee;
        cfg.MallMode = mode;
        cfg.MallDiscountTenths = tenths;
        cfg.MallIncreasePercent = increase;
        return cfg;
    }

    /// <summary>s238：读取活动 60 / 59 的「免金币免材料」复选框（dnf_event_free_flags，free_cost=1 开 / 0 关；表不存在按关）。</summary>
    private bool ReadEventFreeFlagLocked(int eventType)
    {
        if (_db is null || eventType < 1 || eventType > ushort.MaxValue)
            return false;

        using var rows = Prepare("SELECT free_cost FROM dnf_event_free_flags WHERE event_type=?1 LIMIT 1;");
        if (!rows.IsValid)
            return false;

        rows.BindInt64(1, eventType);
        return rows.Step() == raw.SQLITE_ROW && rows.ColInt64(0) != 0;
    }

    /// <summary>s244：读取活动 58「105度的宝库」配置（dnf_event_vault；无记录/表不存在时返回默认：全频道 + 全地下城，无物品）。</summary>
    private EventVaultConfig? ReadEventVaultConfigLocked()
    {
        var cfg = new EventVaultConfig();
        if (_db is null)
            return cfg;

        using var rows = Prepare(
            "SELECT all_channels,all_dungeons,channels,regions,items,monsters,hells " +
            "FROM dnf_event_vault WHERE event_type=58 LIMIT 1;");
        if (!rows.IsValid)
            return cfg;

        int status = rows.Step();
        if (status != raw.SQLITE_ROW)
            return cfg;

        cfg.AllChannels = rows.ColInt64(0) != 0;
        cfg.AllDungeons = rows.ColInt64(1) != 0;
        foreach (string token in (rows.ColText(2) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (byte.TryParse(token, out byte ch) && ch >= 1 && !cfg.Channels.Contains(ch) && cfg.Channels.Count < 64)
                cfg.Channels.Add(ch);
        }
        foreach (string token in (rows.ColText(3) ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string region = EventVaultRules.CanonicalRegion(token);
            if (region.Length > 0 && !cfg.Regions.Contains(region) && cfg.Regions.Count < EventVaultConfig.MaxRegions)
                cfg.Regions.Add(region);
        }
        foreach (string token in (rows.ColText(4) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (ushort.TryParse(token, out ushort itemId) && itemId >= 1 && !cfg.ItemIds.Contains(itemId) && cfg.ItemIds.Count < EventVaultConfig.MaxItems)
                cfg.ItemIds.Add(itemId);
        }
        foreach (string token in (rows.ColText(5) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (byte.TryParse(token, out byte role) && role <= 3 && !cfg.MonsterKinds.Contains(role) && cfg.MonsterKinds.Count < 4)
                cfg.MonsterKinds.Add(role);
        }
        foreach (string token in (rows.ColText(6) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (byte.TryParse(token, out byte tier) && tier <= 3 && !cfg.HellDifficulties.Contains(tier) && cfg.HellDifficulties.Count < 4)
                cfg.HellDifficulties.Add(tier);
        }
        cfg.Channels.Sort();
        cfg.MonsterKinds.Sort();
        cfg.HellDifficulties.Sort();
        // 与全选互斥：有指定频道则全频道失效；有指定地区则全地下城失效
        if (cfg.Channels.Count > 0) cfg.AllChannels = false;
        if (cfg.Regions.Count > 0) cfg.AllDungeons = false;
        return cfg;
    }

#if !VANILLA
    /// <summary>s252：读取活动 67「天界的神力」配置（dnf_event_god_stats，14 项属性逐个存 slot=真实 QolGodStats 索引）。
    /// 无记录 / 表不存在 / 14 项全为 0 时返回 null（等价于活动未生效）。</summary>
    private EventGodConfig? ReadEventGodStatsLocked()
    {
        if (_db is null) return null;
        using var rows = Prepare("SELECT slot,value,channels FROM dnf_event_god_stats WHERE event_type=?1 ORDER BY slot;");
        if (!rows.IsValid) return null;

        rows.BindInt64(1, EventGodConfig.EventId);
        var cfg = new EventGodConfig();
        bool any = false;
        int status;
        while ((status = rows.Step()) == raw.SQLITE_ROW)
        {
            long slot = rows.ColInt64(0);
            long rawValue = rows.ColInt64(1);
            if (slot < 0 || slot >= QolGodStats.Count || !EventGodConfig.IsAllowed((int)slot))
                continue;
            int idx = (int)slot;
            cfg.Values[idx] = (int)Math.Clamp(rawValue, -QolGodStats.MaxAbsValue, QolGodStats.MaxAbsValue);
            foreach (string token in (rows.ColText(2) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (byte.TryParse(token, out byte ch) && ch >= 1 && !cfg.Channels[idx].Contains(ch) &&
                    cfg.Channels[idx].Count < EventGodConfig.MaxChannelsPerStat)
                {
                    cfg.Channels[idx].Add(ch);
                }
            }
            cfg.Channels[idx].Sort();
            any = true;
        }
        return any ? cfg : null;
    }
#endif

    /// <summary>s197：读取 id=12 土罐改版 GM 指定的罐类消耗品清单（dnf_event_pot_items，按 slot 升序，最多 16 个）。</summary>
    private List<ushort> ReadEventPotItemsLocked(int eventType)
    {
        var items = new List<ushort>();
        if (_db is null || eventType < 1 || eventType > ushort.MaxValue)
            return items;

        using var rows = Prepare("SELECT item_id FROM dnf_event_pot_items WHERE event_type=?1 ORDER BY slot LIMIT 16;");
        if (!rows.IsValid)
            return items;

        rows.BindInt64(1, eventType);
        int status;
        while ((status = rows.Step()) == raw.SQLITE_ROW)
        {
            long itemId = rows.ColInt64(0);
            if (itemId >= 1 && itemId <= ushort.MaxValue && !items.Contains((ushort)itemId))
                items.Add((ushort)itemId);
        }
        return items;
    }

    /// <summary>s196：读取 id=6 引导频道 GM 指定的频道列表（dnf_event_channels，按 slot 升序，最多 64 个）。</summary>
    private List<byte> ReadEventChannelItemsLocked(int eventType)
    {
        var channels = new List<byte>();
        if (_db is null || eventType < 1 || eventType > ushort.MaxValue)
            return channels;

        using var rows = Prepare("SELECT channel_id FROM dnf_event_channels WHERE event_type=?1 ORDER BY slot LIMIT 64;");
        if (!rows.IsValid)
            return channels;

        rows.BindInt64(1, eventType);
        int status;
        while ((status = rows.Step()) == raw.SQLITE_ROW)
        {
            long ch = rows.ColInt64(0);
            if (ch >= 1 && ch <= byte.MaxValue && !channels.Contains((byte)ch))
                channels.Add((byte)ch);
        }
        return channels;
    }

    /// <summary>s195：读取 id=5 新建角色赠送物品的自选清单（dnf_event_gift_items，按 slot 升序，最多 3 条）。</summary>
    private List<EventGiftItem> ReadNewCharGiftItemsLocked()
    {
        var items = new List<EventGiftItem>();
        if (_db is null)
            return items;

        using var rows = Prepare("SELECT item_id,item_count FROM dnf_event_gift_items WHERE event_type=5 ORDER BY slot LIMIT 3;");
        if (!rows.IsValid)
            return items;

        int status;
        while ((status = rows.Step()) == raw.SQLITE_ROW)
        {
            long itemId = rows.ColInt64(0);
            long count = rows.ColInt64(1);
            if (itemId >= 1 && itemId <= ushort.MaxValue && count >= 1 && count <= ushort.MaxValue)
                items.Add(new EventGiftItem((ushort)itemId, (ushort)count));
        }
        return items;
    }

    /// <summary>
    /// s177：读取活动总开关（dnf_event_master id=1）。表/行不存在按默认关闭处理；时段已过自动回关（enabled 写 0）。
    /// </summary>
    private void ReadEventMasterLocked(long now, out EventMasterState master)
    {
        master = new EventMasterState();
        if (_db is null)
            return;

        using var rows = Prepare("SELECT enabled,start_time,end_time FROM dnf_event_master WHERE id=1 LIMIT 1;");
        if (rows.IsValid)
        {
            int st = rows.Step();
            if (st == raw.SQLITE_ROW)
            {
                master.Enabled = rows.ColInt64(0) != 0;
                master.StartTime = rows.ColInt64(1);
                master.EndTime = rows.ColInt64(2);
            }
        }

        if (master.WindowEndedAt(now))
        {
            using var upd = Prepare("UPDATE dnf_event_master SET enabled=0,updated_at=?1 WHERE id=1;");
            if (upd.IsValid)
            {
                upd.BindInt64(1, now);
                upd.StepDone();
            }
            master.Enabled = false;
        }
    }

    /// <summary>
    /// s208：活动生效门禁（活动总开关 + 活动单独时间段 dnf_event_windows）。
    /// · 活动设了独立时间段（enabled=1 且 end&gt;start）：只看该时段 —— now∈[start,end) 才生效（总开关关闭也生效），时段外移除；
    /// · 没设独立时间段（或表/行不存在）：沿用总开关判定 —— masterOn 为 false 时移除。
    /// </summary>
    private void GateEventRecordsLocked(long now, List<EventState> records, bool masterOn)
    {
        if (records.Count == 0)
            return;

        Dictionary<int, EventWindowState> windows = ReadEventWindowsLocked();
        for (int i = records.Count - 1; i >= 0; i--)
        {
            ushort id = records[i].Id;
            if (windows.TryGetValue(id, out EventWindowState? win) && win.OwnWindowActive)
            {
                if (!win.ActiveAt(now))
                    records.RemoveAt(i);
                continue;
            }
            if (!masterOn)
                records.RemoveAt(i);
        }
    }

    /// <summary>s208：读取全部活动的独立时间段（dnf_event_windows；表不存在按空处理）。</summary>
    private Dictionary<int, EventWindowState> ReadEventWindowsLocked()
    {
        var windows = new Dictionary<int, EventWindowState>();
        if (_db is null)
            return windows;

        using var rows = Prepare("SELECT event_type,enabled,start_time,end_time FROM dnf_event_windows;");
        if (!rows.IsValid)
            return windows;

        int status;
        while ((status = rows.Step()) == raw.SQLITE_ROW)
        {
            long id = rows.ColInt64(0);
            if (id < 1 || id > ushort.MaxValue)
                continue;
            windows[(int)id] = new EventWindowState
            {
                EventType = (int)id,
                Enabled = rows.ColInt64(1) != 0,
                StartTime = rows.ColInt64(2),
                EndTime = rows.ColInt64(3),
            };
        }
        return windows;
    }
}
