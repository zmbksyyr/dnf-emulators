using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 商城功能道具的使用效果（op507 action 193/58 和 op44 共用）：
//   490016725 DPL专属Lv100成长胶囊 → 角色直升 100 级（已下架，逻辑保留兼容背包存货）
//   490710140 宇尤的黄金成长胶囊（升级支援礼包内） → 角色直升 95 级
//   490021624 100级超级任务完成券 → 完成全部可接的主线/成就/剧情/使命/子任务
// 跨界石（10304349）不走 op44，见 CharStore.AccountCargoItems.cs 的账号金库存放流程。
public sealed partial class GameServer
{
    private const long GrowthCapsuleItem = 490016725;
    private const long GoldenGrowthCapsuleItem = 490710140;
    private const long QuestClearTicketItem = 490021624;

    private static bool IsUtilityItem(long itemId) =>
        itemId == GrowthCapsuleItem || itemId == GoldenGrowthCapsuleItem || itemId == QuestClearTicketItem
        || CharStore.FatiguePotionAmount(itemId) > 0;

    // 胶囊类道具的目标等级；非胶囊返回 0。
    private static int CapsuleTargetLevel(long itemId) =>
        itemId == GrowthCapsuleItem ? 100 : itemId == GoldenGrowthCapsuleItem ? 95 : 0;

    private async Task ProjectUtilityAsync(Stream stream, GameSession s, long itemId, List<uint> completed)
    {
        if (CharStore.FatiguePotionAmount(itemId) > 0)
        {
            await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "use-fatigue36");
            return;
        }
        int target = CapsuleTargetLevel(itemId);
        if (target > 0)
        {
            ulong exp = CharStore.GetExp(s.Selected);
            await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)target, exp, (ushort)AvailableSp(s, target), (ushort)AvailableTp(s)), "use-capsule-exp37");
            // 等级真正被客户端"装上去"靠的是 op2 的 Mode0(637)/Mode1(549)，op37 只更新经验条数值。
            // 110 的 LocalExperienceItemModule 同样按 37 -> 2 Mode0 -> 2 Mode1 -> 19 -> 任务投影 的顺序推，
            // 少这两包客户端就不刷新角色面板、不播升级表现，必须重选角色才更新。
            await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), "use-capsule-state2");
            await SendAsync(stream, s, 0, 2, TownUserInfo549For(s), "use-capsule-state2-details");
            await SendAsync(stream, s, 0, 19, Packets.SkillInfoTown(AvailableSp(s, target), SkillList(s), CharStore.AvailableTp(s.Selected)), "use-capsule-skills19");
            await SendAsync(stream, s, 0, 21, Packets.QuestList(target, QuestCatalog.Available(s.Selected)), "use-capsule-questlist21");
            await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "use-capsule-active561");
            return;
        }
        var reconciled = _store.ReconcileCompletionTickets(s.Selected);
        if (reconciled != null) ApplyTicketRow(s, reconciled);
        await ProjectCompletionTicketsAsync(stream, s, completed);
    }
}

public sealed partial class CharStore
{
    // 商城抗疲劳秘药。活动药的每日限用规则不同，单独处理。
    internal static int FatiguePotionAmount(long itemId) => itemId switch
    {
        490706432 => 10,
        490706433 => 30,
        490709073 => 50,
        _ => 0
    };

    // Commit consumption and progression together. Reject stale snapshots before the ACK.
    internal CharRow? UseUtility(CharRow row, int slot, long itemId, int target, out List<uint> completed)
    {
        completed = new();
        var inv = GetInventory(row);
        int i = inv.FindIndex(x => x.Slot == slot && x.ItemId == itemId && x.Count > 0);
        if (i < 0) return null;
        var item = inv[i];
        inv.RemoveAt(i);
        if (item.Count > 1) inv.Add((slot,itemId,item.Count-1));
        string state = WithInventory(row.StateJson,inv);
        int amount = FatiguePotionAmount(itemId);
        if (amount > 0)
        {
            int fatigue = GetFatigue(row);
            // PVF 要求当前疲劳严格低于 146 / 126 / 106，且不能超出角色上限。
            if (fatigue + amount >= 156 || fatigue + amount > GetFatigueLimit(row)) return null;
            return CommitCharacterState(row, WithFatigue(state, fatigue + amount));
        }
        if (target > 0)
        {
            if (row.Level >= target) return null;
            state = WithExpAndLevel(state,TotalExpForLevel(target),target);
            return CommitCharacterState(row,state,level:target);
        }
        completed = QuestCatalog.UtilityCompletable(row);
        if (completed.Count == 0) return null;
        var accepted = GetAcceptedQuests(row).Except(completed).ToList();
        var done = GetCompletedQuests(row).Union(completed).ToList();
        state = WithCompletedQuests(WithAcceptedQuests(state,accepted),done);
        return CommitCharacterState(row,state);
    }
}
