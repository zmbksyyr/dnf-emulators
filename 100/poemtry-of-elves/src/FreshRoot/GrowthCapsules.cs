using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public static class GrowthCapsules
{
    public const long GoldenLv95 = 490710140; // 宇尤的黄金成长胶囊（升级支援礼包内）

    public static bool IsCapsule(long itemId) => itemId == GoldenLv95;

    // 目标等级；非胶囊返回 0。
    public static int TargetLevel(long itemId) => itemId == GoldenLv95 ? 95 : 0;
}

public sealed partial class GameServer
{
    // 使用成功后的客户端投影：op37 经验条 → op2 Mode0/Mode1 → op19 技能 → 任务投影。
    // 等级真正被客户端"装上去"靠的是 op2 的 Mode0(637)/Mode1(549)，op37 只更新经验条数值。
    // 110 的 LocalExperienceItemModule 同样按此顺序推，缺 op2 客户端要重选角色才刷新。
    private async Task ProjectGrowthCapsuleAsync(Stream stream, GameSession s, long itemId)
    {
        int target = GrowthCapsules.TargetLevel(itemId);
        var autoRow = _store.RestoreAutomaticAwakening(s.Selected, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (autoRow != null && !ReferenceEquals(autoRow, s.Selected)) ApplyTicketRow(s, autoRow);
        ulong exp = CharStore.GetExp(s.Selected);
        await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)target, exp, (ushort)AvailableSp(s, target), (ushort)AvailableTp(s)), "use-capsule-exp37");
        await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), "use-capsule-state2");
        await SendSelfActorAsync(stream, s, TownUserInfo549For(s), "use-capsule-state2-details");
        await SendAsync(stream, s, 0, 19, SkillInfoFor(s, true, AvailableSp(s, target), CharStore.AvailableTp(s.Selected)), "use-capsule-skills19");
        await SendAsync(stream, s, 0, 21, Packets.QuestList(target, QuestCatalog.Available(s.Selected)), "use-capsule-questlist21");
        await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "use-capsule-active561");
    }
}

public sealed partial class CharStore
{
    // 胶囊扣减 + 等级提升，同一事务提交；过期快照返回 null 由调用方回失败 ACK。
    internal CharRow? UseGrowthCapsule(CharRow row, int slot, long itemId, int target)
    {
        var inv = GetInventory(row);
        int i = inv.FindIndex(x => x.Slot == slot && x.ItemId == itemId && x.Count > 0);
        if (i < 0) return null;
        var item = inv[i];
        inv.RemoveAt(i);
        if (item.Count > 1) inv.Add((slot,itemId,item.Count-1));
        string state = WithInventory(row.StateJson,inv);
        if (target <= 0 || row.Level >= target) return null;
        state = WithExpAndLevel(state,TotalExpForLevel(target),target);
        return CommitCharacterState(row,state,level:target);
    }
}
