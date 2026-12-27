using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    // Skill management is also available in the free-duel lobby; combat rounds remain excluded.
    private static bool CanManageSkills(GameSession s) => s.Phase is "Town" or "DuelLobby";

    private async Task HandleSkillResetAsync(Stream stream,GameSession s,byte[] body) {
        if(!IsDuelChannel(s)&&s.Selected!=null&&s.Account!=null&&s.Selected.AccountId==s.Account){var fixedRow=_store.NormalizeSkillQuestDiscount(s.Selected);if(fixedRow!=null){s.Selected=fixedRow;int fixIndex=s.Roster.FindIndex(c=>c.Id==fixedRow.Id);if(fixIndex>=0)s.Roster[fixIndex]=fixedRow;}}
        bool valid=s.Selected!=null&&s.Account==s.Selected.AccountId&&CanManageSkills(s)&&body.Length==2&&body[0]<=1&&body[1]<=1;
        bool duel=IsDuelChannel(s);var updated=valid?(duel?_store.ResetDuelLearnedSkills(s.Account!,s.Selected!):_store.ResetLearnedSkills(s.Selected!)):null;
        if(updated!=null)ApplyTicketRow(s,updated);
        if(s.Selected!=null)await SendAsync(stream,s,0,19,SkillInfoFor(s,true,AvailableSp(s,s.Selected.Level),AvailableTp(s)),"skill483-snapshot19");
        await SendAsync(stream,s,1,483,updated!=null?new byte[]{1,body[0],body[1]}:Packets.BuySkillFail(19),"skill483-reset");
        _log.Write($"DIAG skill483 reset id={s.Selected?.Id} accepted={updated!=null} request={Convert.ToHexString(body)} sp={(s.Selected==null?0:AvailableSp(s,s.Selected.Level))}");
    }
    private async Task HandleSkillTrainingAsync(Stream stream,GameSession s,byte[] body) {
        async Task Fail(string why){_log.Write("DIAG skill29 rejected "+why);await SendAsync(stream,s,1,29,Packets.BuySkillFail(217),"skill29-fail");}
        if(s.Selected==null||s.Account==null||s.Selected.AccountId!=s.Account||(!CanManageSkills(s)&&s.Phase!="Dungeon")||body.Length<7){await Fail("context/body");return;}
        var fixedRow=IsDuelChannel(s)?null:_store.NormalizeSkillQuestDiscount(s.Selected);
        if(fixedRow!=null){s.Selected=fixedRow;int fixIndex=s.Roster.FindIndex(c=>c.Id==fixedRow.Id);if(fixIndex>=0)s.Roster[fixIndex]=fixedRow;}
        var row=s.Selected;int tree=body[0],count=body[1];
        if((tree!=0&&tree!=1&&tree!=255)||count<1||(body.Length!=3+4*count&&body.Length!=7+4*count)){await Fail("tree/length");return;}
        if(!IsDuelChannel(s)&&CharStore.IsSkillTreeExpanded(row)&&tree!=CharStore.GetActiveSkillTree(row)){await Fail("tree/stale");return;}
        int mode=body[2+4*count];if(mode!=0&&mode!=1&&mode!=3){await Fail("mode");return;}
        bool duel=IsDuelChannel(s);int nonDuelLearningLevel=duel?0:_store.SkillLearningLevel(row,DateTimeOffset.UtcNow.ToUnixTimeSeconds());var skills=duel?CharStore.GetDuelSkills(row):CharStore.GetSkills(row);var planned=new Dictionary<int,(int Level,int Slot)>(skills);
        bool autoAllocation=mode==1&&body.Length==7+4*count;
        var changed=new List<(int Slot,int Skill,int Level)>();var used=skills.Values.Select(v=>v.Slot).ToHashSet();
        long spDelta=0;int tpDelta=0;var seen=new HashSet<int>();
        bool includesPurchase = false;
        byte grow = CharStore.GetGrowType(row);
        int formOverride = duel ? DuelSkillRules.FormOverrideSkill(row.Job, grow) : 0;
        var floors=SkillBranches.Initial(grow,row.Level,row.Job,duel).ToDictionary(v=>v[0],v=>v[1]);
        if (!duel) foreach (var floor in AwakeningFreeSkills.Floors(row, nonDuelLearningLevel)) floors[floor.Key] = Math.Max(floors.GetValueOrDefault(floor.Key), floor.Value);
        var legacyFreeRanks = duel ? CharStore.DuelLegacyFreeRanks(row, skills) : null;
        var autoAwakeningPassives = new Dictionary<int, int>();
        if (duel && autoAllocation)
        {
            foreach (int stage in new[] { 2, 3 })
            {
                int slot = stage == 2 ? 110 : 111;
                foreach (var awakening in DuelSkillRules.AwakeningPassives(row.Job, grow, stage))
                {
                    int skillId = awakening[0];
                    if (row.Level >= awakening[2]) autoAwakeningPassives.TryAdd(skillId, slot);
                }
            }
        }
        var removedLegacyFreeRanks = autoAwakeningPassives.Keys.ToHashSet();
        int? learningLevel = duel ? DuelSkillRules.LearningLevel : nonDuelLearningLevel;
        bool questDiscount = CharStore.GetCompletedQuests(row).Contains(SkillQuestDiscounts.QuestId);
        for(int i=0;i<count;i++) {
            int at=2+4*i,id=body[at]|body[at+1]<<8,refund=body[at+2],n=body[at+3];
            if(!seen.Add(id)||refund>1||n==0){await Fail("skill/direction");return;}
            if (formOverride != 0 && id == formOverride)
            {
                if (autoAllocation) continue;
                await Fail("pve-only skill in duel");
                return;
            }
            if (duel && autoAllocation && autoAwakeningPassives.ContainsKey(id)) continue;
            var def=SkillBranches.Get(row.Job,id,grow);
            if(def==null){await Fail("skill/direction");return;}
            skills.TryGetValue(id,out var old);int target=old.Level+(refund==1?-n:n);
            int floor=floors.TryGetValue(id,out var minimum)?minimum:0;
            if (target < floor) { await Fail($"rank bounds skill={id} target={target} floor={floor}"); return; }
            if (refund == 0)
            {
                learningLevel ??= row.Level + (_store.PremiumExpirations(row.AccountId).GetValueOrDefault((byte)27) > DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? 5 : 0);
                int cap = SkillCatalog.Cap(def, learningLevel.Value);
                if (target > cap) { await Fail($"rank bounds skill={id} target={target} cap={cap} level={learningLevel} grow={grow} tp={def.UsesTp}"); return; }
                includesPurchase = true;
            }
            int firstPaidRank = Math.Min(target, old.Level) + 1;
            if (legacyFreeRanks?.Contains(id) == true) firstPaidRank = Math.Max(2, firstPaidRank);
            long cost = 0;
            for (int rank = firstPaidRank; rank <= Math.Max(target, old.Level); rank++)
                cost += SkillQuestDiscounts.Cost(row.Job, id, def, rank, questDiscount);
            if(refund==1)cost=-cost;
            if(def.UsesTp)tpDelta+=checked((int)cost);else spDelta+=cost;
            int slot=skills.ContainsKey(id)?old.Slot:SkillCatalog.AllocateSlot(used,def.Active);used.Add(slot);
            if(target==0)planned.Remove(id);else planned[id]=(target,slot);
            changed.Add((slot,id,target));
        }
        if (duel && autoAllocation && autoAwakeningPassives.Count > 0)
        {
            var primaryBySlot = autoAwakeningPassives.GroupBy(pair => pair.Value)
                .ToDictionary(group => group.Key, group => group.First().Key);
            foreach (var pair in primaryBySlot.OrderBy(pair => pair.Key))
            {
                int slot = pair.Key;
                int primarySkillId = pair.Value;
                int? occupantId = planned.Where(skill => skill.Value.Slot == slot).Select(skill => (int?)skill.Key).FirstOrDefault();
                if (occupantId.HasValue && occupantId.Value != primarySkillId)
                {
                    var occupant = planned[occupantId.Value];
                    used.Remove(slot);
                    var occupantDef = SkillBranches.Get(row.Job, occupantId.Value, grow);
                    int movedSlot = SkillCatalog.AllocateSlot(used, occupantDef?.Active ?? false);
                    used.Add(movedSlot);
                    planned[occupantId.Value] = (occupant.Level, movedSlot);
                    changed.Add((movedSlot, occupantId.Value, occupant.Level));
                }
                used.Add(slot);
            }
            foreach (var pair in autoAwakeningPassives.OrderBy(pair => pair.Value).ThenBy(pair => pair.Key))
            {
                int skillId = pair.Key;
                int targetSlot = primaryBySlot[pair.Value] == skillId
                    ? pair.Value
                    : (planned.TryGetValue(skillId, out var existing) && existing.Slot is >= 102 and <= 254 && existing.Slot != 110 && existing.Slot != 111
                        ? existing.Slot
                        : SkillCatalog.AllocateSlot(used, active: false));
                used.Add(targetSlot);
                planned[skillId] = (0, targetSlot);
                changed.Add((targetSlot, skillId, 0));
            }
        }
        foreach(var pair in planned) {
            var d=SkillBranches.Get(row.Job,pair.Key,grow);if(d==null)continue;
            for(int i=0;i+1<d.Prereq.Length;i+=2)if(!planned.TryGetValue(d.Prereq[i],out var pre)||pre.Level<d.Prereq[i+1]) {
                // Validate new ranks and dependents of refunded skills; tolerate unrelated legacy grants.
                if(seen.Contains(pair.Key)||seen.Contains(d.Prereq[i])){await Fail("prerequisite");return;}
            }
        }
        long spentBefore = duel ? CharStore.GetDuelSpSpent(row) : CharStore.GetSpSpent(row);
        long spent = spentBefore + spDelta;
        long spLimit = duel ? DuelSkillRules.SpBudget : CharStore.TotalSpForLevel(row.Level);
        // Preserve the existing auto-allocation allowance in ordinary channels.
        long autoAllocationAllowance = !duel && autoAllocation ? 600 : 0;
        bool refundOnly = duel && spentBefore > spLimit && !includesPurchase && changed.Count > 0 && spDelta <= 0;
        int availableTp = duel ? CharStore.AvailableDuelTp(row) : CharStore.AvailableTp(row);
        if (spent < 0 || (spent > spLimit + autoAllocationAllowance && !refundOnly) || tpDelta > availableTp)
        {
            await Fail($"points sp={spent}/{spLimit} autoAllowance={autoAllocationAllowance} tpDelta={tpDelta}/{availableTp}");
            return;
        }
        if (autoAllocationAllowance > 0 && spent > spLimit)
            _log.Write($"DIAG skill29 auto-allocation quest-SP allowance id={row.Id} used={spent-spLimit}");
        var updated=duel?_store.SetDuelSkillsAndSpSpent(s.Account,row,planned,spent, removeLegacyFreeRanks: autoAllocation ? removedLegacyFreeRanks : null):_store.SetSkillsAndSpSpent(s.Account,row.Id,planned,spent);if(updated==null){await Fail("persist");return;}
        s.Selected=updated;int index=s.Roster.FindIndex(c=>c.Id==row.Id);if(index>=0)s.Roster[index]=updated;
        if(duel && autoAllocation)s.PracticeAuto=updated.Id;
        int sp=AvailableSp(s,updated.Level),tp=AvailableTp(s);
        await SendAsync(stream,s,1,29,Packets.BuySkillAck(tree,sp,tp,changed,mode),"skill29-ack");
        await SendAsync(stream,s,0,19,SkillInfoFor(s,true,sp,tp),"skill29-sync");
    }
}

