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

// [SERVER_POLICY V5-EV-ENERGY] Cost is evaluated at the current instance level.
// All curve knots are PVF values. Interpolate within a segment, saturate at its
// last knot, use amplification OR reinforcement, then round up once at payment.
public static class Cn115EnergyLevel
{
    public sealed record Basis(uint Item,string Part,int PhysicalAttack,int PhysicalDefense,int MagicalAttack,int MagicalDefense);
    public sealed record Quote(int Before,int After,uint Scroll,uint Material,uint Count);
    private sealed record Segment(int Start,int End,decimal Low,decimal High);
    private sealed record Schedule(uint Material,int Units,decimal Scale,Dictionary<string,decimal> Part,
        Segment[] Level,Segment[] Reinforcement,Segment[] Amplification,Segment[] Forging);
    private static readonly ConditionalWeakTable<PvfContentSource,Schedule> Schedules=new();
    private static Schedule Parse(PvfContentSource source)
    {
        var sequence=source.Read("etc/equipmentlevelemancipate.etc").ToArray();int pos=0;
        PvfToken Next()=>pos<sequence.Length?sequence[pos++]:throw new InvalidDataException("Truncated equipment level formula");
        static void Require(bool ok){if(!ok)throw new InvalidDataException("Unexpected 56.2.17.0 equipment level formula");}
        void Label(string name)=>Require(Next().Label==name);
        int Int(){var t=Next();Require(t.IsInteger);return t.Bits;}
        decimal Weight(){var t=Next();Require(t.Kind==2&&float.IsFinite(t.Single)&&t.Single>0&&t.Single<=144);return (decimal)t.Single;}
        Segment[] Curve(string name,int count,int start,int end)
        {
            Label(name);var ranges=new Segment[count];int last=start;decimal value=1;
            for(int i=0;i<count;i++)
            {
                var r=new Segment(Int(),Int(),Weight(),Weight());Require(r.Start==last&&r.Low==value&&r.End>r.Start&&r.High>=r.Low);
                ranges[i]=r;last=r.End;value=r.High;
            }
            Require(last==end);Label("/"+name);return ranges;
        }
        Label("equipment level emancipate consume item");Label("consume item by rarity");Require(Int()==5);
        uint currency=checked((uint)Int());int units=Int();decimal scale=Weight();Require(currency==3311 && units==3 && scale==1);
        Label("/consume item by rarity");Label("weight by weapon");var part=new Dictionary<string,decimal>(StringComparer.Ordinal);
        foreach(string expected in new[]{"weapon","coat","pants","shoulder","waist","shoes","amulet","wrisat","ring","support","magic stone","earring"})
        {
            var label=Next();Require(label.Text==expected);decimal weight=Weight();Require(weight==(expected=="weapon"?1.2m:1m));
            part.Add("["+(expected=="wrisat"?"wrist":expected)+"]",weight);
        }
        Label("/weight by weapon");var level=Curve("weight by level",3,1,200);var grade=Curve("weight by upgrade",5,0,20);
        var amp=Curve("weight by amplify",5,0,20);var forging=Curve("weight by seperate",3,0,7);
        Label("/equipment level emancipate consume item");Require(pos==sequence.Length);
        return new(currency,units,scale,part,level,grade,amp,forging);
    }
    // Do not divide each segment separately: e.g. +1 amplification at 70
    // on an accessory is 3 * 2 * 7/6 = 7, not a rounded 7.000...001.
    private static (decimal Weight, int Span) At(Segment[] segments,int value)
    {
        foreach(var r in segments)
            if(value<=r.End)return (r.Low*(r.End-value)+r.High*(value-r.Start),r.End-r.Start);
        return (segments[^1].High,1);
    }
    private static int Delta(PvfContentSource pvf,uint id)
    {
        int delta=id switch{10094062=>3,10094063 or 10304573=>5,_=>0};if(delta==0)return 0;
        string file=id==10304573?"stackable/10304001/10304573.stk":$"stackable/10094001/{id}.stk";
        var data=pvf.Read(file).ToArray();int p=Array.FindIndex(data,x=>x.Label=="equipment level emancipate");
        if(p<0||data.Count(t=>t.Label=="equipment level emancipate")!=1)return 0;
        bool L(string l)=>++p<data.Length&&data[p].Label==l;
        bool N(int n)=>++p<data.Length&&data[p].IsInteger&&data[p].Bits==n;
        return L("probability")&&N(75)&&N(100000)&&N(85)&&N(100000)&&L("/probability")&&L("equipment upgrade level")&&N(delta)&&
            L("equipment condition")&&L("rarity")&&N(5)&&L("minimum level")&&N(70)&&L("maximum level")&&N(90)&&
            L("/equipment condition")&&L("ignore index")&&N(450114)&&N(440343)&&L("/ignore index")&&L("/equipment level emancipate") ? delta : 0;
    }
    private sealed record Books(int Three,int Five,int Alternate);
    private static readonly ConditionalWeakTable<PvfContentSource,Books> Tickets=new();
    public static Basis? Read(PvfContentStore items,uint item)
    {
        if(item is 0 or 450114 or 440343 || items.Runtime?.Source is not {} pvf || pvf.Fingerprint!=Cn115LocalActivityCalendar.Baseline ||
           items.FindEquipment(item) is not {} data || !data.Sections.TryGetProperty("[rarity]",out var rarity) ||
           rarity.GetArrayLength()!=1 || rarity[0].GetArrayLength()!=1 || !rarity[0][0].TryGetInt32(out int rank) || rank!=5 ||
           PvfEquipmentRules.Read(data) is not {MinimumLevel:70} rule || !Schedules.GetValue(pvf,Parse).Part.ContainsKey(rule.Type))return null;
        int Value(string name)=>PvfUpgradeTicket.Values(data,name) switch
        {
            []=>0,[var v] when v.TryGetInt32(out int n)&&n is >=0 and <=10000=>n,
            _=>throw new InvalidDataException("Invalid level-energy stat")
        };
        var basis=new Basis(item,rule.Type,Value("[physical attack]"),Value("[physical defense]"),Value("[magical attack]"),Value("[magical defense]"));
        return (basis.PhysicalAttack|basis.PhysicalDefense|basis.MagicalAttack|basis.MagicalDefense)==0?null:basis;
    }
    public static Quote? Price(PvfContentStore items,InventoryItemRecord gear,uint scroll,int current)
    {
        if(current is <70 or >=90 || scroll is not (10094062 or 10094063 or 10304573) || gear.Instance<=0 || gear.Address.Space!=0 || gear.Address.Slot<9 ||
           gear.State.Length!=212 || gear.Sockets.Length!=0 || gear.Auxiliary.Length!=0 || gear.Fusion is {Length:>0} || gear.AvatarSuffix!=0 ||
           BinaryPrimitives.ReadUInt32LittleEndian(gear.State.AsSpan(2))!=gear.Item || Read(items,gear.Item) is not {} rule ||
           items.FindStackable(scroll) is not {} book || PvfUpgradeTicket.Values(book,"[emancipate ticket]") is not [var mode] || mode.GetInt32()!=5)return null;
        var pvf=items.Runtime!.Source;var f=Schedules.GetValue(pvf,Parse);var books=Tickets.GetValue(pvf,p=>new(Delta(p,10094062),Delta(p,10094063),Delta(p,10304573)));
        int delta=scroll switch{10094062=>books.Three,10094063=>books.Five,_=>books.Alternate};if(delta==0)return null;
        var state=EquipmentEnhancementCn115.Read(gear.State);int forge=EquipmentForgingCn115.Read(gear.State);
        if(state.AmplifyType>4 || state.Reinforcement>31 || forge>8 || (forge!=0 && rule.Part!="[weapon]"))return null;
        var lv=At(f.Level,current);
        var rank=At(state.AmplifyType==0?f.Reinforcement:f.Amplification,state.Reinforcement);
        var smith=At(f.Forging,forge);
        decimal numerator=f.Units*f.Scale*f.Part[rule.Part]*lv.Weight*rank.Weight*smith.Weight;
        int denominator=checked(lv.Span*rank.Span*smith.Span);
        return new(current,Math.Min(current+delta,90),scroll,f.Material,checked((uint)decimal.Ceiling(numerator/denominator)));
    }
    // Increment only the matching authored stats of equipped pieces. Do not
    // project generic attack into weapon-attack fields, or count the base twice.
    public static void AddStats(Dictionary<string,long> result,Basis basis,int level)
    {
        if(level is <70 or >90)throw new InvalidDataException("Invalid energized level");
        void Add(string name,int value)
        {
            if(value==0||level==70)return;
            result[name]=checked(result.GetValueOrDefault(name)+((long)value*(level-70)+69)/70);
        }
        Add("physical attack",basis.PhysicalAttack);Add("physical defense",basis.PhysicalDefense);
        Add("magical attack",basis.MagicalAttack);Add("magical defense",basis.MagicalDefense);
    }
}
