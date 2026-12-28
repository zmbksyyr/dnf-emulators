using System.Runtime.CompilerServices;
using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 组队掉落掷骰入包、组队金币分账、过图扣疲劳及 PVP 结算持久化分片
/// （对应 C++ data/party_reward_store.cpp 与 data/pvp_store.cpp）。
/// </summary>
public sealed partial class CharacterStore
{
    // ---------------- data/party_reward_store.cpp ----------------

    /// <summary>
    /// 探测 4 名队员背包容量，对可容纳队员执行轮流顺位与武器偏好掷骰并将掉落物存入获胜者背包。
    /// </summary>
    public StoreItemResult StorePartyDrop(PartyLootRequest request, out PartyLootResult result)
    {
        result = new PartyLootResult();
        return StorePartyDropCore(request, result);
    }

    /// <summary>
    /// 组队掉落入包重载（填充调用方提供的 <see cref="PartyLootResult"/> 实例）。
    /// </summary>
    public StoreItemResult StorePartyDrop(PartyLootRequest request, PartyLootResult result)
    {
        if (result is null)
            return StoreItemResult.Invalid;

        Array.Clear(result.Dice);
        result.Winner = byte.MaxValue;
        result.NextOrdinal = 0;
        result.Slot = 0;
        result.StoredRows.Clear();
        return StorePartyDropCore(request, result);
    }

    private StoreItemResult StorePartyDropCore(PartyLootRequest request, PartyLootResult targetResult)
    {
        lock (_mutex)
        {
            if (_db is null || request is null || !request.Definition.Valid ||
                request.Characters is null || request.Characters.Length < 4 ||
                request.WeaponPreference is null || request.WeaponPreference.Length < 4)
            {
                return StoreItemResult.DatabaseError;
            }

            using var partySp = Savepoint("party_loot");
            if (!partySp.Ok)
                return StoreItemResult.DatabaseError;

            ItemDefinition rule = request.Definition;
            bool quick = PartyLootRules.IsQuickConsumableSlotRule(rule);

            StoreItemResult InsertForMember(long characterId, List<CharacterItem> storedOut)
            {
                CharacterItem item = request.Item.Clone();
                item.Space = rule.Space;
                return StoreItemSplitLocked(
                    characterId,
                    item,
                    rule.Begin,
                    rule.End,
                    rule.Stackable,
                    rule.StackLimit,
                    storedOut,
                    quick ? 3u : 1u,
                    quick ? 8u : 0u);
            }

            Span<bool> eligible = stackalloc bool[4];
            int count = 0;
            for (int i = 0; i < 4; i++)
            {
                long memberId = request.Characters[i];
                if (memberId == 0)
                    continue;

                using var capSp = Savepoint("loot_capacity");
                if (!capSp.Ok)
                    return StoreItemResult.DatabaseError;

                var probeRows = new List<CharacterItem>();
                StoreItemResult status = InsertForMember(memberId, probeRows);
                capSp.Rollback();

                if (status != StoreItemResult.Ok && status != StoreItemResult.Full)
                    return status;

                eligible[i] = status == StoreItemResult.Ok;
                if (eligible[i])
                    count++;
            }

            if (count == 0)
                return StoreItemResult.Full;

            StoreItemResult rollStatus = PartyLootRules.RollPartyWinner(request, eligible, out PartyLootResult pending);
            if (rollStatus != StoreItemResult.Ok)
                return rollStatus;

            if (pending.Winner >= 4)
                return StoreItemResult.Invalid;

            var winnerRows = new List<CharacterItem>();
            StoreItemResult commitStatus = InsertForMember(request.Characters[pending.Winner], winnerRows);
            if (commitStatus != StoreItemResult.Ok || winnerRows.Count == 0)
                return commitStatus != StoreItemResult.Ok ? commitStatus : StoreItemResult.DatabaseError;

            pending.Slot = winnerRows[0].SlotIndex;
            if (!partySp.Release())
                return StoreItemResult.DatabaseError;

            pending.Dice.AsSpan().CopyTo(targetResult.Dice);
            targetResult.Winner = pending.Winner;
            targetResult.NextOrdinal = pending.NextOrdinal;
            targetResult.Slot = pending.Slot;
            targetResult.StoredRows.Clear();
            targetResult.StoredRows.AddRange(winnerRows);
            return StoreItemResult.Ok;
        }
    }

