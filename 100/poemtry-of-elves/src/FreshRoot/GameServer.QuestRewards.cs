using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task OfferNextEpicAsync(Stream stream, GameSession s, uint finished)
    {
        var row = s.Selected;
        if (row==null || s.Account!=row.AccountId) return;
        uint next = QuestCatalog.NextEpic(row,finished);
        if (next==0 || !BladeSongRestrictions.CanAcceptQuest(row,next,BladeSongEventEnded())) return;
        // Offer the next quest before the finish acknowledgement. Only C31 accepts it.
        await SendAsync(stream,s,0,21,Packets.QuestList(row.Level,QuestCatalog.GuidanceOffers(row)),"epic-offer21");
        _log.Write($"DIAG epic-offer char={row.Id} finished={finished} next={next}");
    }

    // Preflight before the objective is retired. Some quests already reserve and
    // deliver their item in the objective transaction itself.
    private static long[] BladeStoryGear(uint questId) => questId switch
    {
        12450=>[101010438,10403,12403,14403,16403,18403],
        12456=>[101010440,10407,12407,14407,16407,18407],
        12457=>[20008,24007,22006],
        12461=>[101010373,100060157,100110146,100160110,100210132,100260138],
        _=>[]
    };

    private static bool CanDeliverQuestReward(CharRow row, uint id, ushort choice)
    {
        var (_,gold,items)=QuestRewards.Resolve(row,id,choice);
        if(items.Count==0 && id is >=12450 and <=12461 && IsBladeSongChar(row))
            items.AddRange(BladeStoryGear(id).Select(item=>(item,1L)));
        if(!QuestSeries.Catalog.ContainsKey(id) && ClassQuestRules.Stage(id)==0 &&
           id is not (>=8884 and <=8886 or >=8891 and <=8893 or 8895 or 8896 or 9758 or 9759) &&
           !items.Any(x=>CharStore.IsPetGrant(x.Item) || DungeonRewards.IsDropGear(x.Item)))return true;
        if(id is 3473 or 676 or 677 or 2711 or 12483 or 8893 or 9758 or 9759)items.Clear();
        if(items.Count==0 && gold==0)return true;
        return CharStore.PlanDungeonLoot(row,$"quest:{QuestSeries.Receipt(id)}",items,checked((int)gold))!=null;
    }

    private async Task<uint> GrantQuestRewardsAsync(Stream stream, GameSession s, uint questId, ushort selection, bool skipItems = false)
    {
        if (s.Selected == null || s.Account == null) return 0u;
        var (exp, gold, items) = QuestRewards.Resolve(s.Selected, questId, selection);
        // Apply only to the table reward, before any level catch-up replaces it.
        if (exp > 0 && s.Selected.Level < 100 && PremiumActive(s, PremiumContracts.GrowthType, DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            exp = QuestGrowth.BoostExperience(exp);
        // These class-specific acts are missing from the general reward table.
        if(questId is >=12450 and <=12461 && IsBladeSongChar(s.Selected))
        {
            if(items.Count==0)items.AddRange(BladeStoryGear(questId).Select(id=>(id,1L)));
            int target=BladeSongRestrictions.QuestEntries.FirstOrDefault(q=>q.Id==questId+1)?.Min??17;
            if(s.Selected.Level<target)
            {
                var needed=CharStore.TotalExpForLevel(target);
                var actual=CharStore.GetExp(s.Selected);
                if(needed>actual)exp=(uint)Math.Min(uint.MaxValue,needed-actual);
            }
        }
        if (skipItems) items.Clear();
        if (exp == 0 && gold == 0 && items.Count == 0) return 0u;

        if (items.Count > 0 || gold > 0)
        {
            var before = CharStore.GetInventory(s.Selected);
            var safeItems = items.Where(i => !CharStore.IsTalisman(i.Item)).ToList();
            var lootRow = _store.GrantDungeonLoot(s.Selected, $"quest:{QuestSeries.Receipt(questId)}", safeItems, checked((int)gold));
            if (lootRow == null && gold > 0 && !QuestSeries.Catalog.ContainsKey(questId))
            {
                lootRow = _store.GrantDungeonLoot(s.Selected, $"quest-gold:{QuestSeries.Receipt(questId)}", new List<(long, long)>(), checked((int)gold));
            }
            if (lootRow != null)
            {
                ApplyTicketRow(s, lootRow);
                if(safeItems.Any(i=>CharStore.IsPetGrant(i.Item)))await SendPetsAsync(stream,s);
                var afterInv = CharStore.GetInventory(lootRow);
                foreach (var changed in afterInv.Where(i => !before.Contains(i)))
                {
                    await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(changed.Slot, changed.ItemId, changed.Count, CharStore.GetUnsealed(lootRow), CharStore.GetDurability(lootRow)), "quest-reward14");
                }
                if (gold > 0)
                {
                    await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)CharStore.GetGold(lootRow)), "quest-reward-gold14");
                }
            }
        }

        uint grantedExp = 0u;
        if (exp > 0 && s.Selected.Level < 100)
        {
            int oldLv = s.Selected.Level;
            var (newLv, totalExp) = _store.AddExp(s.Account, s.Selected.Id, exp);
            var refreshed = _store.ListCharacters(s.Account).FirstOrDefault(c => c.Id == s.Selected.Id);
            if (refreshed != null) ApplyTicketRow(s, refreshed);
            grantedExp = exp;
            await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)newLv, totalExp, (ushort)AvailableSp(s, newLv), (ushort)AvailableTp(s)), "quest-reward-exp37");
            if (newLv != oldLv)
            {
                _log.Write($"DIAG quest-reward-levelup id={s.Selected.Id} quest={questId} level={oldLv}->{newLv} totalExp={totalExp}");
            }
        }
        int nextEpicMin = QuestSeries.Catalog.ContainsKey(questId) || BladeSongRestrictions.IsRestricted(s.Selected)?0:QuestCatalog.NextBlockedEpicMinLevel(s.Selected);
        if (nextEpicMin > s.Selected.Level)
        {
            ulong needExp = CharStore.TotalExpForLevel(nextEpicMin);
            ulong curExp = CharStore.GetExp(s.Selected);
            if (needExp > curExp)
            {
                ulong bonus = needExp - curExp;
                int oldLv = s.Selected.Level;
                var (newLv, totalExp) = _store.AddExp(s.Account, s.Selected.Id, bonus);
                var refreshed = _store.ListCharacters(s.Account).FirstOrDefault(c => c.Id == s.Selected.Id);
                if (refreshed != null) ApplyTicketRow(s, refreshed);
                grantedExp = (uint)Math.Min(uint.MaxValue, (ulong)grantedExp + bonus);
                await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)newLv, totalExp, (ushort)AvailableSp(s, newLv), (ushort)AvailableTp(s)), "quest-reward-topup37");
                _log.Write($"DIAG quest-epic-topup id={s.Selected.Id} quest={questId} level={oldLv}->{newLv} bonus={bonus} totalExp={totalExp}");
            }
        }

        _log.Write($"DIAG quest-reward id={s.Selected.Id} quest={questId} exp={grantedExp} gold={gold} items={items.Count}");
        return grantedExp;
    }
}
