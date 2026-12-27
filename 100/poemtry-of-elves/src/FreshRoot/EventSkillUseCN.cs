using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class EventSkillUseCN
{
    internal static bool ConsumesCube(int job,int skill) =>
        job>=0 && job<CubeSkills.Length && Array.BinarySearch(CubeSkills[job],skill)>=0;

    internal static int AwakeningMission(int job,byte grow,int id)
    {
        int stage=grow>>4, branch=grow&15;
        if (stage<2 || id<=0) return 0;
        var profile=AwakeningProfiles.Get(job,branch,stage);
        if (profile?.Selectable is {Length:>=2} && profile.Selectable[1]==id) return 13;
        // The Creator's two child actions are separate from the selector skills.
        if (job==10 && id==262) return 13;
        if (stage!=3 || AwakeningProfiles.Maximum(job,branch,stage,id) is not >0) return 0;
        var def=SkillBranches.Get(job,id,grow);
        if (def is not {RequiredLevel:100}) return 0;
        // Mortal Gospel has no [type] and Catastrophe is an affiliated skill.
        return def.Active || job==4 && id==299 || job==10 && id==411 ? 22 : 0;
    }
}


public sealed partial class CharStore
{
    internal CharRow PaySkillCubes(CharRow row,List<(uint Reason,int Slot,long TemplateId,long Count)> payments)
    {
        if(payments.Any(p=>p.Reason!=2 || p.Count is <=0 or >15 ||
            !AllowedBagPosition(row,p.TemplateId,p.Slot) && FixedCubeSlot(p.TemplateId)!=p.Slot) ||
            PrepareBagRemoval(row,payments,out var items) is not {} root ||
            WriteReceivedItems(row,root.ToJsonString(),items) is not {} state)return null;
        return CommitCharacterState(row,state);
    }
    internal CharRow AdvanceSkillTitles(CharRow row,bool awakening,int paid)
    {
        var root=JsonNode.Parse(row.StateJson).AsObject();
        var active=GetAcceptedQuests(row);
        var done=GetCompletedQuests(row);
        bool Credit(uint id,int amount,int goal)
        {
            if(amount<=0 || !active.Contains(id) || done.Contains(id))return false;
            int left=(int)TitleAchievements.Remaining(row,id);
            if(left<=0)return false;
            root["skill_title_"+id]=goal-left+Math.Min(amount,left);
            return true;
        }
        bool changed=Credit(6532,paid,10000);
        if(awakening)changed|=Credit(6597,1,500);
        return changed ? CommitCharacterState(row,root.ToJsonString()) : null;
    }
}

public sealed partial class GameServer
{
    private bool LiveSkillRoom(GameSession s)=>CurrentPlayer(s) && s.Phase=="Dungeon" &&
        s.DungeonId!=0 && s.MapId!=0 && !s.PlayerDead && !s.SettlementStarted &&
        !s.SettlementPublished && !IsDuelChannel(s) && s.Expedition?.Expired!=true;

    private async Task<bool> SkillCostAsync(Stream stream,GameSession s,byte[] body)
    {
        if(!TryParseDeleteItem(body,out int container,out var rows,out _) || container!=0 ||
            !rows.Any(v=>v.Reason==2 && v.TemplateId==3037))return false;
        var entry=rows.First(p=>p.TemplateId==3037 && p.Reason==2);
        long tick=Environment.TickCount64;
        var before=s.Selected;
        if(entry.Slot!=CharStore.FixedCubeSlot(3037) || !LiveSkillRoom(s) ||
            EpicReplay(s,18,s.EpicSequence) || (s.EpicSequence==null && s.PaidSkillCubes is {} last &&
            last.Character==before.Id && tick-last.Tick<500 && last.Count==entry.Count) ||
            _store.PaySkillCubes(before,rows) is not {} after)
        {
            await SendAsync(stream,s,1,18,BuildDeleteItemFail(0),"skill-cost-invalid");
            return true;
        }
        RememberEpic(s,18,s.EpicSequence);
        ApplyTicketRow(s,after);
        s.PaidSkillCubes=(after.Id,s.DungeonId,s.MapId,s.DungeonEnteredAt.UtcTicks,tick,(int)entry.Count);
        await SendAsync(stream,s,1,18,BuildDeleteItemOk(0,rows.Select(p=>((ushort)p.Slot,(uint)p.Count,p.Reason)).ToList()),"skill-cost");
        await SendCraftChangesAsync(stream,s,before);
        return true;
    }
    private async Task SkillTitleCastAsync(Stream stream,GameSession s,byte[] body)
    {
        if(!LiveSkillRoom(s) || EpicReplay(s,38,s.EpicSequence))return;
        RememberEpic(s,38,s.EpicSequence);
        var receipt=s.PaidSkillCubes;
        s.PaidSkillCubes=null;
        if(body.Length<15 || (body.Length-15)%161!=0)return;
        int id=BitConverter.ToUInt16(body,1);
        var row=s.Selected;
        if(id<=0 || !CharStore.GetSkills(row).TryGetValue(id,out var skill) || skill.Level<=0)return;
        long now=Environment.TickCount64;
        if(s.LastSkillCast is {} previous && previous.Character==row.Id && now-previous.Tick<500 &&
            previous.Body.AsSpan().SequenceEqual(body))return;
        s.LastSkillCast=(row.Id,now,(byte[])body.Clone());
        byte grow=CharStore.GetGrowType(row);
        bool awakening=EventSkillUseCN.AwakeningMission(row.Job,grow,id)!=0 ||
            grow>>4>=1 && AwakeningProfiles.Get(row.Job,grow&15,grow>>4)?.Selectable is [var first,..] && first==id;
        int paid=receipt is {} fee && fee.Character==row.Id && fee.Dungeon==s.DungeonId &&
            fee.Map==s.MapId && fee.Enter==s.DungeonEnteredAt.UtcTicks && now-fee.Tick is >=0 and <5000 &&
            EventSkillUseCN.PaidCost(row.Job,id,fee.Count) ? fee.Count : 0;
        if(paid==0 && (!awakening || EventSkillUseCN.ConsumesCube(row.Job,id)))return;
        if(_store.AdvanceSkillTitles(row,awakening,paid) is {} saved)
        {
            ApplyTicketRow(s,saved);
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,saved),"skill-title561");
        }
    }
}
