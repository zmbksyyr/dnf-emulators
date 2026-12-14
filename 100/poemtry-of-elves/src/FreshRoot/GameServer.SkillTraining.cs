using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    private async Task HandleSkillResetAsync(Stream stream,GameSession s,byte[] body) {
        bool valid=s.Selected!=null&&s.Account==s.Selected.AccountId&&s.Phase=="Town"&&body.Length==2&&body[0]<=1&&body[1]<=1;
        var updated=valid?_store.ResetLearnedSkills(s.Selected):null;
        if(updated!=null)ApplyTicketRow(s,updated);
        if(s.Selected!=null)await SendAsync(stream,s,0,19,Packets.SkillInfoTown(AvailableSp(s,s.Selected.Level),SkillList(s),CharStore.AvailableTp(s.Selected)),"skill483-snapshot19");
        await SendAsync(stream,s,1,483,updated!=null?new byte[]{1,body[0],body[1]}:Packets.BuySkillFail(19),"skill483-reset");
        _log.Write($"DIAG skill483 reset id={s.Selected?.Id} accepted={updated!=null} request={Convert.ToHexString(body)} sp={(s.Selected==null?0:CharStore.AvailableSp(s.Selected))}");
    }
    private async Task HandleSkillTrainingAsync(Stream stream,GameSession s,byte[] body) {
        async Task Fail(string why){_log.Write("DIAG skill29 rejected "+why);await SendAsync(stream,s,1,29,Packets.BuySkillFail(217),"skill29-fail");}
        if(s.Selected==null||s.Account==null||s.Selected.AccountId!=s.Account||s.Phase is not ("Town" or "Dungeon")||body.Length<7){await Fail("context/body");return;}
        var row=s.Selected;int tree=body[0],count=body[1];
        if((tree!=0&&tree!=1&&tree!=255)||count<1||(body.Length!=3+4*count&&body.Length!=7+4*count)){await Fail("tree/length");return;}
        int mode=body[2+4*count];if(mode!=0&&mode!=1&&mode!=3){await Fail("mode");return;}
        var skills=CharStore.GetSkills(row);var planned=new Dictionary<int,(int Level,int Slot)>(skills);
        var changed=new List<(int Slot,int Skill,int Level)>();var used=skills.Values.Select(v=>v.Slot).ToHashSet();
        long spDelta=0;int tpDelta=0;var seen=new HashSet<int>();
        var floors=SkillBranches.Initial(CharStore.GetGrowType(row),row.Level,row.Job).ToDictionary(v=>v[0],v=>v[1]);
        for(int i=0;i<count;i++) {
            int at=2+4*i,id=body[at]|body[at+1]<<8,refund=body[at+2],n=body[at+3];
            var def=SkillBranches.Get(row.Job,id,CharStore.GetGrowType(row));
            if(!seen.Add(id)||refund>1||n==0||def==null){await Fail("skill/direction");return;}
            skills.TryGetValue(id,out var old);int target=old.Level+(refund==1?-n:n);
            int floor=floors.TryGetValue(id,out var minimum)?minimum:0;
            if(target<floor||target<0||(refund==0&&target>SkillCatalog.Cap(def,row.Level+(_store.PremiumExpirations(row.AccountId).GetValueOrDefault((byte)27)>DateTimeOffset.UtcNow.ToUnixTimeSeconds()?5:0)))){await Fail("rank bounds");return;}
            long cost=0;for(int r=Math.Min(target,old.Level)+1;r<=Math.Max(target,old.Level);r++)cost+=SkillCatalog.Cost(def,r);
            if(refund==1)cost=-cost;
            if(def.UsesTp)tpDelta+=checked((int)cost);else spDelta+=cost;
            int slot=skills.ContainsKey(id)?old.Slot:SkillCatalog.AllocateSlot(used,def.Active);used.Add(slot);
            if(target==0)planned.Remove(id);else planned[id]=(target,slot);
            changed.Add((slot,id,target));
        }
        foreach(var pair in planned) {
            var d=SkillBranches.Get(row.Job,pair.Key,CharStore.GetGrowType(row));if(d==null)continue;
            for(int i=0;i+1<d.Prereq.Length;i+=2)if(!planned.TryGetValue(d.Prereq[i],out var pre)||pre.Level<d.Prereq[i+1]) {
                // Validate new ranks and dependents of refunded skills; tolerate unrelated legacy grants.
                if(seen.Contains(pair.Key)||seen.Contains(d.Prereq[i])){await Fail("prerequisite");return;}
            }
        }
        long spent=CharStore.GetSpSpent(row)+spDelta;
        if(spent<0||spent>CharStore.TotalSpForLevel(row.Level)||tpDelta>CharStore.AvailableTp(row)){await Fail("points");return;}
        var updated=_store.SetSkillsAndSpSpent(s.Account,row.Id,planned,spent);if(updated==null){await Fail("persist");return;}
        s.Selected=updated;int index=s.Roster.FindIndex(c=>c.Id==row.Id);if(index>=0)s.Roster[index]=updated;
        int sp=(int)CharStore.AvailableSp(updated),tp=CharStore.AvailableTp(updated);
        await SendAsync(stream,s,1,29,Packets.BuySkillAck(tree,sp,tp,changed,mode),"skill29-ack");
        await SendAsync(stream,s,0,19,Packets.SkillInfoTown(sp,SkillList(s),tp),"skill29-sync");
    }
}

