using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 PVF 读取黑鸦之境：单人 100002663、四人普通 100000521 的三套迷宫、传送边、
/// 暗黑骑士/追随者/可救援 APC 的地图与权重（etc/semiraid/blackpurgatory/blackpurgatory.etc）。
/// </summary>
public static class LocalBlackCrowCatalog
{
    private const string Rules="etc/semiraid/blackpurgatory/blackpurgatory.etc";

    public static LocalBlackCrowRules? Load(PvfResourceProvider resources,LocalPvfItemTemplates? items=null)
    {
        const int budget=1048576;
        try
        {
            var dungeons=resources.ReadIndex("dungeon",budget);
            var maps=resources.ReadIndex("map",budget);
            var monsters=resources.ReadIndex("monster",budget);
            string rules=resources.ReadText(Rules,budget);
            // 入场日/周次数取 dungeonincountinfo.etc 中四座黑鸦副本的组（当前 1/0/2 → 日1周2）。
            int[] counts=Values(resources.ReadText("etc/dungeonetc/dungeonincountinfo.etc",budget),"dungeon incount info");
            bool limitsSet=false;
            for(int at=0;at<counts.Length;)
            {
                if(at+1>=counts.Length)throw new InvalidDataException("Truncated dungeon incount group");
                int length=counts[at+1];
                if(length<=0||at+length+5>counts.Length)throw new InvalidDataException("Invalid dungeon incount group");
                if(counts[at]==0&&LocalBlackCrowCounts.Dungeons.All(id=>counts.AsSpan(at+2,length).Contains((int)id)))
                {
                    if(length!=LocalBlackCrowCounts.Dungeons.Length)
                        throw new InvalidDataException("Black Purgatory entry group changed");
                    LocalBlackCrowCounts.SetEntryLimits(counts[at+2+length],counts[at+4+length]);
                    limitsSet=true;
                }
                at+=length+5;
            }
            if(!limitsSet)throw new InvalidDataException("Black Purgatory entry limits are absent");
            foreach(uint id in new[]{LocalBlackCrowCounts.EntryTicket,LocalBlackCrowCounts.BothTicket,LocalBlackCrowCounts.CardTicket})
            {
                try{items?.Prepare([id]);}
                catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or OverflowException){}
            }
            if(Read(LocalBlackCrowRules.DungeonId,LocalBlackCrowRules.SingleMode) is not {} single)return null;
            return single with
            {
                Party=Optional(LocalBlackCrowRules.PartyDungeonId,LocalBlackCrowRules.PartyMode),
                Guide=Optional(LocalBlackCrowRules.GuideDungeonId,LocalBlackCrowRules.GuideMode),
                Squad=Optional(LocalBlackCrowRules.SquadDungeonId,LocalBlackCrowRules.SquadMode)
            };
            LocalBlackCrowRules? Optional(uint id,ushort mode)
            {
                try{return Read(id,mode);}
                catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
                {return null;}
            }

            LocalBlackCrowRules? Read(uint id,ushort mode)
            {
                string text=resources.ReadText(dungeons.Entries[id],budget);
                bool linear=mode is LocalBlackCrowRules.GuideMode or LocalBlackCrowRules.SquadMode;
                var cards=ReadCards(resources,id,items);
                LocalBlackCrowRules ReadMaze(int index)
                {
                    var parsed=LocalDungeonCatalog.ParseDefinition(id,text,
                        map=>resources.ReadDungeonMapText(maps.Entries[map],budget),code=>monsters.Entries.ContainsKey(code),mazeIndex:index,mainline:true);
                    if(parsed is null)throw new InvalidDataException("Black Purgatory layout missing");
                    // 保留 N29 触发器的槽位和编号；BreakInMonsterTrigger / RescueApcTrigger 不可选中，不要求击杀。
                    var rooms=parsed.Rooms.Select(r=>r with {Monsters=r.Monsters.Select(m=>m.Code is 109012125 or 109012126
                        ?m with {BlocksRoom=false}:m).ToImmutableArray()}).ToImmutableArray();
                    // 成品服单人起点 (3,0)，普通按典藏版首房 (0,1)，开放前置救援岔路。
                    var start=rooms.Single(r=>linear?r.X==0&&r.Y==0:mode==LocalBlackCrowRules.SingleMode?r.X==3&&r.Y==0:r.X==0&&r.Y==1);
                    if(linear&&(rooms.Length!=11||parsed.BossX!=10||parsed.BossY!=0||rooms.Any(r=>r.Y!=0||r.X>10)))
                        throw new InvalidDataException("Invalid Black Purgatory linear route");
                    // PVF 声明 [no fatigue]，抓包整局疲劳不变。
                    var definition=parsed with {Start=start,Rooms=rooms,Warps=linear?[]:Warps(text,parsed),EntryFatigueCost=0,RoomFatigueCost=0,DedicatedDropsOnly=true,SelectableDifficulties=[parsed.Difficulty]};
                    return Parse(definition,Values(text,"coin limit").Single(),rules,mode,index) with {Cards=cards};
                }
                return ReadMaze(0) with {Alternates=linear?[ReadMaze(1)]:[ReadMaze(1),ReadMaze(2)]};
            }
        }
        catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or InvalidOperationException
            or FormatException or OverflowException)
        {return null;}
    }

    internal static LocalBlackCrowRules Parse(LocalDungeonDefinition definition,int coins,string rules,ushort mode=LocalBlackCrowRules.SingleMode,int index=0)
    {
        bool linear=mode is LocalBlackCrowRules.GuideMode or LocalBlackCrowRules.SquadMode;
        string section=mode switch
        {
            LocalBlackCrowRules.SingleMode=>Between(rules,"[single]","[/maze specific info]"),
            LocalBlackCrowRules.GuideMode=>Between(rules,"[guide]","[squad]"),
            LocalBlackCrowRules.SquadMode=>Between(rules,"[squad]","[single]"),
            _=>Between(rules,"[normal]","[guide]")
        };
        string maze=section.Split("[maze]",StringSplitOptions.None).Skip(1+index).First().Split("[/maze]",StringSplitOptions.None)[0];
        var weights=Values(rules,"fix map apc enter rate").Chunk(6).Where(r=>r.Length==6&&r[0]==mode)
            .Select(r=>new LocalBlackCrowApc(checked((uint)r[1]),r[3],r[4],r[5])).ToImmutableArray();
        var knights=Values(rules,"dark monster index").Chunk(2).Where(r=>r.Length==2&&r[0]==mode).Select(r=>checked((uint)r[1])).ToImmutableHashSet();
        var followers=Values(rules,"follower monster index").Chunk(2).Where(r=>r.Length==2&&r[0]==mode).Select(r=>checked((uint)r[1])).ToImmutableHashSet();
        uint select=linear?0:checked((uint)Values(rules,"select map apc enter rate").Chunk(2).Single(r=>r[0]==mode)[1]);
        var dark=linear?ImmutableHashSet<uint>.Empty:Values(maze,"dark monster map index").Select(v=>checked((uint)v)).ToImmutableHashSet();
        uint selectMap=linear?0:checked((uint)Values(maze,"select map index for apc").Single()),fixMap=checked((uint)Values(maze,"fix map index for apc").Single());
        if(weights.Sum(w=>w.Weight)<=0||weights.Any(w=>w.Weight<0||w.Uses<=0||w.CooldownMs<=0)||followers.IsEmpty||knights.IsEmpty||coins<0
            ||!linear&&(dark.IsEmpty||!definition.Rooms.Any(r=>r.MapId==selectMap))
            ||!dark.Add(fixMap).All(map=>definition.Rooms.Any(r=>r.MapId==map)))
            throw new InvalidDataException("Black Purgatory rules do not match their maze");
        return new(definition,coins,dark,followers,selectMap,select,fixMap,weights){Mode=mode,Knights=knights};
    }

    private static ImmutableArray<LocalExileRewards> ReadCards(PvfResourceProvider resources,uint dungeon,LocalPvfItemTemplates? items)
    {
        const int budget=1048576;
        var stacks=resources.ReadCommerceIndex("stackable").Entries;
        var rows=LocalGameplayResourceText.Section(resources.ReadText("etc/dungeonspecialreward.etc",budget),"dungeon special reward add");
        var row=LocalGameplayResourceText.Blocks(rows,"dungeon").Single(b=>Regex.IsMatch(b,@"^\s*"+dungeon+@"\s"));
        int[] values=LocalGameplayResourceText.Integers(row).ToArray();
        // The source row is 0/1/1. Apply the server weekly allowance only to the prepared decks.
        if(values is not [_,0,1,1,..])throw new InvalidDataException("Black Purgatory reward limits changed");
        // 0 基础牌每行 8 列，1 网吧/队伍牌多一列，4 活动牌另算。黑鸦按进度抽一张，再各抽一次盒内的独立 [etc] 池。
        var decks=Enumerable.Range(0,5).Select(_=>ImmutableArray.CreateBuilder<LocalExileCard>()).ToArray();
        for(int at=4;at<values.Length;)
        {
            if(values.Length-at<8||values[at+4] is <0 or >4||values[at+5]<=0||values[at+7]!=1)
                throw new InvalidDataException("Malformed Black Purgatory card");
            int kind=values[at+1];
            if(kind==0)
            {
                var item=resources.ReadText(stacks[checked((uint)values[at])],budget);
                var groups=LocalGameplayResourceText.Blocks(LocalGameplayResourceText.Section(item,"booster info"),"etc").Select(g=>
                {
                    var n=LocalGameplayResourceText.Integers(g).ToArray();
                    if(n.Length<4||(n.Length-1)%3!=0||n[0]!=1||n.Any(v=>v<=0))throw new InvalidDataException("Invalid Black Purgatory booster");
                    return new LocalExileGroup(1,n.Skip(1).Chunk(3).Select(c=>new LocalExileChoice((uint)c[0],(uint)c[1],(uint)c[2])).ToImmutableArray());
                }).ToImmutableArray();
                if(groups.Length is <2 or >3)throw new InvalidDataException("Missing Black Purgatory booster pool");
                decks[values[at+4]].Add(new((uint)values[at+5],groups));
            }
            at+=kind==1?9:8;
        }
        if(decks.Any(d=>d.Sum(c=>(long)c.Weight)!=10000))throw new InvalidDataException("Invalid Black Purgatory stage weight");
        var result=decks.Select((d,i)=>new LocalExileRewards(1,(byte)values[2],0,d.ToImmutable(),[],[], 
            $"crow:card:{dungeon}:{i}")).ToImmutableArray();
        if(items is not null)
            foreach(var id in result.SelectMany(r=>r.Items).Distinct())items.PrepareGm(id);
        return result;
    }

    internal static ImmutableArray<LocalDungeonWarp> Warps(string text,LocalDungeonDefinition definition)
    {
        string body=Between(text,"[warp map condition]","[/warp map condition]");
        var rows=Regex.Matches(body,@"\[source grid pos\]\s+(\d+)\s+(\d+)\s+\[dest grid pos\]\s+(\d+)\s+(\d+)");
        var warps=rows.Select(m=>new LocalDungeonWarp(At(m,1),At(m,2),At(m,3),At(m,4))).Distinct().ToImmutableArray();
        bool Known(byte x,byte y)=>definition.Rooms.Any(r=>r.X==x&&r.Y==y);
        if(warps.IsEmpty||warps.Any(w=>!Known(w.SourceX,w.SourceY)||!Known(w.DestinationX,w.DestinationY)))
            throw new InvalidDataException("Black Purgatory warp leaves its maze");
        return warps;
        static byte At(Match m,int group)=>byte.Parse(m.Groups[group].Value,CultureInfo.InvariantCulture);
    }

    private static string Between(string text,string open,string close)
    {
        int from=text.IndexOf(open,StringComparison.OrdinalIgnoreCase);
        int to=from<0?-1:text.IndexOf(close,from+open.Length,StringComparison.OrdinalIgnoreCase);
        return to<0?throw new InvalidDataException("Resource block is missing: "+open):text[(from+open.Length)..to];
    }
    private static int[] Values(string text,string tag)
    {
        var match=Regex.Match(text,@"(?m)^\["+Regex.Escape(tag)+@"\]\s*([-\d\s]+)");
        return match.Success?match.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .Select(v=>int.Parse(v,CultureInfo.InvariantCulture)).ToArray():throw new InvalidDataException("Resource section is missing: "+tag);
    }
}
