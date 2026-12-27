using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.IO;
namespace FreshRoot;

public sealed partial class CharStore
{
    private const string SkillSwitchKey="skill_switch";
    public sealed record SwitchRow(int EquipSlot,int List,int Slot,long Item);

    // Buff强化（S100 SkillSwitchInventoryV1）：只记「哪个装备槽绑了哪件物品」，不做移动。
    // 原生是把物品打上 skill_switch_instance_v1 标记再按实例回查，这里按 list+slot 回查，
    // 物品被挪走或换掉时该行自动失效（Project 会过滤掉）。
    public static (ushort Skill,List<SwitchRow> Rows) ProjectSkillSwitch(CharRow? row)
    {
        if(row==null)return (0,new List<SwitchRow>());
        ushort skill=0;var stored=new List<SwitchRow>();
        try
        {
            var node=JsonNode.Parse(row.StateJson)?.AsObject()[SkillSwitchKey] as JsonObject;
            if(node==null)return (0,new List<SwitchRow>());
            skill=node["skill"]?.GetValue<ushort>()??0;
            if(node["slots"] is JsonObject slots)
                foreach(var (key,value) in slots)
                {
                    if(value is not JsonObject e)continue;
                    if(!int.TryParse(key,out var equipSlot))continue;
                    stored.Add(new SwitchRow(equipSlot,e["list"]?.GetValue<int>()??-1,e["slot"]?.GetValue<int>()??-1,e["item"]?.GetValue<long>()??0));
                }
        }
        catch(System.Text.Json.JsonException){}
        var rows=new List<SwitchRow>();
        foreach(var r in stored.OrderBy(r=>r.EquipSlot))
        {
            long now=ResolveSwitchItem(row,r.List,r.Slot);
            if(now>0&&now==r.Item)rows.Add(r);
        }
        return (skill,rows);
    }

    private static long ResolveSwitchItem(CharRow row,int list,int slot)
    {
        switch(list)
        {
            case 0:
            {
                var i=GetInventory(row).FirstOrDefault(x=>x.Slot==slot);
                return i.ItemId;
            }
            case 1:
            {
                var i=GetAvatarInventory(row).FirstOrDefault(x=>x.Slot==slot);
                return i.ItemId;
            }
            case 3:
            {
                if(slot==26) return PetInventory.Read(row).FirstOrDefault(p=>p.Slot==1000)?.Item ?? 0;
                if(slot is >=0 and <=10) return GetWornAvatars(row).FirstOrDefault(a=>a.Slot==slot).ItemId;
                int equipSlot=InternalSlotForActorSlot(slot);
                return GetEquipment(row).FirstOrDefault(e=>e.EquipSlot==equipSlot).ItemId;
            }
            case 7:
                return PetInventory.Read(row).FirstOrDefault(p=>p.Slot==slot)?.Item ?? 0;
            default:
                return 0;
        }
    }

    private static string WithSkillSwitch(string state,ushort skill,IEnumerable<SwitchRow> rows)
    {
        var json=JsonNode.Parse(state)!.AsObject();
        var slots=new JsonObject();
        foreach(var r in rows.OrderBy(r=>r.EquipSlot))
            slots[r.EquipSlot.ToString()]=new JsonObject{["list"]=r.List,["slot"]=r.Slot,["item"]=r.Item};
        json[SkillSwitchKey]=new JsonObject{["skill"]=skill,["slots"]=slots};
        return json.ToJsonString();
    }

