using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task AcceptNextEpicAsync(Stream stream, GameSession s, uint finished)
    {
        var row = s.Selected;
        if (row==null || s.Account!=row.AccountId) return;
        uint next = QuestCatalog.NextEpic(row,finished);
        if (next==0 || !BladeSongRestrictions.CanAcceptQuest(row,next,BladeSongEventEnded())) return;
        var updated = _store.AcceptSuccessor(row,next);
        if (updated==null)
        {
            _log.Write($"DIAG epic-next-conflict char={row.Id} finished={finished} next={next}");
            return;
        }
        ApplyTicketRow(s,updated);
        // Publish the successor before FINISH_QUEST. The caller sends active
        // quests after the acknowledgement, including this persisted quest.
        await SendAsync(stream,s,0,21,Packets.QuestList(updated.Level,QuestCatalog.Available(updated)),"epic-before-finish21");
        _log.Write($"DIAG epic-auto-accepted char={row.Id} finished={finished} next={next}");
    }

    private async Task<uint> GrantQuestRewardsAsync(Stream stream, GameSession s, uint questId, ushort selection, bool skipItems = false)
    {
        if (s.Selected == null || s.Account == null) return 0u;
        var (exp, gold, items) = QuestRewards.Resolve(s.Selected, questId, selection);
        if (skipItems) items.Clear();
        if (exp == 0 && gold == 0 && items.Count == 0) return 0u;

        if (items.Count > 0 || gold > 0)
        {
            var before = CharStore.GetInventory(s.Selected);
            var safeItems = items.Where(i => !CharStore.IsTalisman(i.Item)).ToList();
            var lootRow = _store.GrantDungeonLoot(s.Selected, $"quest:{questId}", safeItems, checked((int)gold));
            if (lootRow == null && gold > 0)
            {
                lootRow = _store.GrantDungeonLoot(s.Selected, $"quest-gold:{questId}", new List<(long, long)>(), checked((int)gold));
            }
            if (lootRow != null)
            {
                ApplyTicketRow(s, lootRow);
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
            await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)newLv, totalExp, (ushort)AvailableSp(s, newLv)), "quest-reward-exp37");
            if (newLv != oldLv)
            {
                _log.Write($"DIAG quest-reward-levelup id={s.Selected.Id} quest={questId} level={oldLv}->{newLv} totalExp={totalExp}");
            }
        }
        int nextEpicMin = QuestCatalog.NextBlockedEpicMinLevel(s.Selected);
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
                await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)newLv, totalExp, (ushort)AvailableSp(s, newLv)), "quest-reward-topup37");
                _log.Write($"DIAG quest-epic-topup id={s.Selected.Id} quest={questId} level={oldLv}->{newLv} bonus={bonus} totalExp={totalExp}");
            }
        }

        _log.Write($"DIAG quest-reward id={s.Selected.Id} quest={questId} exp={grantedExp} gold={gold} items={items.Count}");
        return grantedExp;
    }
}

public sealed partial class CharStore
{
    internal CharRow? AcceptSuccessor(CharRow expected,uint next)
    {
        var active=GetAcceptedQuests(expected);
        if(active.Contains(next) || GetCompletedQuests(expected).Contains(next))return null;
        active.Add(next);
        return CommitCharacterState(expected,WithAcceptedQuests(expected.StateJson,active));
    }
}
