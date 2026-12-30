#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY V5-EV-LEAP] Growth is separate from both the private item's
// representation and player experience. One local kill counts for 100 units
// of the base progression; the PVF stage thresholds and death weights stay intact.
public static class Cn115DragonLeap
{
    public sealed record Step(uint Source,uint Target,int Stage,int Limit,int Durability,uint Furnace);
    public sealed record Upgrade(Step Step,uint Scroll,bool Keep);
    private sealed record Schedule(int Base,int[] Percent,int[] Cap);
    private static readonly ConditionalWeakTable<PvfContentSource,Schedule> Schedules=new();
    private static Schedule ReadSchedule(PvfContentSource source)
    {
        var tokens=source.Read("etc/equipment_grow.etc").ToArray();int n=0;
        PvfToken Next()=>n<tokens.Length?tokens[n++]:throw new InvalidDataException("Truncated growth group");
        void Require(bool ok){if(!ok)throw new InvalidDataException("Invalid equipment growth group");}
        void Label(string name)=>Require(Next().Label==name);
        int Number(){var t=Next();Require(t.IsInteger);return t.Bits;}
        Label("group");Require(Number()==1);Label("max level");Require(Number()==7);
        Label("exp acquire");Require(Next().Text=="death");Label("point");int basis=Number();Require(basis==5);
        Label("kind");Require(Number()==4);var weights=new int[5];weights[0]=100;
        for(int i=1;i<=4;i++){Require(Number()==i);weights[i]=Number();}
        Require(weights.SequenceEqual(new[]{100,100,100,300,140}));Label("level correction");
        foreach(int v in new[]{3,3,10,5,90,10})Require(Number()==v);
        Label("difficulty correction");for(int i=0;i<5;i++)Require(Number()==100);Label("/exp acquire");
        var cap=new int[8];
        for(int stage=1;stage<=7;stage++)
        {
            Label("exp base");Require(Number()==stage);cap[stage]=Number();Require(Number()==(stage<=2?1:0));
            if(stage<7){Label("penalty");Require(Next().Text=="fatigue" && Number()==30 && Number()==20);Label("/penalty");}
            Label("/exp base");
        }
        Label("/group");Require(n==tokens.Length && cap.SequenceEqual(new[]{0,1794,3174,4830,6141,8694,11868,0}));
        return new Schedule(basis,weights,cap);
    }
    private static int[] Numbers(PvfContentRecord item,string label)=>PvfUpgradeTicket.Values(item,label)
        .Select(v=>v.TryGetInt32(out var i)?i:throw new InvalidDataException("Noninteger growth field")).ToArray();
    public static Step? Read(PvfContentStore items,uint source)
    {
        if(items.Runtime?.Source is not {} pvf || pvf.Fingerprint!=Cn115LocalActivityCalendar.Baseline ||
            items.FindEquipment(source) is not {} from || !from.Sections.TryGetProperty("[equipment grow]",out _))return null;
        if(Numbers(from,"[equipment grow]") is not [1,var stage] || stage is <1 or >7 ||
           PvfEquipmentRules.Read(from) is not {Type:"[weapon]",MinimumLevel:75,Durability:int durability} a || durability<=0 ||
           PvfAvatarRecastCatalog.Number(from,"[rarity]")!=(stage==7?3:2))return null;
        var schedule=Schedules.GetValue(pvf,ReadSchedule);
        var fees=Numbers(from,"[input]");var targets=Numbers(from,"[output]");
        if(stage==7)return fees.Length==0 && targets.Length==0?new Step(source,0,7,0,durability,0):null;
        if(fees is not [10000224,var units] || !(units==1 || (stage==6 && units==2)) ||
            targets is not [var target,1] || target<=0 || target==source || items.FindEquipment((uint)target) is not {} to ||
            Numbers(to,"[equipment grow]") is not [1,var next] || next!=stage+1 ||
            PvfEquipmentRules.Read(to) is not {Type:"[weapon]",MinimumLevel:75} b || b.Durability!=durability ||
            !a.Jobs.SequenceEqual(b.Jobs) || PvfAvatarRecastCatalog.Number(to,"[rarity]")!=(next==7?3:2))return null;
        // The second equipment-type number can change at six stars.  The explicit
        // one-result edge, not source+1 or the translated item name, determines the target.
        return new Step(source,(uint)target,stage,schedule.Cap[stage],durability,(uint)units);
    }
    public static (int Points,int Limit) Credit(PvfContentStore items,uint source,byte kind)
    {
        if(kind>4 || Read(items,source) is not {Limit:>0} rule)return default;
        var schedule=Schedules.GetValue(items.Runtime!.Source,ReadSchedule);
        // 0 is the ordinary (unclassified) monster.  No bonus for level gap,
        // and no temporal fatigue decay: the PVF gives no local time reference.
        return (checked(schedule.Base*schedule.Percent[kind]),rule.Limit);
    }
    public static Upgrade? Quote(PvfContentStore items,uint source,uint scroll)
    {
        if(scroll is not (10012055 or 10012056) || Read(items,source) is not {Stage:>=3 and <=6} rule ||
           items.FindStackable(scroll) is not {} ticket || Numbers(ticket,"[emancipate ticket]") is not [var mode] ||
           mode!=(scroll==10012055?2:3) || Numbers(ticket,"[group]") is not [1,4,3,4,5,6])return null;
        var revision=Numbers(ticket,"[emancipate material revision]");
        if(mode==2?revision.Length!=0:revision is not [-1,100])return null;
        return new Upgrade(rule,scroll,mode==3);
    }
    // [SERVER_POLICY] Early stages carry the furnace input but neither of the
    // breath scrolls. Explicit consent is required, never debit in a kill callback.
    public static Step? Early(PvfContentStore items,uint source) =>
        Read(items,source) is {Stage:1 or 2,Furnace:1,Limit:>0,Target:>0} step ? step:null;
    public static byte[] TransformEarly(PvfContentStore items,InventoryItemRecord gear,Step step,int available)
    {
        if(Early(items,gear.Item)!=step)throw new InvalidDataException("Invalid early growth step");
        return Replace(gear,step,available,true);
    }
    public static byte[] Transform(PvfContentStore items,InventoryItemRecord gear,Upgrade quote,int available)
    {
        if(Quote(items,gear.Item,quote.Scroll)!=quote)throw new InvalidDataException("Invalid growth scroll");
        return Replace(gear,quote.Step,available,quote.Keep);
    }
    private static byte[] Replace(InventoryItemRecord gear,Step step,int available,bool keep)
    {
        var state=gear.State;
        if(available!=step.Limit || available<=0 || gear.Instance<=0 || gear.Item!=step.Source || gear.Address.Space!=0 || gear.Address.Slot<9 ||
            gear.Sockets.Length!=0 || gear.Auxiliary.Length!=0 || gear.Fusion is {Length:>0} ||
            gear.AvatarSuffix!=0 || state.Length!=212 || BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2))!=gear.Item ||
            state[13]!=0 || state[186]!=0 || state[60]>2 || BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(11))>step.Durability ||
            EquipmentAwakeningCn115.Level(state)!=0 || EquipmentForgingCn115.Read(state)>8)
            throw new InvalidDataException("Invalid local growth transition");
        var old=EquipmentEnhancementCn115.Read(state);
        if(old.Card==uint.MaxValue)throw new InvalidDataException("Invalid weapon card");
        var result=keep?state.ToArray():EquipmentEnhancementCn115.Apply(state,new(0,0,0,0,0));
        if(!keep){result=EquipmentForgingCn115.Apply(result,0);result.AsSpan(60,9).Clear();}
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2),step.Target);
        return result;
    }
}