    // V34 etc/skilllevelupgroup.etc 第 17 组，按职业索引。组内顺序不是转职顺序。
    // 只有当前转职能用且已学习的候选恰好一个时，才可代选。
    private static ushort SingleLearnedSwitchBuff(CharRow row,Dictionary<int,(int Level,int Slot)> skills)
    {
        ReadOnlySpan<ushort> candidates=row.Job switch
        {
            0 => [38,18,40,52,290], 1 => [30,37,38,50], 2 => [60,62,46,261,365],
            3 => [29,81,41,306,335], 4 => [45,258,35,47,48,131], 5 => [60,46,62,261],
            6 => [235,50,85,101], 7 => [36,37,43,50], 8 => [28,31,119,75,98],
            9 => [262], 10 => [267], 11 => [14,76,32,84,281], 12 => [41,80,114,137],
            13 => [11,56,72,94], 14 => [14,44,57,82], 15 => [46,24,62,88],
            _ => []
        };
        byte grow=GetGrowType(row);
        ushort found=0;
        foreach(ushort id in candidates)
        {
            if(!skills.TryGetValue(id,out var learned) || learned.Level<=0 ||
                SkillBranches.Get(row.Job,id,grow) is not {GrowMax0:>0})continue;
            if(found!=0)return 0;
            found=id;
        }
        return found;
    }

    // 1421 (SKILL_SWITCH_INVENTORY)：U16 技能 / U8 装备槽 / U8 来源 list / U16 来源槽。
    // 技能选择 = (38,49,0xFFFF)；取消 = (<38,49,0xFFFF)。
    public CharRow? ApplySkillSwitch(CharRow expected,ushort skill,int equipSlot,int list,int slot,out string reason)
    {
        reason="";
        var (currentSkill,currentRows)=ProjectSkillSwitch(expected);
        bool remove=list==49 && slot==ushort.MaxValue;
        var skills=GetSkills(expected);
        if(skill!=0 && (!skills.TryGetValue(skill,out var learned) || learned.Level<=0))
        {
            reason="skill is not learned";
            return null;
        }
        ushort nextSkill=equipSlot==38 || skill!=0 ? skill : currentSkill;
        var rows=currentRows.Where(r=>r.EquipSlot!=equipSlot).ToList();
        if(equipSlot==38 && remove)
            return CommitCharacterState(expected,WithSkillSwitch(expected.StateJson,nextSkill,rows));
        if(equipSlot is <0 or >=38){reason=$"equipment slot {equipSlot}";return null;}
        if(remove)
            return CommitCharacterState(expected,WithSkillSwitch(expected.StateJson,nextSkill,rows));
        // 客户端可以先点装备，直接发 skill=0 的登记包。仅在新增登记时补选，
        // 不在进城、恢复、移除或明确清空时补选。装备校验完成后再一起保存。
        if(nextSkill==0) nextSkill=SingleLearnedSwitchBuff(expected,skills);
        if(nextSkill==0 || (skill!=0 && nextSkill!=currentSkill) ||
            !skills.TryGetValue(nextSkill,out var selected) || selected.Level<=0)
        { reason="select a learned skill first"; return null; }
        if(slot<0||slot>=ushort.MaxValue||list<0){reason=$"source {list}:{slot}";return null;}
        long item=ResolveSwitchItem(expected,list,slot);
        if(item<=0){reason=$"no item at {list}:{slot}";return null;}
        bool compatible = equipSlot switch
        {
            >= 12 and <= 23 or 25 =>
                (list==3 && slot==equipSlot || list==0 && slot is >=3 and <=64 &&
                    GetInventory(expected).Any(x=>x.Slot==slot && x.Count==1)) &&
                WornSlotForEquipment(item)==InternalSlotForActorSlot(equipSlot),
            >=0 and <=10 => (list==1 || list==3 && slot==equipSlot) && AvatarWornSlot(item)==equipSlot,
            26 => (list==7 && slot<160 || list==3 && slot==26) &&
                PetInventory.Read(expected).Any(p=>p.Slot==(list==3 ? 1000 : slot) && p.Serial!=0),
            _ => false
        };
        if(!compatible || rows.Any(r=>r.List==list && r.Slot==slot))
        { reason="incompatible or duplicate source"; return null; }
        rows.Add(new SwitchRow(equipSlot,list,slot,item));
        return CommitCharacterState(expected,WithSkillSwitch(expected.StateJson,nextSkill,rows.OrderBy(r=>r.EquipSlot)));
    }
}

