using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfPotionCatalog
{
    private sealed record PotionLimits(ImmutableHashSet<uint> Items,ImmutableDictionary<uint,uint> Dungeons);
    private readonly Lazy<PotionLimits>? _limits;
    public uint DungeonLimit(uint template,uint dungeon)
        =>_limits is {IsValueCreated:true}&&_limits.Value.Items.Contains(template)
            ?_limits.Value.Dungeons.GetValueOrDefault(dungeon):0;

    private static PotionLimits ReadLimits(string? text)
    {
        if(text is null)return new([],ImmutableDictionary<uint,uint>.Empty);
        var script=new GiftResourceScript(text);
        var items=GiftResourceScript.Integers(script.Section("potion list"));
        var pairs=GiftResourceScript.Integers(script.Section("dungeon list"));
        if(items.Contains(0u)||pairs.Length%2!=0)throw new InvalidDataException("Invalid dungeon potion limit table");
        var limits=ImmutableDictionary.CreateBuilder<uint,uint>();
        for(int i=0;i<pairs.Length;i+=2)
        {
            uint dungeon=pairs[i],maximum=pairs[i+1];
            if(dungeon==0||limits.TryGetValue(dungeon,out uint existing)&&existing!=maximum)
                throw new InvalidDataException("Conflicting dungeon potion limits");
            limits[dungeon]=maximum;
        }
        return new(items.ToImmutableHashSet(),limits.ToImmutable());
    }

    private static LocalPotionDefinition ParseRaid(LocalItemTemplate template,GiftResourceScript script,ImmutableHashSet<uint> scope)
    {
        uint id=template.TemplateId;
        var attack=LocalRaidPotions.Attack(id);
        bool resist=id is 490008623 or 490011548 or 10312387 or 10308799 or 10312390;
        bool cure=resist||id==490021208;
        byte minimum=attack is {FlatAttack:>0}?(byte)5:(byte)1;
        uint cooldown=attack is null?10000u:id==490021209?600000u:60000u;
        uint group=id switch
        {
            490007845 or 490011252 or 10312384=>18,
            490008623 or 490011548 or 10312387=>1,
            10308799 or 10312390=>103,
            10319601=>2,
            490011253=>10,
            _=>attack is null?102u:14u
        };
        uint stack=id switch
        {
            490007845 or 490011252 or 10312384=>15,
            490008623 or 490011548 or 10312387=>10,
            10308797=>3,490021209=>2,_=>5
        };
        byte? weekly=id switch
        {
            490007845 or 490007846 or 490008623 or 490011252 or 490011253 or 490011548 or 10308797=>null,
            10315106 or 10316225 or 10319601=>4,
            _=>6
        };
        if(!template.PvfGiftItem||template.MinimumLevel!=minimum||template.UsableJobs!=ushort.MaxValue||template.StackLimit!=stack
            ||template.DailyDeletion!=!weekly.HasValue||template.WeeklyDeletionDay!=weekly||template.FatigueTimeMonthlyDeletion
            ||template.ResourceExpiration is not null||template.RelativeLifetimeSeconds!=0)
            throw new InvalidDataException("Raid potion acquisition, level or deletion policy is inconsistent");

        // The large white lists must be closed and match this specific item.
        // Keep the same immutable set on repeated preparation by different owners.
        var ids=GiftResourceScript.Integers(script.Section("action usable dungeon"));
        if(ids.Length!=scope.Count||!scope.SetEquals(ids))
            throw new InvalidDataException("Raid potion dungeon permissions differ from the matched resource");
        var fields=new Dictionary<string,string>(StringComparer.Ordinal)
        {
            ["usable job"]="`[all]`",["/usable job"]="",
            ["attach type"]="`[account]`",["stackable type"]=attack is null?"`[waste]` 0":"`[waste]` 4",
            ["stack limit"]=stack.ToString(CultureInfo.InvariantCulture),["cool time"]=cooldown.ToString(CultureInfo.InvariantCulture),
            ["cooltime group"]=group.ToString(CultureInfo.InvariantCulture),
            ["action usable place"]="`[dungeon]`",["/action usable place"]="",
            ["action usable dungeon"]=string.Join(' ',ids),["/action usable dungeon"]=""
        };
        if(id!=490021209)fields["minimum level"]=minimum.ToString(CultureInfo.InvariantCulture);
        if(weekly is {} day)fields["weekly delete item"]=day.ToString(CultureInfo.InvariantCulture);
        else fields["daily delete item"]="1";
        if(id!=10319601)
        {
            fields["item group name"]="`potion`";
            fields["impossible contents"]="`ban redeemitem`";
            fields["/impossible contents"]="";
        }
        if(id==10316274)fields["enchant"]="";
        if(cure)fields["active status recovery"]="`any` 999 `myself`";
        LocalPotionRecovery? recovery=null;
        LocalPotionNativeSelfStatChanges? stats=null;
        if(attack is not null)
        {
            fields["stat change"]=attack.FlatAttack==0
                ?"`%` 30 `physical attack bonus` `%` 30 `magical attack bonus`"
                :"`+` 175 `physical attack` `+` 175 `magical attack` `%` 12 `physical attack bonus` `%` 12 `magical attack bonus`";
            fields["/stat change"]="";
            fields["stat change duration"]=attack.DurationMilliseconds.ToString(CultureInfo.InvariantCulture)+" `myself`";
            fields["use action packet"]="1";
            if(id is 10308798 or 10312389 or 490021209)fields["use effect explain"]="0";
        }
        else if(resist)
        {
            fields["stat change"]="`+` 1000 `all activestatus resistance`";
            fields["/stat change"]="";
            fields["stat change duration"]="10000 `myself`";
            stats=new(10000,[new(LocalPotionNativeStat.AllActiveStatusResistance,1000)]);
        }
        else
        {
            fields["hp recovery"]=fields["mp recovery"]="`%` 30 500 `myself`";
            recovery=new(true,30,500);
        }
        for(int i=0;i<script.Fields.Count;i++)
        {
            var field=script.Fields[i];
            if(field.Name is "name" or "explain" or "flavor text" or "grade" or "rarity" or "weight" or "price"
                or "value" or "icon" or "icon mark" or "field image" or "move wav")continue;
            if(!fields.Remove(field.Name,out var expected)||Regex.Replace(field.Value,@"\s+"," ")!=expected
                ||field.Name.StartsWith('/')&&(i==0||script.Fields[i-1].Name!=field.Name[1..]))
                throw new InvalidDataException("Unknown or changed raid potion field: "+field.Name);
        }
        if(fields.Count!=0)throw new InvalidDataException("Missing raid potion field: "+fields.Keys.First());
        return new(id,template.ResourceHash,minimum,255,ushort.MaxValue,recovery,recovery,cooldown,group)
        {
            AcquisitionTemplate=template,Dungeons=scope,WeeklyDeletionDay=weekly,NativeAnyStatusRecoveryLevel=cure?999u:null,
            NativeSelfStatChanges=stats,NativeRaidAttack=attack
        };
    }
}
