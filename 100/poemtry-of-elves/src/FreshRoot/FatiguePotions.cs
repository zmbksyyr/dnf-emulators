using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 抗疲劳秘药使用成功后的客户端投影：单包 op36 疲劳值。
    private async Task ProjectFatiguePotionAsync(Stream stream, GameSession s, long itemId)
    {
        if (CharStore.FatiguePotionAmount(itemId) > 0)
            await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "use-fatigue36");
    }
}

public sealed partial class CharStore
{
    // 商城抗疲劳秘药。活动药的每日限用规则不同，单独处理。
    internal static int FatiguePotionAmount(long itemId) => itemId switch
    {
        490706432 => 10,
        490706433 => 30,
        490025830 => 30, // 成长加速作战 抗疲劳秘药 (30点)
        490709073 or 490709305 or 490007909 => 50,
        490709304 => 30,
        _ => 0
    };

    // 扣减 + 加疲劳，同一事务提交；超出上限或已满返回 null 由调用方回失败 ACK。
    internal CharRow? UseFatiguePotion(CharRow row, int slot, long itemId)
    {
        var inv = GetInventory(row);
        int i = inv.FindIndex(x => x.Slot == slot && x.ItemId == itemId && x.Count > 0);
        if (i < 0) return null;
        var item = inv[i];
        inv.RemoveAt(i);
        if (item.Count > 1) inv.Add((slot, itemId, item.Count - 1));
        string state = WithInventory(row.StateJson, inv);
        int amount = FatiguePotionAmount(itemId);
        int fatigue = GetFatigue(row);
        // PVF 要求当前疲劳严格低于 146 / 126 / 106，且不能超出角色上限。
        if (fatigue + amount >= 156 || fatigue + amount > GetFatigueLimit(row)) return null;
        if(itemId is 490709304 or 490709305){
            var st=GetSeason(row.AccountId);st.Reset(DateTimeOffset.UtcNow);
            if(!st.Take($"d/pass21/potion/{row.Id}/{itemId}"))return null;
            return CommitSeasonState(row,st,row with{StateJson=WithFatigue(state,fatigue+amount)},0);
        }
        return CommitCharacterState(row, WithFatigue(state, fatigue + amount));
    }
}