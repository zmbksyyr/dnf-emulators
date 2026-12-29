#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDesktopCatalog
{
    public const string Fingerprint = "a296ca1e3eee7dfdf1f819dca21d1443f94c323c23bc0cb1d47ed56cfa7fe774";
    public const string GrowthPath = "event/chn_event/chn_growthequipmentevent.evt";
    public const string ReturnPath = "event/chn_event/200114_newreturnsystem/chn_returnsystem.evt";
    public sealed record GrowthRules(int JoinableLevel,int MaxPoints,int DailyClearLimit,uint BoxItem,uint UpgradeItem,int UpgradeValue,uint UnlimitedItem,int UnlimitedValue);
    public const string GrowthBoxPath = "stackable/event/chn_event_20131126_growth_weapon/chn_growthweapon_box_10002510.stk";
    public sealed record ReturnMission(int Id,int Level,int Goal,string Type,IReadOnlyList<(uint Item,uint Count)> Rewards);
    public sealed record ReturnRules(string Edition,int BenefitPeriod,IReadOnlyList<(uint Item,uint Count)> Welcome,IReadOnlyList<ReturnMission> Missions);
    public GrowthRules Growth { get; }
    public ReturnRules Return { get; }
    public string SourceFingerprint { get; }

    public PvfDesktopCatalog(PvfGameContent live)
    {
        ArgumentNullException.ThrowIfNull(live);
        SourceFingerprint=live.Source.Fingerprint;
        if(!string.Equals(SourceFingerprint,Fingerprint,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Desktop catalog PVF fingerprint mismatch");
        PvfToken[] growth=live.Source.Read(GrowthPath).ToArray();
        int[] upgrade=FieldInts(growth,"upgrade item info");int[] unlimited=FieldInts(growth,"unlimited item info");
        Growth=new(
            Single(growth,"joinable level"),Single(growth,"max point"),Single(growth,"daily dungeon clear count"),
            checked((uint)Single(growth,"growth equipment box index")),
            checked((uint)PairFirst(upgrade,"upgrade item info")),PairSecond(upgrade,"upgrade item info"),
            checked((uint)PairFirst(unlimited,"unlimited item info")),PairSecond(unlimited,"unlimited item info"));
        if(Growth.BoxItem!=10002510||Growth.UnlimitedItem!=10005935||Growth.UpgradeItem!=10005937)
            throw new InvalidDataException("Current growth event PVF identifiers differ from the traced event contract");
        // [SERVER_POLICY] The named event box is absent from list/stackable.lst but remains as an authored current-PVF archive script.
        live.Items.RegisterRuntimeItem("stackable",Growth.BoxItem,GrowthBoxPath);
        PvfToken[] returns=live.Source.Read(ReturnPath).ToArray();
        int period=Single(returns,"benefit period");
        var welcome=Pairs(FieldInts(returns,"welcome reward"),"welcome reward");
        var missions=new List<ReturnMission>();
        for(int i=0;i<returns.Length;i++)
        {
            if(returns[i].Label!="mission")continue;
            int end=Array.FindIndex(returns,i+1,t=>t.Label=="mission");
            if(end<0)end=Array.FindIndex(returns,i+1,t=>t.Label=="/return mission list");
            if(end<0)end=returns.Length;
            PvfToken[] row=returns[(i+1)..end];
            if(!row.Any(t=>t.Label=="id"))continue;
            int id=Single(row,"id");int level=Single(row,"level");int goal=Single(row,"count");
            string type=StringField(row,"type");
            var rewards=Pairs(FieldInts(row,"reward"),$"mission {id} reward");
            if(id<=0||level<0||goal<=0||rewards.Count==0)throw new InvalidDataException($"Invalid return mission {id}");
            missions.Add(new(id,level,goal,type,rewards));
            i=end;
        }
        if(period<=0||welcome.Count==0||missions.Count==0||missions.Select(m=>m.Id).Distinct().Count()!=missions.Count)
            throw new InvalidDataException("Incomplete current PVF return-system catalog");
        Return=new(SourceFingerprint,period,welcome,missions);
    }

    static PvfToken[] Field(IReadOnlyList<PvfToken> tokens,string name)
    {
        string open="["+name+"]",close="[/"+name+"]";int start=-1;
        for(int i=0;i<tokens.Count;i++)if(tokens[i].Label==name){start=i+1;break;}
        if(start<0)throw new InvalidDataException("Missing PVF field ["+name+"]");
        int end=start;for(;end<tokens.Count;end++)if(tokens[end].Label is not null)break;
        if(end==start)throw new InvalidDataException("Empty PVF field ["+name+"]");
        return tokens.Skip(start).Take(end-start).Where(t=>t.Label is null).ToArray();
    }
    static int[] FieldInts(IReadOnlyList<PvfToken> tokens,string name)
    {
        PvfToken[] rows=Field(tokens,name);
        if(rows.Any(t=>!t.IsInteger))throw new InvalidDataException("Expected integer values in PVF ["+name+"]");
        return rows.Select(t=>t.Bits).ToArray();
    }
    static int Single(IReadOnlyList<PvfToken> tokens,string name)
    {int[] v=FieldInts(tokens,name);if(v.Length!=1)throw new InvalidDataException("Expected one PVF integer in ["+name+"]");return v[0];}
    static int PairFirst(int[] values,string name){if(values.Length!=2)throw new InvalidDataException("Expected PVF pair in ["+name+"]");return values[0];}
    static int PairSecond(int[] values,string name){if(values.Length!=2||values[1]<=0)throw new InvalidDataException("Expected positive PVF pair value in ["+name+"]");return values[1];}
    static string StringField(IReadOnlyList<PvfToken> tokens,string name)
    {PvfToken[] v=Field(tokens,name);if(v.Length!=1||v[0].Text is null)throw new InvalidDataException("Expected PVF text in ["+name+"]");return v[0].Text.Trim('`',' ');}
    static IReadOnlyList<(uint Item,uint Count)> Pairs(int[] values,string name)
    {if(values.Length==0||values.Length%2!=0)throw new InvalidDataException("Malformed PVF item pairs in ["+name+"]");var result=new List<(uint,uint)>();for(int i=0;i<values.Length;i+=2){if(values[i]<=0||values[i+1]<=0)throw new InvalidDataException("Invalid PVF reward in ["+name+"]");result.Add((checked((uint)values[i]),checked((uint)values[i+1])));}return result;}
}
