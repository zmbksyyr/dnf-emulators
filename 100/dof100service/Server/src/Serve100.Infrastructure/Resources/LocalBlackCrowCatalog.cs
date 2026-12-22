using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 PVF 读取黑鸦之境：单人 100002663 第一套迷宫（成品服抓包走的那一套）、四人普通 100000521 同一套布局、传送边、
/// 暗黑骑士/追随者/可救援 APC 的地图与权重（etc/semiraid/blackpurgatory/blackpurgatory.etc）。
/// </summary>
public static class LocalBlackCrowCatalog
{
    private const string Rules="etc/semiraid/blackpurgatory/blackpurgatory.etc";
    // [start map] 列了 15 个候选点，成品服单人开局落在 (3,0)。只有一次抓包，未见其它起点。
    private const byte StartX=3,StartY=0;

    public static LocalBlackCrowRules? Load(PvfResourceProvider resources)
    {
        const int budget=1048576;
        try
        {
            var dungeons=resources.ReadIndex("dungeon",budget);
            var maps=resources.ReadIndex("map",budget);
            var monsters=resources.ReadIndex("monster",budget);
            string rules=resources.ReadText(Rules,budget);
            if(Read(LocalBlackCrowRules.DungeonId,LocalBlackCrowRules.SingleMode) is not {} single)return null;
            // 普通模式资源不全时只关掉组队，不影响单人。
            LocalBlackCrowRules? party=null;
            try{party=Read(LocalBlackCrowRules.PartyDungeonId,LocalBlackCrowRules.PartyMode);}
            catch(Exception e) when(e is InvalidDataException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException){}
            return single with {Party=party};

            LocalBlackCrowRules? Read(uint id,ushort mode)
            {
            string text=resources.ReadText(dungeons.Entries[id],budget);
            var parsed=LocalDungeonCatalog.ParseDefinition(id,text,
                map=>resources.ReadDungeonMapText(maps.Entries[map],budget),code=>monsters.Entries.ContainsKey(code),mazeIndex:0,mainline:true);
            var start=parsed?.Rooms.SingleOrDefault(r=>r.X==StartX&&r.Y==StartY);
            if(parsed is null||start is null)return null;
            // PVF 声明 [no fatigue]，抓包整局疲劳不变。
            var definition=parsed with {Start=start,Warps=Warps(text,parsed),EntryFatigueCost=0,RoomFatigueCost=0};
            return Parse(definition,Values(text,"coin limit").Single(),rules,mode);
            }
        }
        catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or InvalidOperationException
            or FormatException or OverflowException)
        {return null;}
    }

    internal static LocalBlackCrowRules Parse(LocalDungeonDefinition definition,int coins,string rules,ushort mode=LocalBlackCrowRules.SingleMode)
    {
        string section=mode==LocalBlackCrowRules.SingleMode?Between(rules,"[single]","[/maze specific info]"):Between(rules,"[normal]","[guide]");
        string maze=Between(section,"[maze]","[/maze]");
        var weights=Values(rules,"fix map apc enter rate").Chunk(6).Where(r=>r.Length==6&&r[0]==mode)
            .Select(r=>new LocalBlackCrowApc(checked((uint)r[1]),r[3],r[4])).ToImmutableArray();
        var followers=Values(rules,"follower monster index").Chunk(2).Where(r=>r.Length==2&&r[0]==mode).Select(r=>checked((uint)r[1])).ToImmutableHashSet();
        uint select=checked((uint)Values(rules,"select map apc enter rate").Chunk(2).Single(r=>r[0]==mode)[1]);
        var dark=Values(maze,"dark monster map index").Select(v=>checked((uint)v)).ToImmutableHashSet();
        uint selectMap=checked((uint)Values(maze,"select map index for apc").Single()),fixMap=checked((uint)Values(maze,"fix map index for apc").Single());
        if(weights.Sum(w=>w.Weight)<=0||weights.Any(w=>w.Weight<0||w.Uses<=0)||followers.IsEmpty||dark.IsEmpty||coins<0
            ||!dark.Add(selectMap).Add(fixMap).All(map=>definition.Rooms.Any(r=>r.MapId==map)))
            throw new InvalidDataException("Black Purgatory rules do not match their maze");
        return new(definition,coins,dark,followers,selectMap,select,fixMap,weights){Mode=mode};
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
