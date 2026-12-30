using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalWisdomEquipmentCatalog
{
    private sealed record GuestRule(uint Code,byte Level,int X,int Y,int Z,uint Weight,
        ImmutableArray<(LocalItemTemplate Template,uint Weight)> Prizes);
    private ImmutableArray<GuestRule> _guests;
    private uint _siroccoWeight;
    private string _guestSource=null!;

    private void PrepareEndGuideGuests(string watcher,string table,Func<uint,LocalItemTemplate> gear,Func<uint,LocalItemTemplate> material)
    {
        var chances=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(watcher,"break in monster prob reward dungeon"));
        var spawns=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(watcher,"break in monster create info"))
            .Chunk(6).ToDictionary(row=>row[0]);
        var area=Regex.Matches(table,@"\[drop area\]\s*(\d+)(.*?)\[/drop area\]",RegexOptions.Singleline)
            .Single(match=>match.Groups[1].Value=="120").Groups[2].Value;
        var pools=LocalGameplayResourceText.Blocks(area,"drop epic item list").Select(LocalGameplayResourceText.Integers)
            .Where(row=>row[0] is >=2 and <=7).ToDictionary(row=>row[0],row=>row.Skip(1).Chunk(2).ToArray());
        items.Prepare(pools.Values.SelectMany(pool=>pool).Select(row=>checked((uint)row[0])));
        // 台湾版 GameServer.JewelWatcher 按怪物身份选池。门将排在洛多斯之前，不能按出现顺序分组。
        if(chances is not [109013266,_,109013265,_,109013267,_,109013268,_,109013269,_,109013271,_])
            throw new InvalidDataException("End Guide encounter table differs from the Watcher reward dungeon");
        _guests=chances.Chunk(2).Select(row=>
        {
            int code=row[0],group=code==109013271?2:3+code-109013265;
            var spawn=spawns[code];
            var prizes=pools[group].Select(pair=>
            {
                uint id=checked((uint)pair[0]);
                var template=id==10316033?material(id):gear(id);
                if(group==2)template=equipment.WithMythology(template);
                if((group==2)!=(template.MythologyHash is not null)||pair[1]<=0)
                    throw new InvalidDataException("Invalid End Guide guest reward");
                return (template,checked((uint)pair[1]));
            }).ToImmutableArray();
            return new GuestRule((uint)code,checked((byte)spawn[2]),spawn[3],spawn[4],spawn[5],checked((uint)row[1]),prizes);
        }).ToImmutableArray();
        _siroccoWeight=checked((uint)_guests.Take(5).Sum(rule=>(long)rule.Weight));
        _guestSource=Sha("EndGuide/guest\n"+watcher+"\n"+area+"\n"+
            string.Join('\n',_guests.SelectMany(rule=>rule.Prizes).Select(p=>p.Template.ResourceHash+":"+p.Template.MythologyHash)));
    }

    // 先给神话留出概率上限，再按原表顺序分配同一张百万分票。未命中也不再重抽。
    // 追击药水给五名希洛克各加同样的权重，合计占满整张票时门将让位，保证一定出现。
    internal uint EndGuideGuestCode(uint ticket,int epicPercent=100,int mythicPercent=100,uint pursuitBonus=0)
    {
        const uint total=LocalWisdomRules.Denominator;
        var mythic=_guests[^1];
        uint sirocco=checked(_siroccoWeight+pursuitBonus*(uint)(_guests.Length-1));
        ulong myth=pursuitBonus!=0&&sirocco>=total?0:LocalPlayPolicy.Scale(mythic.Weight,mythicPercent,total);
        ulong epic=Math.Min(total-myth,LocalPlayPolicy.Scale(sirocco,epicPercent,total));
        if(ticket>=epic)return ticket<epic+myth?mythic.Code:0;
        ulong draw=(ulong)ticket*sirocco/epic;
        foreach(var rule in _guests)
        {
            ulong weight=rule.Weight+pursuitBonus;
            if(draw<weight)return rule.Code;
            draw-=weight;
        }
        throw new InvalidDataException("End Guide encounter selection exceeds its source weights");
    }

    public LocalWisdomReward PlanEndGuide(uint seed,int epicPercent=100,int mythicPercent=100,uint pursuitBonus=0)
    {
        // 守护者必掉的史诗不受乱入倍率或抽取次数影响。灵界之石和侧房引导石由独立掉落表给。
        var plan=Plan(seed,null,baseRates:new(LocalWisdomRules.Denominator,0,"pvf")) with
        {
            PillarRewards=false,NormalMaterials=[],AdventureMaterials=[],
            GuestEpicPercent=epicPercent==100?null:epicPercent,GuestMythicPercent=mythicPercent==100?null:mythicPercent,
            PursuitBonus=pursuitBonus
        };
        var next=SeededDraw(_guestSource,seed);
        uint code=EndGuideGuestCode(next(LocalWisdomRules.Denominator),epicPercent,mythicPercent,pursuitBonus);
        if(code==0)return plan;
        var rule=_guests.Single(row=>row.Code==code);
        uint draw=next(checked((uint)rule.Prizes.Sum(row=>(long)row.Weight)));
        foreach(var (template,weight) in rule.Prizes)
        {
            if(draw>=weight){draw-=weight;continue;}
            LocalDungeonDropReward reward=template.Kind==LocalItemKind.Stackable
                ?new(0,template){StackCount=1,PvfDungeonReward=true}
                :new(0,template,next(999999998)+1,template.MaximumDurability){Mythology=equipment.CreateMythology(template,next)};
            LocalDungeonDropRules.ValidateReward(reward);
            return plan with {EndGuideGuest=new(code,rule.Level,rule.X,rule.Y,rule.Z,reward)};
        }
        throw new InvalidDataException("End Guide guest reward selection exceeds its source weights");
    }
}
