using System.Numerics;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalElfRequest(ushort Opcode,ushort Sequence,byte[] Body,ushort Character,
    bool NearElder=false,bool NearJeweler=false,Guid Play=default,bool NearBhan=false);
public readonly record struct LocalElfEvents(bool Tree,bool Song,bool Forest,bool Jewels,bool Sanctuary=false)
{
    public static LocalElfEvents At(long unix)
    {
        bool Open(ushort id)=>LocalFestivalCalendar.Active(id,unix);
        return new(Open(4182),Open(4180),Open(4188)&&Open(10003),Open(4181)&&Open(4179),Open(2646));
    }
}
public sealed record LocalElfChange(string State,Guid Play,byte[]? Tree,byte[]? Song,byte[]? Forest,byte[]? Jewels,
    byte[]? Reply,List<(uint Item,int Count)> Mail,List<(uint Item,int Count)> Costs,uint Purchase);

// 典藏 1.7 Activities03，精灵活动按账号结算，客户端仅选择操作、任务行或宝石位图。
public static partial class LocalElfFestival
{
    public const uint Elder=500000175,Shop=500000103,Leaf=490025698,ResearchItem=490025699,ExtraTicket=490026072;
    public static IEnumerable<uint> Templates=>ElfFestivalRules.TreeMissions.Select(x=>(uint)x.Item)
        .Concat(ElfFestivalRules.TreePoints.Select(x=>(uint)x.Item)).Concat(ElfFestivalRules.Gems.Select(x=>(uint)x.Item))
        .Concat(ElfFestivalRules.ElderShop.Select(x=>x.Item)).Concat(ElfForest.Stages.SelectMany(x=>new[]{x.FirstBox,x.RepeatBox}))
        .Append(ResearchItem).Append(Leaf).Concat([Mark,490026352u,490026420u,490025760u]).Distinct();
    public static IEnumerable<(uint Dungeon,IEnumerable<uint> Maps)> ForestMaps=>
        ElfForest.Stages.Select(s=>(s.Dungeon,s.Rooms.Select(r=>r.Map)));
    private static Festival Load(string? raw)
    {
        if(raw==null)return new();
        try{return JsonSerializer.Deserialize<Festival>(raw)??throw new InvalidDataException("精灵活动存档为空。");}
        catch(JsonException e){throw new InvalidDataException("精灵活动存档格式错误。",e);}
    }
    private static InvalidDataException Invalid(string reason="请重新打开精灵活动。")=>new(reason);
    public static (int Set,long Until) BattleSet(string raw,long now)
    {
        var ring=Load(raw).ActiveRing;
        return ring is {Set:19 or 36 or 42}&&ring.Active(now)?(ring.Set,ring.Until):default;
    }
    public static string? Cleared(string? raw,DateTimeOffset now,IEnumerable<LocalActivityFact> facts,LocalElfEvents events)
    {
        int proper=facts.Count(f=>f.Type==5),raids=facts.Count(f=>f.Type==20);
        var current=Load(raw);
        var next=current;
        if(events.Tree&&(proper>0||raids>0))
        {
            var day=FestivalDay(now);
            var t=current.Tree.At(day);
            if(t.Day!=day)throw Invalid();
            next=next with {Tree=t with {ProperToday=t.ProperToday+proper,ProperAll=t.ProperAll+proper,
                RaidWeek=t.RaidWeek+raids,RaidAll=t.RaidAll+raids}};
        }
        if(events.Jewels&&current.ActiveRing is {} ring&&ring.Active(now.ToUnixTimeSeconds()))
        {
            foreach(var item in facts.Where(f=>f.Type==LocalActivityFacts.DungeonClear))ring=ring.Advance(item.Dungeon,0);
            next=next with {ActiveRing=ring};
        }
        return next==current?raw:JsonSerializer.Serialize(next);
    }
    public static LocalElfChange Plan(string? raw,LocalElfRequest request,DateTimeOffset now,LocalElfEvents events,
        Func<int,int[],bool>? supportsRing=null)
    {
        var old=Load(raw);
        int day=FestivalDay(now);
        long unix=now.ToUnixTimeSeconds();
        var s=old;
        var body=request.Body;
        int I(int at)=>BitConverter.ToInt32(body,at);
        List<(uint Item,int Count)> mail=[],costs=[];
        uint buy=0;
        byte[]? reply=null;
        if(events.Tree)
        {
            var t=s.Tree.At(day);
            if(t.Day!=day)throw Invalid();
            if(t.LastLogin<day)t=t with {LastLogin=day,LoginWeek=t.LoginWeek+1,LoginAll=t.LoginAll+1};
            s=s with {Tree=t};
        }
        if(events.Forest&&s.Forest.Day<0)s=s with {Forest=s.Forest with {Day=day,Chances=ElfForest.Daily}};
        if(events.Song)
        {
            if(s.Song.Day>day||s.LeafDay03>day)throw Invalid();
            // N2149 不含下一波编号。断线只恢复首波准备，已过的波次按原角色结算。
            if(s.Song.Play!=Guid.Empty&&s.Song.Character==request.Character&&
                (s.Song.Day<day||s.Song.Play!=request.Play&&s.Song.Cleared>0))
                s=Close(s,mail);
            if(s.Song.Play==Guid.Empty)s=s with {Song=s.Song.At(day)};
        }
        switch(request.Opcode)
        {
            case 0:break;
            case 681 when body.Length==12&&I(0)==4182&&events.Tree:
                s=Claim(s,I(4),I(8),mail);
                break;
            case 681 when body.Length==8&&I(0)==4179&&events.Jewels&&request.NearJeweler:
                s=Socket(s,I(4),request.Character,unix,events.Tree,supportsRing,costs);
                break;
            case 21 when events.Sanctuary&&request.NearBhan&&body.Length==17&&I(8)==BhanShop&&I(12)==Bhan&&body[16]==0:
                buy=BitConverter.ToUInt32(body);
                s=BuySanctuary(s,buy,I(4),day,costs);
                break;
            case 1953 or 1954 or 1955 when events.Song&&request.NearElder:
                if(s.Song.Day!=day)throw Invalid("请原角色先结算上次战歌。");
                (s,reply)=Defense(s,request,now,events.Tree,mail);
                break;
            case 44 or 507 when events.Song&&s.Song.Day==day:
                bool extra=request.Opcode==507;
                if((extra?body.Length!=19:body.Length is not (15 or 16))||body[2]!=0||
                    (extra?I(3)!=0||I(11)!=0||I(15)!=0:I(7) is not (0 or (int)ResearchItem)))throw Invalid();
                costs.Add((extra?ExtraTicket:ResearchItem,1));
                s=s with {Song=s.Song with {Research=checked(s.Song.Research+(extra?0:1)),
                    BonusEntries=checked(s.Song.BonusEntries+(extra?1:0)),Revision=s.Song.Revision+1}};
                break;
            case 21 when events.Tree&&request.NearElder&&body.Length==17&&I(8)==Shop&&I(12)==Elder&&body[16]==0:
                buy=BitConverter.ToUInt32(body);
                var offer=ElfFestivalRules.ElderShop.SingleOrDefault(x=>x.Item==buy)??throw Invalid();
                int quantity=I(4);
                if(quantity<=0||quantity>int.MaxValue/offer.Price)throw Invalid();
                int period=offer.Period switch {"daily"=>day,"weekly"=>(day-3)/7,_=>0};
                var last=s.Elder.GetValueOrDefault(buy);
                int owned=last?.Period==period?last.Quantity:0;
                if(offer.Cap!=0)
                {
                    if(quantity>offer.Cap-owned)throw Invalid("世界树之叶商店限购次数不足。");
                    s=s with {Elder=new(s.Elder){[buy]=new(period,owned+quantity)}};
                }
                costs.Add((Leaf,offer.Price*quantity));
                break;
            default:throw Invalid("活动未开放，或当前地点无法参加。");
        }
        var projection=events.Song?SongData(s,request):null;
        var play=request.Opcode==1955&&I(13)==2?s.Song.Play:s.Song.Play==request.Play?request.Play:Guid.Empty;
        return new(s==old&&raw!=null?raw:JsonSerializer.Serialize(s),play,events.Tree?TreeData(s):null,projection,
            events.Forest?ForestData(s,day):null,events.Jewels?JewelData(s,unix):null,reply,mail,costs,buy);
    }
    private static Festival Claim(Festival s,int group,int index,List<(uint Item,int Count)> mail)
    {
        var kind=(group,index) switch {(1,>=0 and <4)=>"daily",(1,>=4 and <8)=>"weekly",
            (2,>=0 and <10)=>"challenge",_=>throw Invalid()};
        var rule=ElfFestivalRules.TreeMissions.Single(x=>x.Group==kind&&x.Id==index);
        var t=s.Tree;
        var bit=1u<<index;
        var mask=kind switch {"daily"=>t.DailyMask,"weekly"=>t.WeeklyMask,_=>t.ChallengeMask};
        if((mask&bit)!=0||t.Count(rule,s)<rule.Goal)throw Invalid("任务尚未达成或奖励已经领取。");
        t=kind switch {"daily"=>t with {DailyMask=mask|bit},"weekly"=>t with {WeeklyMask=mask|bit},
            _=>t with {ChallengeMask=mask|bit}};
        mail.Add(((uint)rule.Item,rule.Count));
        t=t with {Points=checked(t.Points+rule.Points)};
        for(int i=0;i<ElfFestivalRules.TreePoints.Length;i++)
        {
            var row=ElfFestivalRules.TreePoints[i];
            if(row.Threshold<=s.Tree.Points||row.Threshold>t.Points||(t.PointMask&(1u<<i))!=0)continue;
            t=t with {PointMask=t.PointMask|(1u<<i)};
            mail.Add(((uint)row.Item,row.Count));
        }
        return s with {Tree=t};
    }
    private static Festival Socket(Festival s,int mask,ushort actor,long now,bool tree,Func<int,int[],bool>? supported,
        List<(uint Item,int Count)> costs)
    {
        var old=s.ActiveRing;
        if(mask==0&&old!=null&&old.Active(now))
            return s with {ActiveRing=old with {Remaining=0,Until=0,Revision=old.Revision+1}};
        if(mask is <=0 or >=128||BitOperations.PopCount((uint)mask)!=3||old?.Active(now)==true)throw Invalid();
        var gems=ElfFestivalRules.Gems.Where(g=>(mask&(1<<(g.Id-1)))!=0).ToArray();
        string key=string.Concat(gems.Select(g=>g.Name));
        var set=ElfFestivalRules.Sets.Single(x=>x.Key==key);
        var ids=gems.Select(x=>x.Id).ToArray();
        var effects=ids.Append(set.Id).Select(i=>ElfFestivalRules.Effects.Single(e=>e.Id==i)).ToArray();
        if(supported?.Invoke(set.Id,effects.Select(x=>x.Buff).ToArray())!=true)
            throw Invalid("当前角色无法应用宝戒的全部属性，未扣除宝石。");
        costs.AddRange(gems.Select(g=>((uint)g.Item,1)));
        var effect=effects[^1];
        long until=effect.Kind=="expire_time"?now+effect.Limit:0;
        var ring=new Ring(actor,set.Id,ids,until==0?effect.Limit:0,until,(old?.Revision??0)+1);
        ulong bit=1UL<<(set.Id-11);
        var t=s.Tree;
        if(tree)t=t with {CraftToday=t.CraftToday+1,CraftWeek=t.CraftWeek+1,CraftAll=t.CraftAll+1,Sets=t.Sets|bit};
        return s with {Tree=t,ActiveRing=ring,FoundSets=s.FoundSets|bit};
    }
    private static byte[] TreeData(Festival s)
    {
        var data=new byte[238];
        var t=s.Tree;
        foreach(var row in ElfFestivalRules.TreeMissions)
        {
            var mask=row.Group switch {"daily"=>t.DailyMask,"weekly"=>t.WeeklyMask,_=>t.ChallengeMask};
            int pos=13*(row.Group=="challenge"?8+row.Id:row.Id);
            BitConverter.GetBytes(Math.Clamp(t.Count(row,s),0,row.Goal)).CopyTo(data,pos);
            data[pos+12]=(byte)((mask>>row.Id)&1);
        }
        BitConverter.GetBytes(t.Points).CopyTo(data,234);
        return data;
    }
    private static byte[] ForestData(Festival s,int day)
    {
        var data=new byte[24];
        for(int i=0;i<20;i++)data[i]=(byte)((s.Forest.Cleared>>i)&1);
        BitConverter.GetBytes(s.Forest.Available(day)).CopyTo(data,20);
        return data;
    }
    private static byte[] JewelData(Festival s,long now)
    {
        var data=new byte[37];
        BitConverter.GetBytes(4179).CopyTo(data,0);
        BitConverter.GetBytes(JewelAlbum(s.FoundSets)).CopyTo(data,9);
        if(s.ActiveRing is {} ring&&ring.Active(now))
        {
            BitConverter.GetBytes(ring.Gems.Sum(x=>1<<(x-1))).CopyTo(data,5);
            BitConverter.GetBytes(ring.Remaining).CopyTo(data,17);
            BitConverter.GetBytes((int)Math.Clamp(ring.Until,0,int.MaxValue)).CopyTo(data,21);
        }
        return data;
    }
}
