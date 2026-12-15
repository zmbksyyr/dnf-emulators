using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 商城功能道具的使用效果（客户端 op44 使用消耗品时触发）：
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
        itemId == GrowthCapsuleItem || itemId == GoldenGrowthCapsuleItem || itemId == QuestClearTicketItem;

    // 胶囊类道具的目标等级；非胶囊返回 0。
    private static int CapsuleTargetLevel(long itemId) =>
        itemId == GrowthCapsuleItem ? 100 : itemId == GoldenGrowthCapsuleItem ? 95 : 0;

    // 使用前的校验：不满足条件时返回 false 并已向客户端发送失败包（道具不消耗）。
    private async Task<bool> UtilityItemPrecheckAsync(Stream stream, GameSession s, long itemId)
    {
        int target = CapsuleTargetLevel(itemId);
        if (target == 0) return true;
        if (s.Selected == null || s.Selected.Level >= target)
        {
            _log.Write($"DIAG use-capsule-reject id={s.Selected?.Id} item={itemId} level={s.Selected?.Level} target={target}");
            await SendAsync(stream, s, 1, 44, Packets.Fail(20), "use-capsule-maxlevel44");
            return false;
        }
        return true;
    }

    // 道具已扣除并回包后，应用效果并把状态投影到客户端。
    private async Task ApplyUtilityItemEffectAsync(Stream stream, GameSession s, long itemId)
    {
        if (s.Selected == null || s.Account == null) return;
        int target = CapsuleTargetLevel(itemId);
        if (target > 0)
        {
            int oldLevel = s.Selected.Level;
            var leveled = _store.SetLevel(s.Account, s.Selected.Id, target);
            if (leveled == null)
            {
                _log.Write($"DIAG use-capsule id={s.Selected.Id} item={itemId} level={oldLevel} result=setlevel-failed");
                return;
            }
            ApplyTicketRow(s, leveled);
            ulong exp = CharStore.GetExp(s.Selected);
            await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)target, exp, (ushort)AvailableSp(s, target)), "use-capsule-exp37");
            // 等级真正被客户端"装上去"靠的是 op2 的 Mode0(637)/Mode1(549)，op37 只更新经验条数值。
            // 110 的 LocalExperienceItemModule 同样按 37 -> 2 Mode0 -> 2 Mode1 -> 19 -> 任务投影 的顺序推，
            // 少这两包客户端就不刷新角色面板、不播升级表现，必须重选角色才更新。
            await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), "use-capsule-state2");
            await SendAsync(stream, s, 0, 2, TownUserInfo549For(s), "use-capsule-state2-details");
            await SendAsync(stream, s, 0, 19, Packets.SkillInfoTown(AvailableSp(s, target), SkillList(s), CharStore.AvailableTp(s.Selected)), "use-capsule-skills19");
            await SendAsync(stream, s, 0, 21, Packets.QuestList(target, QuestCatalog.Available(s.Selected)), "use-capsule-questlist21");
            await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "use-capsule-active561");
            _log.Write($"DIAG use-capsule id={s.Selected.Id} item={itemId} level={oldLevel}->{target} totalExp={exp}");
            return;
        }
        if (itemId == QuestClearTicketItem)
        {
            var targets = QuestCatalog.UtilityCompletable(s.Selected);
            if (targets.Count == 0)
            {
                _log.Write($"DIAG use-questticket id={s.Selected.Id} result=nothing-to-complete");
                return;
            }
            var done = _store.CompleteQuests(s.Account, s.Selected.Id, targets);
            if (done.Row == null)
            {
                _log.Write($"DIAG use-questticket id={s.Selected.Id} result=complete-failed");
                return;
            }
            ApplyTicketRow(s, done.Row);
            // 觉醒/转职票券随任务完成一起对账，再按已有流程把完成状态投影给客户端。
            var reconciled = _store.ReconcileCompletionTickets(s.Selected);
            if (reconciled != null) ApplyTicketRow(s, reconciled);
            await ProjectCompletionTicketsAsync(stream, s, done.Completed);
            _log.Write($"DIAG use-questticket id={s.Selected.Id} completed={done.Completed.Count} already={done.AlreadyCompleted.Count}");
        }
    }
}