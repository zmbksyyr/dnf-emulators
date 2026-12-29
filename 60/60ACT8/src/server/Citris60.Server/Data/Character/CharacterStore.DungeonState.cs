using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 城镇位置、疲劳与燃烧疲劳返还、单人/组队副本门票与次元次数扣费、副本难度解锁、虚弱体力 CAS 与表情状态（对应 C++ data/character_dungeon_state.cpp 及体力/表情部分）。
/// </summary>
public sealed partial class CharacterStore
{
    private bool LoadEventRuntimeSnapshotLocked(long now, EventRuntime result)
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
            if (id < 1 || id > ushort.MaxValue ||
                p1 < -1 || p1 > ushort.MaxValue ||
                p2 < 0 || p2 > ushort.MaxValue)
            {
                return false;
            }
            records.Add(new EventState((ushort)id, (int)p1, (ushort)p2));
        }

        if (status != raw.SQLITE_DONE)
            return false;

        // s177：活动总开关门禁（与 ReadEventRuntimeCore 同一口径）
        ReadEventMasterLocked(now, out EventMasterState master);
        // s208：叠加「活动单独时间段」门禁（dnf_event_windows）：设了独立时段的活动只看自己的时段，不受总开关影响。
        GateEventRecordsLocked(now, records, master.ActiveAt(now));
        // s195：id=5 新建角色赠送物品自选清单（dnf_event_gift_items，最多 3 种；无记录时走旧默认）。
        List<EventGiftItem>? newCharGift = records.Exists(r => r.Id == 5) ? ReadNewCharGiftItemsLocked() : null;
        // s196：id=6 引导频道 GM 指定的频道列表（dnf_event_channels，1 个或多个；无记录时沿用旧规则 Lv ≤ 18 全频道）。
        List<byte>? guideChannels = records.Exists(r => r.Id == 6) ? ReadEventChannelItemsLocked(6) : null;
        // s199：id=12 土罐改版 —— GM 填写的道具名称关键词清单（dnf_event_pot_keywords，1~16 个；名称包含任一关键词的随机开启类消耗品生效）。
        List<string>? potKeywords = records.Exists(r => r.Id == 12) ? ReadEventPotKeywordsLocked(12) : null;
        // s197 兼容：id=12 土罐改版 —— 旧版按物品 ID 配置的罐类清单（dnf_event_pot_items；WebGM 迁移成关键词后为空）。
        List<ushort>? potItems = records.Exists(r => r.Id == 12) ? ReadEventPotItemsLocked(12) : null;
        return result.Replace(records, newCharGift, guideChannels, potKeywords, potItems);
    }

    private bool LoadUnlimitedFatigueActiveLocked(out bool active)
    {
        active = false;
        var runtime = new EventRuntime();
        if (!LoadEventRuntimeSnapshotLocked(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), runtime))
            return false;

        active = runtime.Effects.UnlimitedFatigue;
        return true;
    }

    /// <summary>
    /// 角色级无限疲劳：挑战者礼品（item 29，character_timed_items kind=1，effect=86400s）生效期内疲劳不消耗。
    /// </summary>
    private bool LoadCharacterUnlimitedFatigueLocked(long characterId, out bool active)
    {
        active = false;
        if (_db is null || characterId <= 0)
            return false;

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
            return query.StepDone();
        }
        return status == raw.SQLITE_DONE;
    }

    private bool LoadUnlimitedFatigueActiveLocked(long characterId, out bool active)
    {
        if (!LoadUnlimitedFatigueActiveLocked(out active))
            return false;
        if (!active && LoadCharacterUnlimitedFatigueLocked(characterId, out bool personal))
            active = personal;
        return true;
    }

    public bool RaiseDungeonPermission(long characterId, ushort dungeonId, byte difficulty)
    {
        lock (_mutex)
        {
            if (_db is null || characterId <= 0 || dungeonId == 0 || difficulty > 3)
                return false;

            using var update = Prepare(
                "INSERT INTO character_dungeon_permissions(character_id,dungeon_id,difficulty) VALUES(?1,?2,?3) " +
                "ON CONFLICT(character_id,dungeon_id) DO UPDATE SET difficulty=MAX(difficulty,excluded.difficulty);");
            if (!update.IsValid)
                return false;

            update.BindInt64(1, characterId);
            update.BindInt(2, dungeonId);
            update.BindInt(3, difficulty);
            return update.StepDone();
        }
    }

    public List<(ushort DungeonId, byte Difficulty)> DungeonPermissions(long accountId)
    {
        var result = new List<(ushort DungeonId, byte Difficulty)>();
        lock (_mutex)
        {
            if (_db is null)
                return result;

            using var query = Prepare(
                "SELECT p.dungeon_id,MAX(p.difficulty) FROM character_dungeon_permissions p " +
                "JOIN characters c ON c.character_id=p.character_id WHERE c.account_id=?1 " +
                "GROUP BY p.dungeon_id ORDER BY p.dungeon_id;");
            if (!query.IsValid)
                return result;

            query.BindInt64(1, accountId);
            while (query.StepRow())
            {
                result.Add((query.ColUShort(0), query.ColByte(1)));
            }
            return result;
        }
    }

    public bool ClaimDungeonDifficultyNotice(long accountId, long characterId, out bool show)
    {
        show = false;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0)
                return false;

            // A66 getCurCharacTutorialFlag 检测前 32 位教学位；副本权限虽为账号共享，但难度提示标志归属单角色。
            using var update = Prepare(
                "UPDATE characters SET dungeon_difficulty_notice=1 " +
                "WHERE character_id=?1 AND account_id=?2 AND dungeon_difficulty_notice=0 " +
                "AND EXISTS(SELECT 1 FROM character_modules WHERE character_id=?1 AND module_id<32) " +
                "RETURNING character_id;");
            if (!update.IsValid)
                return false;

            update.BindInt64(1, characterId);
            update.BindInt64(2, accountId);
            int result = update.Step();
            if (result == raw.SQLITE_DONE)
                return true;
            if (result != raw.SQLITE_ROW || !update.StepDone())
                return false;

            show = true;
            return true;
        }
    }

    public bool UpdateArea(long characterId, byte town, byte area, ushort x, ushort y, byte direction)
    {
        lock (_mutex)
        {
            if (_db is null || characterId <= 0)
                return false;

            using var update = Prepare(
                "UPDATE characters SET town_id=?2,area_id=?3,pos_x=?4,pos_y=?5,direction=?6," +
                "updated_at=CURRENT_TIMESTAMP WHERE character_id=?1;");
            if (!update.IsValid)
                return false;

            update.BindInt64(1, characterId);
            update.BindInt(2, town);
            update.BindInt(3, area);
            update.BindInt(4, x);
            update.BindInt(5, y);
            update.BindInt(6, direction);
            return update.StepDone() && Changes() == 1;
        }
    }

    internal bool AdvanceCumulativeFatigueLocked(long characterId, uint amount, bool unlimited)
    {
        if (amount == 0)
            return true;

        long currentDay = ExperienceAndFatigueRules.CurrentGameDay();
        ushort before;
        ushort after;
        {
            using var prior = Prepare(
                "SELECT CASE WHEN cumulative_fatigue_day=?2 THEN cumulative_fatigue ELSE 0 END " +
                "FROM characters WHERE character_id=?1;");
            if (!prior.IsValid)
                return false;

            prior.BindInt64(1, characterId);
            prior.BindInt64(2, currentDay);
            if (!prior.StepRow())
                return false;

            before = prior.ColUShort(0);
            after = (ushort)Math.Min((ulong)ushort.MaxValue, (ulong)before + amount);
            if (!prior.StepDone())
                return false;
        }

        var events = new EventRuntime();
        if (!LoadEventRuntimeSnapshotLocked(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), events))
            return false;

        bool burning = false;
        foreach (EventState ev in events.Active)
        {
            if (ev.Id == 15)
            {
                burning = true;
                break;
            }
        }

        if (burning && _burningRules.Count == 0)
            return false;

        ushort refill = burning && !unlimited
            ? ExperienceAndFatigueRules.BurningRefill(_burningRules, before, after)
            : (ushort)0;
        // 疯狂疲劳值的经验加成只看累计疲劳所处阶段，和无疲劳活动是否开启无关：
        // 早先这里跟着 !unlimited 一起被清零，导致无限疲劳活动期间 fatigue_buff 恒为 0、燃魂经验%整体失效。
        ushort buff = burning
            ? ExperienceAndFatigueRules.BurningExperience(_burningRules, after)
            : (ushort)0;

        using var update = Prepare(
            "UPDATE characters SET cumulative_fatigue=?2,cumulative_fatigue_day=?3,used_fatigue=MAX(0,used_fatigue-?4),fatigue_buff=?5 " +
            "WHERE character_id=?1;");
        if (!update.IsValid)
            return false;

        update.BindInt64(1, characterId);
        update.BindInt(2, after);
        update.BindInt64(3, currentDay);
        update.BindInt(4, refill);
        update.BindInt(5, buff);
        return update.StepDone() && Changes() == 1;
    }

    public bool RefreshAccountDailyFatigue(long accountId, long currentDay)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0)
                return false;

            using var update = Prepare(
                "UPDATE characters SET used_fatigue=0,cumulative_fatigue=0,fatigue_buff=0,fatigue_day=?2 " +
                "WHERE account_id=?1 AND fatigue_day<?2;");
            if (!update.IsValid)
                return false;

            update.BindInt64(1, accountId);
            update.BindInt64(2, currentDay);
            return update.StepDone();
        }
    }

    public bool RefreshDailyFatigue(long characterId, long currentDay, out bool refreshed)
    {
        refreshed = false;
        lock (_mutex)
        {
            if (_db is null || characterId <= 0)
                return false;

            using var update = Prepare(
                "UPDATE characters SET used_fatigue=0,cumulative_fatigue=0,fatigue_buff=0,fatigue_day=?2 " +
                "WHERE character_id=?1 AND fatigue_day<?2;");
            if (!update.IsValid)
                return false;

            update.BindInt64(1, characterId);
            update.BindInt64(2, currentDay);
            if (!update.StepDone())
                return false;

            refreshed = Changes() > 0;
            return true;
        }
    }

    public bool RecoverFatigue(
        long characterId,
        ushort amount,
        out ushort actualRecovered,
        out ushort newUsedFatigue,
        out ushort maxFatigue)
    {
        actualRecovered = 0;
        newUsedFatigue = 0;
        maxFatigue = 0;
        if (characterId <= 0 || amount == 0)
            return false;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            ushort used;
            ushort maximum;
            using (var query = Prepare("SELECT used_fatigue,max_fatigue FROM characters WHERE character_id=?1;"))
            {
                if (!query.IsValid)
                    return false;
                query.BindInt64(1, characterId);
                if (!query.StepRow())
                    return false;
                used = query.ColUShort(0);
                maximum = query.ColUShort(1);
                if (!query.StepDone())
                    return false;
            }

            ushort clampedUsed = Math.Min(used, maximum);
            if (clampedUsed == 0 && used <= maximum)
                return false;

            ushort after = clampedUsed > amount ? (ushort)(clampedUsed - amount) : (ushort)0;
            ushort recovered = (ushort)(clampedUsed - after);
            if (recovered == 0 && used > maximum)
                recovered = 1;

            using (var update = Prepare("UPDATE characters SET used_fatigue=?2,updated_at=CURRENT_TIMESTAMP WHERE character_id=?1;"))
            {
                if (!update.IsValid)
                    return false;
                update.BindInt64(1, characterId);
                update.BindInt(2, after);
                if (!update.StepDone() || Changes() != 1)
                    return false;
            }

            if (!tx.Commit())
                return false;

            actualRecovered = recovered;
            newUsedFatigue = after;
            maxFatigue = maximum;
            return true;
        }
    }

    /// <summary>
    /// 玩家快捷指令 //pl：直接将当前角色剩余疲劳值设定为指定值（0..max_fatigue），保留当日累计疲劳记录。
    /// </summary>
    public bool SetRemainingFatigue(
        long characterId,
        ushort remaining,
        long currentDay,
        out ushort maxFatigueOut)
    {
        maxFatigueOut = 0;
        if (characterId <= 0)
            return false;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            ushort maximum;
            using (var query = Prepare("SELECT max_fatigue FROM characters WHERE character_id=?1;"))
            {
                if (!query.IsValid)
                    return false;
                query.BindInt64(1, characterId);
                if (!query.StepRow())
                    return false;
                maximum = query.ColUShort(0);
                if (!query.StepDone())
                    return false;
            }

            if (remaining > maximum)
            {
                maxFatigueOut = maximum;
                return false;
            }

            ushort newUsed = (ushort)(maximum - remaining);
            using (var update = Prepare(
                "UPDATE characters SET used_fatigue=?2,fatigue_day=?3,updated_at=CURRENT_TIMESTAMP WHERE character_id=?1;"))
            {
                if (!update.IsValid)
                    return false;
                update.BindInt64(1, characterId);
                update.BindInt(2, newUsed);
                update.BindInt64(3, currentDay);
                if (!update.StepDone() || Changes() != 1)
                    return false;
            }

            if (!tx.Commit())
                return false;

            maxFatigueOut = maximum;
            return true;
        }
    }

    public bool AddUsedFatigue(
        long characterId,
        int delta,
        out ushort usedFatigueOut,
        out ushort remainingFatigueOut,
        out ushort maxFatigueOut,
        out ushort previousUsedOut,
        bool requireRemaining = false,
        bool applyUnlimitedEvent = false)
    {
        usedFatigueOut = 0;
        remainingFatigueOut = 0;
        maxFatigueOut = 0;
        previousUsedOut = 0;
        if (characterId <= 0)
            return false;

        MentorOnlineHint mentorHint = delta > 0 ? ProbeMentorOnlineUnlocked(characterId) : default;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            // 扣前已用疲劳（角色日事件按原版 FatigueUp(prevFatigue, v) 语义需要扣前值）。
            ushort previousUsed;
            using (var readBefore = Prepare("SELECT used_fatigue FROM characters WHERE character_id=?1;"))
            {
                if (!readBefore.IsValid)
                    return false;
                readBefore.BindInt64(1, characterId);
                if (!readBefore.StepRow())
                    return false;
                previousUsed = readBefore.ColUShort(0);
                if (!readBefore.StepDone())
                    return false;
            }

            bool unlimited = false;
            if (applyUnlimitedEvent && delta > 0 && !LoadUnlimitedFatigueActiveLocked(characterId, out unlimited))
                return false;

            uint guildFatigue = applyUnlimitedEvent && delta > 0 ? (uint)delta : 0u;
            if (unlimited)
                delta = 0;

            using (var update = Prepare(
                "UPDATE characters SET used_fatigue=MIN(MAX(used_fatigue+?2,0),max_fatigue)," +
                "updated_at=CURRENT_TIMESTAMP WHERE character_id=?1 AND (?3=0 OR used_fatigue<max_fatigue);"))
            {
                if (!update.IsValid)
                    return false;
                update.BindInt64(1, characterId);
                update.BindInt(2, delta);
                update.BindInt(3, requireRemaining && !unlimited ? 1 : 0);
                if (!update.StepDone() || Changes() != 1)
                    return false;
            }

            if (!AdvanceCumulativeFatigueLocked(characterId, guildFatigue, unlimited))
                return false;

            ushort used;
            ushort maximum;
            using (var read = Prepare("SELECT used_fatigue,max_fatigue FROM characters WHERE character_id=?1;"))
            {
                if (!read.IsValid)
                    return false;
                read.BindInt64(1, characterId);
                if (!read.StepRow())
                    return false;
                used = read.ColUShort(0);
                maximum = read.ColUShort(1);
                if (!read.StepDone())
                    return false;
            }

            if ((delta > 0 && !RecordMentorContributionLocked(characterId, 0, (uint)delta, mentorHint)) ||
                (guildFatigue != 0 && !RecordGuildFatigueLocked(characterId, guildFatigue, false)) ||
                !tx.Commit())
            {
                return false;
            }

            usedFatigueOut = used;
            maxFatigueOut = maximum;
            remainingFatigueOut = maximum > used ? (ushort)(maximum - used) : (ushort)0;
            previousUsedOut = previousUsed;
            return true;
        }
    }

    public bool ChargeDungeonEntry(
        long characterId,
        uint itemId,
        uint count,
        bool consume,
        out ushort used,
        out ushort remaining,
        out ushort maximum,
        List<CharacterItem> changed,
        bool usesFatigue = true)
    {
        used = 0;
        remaining = 0;
        maximum = 0;
        if (changed is null)
            return false;

        changed.Clear();
        if ((itemId == 0) != (count == 0))
            return false;

        IReadOnlyList<EntryItemCost> costs = itemId != 0
            ? [new EntryItemCost { Item = itemId, Count = count, Consume = consume }]
            : [];

        return ChargeDungeonEntry(characterId, costs, out used, out remaining, out maximum, out _, changed, usesFatigue);
    }

    public bool ChargeDungeonEntry(
        long characterId,
        IReadOnlyList<EntryItemCost> costs,
        out ushort used,
        out ushort remaining,
        out ushort maximum,
        out ushort previousUsed,
        List<CharacterItem> changed,
        bool usesFatigue,
        byte dimensionGroup = 0,
        byte dailyLimit = 0)
    {
        used = 0;
        remaining = 0;
        maximum = 0;
        previousUsed = 0;
        if (costs is null || changed is null)
            return false;

        changed.Clear();
        MentorOnlineHint mentorHint = usesFatigue ? ProbeMentorOnlineUnlocked(characterId) : default;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            var pending = new List<CharacterItem>();
            if (!ChargeDungeonEntryLocked(
                    characterId,
                    costs,
                    out ushort nextUsed,
                    out ushort nextRemaining,
                    out ushort nextMaximum,
                    out ushort nextPrevUsed,
                    pending,
                    usesFatigue,
                    dimensionGroup,
                    dailyLimit,
                    mentorHint) ||
                !tx.Commit())
            {
                return false;
            }

            used = nextUsed;
            remaining = nextRemaining;
            maximum = nextMaximum;
            previousUsed = nextPrevUsed;
            changed.AddRange(pending);
            return true;
        }
    }

    public bool ChargePartyDungeonEntry(IReadOnlyList<DungeonEntryCharge> members)
    {
        if (members is null || members.Count == 0 || members.Count > 4)
            return false;

        var partyIds = new long[4];
        for (int i = 0; i < members.Count; i++)
        {
            DungeonEntryCharge member = members[i];
            if (member is null || member.Account <= 0 || member.Character <= 0)
                return false;

            for (int j = 0; j < i; j++)
            {
                if (member.Character == members[j].Character || member.Account == members[j].Account)
                    return false;
            }
            partyIds[i] = member.Character;
        }

        var mentorHints = ProbePartyMentorsOnlineUnlocked(partyIds);

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            long revengePeriod = VillageSiegeRewardClock.Start(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), _siegeRewardAnchor);
            var results = new (ushort Used, ushort Remaining, ushort Maximum, ushort Previous, List<CharacterItem> Changed)[members.Count];

            for (int idx = 0; idx < members.Count; idx++)
            {
                DungeonEntryCharge member = members[idx];
                if (member.VillageRevenge)
                {
                    using var ticket = Prepare(
                        "UPDATE character_village_siege_period SET entries=entries-1 " +
                        "WHERE character_id=?1 AND cycle_start=?2 AND entries>0;");
                    if (!ticket.IsValid)
                        return false;
                    ticket.BindInt64(1, member.Character);
                    ticket.BindInt64(2, revengePeriod);
                    if (!ticket.StepDone() || Changes() != 1)
                        return false;
                }

                {
                    using var owner = Prepare("SELECT 1 FROM characters WHERE account_id=?1 AND character_id=?2;");
                    if (!owner.IsValid)
                        return false;
                    owner.BindInt64(1, member.Account);
                    owner.BindInt64(2, member.Character);
                    if (!owner.StepRow())
                        return false;
                }

                var memberChanged = new List<CharacterItem>();
                if (!ChargeDungeonEntryLocked(
                        member.Character,
                        member.Costs,
                        out ushort used,
                        out ushort remaining,
                        out ushort maximum,
                        out ushort prevUsed,
                        memberChanged,
                        member.UsesFatigue,
                        member.DimensionGroup,
                        member.DailyEntryLimit,
                        mentorHints[idx]))
                {
                    return false;
                }

                results[idx] = (used, remaining, maximum, prevUsed, memberChanged);
            }

            if (!tx.Commit())
                return false;

            for (int idx = 0; idx < members.Count; idx++)
            {
                DungeonEntryCharge member = members[idx];
                member.Used = results[idx].Used;
                member.Remaining = results[idx].Remaining;
                member.Maximum = results[idx].Maximum;
                member.PreviousUsed = results[idx].Previous;
                member.Changed.Clear();
                member.Changed.AddRange(results[idx].Changed);
            }

            return true;
        }
    }

    internal bool ChargeDungeonEntryLocked(
        long characterId,
        IReadOnlyList<EntryItemCost> costs,
        out ushort used,
        out ushort remaining,
        out ushort maximum,
        out ushort previousUsed,
        List<CharacterItem> changed,
        bool usesFatigue,
        byte dimensionGroup,
        byte dailyLimit,
        MentorOnlineHint mentorHint)
    {
        used = 0;
        remaining = 0;
        maximum = 0;
        previousUsed = 0;
        if (costs is null || changed is null)
            return false;

        changed.Clear();
        if (_db is null || characterId <= 0)
            return false;

        bool bypassTickets;
        {
            using var permission = Prepare(
                "SELECT a.gm_enabled FROM characters c JOIN accounts a ON a.account_id=c.account_id " +
                "WHERE c.character_id=?1;");
            if (!permission.IsValid)
                return false;
            permission.BindInt64(1, characterId);
            if (!permission.StepRow())
                return false;
            bypassTickets = permission.ColInt(0) != 0;
        }

        if (dimensionGroup > _dimensionLimits.Length || (dimensionGroup == 0) != (dailyLimit == 0))
            return false;
        if (dimensionGroup != 0 && dailyLimit != _dimensionLimits[dimensionGroup - 1])
            return false;

        if (dimensionGroup != 0 && !bypassTickets)
        {
            if (dailyLimit == 0 || dailyLimit > sbyte.MaxValue)
                return false;

            using var entry = Prepare(
                "INSERT INTO character_entry_usage(character_id,entry_group,game_day,used_count) " +
                "VALUES(?1,?2,?3,1) ON CONFLICT(character_id,entry_group) DO UPDATE SET " +
                "game_day=excluded.game_day,used_count=CASE WHEN game_day<excluded.game_day THEN 1 ELSE used_count+1 END " +
                "WHERE game_day<=excluded.game_day AND (game_day<excluded.game_day OR used_count<?4);");
            if (!entry.IsValid)
                return false;

            entry.BindInt64(1, characterId);
            entry.BindInt(2, dimensionGroup);
            entry.BindInt64(3, ExperienceAndFatigueRules.CurrentGameDay());
            entry.BindInt(4, dailyLimit);
            if (!entry.StepDone() || Changes() != 1)
                return false;
        }

        var totals = new SortedDictionary<uint, (ulong ConsumeCount, uint RequiredHold)>();
        foreach (EntryItemCost rawCost in costs)
        {
            EntryItemCost cost = rawCost;
            if (cost.Item == 0 || cost.Count == 0)
                return false;
            if ((cost.PreferredItem == 0) != (cost.PreferredCount == 0))
                return false;

            if (cost.PreferredItem != 0)
            {
                using var available = Prepare(
                    "SELECT COALESCE(SUM(item_count),0) FROM character_items " +
                    "WHERE character_id=?1 AND item_key=?2 AND item_space=0 AND slot_index>=3 " +
                    "AND item_count>0 AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER));");
                if (!available.IsValid)
                    return false;
                available.BindInt64(1, characterId);
                available.BindInt64(2, cost.PreferredItem);
                if (!available.StepRow())
                    return false;
                bool preferred = available.ColInt64(0) >= cost.PreferredCount;
                if (!available.StepDone())
                    return false;

                if (preferred)
                {
                    cost.Item = cost.PreferredItem;
                    cost.Count = cost.PreferredCount;
                    cost.Consume = cost.PreferredConsume;
                }
            }

            totals.TryGetValue(cost.Item, out var currentTotal);
            if (cost.Consume)
                currentTotal.ConsumeCount += cost.Count;
            else
                currentTotal.RequiredHold = Math.Max(currentTotal.RequiredHold, cost.Count);

            if (currentTotal.ConsumeCount > uint.MaxValue)
                return false;
            totals[cost.Item] = currentTotal;
        }

        bool unlimited = false;
        if (usesFatigue && !LoadUnlimitedFatigueActiveLocked(characterId, out unlimited))
            return false;

        var updates = new List<CharacterItem>();
        var allUpdates = new List<CharacterItem>();
        foreach (var kv in totals)
        {
            updates.Clear();
            uint itemId = kv.Key;
            uint count = (uint)kv.Value.ConsumeCount;
            uint required = Math.Max(count, kv.Value.RequiredHold);

            ulong totalHeld = 0;
            {
                using var query = Prepare(
                    "SELECT slot_index,item_count,durability,enhance_type,enhance_value,sealed,item_attr,expires_at,creature_uid,enchant_card FROM character_items " +
                    "WHERE character_id=?1 AND item_key=?2 AND item_space=0 AND slot_index>=3 " +
                    "AND item_count>0 AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER)) ORDER BY slot_index;");
                if (!query.IsValid)
                    return false;

                query.BindInt64(1, characterId);
                query.BindInt64(2, itemId);

                int status;
                while ((status = query.Step()) == raw.SQLITE_ROW)
                {
                    var item = new CharacterItem
                    {
                        ItemKey = itemId,
                        SlotIndex = query.ColUInt(0),
                        ItemCount = query.ColUInt(1),
                        Durability = query.ColUInt(2),
                        EnhanceType = query.ColUInt(3),
                        EnhanceValue = query.ColUInt(4),
                        Sealed = query.ColInt(5) != 0,
                        ItemAttr = query.ColByte(6),
                        ExpiresAt = query.ColInt64(7),
                        CreatureUid = query.ColUInt(8),
                        EnchantCard = query.ColUInt(9),
                    };
                    totalHeld += item.ItemCount;
                    updates.Add(item);
                }

                if (status != raw.SQLITE_DONE || totalHeld < required)
                    return false;
            }

            if (count != 0)
            {
                uint rest = count;
                int modified = 0;
                foreach (CharacterItem item in updates)
                {
                    if (rest == 0)
                        break;

                    uint take = Math.Min(rest, item.ItemCount);
                    item.ItemCount -= take;
                    rest -= take;

                    using var change = Prepare(item.ItemCount != 0
                        ? "UPDATE character_items SET item_count=?3 WHERE character_id=?1 AND item_space=0 AND slot_index=?2;"
                        : "DELETE FROM character_items WHERE character_id=?1 AND item_space=0 AND slot_index=?2;");
                    if (!change.IsValid)
                        return false;

                    change.BindInt64(1, characterId);
                    change.BindInt64(2, item.SlotIndex);
                    if (item.ItemCount != 0)
                        change.BindInt64(3, item.ItemCount);
                    else
                        item.ItemKey = uint.MaxValue;

                    if (!change.StepDone() || Changes() != 1)
                        return false;

                    modified++;
                }

                for (int i = 0; i < modified; i++)
                    allUpdates.Add(updates[i]);
            }
        }

        ushort nextUsed;
        ushort nextMax;
        using (var fatigue = Prepare(
            "UPDATE characters SET used_fatigue=used_fatigue+?2 " +
            "WHERE character_id=?1 AND (?2=0 OR used_fatigue<max_fatigue) RETURNING used_fatigue,max_fatigue;"))
        {
            if (!fatigue.IsValid)
                return false;
            fatigue.BindInt64(1, characterId);
            fatigue.BindInt(2, usesFatigue && !unlimited ? 1 : 0);
            if (!fatigue.StepRow())
                return false;
            nextUsed = fatigue.ColUShort(0);
            nextMax = fatigue.ColUShort(1);
            if (!fatigue.StepDone())
                return false;
        }

        if (!AdvanceCumulativeFatigueLocked(characterId, usesFatigue ? 1u : 0u, unlimited))
            return false;

        using (var remainingRead = Prepare("SELECT used_fatigue FROM characters WHERE character_id=?1;"))
        {
            if (!remainingRead.IsValid)
                return false;
            remainingRead.BindInt64(1, characterId);
            if (!remainingRead.StepRow())
                return false;
            nextUsed = remainingRead.ColUShort(0);
            if (!remainingRead.StepDone())
                return false;
        }

        if (usesFatigue && !unlimited && !RecordMentorContributionLocked(characterId, 0, 1, mentorHint))
            return false;
        if (!RecordGuildFatigueLocked(characterId, usesFatigue ? 1u : 0u, true))
            return false;

        used = nextUsed;
        maximum = nextMax;
        remaining = nextMax > nextUsed ? (ushort)(nextMax - nextUsed) : (ushort)0;
        previousUsed = (ushort)(nextUsed - ((usesFatigue && !unlimited) ? 1 : 0));
        changed.AddRange(allUpdates);
        return true;
    }

    public bool CompareExchangeStamina(
        long accountId,
        long characterId,
        byte expectedValue,
        long expectedTime,
        byte value,
        long updatedAt)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 ||
                value > 100 || expectedValue > 100 ||
                expectedTime < 0 || updatedAt < expectedTime)
            {
                return false;
            }

            using var statement = Prepare(
                "UPDATE characters SET stamina=?5,stamina_updated_at=?6,updated_at=CURRENT_TIMESTAMP " +
                "WHERE account_id=?1 AND character_id=?2 AND stamina=?3 AND stamina_updated_at=?4;");
            if (!statement.IsValid)
                return false;

            statement.BindInt64(1, accountId);
            statement.BindInt64(2, characterId);
            statement.BindInt(3, expectedValue);
            statement.BindInt64(4, expectedTime);
            statement.BindInt(5, value);
            statement.BindInt64(6, updatedAt);
            return statement.StepDone() && Changes() == 1;
        }
    }

    public bool BuyStaminaRecovery(
        long accountId,
        CharacterRecord expected,
        uint cost,
        long now,
        out uint balance)
    {
        balance = 0;
        if (expected is null)
            return false;

        lock (_mutex)
        {
            if (_db is null || expected.Stamina >= 100 || expected.Gold < cost || now < expected.StaminaUpdatedAt)
                return false;

            using var update = Prepare(
                "UPDATE characters SET gold=gold-?1,stamina=100,stamina_updated_at=?2,updated_at=CURRENT_TIMESTAMP " +
                "WHERE account_id=?3 AND character_id=?4 AND stamina=?5 AND stamina_updated_at=?6 AND gold=?7 AND level=?8;");
            if (!update.IsValid)
                return false;

            update.BindInt64(1, cost);
            update.BindInt64(2, now);
            update.BindInt64(3, accountId);
            update.BindInt64(4, expected.CharacterId);
            update.BindInt(5, expected.Stamina);
            update.BindInt64(6, expected.StaminaUpdatedAt);
            update.BindInt64(7, expected.Gold);
            update.BindInt(8, expected.Level);

            if (!update.StepDone() || Changes() != 1)
                return false;

            balance = expected.Gold - cost;
            return true;
        }
    }

    public bool SetEmotion(long accountId, long characterId, ushort emotion)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || emotion > short.MaxValue)
                return false;

            using var statement = Prepare(
                "UPDATE characters SET emotion=?3,updated_at=CURRENT_TIMESTAMP " +
                "WHERE account_id=?1 AND character_id=?2;");
            if (!statement.IsValid)
                return false;

            statement.BindInt64(1, accountId);
            statement.BindInt64(2, characterId);
            statement.BindInt(3, emotion);
            return statement.StepDone() && Changes() == 1;
        }
    }

    /// <summary>
    /// id=2 最大疲劳值活动（自定义模拟）：把全部角色的疲劳上限调平为 基准（156；黑钻特权角色 188）+ 活动加成，
    /// 已有消耗不变（剩余疲劳随上限增加），上限回落时把已消耗钳制到新上限。黑钻调平（ReconcileBlackDiamond）同样带该加成。
    /// </summary>
    public bool ApplyMaxFatigueBonus(ushort bonus)
    {
        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;
            using (var update = Prepare(
                "UPDATE characters SET " +
                "used_fatigue=MIN(used_fatigue,(CASE WHEN EXISTS(SELECT 1 FROM character_premium_effects e " +
                "WHERE e.character_id=characters.character_id AND e.service_id=256 AND e.active=1) THEN 188+?1 ELSE 156+?1 END)), " +
                "max_fatigue=(CASE WHEN EXISTS(SELECT 1 FROM character_premium_effects e " +
                "WHERE e.character_id=characters.character_id AND e.service_id=256 AND e.active=1) THEN 188+?1 ELSE 156+?1 END) " +
                "WHERE max_fatigue<>(CASE WHEN EXISTS(SELECT 1 FROM character_premium_effects e " +
                "WHERE e.character_id=characters.character_id AND e.service_id=256 AND e.active=1) THEN 188+?1 ELSE 156+?1 END) " +
                "OR used_fatigue>(CASE WHEN EXISTS(SELECT 1 FROM character_premium_effects e " +
                "WHERE e.character_id=characters.character_id AND e.service_id=256 AND e.active=1) THEN 188+?1 ELSE 156+?1 END);"))
            {
                if (!update.IsValid)
                    return false;
                update.BindInt(1, bonus);
                if (!update.StepDone())
                    return false;
            }
            return tx.Commit();
        }
    }

    /// <summary>
    /// s175：105度深渊召唤活动入场金币 —— 对本次进入深渊的每个成员各扣 amount 金币（单事务，任一成员余额不足则整体回滚）。
    /// 与「管家免门票模式」无关：免门票只免深渊邀请函（[item condition]），不免这笔金币。
    /// </summary>
    public bool ChargeHellSummonGold(IReadOnlyList<long> characterIds, uint amount)
    {
        if (characterIds is null || characterIds.Count == 0 || characterIds.Count > 4 || amount == 0 || amount > int.MaxValue)
            return false;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            foreach (long characterId in characterIds)
            {
                if (characterId <= 0)
                    return false;

                using var update = Prepare(
                    "UPDATE characters SET gold=gold-?2,updated_at=CURRENT_TIMESTAMP " +
                    "WHERE character_id=?1 AND gold>=?2 AND gold<=2147483647;");
                if (!update.IsValid)
                    return false;

                update.BindInt64(1, characterId);
                update.BindInt64(2, amount);
                if (!update.StepDone() || Changes() != 1)
                    return false;
            }

            return tx.Commit();
        }
    }
}