public sealed partial class GameServer
{
    private async Task HandleSkillSwitchAsync(Stream stream,GameSession s,byte[] body)
    {
        CharRow? saved=null;string reason="";
        // 原生 SkillSwitchRequest.Read 要求完整 6B：技能 U16 / 部位 U8 / 来源 list U8 / 来源槽 U16。
        var before=CharStore.ProjectSkillSwitch(s.Selected);
        if(body.Length!=6) reason=$"length {body.Length}";
        else if(CurrentPlayer(s)&&s.Phase=="Town"&&s.Selected!=null)
            saved=_store.ApplySkillSwitch(s.Selected,BitConverter.ToUInt16(body,0),body[2],body[3],BitConverter.ToUInt16(body,4),out reason);
        else reason=$"gate: player={CurrentPlayer(s)} phase={s.Phase} length={body.Length}";
        if(saved==null)
        {
            _log.Write($"DIAG skill-switch-rejected char={s.Selected?.Id} body={Convert.ToHexString(body)} why={reason}");
            await SendAsync(stream,s,1,1421,Packets.Fail(20),"fail-skill-switch1421");
            if(reason is "select a learned skill first" or "skill is not learned")
                await ActivityFeedbackAsync(stream,s,"请先点击 Buff 强化窗口上方的技能图标，选择已学会的强化技能。");
            return;
        }
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,1421,new byte[]{1},"skill-switch1421");
        // 原生 SkillProtocolHandler.SetSwitchInventory：先 ACK{1}，之后要么一包 N1361
        // （技能选择/技能变化），要么一包 N1360 增量（只有部位变化）。
        var after=CharStore.ProjectSkillSwitch(s.Selected);
        bool skillChanged=body[2]==38||before.Skill!=after.Skill;
        if(skillChanged) await SendAsync(stream,s,0,1361,Packets.SkillSwitchAll(after.Skill,after.Rows),"skill-switch-alldata");
        else if(!before.Rows.SequenceEqual(after.Rows))
            await SendAsync(stream,s,0,1360,Packets.SkillSwitchDelta(before.Rows,after.Rows),"skill-switch-equipment");
        _log.Write($"DIAG skill-switch char={s.Selected?.Id} skill={after.Skill} requested={BitConverter.ToUInt16(body,0)} part={body[2]} list={body[3]} source={BitConverter.ToUInt16(body,4)} rows={after.Rows.Count}");
    }

    private async Task SendSkillSwitchAsync(Stream stream,GameSession s,string tag)
    {
        if(s.Selected==null)return;
        // 原生只在 session selection/generation 变化时 Restore 一次全量；进城包与
        // 加载完成都会走这里，重复推全量会把客户端的已选内容重置。
        var once=tag is "town-1361" or "finish-1361";
        if(once){ if(s.SkillSwitchPushed)return; s.SkillSwitchPushed=true; }
        var (skill,rows)=CharStore.ProjectSkillSwitch(s.Selected);
        // 原生 SkillSwitchProjection.Restore 只发一包 N1361：技能 + 实际登记行。
        // 不发 skill=0 的「复位包」——客户端该包是切换语义，多余的 0 会把选择清掉。
        await SendAsync(stream,s,0,1361,Packets.SkillSwitchAll(skill,rows),tag);
    }

    // Mode1（op2 角色包）里的 registeredCount 固定为 0：客户端读完这包会把已登记
    // 的强化装备清掉（技能位来自我们写进包的 BuffSkill，所以技能还在）。
    // 因此每给本人发一包 Mode1，就要补一包 N1360 把登记行重新投影回去；不能再用
    // N1361，它是「切换」语义，同一技能再发一次会把勾选翻掉。
    private async Task SendSelfActorAsync(Stream stream,GameSession s,byte[] body,string tag)
    {
        await SendAsync(stream,s,0,2,body,tag);
        await SendSkillSwitchRowsAsync(stream,s,tag+"-buffrows");
    }

    private async Task SendSkillSwitchRowsAsync(Stream stream,GameSession s,string tag)
    {
        if(s.Selected==null)return;
        var (_,rows)=CharStore.ProjectSkillSwitch(s.Selected);
        if(rows.Count==0)return;
        await SendAsync(stream,s,0,1360,Packets.SkillSwitchRows(rows),tag);
    }
}
