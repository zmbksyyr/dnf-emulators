using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Prepared before admission. Get performs no resource IO on the session owner.
public sealed class LocalTutorialCatalog(PvfResourceProvider resources):ILocalTutorialCatalog
{
    private ImmutableDictionary<byte,LocalTutorialDefinition>? _definitions;
    public LocalTutorialDefinition? Get(byte job)=>(_definitions??throw new InvalidOperationException("Tutorial catalog is not prepared")).GetValueOrDefault(job);
    public int Prepare()
    {
        if(_definitions is not null)return _definitions.Count;
        const int budget=1024*1024;
        string flow=resources.ReadText("etc/tutorial/tutorialflow.etc",budget);
        var dungeonIndex=resources.ReadIndex("dungeon",budget).Entries;
        var maps=resources.ReadIndex("map",budget).Entries;
        var monsters=resources.ReadIndex("monster",budget).Entries;
        var aics=resources.ReadIndex("aicharacter",budget).Entries;
        var result=ImmutableDictionary.CreateBuilder<byte,LocalTutorialDefinition>();
        string[] jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","ds swordman","creator","at swordman","knight","demonic lancer","at priest","gun blader"];
        foreach(Match row in Regex.Matches(flow,@"(?is)\[tutorial flow\](.*?)\[/tutorial flow\]"))
        {
            string text=row.Groups[1].Value;
            var jobName=Regex.Match(text,@"^\s*`\[([^\]]+)\]`",RegexOptions.Singleline);
            int job=Array.IndexOf(jobs,jobName.Groups[1].Value);
            if(job<0||result.ContainsKey((byte)job))throw new InvalidDataException("Unknown or duplicate tutorial job");
            uint id=Number(text,@"\[dungeon index\]\s*(\d+)");
            var town=Regex.Match(text,@"\[town\]\s*(\d+)\s+(\d+)",RegexOptions.IgnoreCase);
            var pos=Regex.Match(text,@"\[startPos\]\s*(\d+)\s+(\d+)",RegexOptions.IgnoreCase);
            if(!town.Success||!pos.Success)throw new InvalidDataException("Tutorial return point is missing");
            Add((byte)job,id,new(checked((byte)Parse(town.Groups[1].Value)),checked((byte)Parse(town.Groups[2].Value)),
                checked((ushort)Parse(pos.Groups[1].Value)),checked((ushort)Parse(pos.Groups[2].Value)),5),text);
        }
        // Native 04F210A0/02B4A6AD: these jobs have a built-in fallback rather
        // than a tutorialflow row. The local empty-cell policy below is separate.
        if(!result.ContainsKey(9))Add(9,10001,new(38,0,1677,222,5),"native-timegate-9");
        if(!result.ContainsKey(10))Add(10,10002,new(38,0,1677,222,5),"native-timegate-10");
        _definitions=result.ToImmutable();return _definitions.Count;
        void Add(byte job,uint id,LocalTownPoint point,string source)
        {
            if(!dungeonIndex.TryGetValue(id,out var path))throw new InvalidDataException("Tutorial dungeon is absent");
            string raw=resources.ReadText(path,budget);
            if(!Regex.IsMatch(raw,@"\[tutorial dungeon\]\s*1\b",RegexOptions.IgnoreCase))throw new InvalidDataException("Not a tutorial dungeon");
            string parsed=raw;
            if(job is 9 or 10)parsed=NormalizeTimegate(id,raw);
            var mapTexts=new Dictionary<uint,string>();
            var dungeon=LocalDungeonCatalog.ParseDefinition(id,parsed,map=>maps.TryGetValue(map,out var mapPath)
                ?mapTexts[map]=resources.ReadDungeonMapText(mapPath,budget):throw new InvalidDataException("Tutorial map is absent"),code=>monsters.ContainsKey(code),
                // 部分职业的开场靠地图 APC 推进（男枪手 10443、圣职者 22005/22006、魔枪士 65004），不下发会卡在该房。
                knownAic:code=>aics.ContainsKey(code))
                ??throw new InvalidDataException("Tutorial maze is absent");
            dungeon=ReleaseScriptHelpers(dungeon,mapTexts,code=>resources.ReadText(monsters[code],budget));
            // Opening scenes use their client scripts; ordinary economy pools
            // must not be invented for an opening that has no clear reward.
            // Independent world materials also require DisableDrops; tutorial
            // definitions are not members of their frozen ordinary source pool.
            dungeon=dungeon with {UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,DisableDrops=true,DisableClearReward=true};
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source+"\n"+raw+"\n"+dungeon.ResourceHash)));
            result.Add(job,new(job,dungeon,point,hash));
        }
    }
    // 开场地图把剧本辅助物摆在可走区域之外（Y<0），如女圣职者 57802/57803 的 63821
    // （[fixture]、90 万倍血）、枪剑士 70577 的任务假人 70216、魔枪士起始房 61030 的 66013。
    // 玩家打不到，客户端不报死亡，按阻塞行算房间就永远不能换房。非终点房的屏幕外行与
    // 任意房的 [fixture] 行不计阻塞；终点房里会走进场的剧情 Boss/假 Boss 保持阻塞。
    public static LocalDungeonDefinition ReleaseScriptHelpers(LocalDungeonDefinition dungeon,
        IReadOnlyDictionary<uint,string> mapTexts,Func<uint,string> monsterText)
    {
        const string row=@"(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(\d+)\s+(\d+)\s+`([^`]+)`\s+`([^`]+)`(?:\s+`([^`]+)`)?";
        var fixtures=new Dictionary<uint,bool>();
        bool Fixture(uint code)
        {
            if(!fixtures.TryGetValue(code,out bool value))
                fixtures[code]=value=Regex.Match(monsterText(code),@"(?is)\[category\](.*?)\[/category\]").Groups[1].Value.Contains("`[fixture]`",StringComparison.OrdinalIgnoreCase);
            return value;
        }
        LocalDungeonRoom Release(LocalDungeonRoom room)
        {
            int placed=room.Monsters.Count(m=>m.AiScriptIndex is null);
            if(placed==0)return room;
            var body=Regex.Match(mapTexts[room.MapId],@"(?is)\[monster\](.*?)\[/monster\]");
            var rows=Regex.Matches(body.Groups[1].Value,row).ToArray();
            if(rows.Length!=placed)throw new InvalidDataException("Tutorial monster rows differ from the parsed room");
            bool terminal=room.X==dungeon.BossX&&room.Y==dungeon.BossY;
            // 91210.act 的整场电影 5210 只 DESTROY 行 4，另外五名追兵只移动和说话。
            // 保留全部生成行及演员编号，清房不等这些演员的死亡包。
            bool empire=terminal&&dungeon.Id==7118&&room.MapId==91210&&room.Monsters is
                [{Code:107000122},{Code:107000122},{Code:107000122},{Code:107000122},{Code:107000125,Type:3},{Code:107000123}];
            var monsters=room.Monsters.ToBuilder();
            for(int i=0;i<rows.Length;i++)
            {
                if(uint.Parse(rows[i].Groups[1].Value,CultureInfo.InvariantCulture)!=monsters[i].Code)
                    throw new InvalidDataException("Tutorial monster row order differs from the parsed room");
                bool offscreen=int.Parse(rows[i].Groups[5].Value,CultureInfo.InvariantCulture)<0;
                if(monsters[i].BlocksRoom&&(offscreen&&!terminal||empire&&i!=4||Fixture(monsters[i].Code)))
                    monsters[i]=monsters[i] with {BlocksRoom=false};
            }
            return room with {Monsters=monsters.ToImmutable()};
        }
        var rooms=dungeon.Rooms.Select(Release).ToImmutableArray();
        var start=rooms.Single(r=>r.X==dungeon.Start.X&&r.Y==dungeon.Start.Y);
        return dungeon with {Rooms=rooms,Start=start};
    }
    public static string NormalizeTimegate(uint id,string raw)
    {
        if(id is not (10001 or 10002))throw new InvalidDataException("Unknown timegate fallback");
        // Explicit local compatibility policy: this resource declares an empty
        // start cell (0,0). Enter its first declared map (1,0), without guessing
        // an absent map ID or editing PVF. Other malformed layouts fail closed.
        var specs=Regex.Matches(raw,@"`map`\s+(\d+)\s+(\d+)\s+(\d+)").ToArray();
        int count=id==10001?6:7;
        if(specs.Length!=count||specs.Where((m,i)=>Parse(m.Groups[1].Value)!=i+1||Parse(m.Groups[2].Value)!=0).Any()
            ||!Regex.IsMatch(raw,@"\[start map\]\s*0\s+0\s*\[/start map\]",RegexOptions.IgnoreCase))
            throw new InvalidDataException("Unsupported timegate empty-start layout");
        return Regex.Replace(raw,@"(\[start map\]\s*)0\s+0(\s*\[/start map\])","${1}1 0${2}",RegexOptions.IgnoreCase);
    }
    private static uint Number(string text,string pattern)
    {var match=Regex.Match(text,pattern,RegexOptions.IgnoreCase);return match.Success?Parse(match.Groups[1].Value):throw new InvalidDataException("Tutorial field is missing");}
    private static uint Parse(string value)=>uint.Parse(value,CultureInfo.InvariantCulture);
}
