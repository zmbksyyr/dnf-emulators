using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 成长加速作战 (368) 活动功能性道具的使用：本客户端使用道具走 op507，
    // 任务完成券/觉醒券已由 HandleUseTicketAsync 按 action 130/119/122 接管；
    // 这里按物品 ID 接管其余使用类道具（无论客户端附带什么 action 值）：
    //   490025819 物品栏扩展券     → 背包 +8 格（每角色最多 3 次）
    //   110       银质金库升级工具 → 个人金库扩到 40 格（stage 2）
    //   490025879 升级券(Lv50~99)  → 等级 +1（上限 99）
    // 成功：op507 ACK 8B → op14（该格剩余数）→ 对应投影（扩展 op66 / 升级 op37+op2+op19+任务）
    private async Task<bool> TryHandleGrowthBoosterUse507Async(Stream stream, GameSession s, ushort slot, uint action, CharRow row, (int Slot, long ItemId, long Count) item)
    {
        long id = item.ItemId;
        if (id is not (490025819 or 110 or 490025879)) return false;
        if (!CurrentPlayer(s) || s.Phase != "Town" || row.AccountId != s.Account)
        {
            await SendTicket507FailAsync(stream, s, slot, action);
            return true;
        }
        CharRow? saved;
        string what;
        if (id == 490025819)
        {
            int stage = CharStore.GetExpansionStage(row);
            saved = _store.UseInventoryExpansionTicket(row, slot, id);
            what = "expand-inventory";
            if (saved != null)
                await SendAsync(stream, s, 0, 66, Packets.InventoryExpanded66((ushort)((stage + 1) * 8)), "use507-expansion66");
        }
        else if (id == 110)
        {
            saved = _store.UseSilverCargoTool(row, slot, id);
            what = "silver-cargo";
            if (saved != null)
                await SendAsync(stream, s, 0, 66, Packets.CargoExpanded66(CharStore.GetCargoCapacity(saved)), "use507-cargo66");
        }
        else
        {
            saved = _store.UseLevelUpTicket(row, slot, id);
            what = "level-up-ticket";
        }
        if (saved == null)
        {
            await SendTicket507FailAsync(stream, s, slot, action);
            return true;
        }
        ApplyTicketRow(s, saved);
        var ack = new byte[8];
        ack[0] = 1;
        BitConverter.GetBytes(slot).CopyTo(ack, 1);
        BitConverter.GetBytes(action).CopyTo(ack, 4);
        await SendAsync(stream, s, 1, 507, ack, "ack-use507-" + what);
        long remaining = CharStore.GetInventory(saved).Where(i => i.Slot == slot).Sum(i => i.Count);
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, remaining > 0 ? id : uint.MaxValue, remaining), "use507-" + what + "-item14");
        if (id == 490025879) await ProjectLevelUpTicketAsync(stream, s);
        _log.Write($"DIAG use507-{what} id={s.Selected!.Id} slot={slot} item={id} level={saved.Level} remaining={remaining}");
        return true;
    }

    // 升级券改等级后的客户端投影：与成长胶囊相同顺序
    // op37 经验 → op2 Mode0 → Mode1 → op19 技能 → 任务列表 21/561，缺 op2 客户端不刷新等级。
    private async Task ProjectLevelUpTicketAsync(Stream stream, GameSession s)
    {
        if (s.Selected == null) return;
        var autoRow = _store.RestoreAutomaticAwakening(s.Selected, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (autoRow != null && !ReferenceEquals(autoRow, s.Selected)) ApplyTicketRow(s, autoRow);
        int level = s.Selected.Level;
        await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)level, CharStore.GetExp(s.Selected), (ushort)AvailableSp(s, level), (ushort)AvailableTp(s)), "use507-level-exp37");
        await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), "use507-level-state2");
        await SendSelfActorAsync(stream, s, TownUserInfo549For(s), "use507-level-details2");
        await SendAsync(stream, s, 0, 19, SkillInfoFor(s, true, AvailableSp(s, level), CharStore.AvailableTp(s.Selected)), "use507-level-skills19");
        await SendAsync(stream, s, 0, 21, Packets.QuestList(level, QuestCatalog.GuidanceOffers(s.Selected)), "use507-level-questlist21");
        await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "use507-level-active561");
    }
}