    /// <summary>
    /// 原子发放组队拾取金币并记录在线师父贡献度。
    /// </summary>
    [OverloadResolutionPriority(1)]
    public bool AddPartyGold(ReadOnlySpan<long> members, ReadOnlySpan<uint> amounts)
    {
        if (members.Length != 4 || amounts.Length != 4)
            return false;

        Span<MentorOnlineHint> mentorHints = stackalloc MentorOnlineHint[4];
        for (int i = 0; i < 4; i++)
        {
            if (members[i] > 0)
                mentorHints[i] = ProbeMentorOnlineUnlocked(members[i]);
        }

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var sp = Savepoint("party_gold");
            if (!sp.Ok)
                return false;

            for (int i = 0; i < 4; i++)
            {
                if (members[i] == 0)
                    continue;

                using var update = Prepare("UPDATE characters SET gold=gold+?2 WHERE character_id=?1 AND gold+?2<=2147483647;");
                if (!update.IsValid)
                    return false;

                update.BindInt64(1, members[i]);
                update.BindInt64(2, amounts[i]);
                if (!update.StepDone() || Changes() != 1)
                    return false;
            }

            for (int i = 0; i < 4; i++)
            {
                if (members[i] != 0 && !RecordMentorContributionLocked(members[i], amounts[i], 0, mentorHints[i]))
                    return false;
            }

            return sp.Release();
        }
    }

    /// <summary>
    /// 原子发放组队拾取金币（列表重载）。
    /// </summary>
    public bool AddPartyGold(IReadOnlyList<long> members, IReadOnlyList<uint> amounts)
    {
        if (members is null || amounts is null || members.Count != 4 || amounts.Count != 4)
            return false;

        Span<long> m = [members[0], members[1], members[2], members[3]];
        Span<uint> a = [amounts[0], amounts[1], amounts[2], amounts[3]];
        return AddPartyGold(m, a);
    }

    /// <summary>
    /// 组队进入新房间扣除疲劳值（兼容无限疲劳活动、燃烧疲劳返还、师徒与公会疲劳统计）。
    /// </summary>
    [OverloadResolutionPriority(1)]
    public bool ChargePartyRoom(ReadOnlySpan<long> members)
    {
        if (members.Length != 4)
            return false;

        Span<MentorOnlineHint> mentorHints = stackalloc MentorOnlineHint[4];
        for (int i = 0; i < 4; i++)
        {
            if (members[i] > 0)
                mentorHints[i] = ProbeMentorOnlineUnlocked(members[i]);
        }

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var sp = Savepoint("party_room");
            if (!sp.Ok)
                return false;

            if (!ReadUnlimitedFatigueEventCore(out bool unlimited))
                return false;

            for (int i = 0; i < 4; i++)
            {
                long character = members[i];
                if (character == 0)
                    continue;

                using var update = Prepare("UPDATE characters SET used_fatigue=MIN(used_fatigue+?2,max_fatigue) WHERE character_id=?1;");
                if (!update.IsValid)
                    return false;

                update.BindInt64(1, character);
                update.BindInt(2, unlimited ? 0 : 1);
                if (!update.StepDone() || Changes() != 1)
                    return false;

                if (!AdvanceCumulativeFatigueLocked(character, 1, unlimited))
                    return false;
            }

            for (int i = 0; i < 4; i++)
            {
                if (members[i] != 0 && !unlimited && !RecordMentorContributionLocked(members[i], 0, 1, mentorHints[i]))
                    return false;
            }

            for (int i = 0; i < 4; i++)
            {
                if (members[i] != 0 && !RecordGuildFatigueLocked(members[i], 1, false))
                    return false;
            }

            return sp.Release();
        }
    }

    /// <summary>
    /// 组队进入新房间扣除疲劳值（列表重载）。
    /// </summary>
    public bool ChargePartyRoom(IReadOnlyList<long> members)
    {
        if (members is null || members.Count != 4)
            return false;

        Span<long> m = [members[0], members[1], members[2], members[3]];
        return ChargePartyRoom(m);
    }

    // ---------------- data/pvp_store.cpp ----------------
    // 注：AddVictoryPoints 已由 Data/Character/CharacterStore.Experience.cs 分片承载，避免重复定义。

    /// <summary>
    /// 原子提交整场决斗对局所有参战角色的 PVP 经验、段位、胜负平场次与胜点（带乐观并发校验）。
    /// </summary>
    public bool CommitPvpResults(IReadOnlyList<PvpSettlement> results)
    {
        lock (_mutex)
        {
            if (_db is null || results is null || results.Count == 0 || results.Count > 8)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            var unique = new HashSet<long>();
            foreach (PvpSettlement result in results)
            {
                if (result is null ||
                    result.AccountId <= 0 ||
                    result.CharacterId <= 0 ||
                    result.Grade > 34 ||
                    result.ExpectedGrade > 34 ||
                    result.Outcome > 2 ||
                    result.VictoryPoints > int.MaxValue ||
                    !unique.Add(result.CharacterId))
                {
                    return false;
                }

                using var update = Prepare(
                    "UPDATE characters SET pvp_exp=pvp_exp+?3,pvp_grade=?4," +
                    "pvp_wins=pvp_wins+?5,pvp_losses=pvp_losses+?6,pvp_draws=pvp_draws+?7,win_points=win_points+?8 " +
                    "WHERE account_id=?1 AND character_id=?2 AND pvp_exp=?9 AND pvp_grade=?10 " +
                    "AND pvp_exp+?3 BETWEEN 0 AND 2147483647 AND win_points<=2147483647-?8 " +
                    "AND pvp_wins<=2147483647-?5 AND pvp_losses<=2147483647-?6 AND pvp_draws<=2147483647-?7;");
                if (!update.IsValid)
                    return false;

                update.BindInt64(1, result.AccountId);
                update.BindInt64(2, result.CharacterId);
                update.BindInt(3, result.ExperienceDelta);
                update.BindInt(4, result.Grade);
                update.BindInt(5, result.Outcome == 1 ? 1 : 0);
                update.BindInt(6, result.Outcome == 2 ? 1 : 0);
                update.BindInt(7, result.Outcome == 0 ? 1 : 0);
                update.BindInt64(8, result.VictoryPoints);
                update.BindInt64(9, result.ExpectedExperience);
                update.BindInt(10, result.ExpectedGrade);

                if (!update.StepDone() || Changes() != 1)
                    return false;
            }

            return tx.Commit();
        }
    }
}
