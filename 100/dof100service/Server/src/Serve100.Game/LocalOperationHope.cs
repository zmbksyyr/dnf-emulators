using System.Collections.Immutable;

namespace Serve100.Game;

// 守住实际房间之间的有向边。普通小地图的连通格会绕过扣疲房，(8,1) 只是客户端 Boss 标记。
public sealed record LocalOperationHopeCell(byte Area,ushort Mission,bool Paid,bool Terminal,ImmutableArray<uint> Exits);
public sealed record LocalHopeMission(byte Area,ImmutableArray<int> Arms,ImmutableArray<int> Holds);
public sealed record LocalOperationHopeMaze(ImmutableDictionary<uint,LocalOperationHopeCell> Cells,uint HiddenRate,uint HiddenTotal)
{
    // 四个隐藏布局未单列权重，命中后用同一随机数的商均分。
    public byte MazeIndex(uint seed)=>seed%HiddenTotal<HiddenRate?(byte)(1+seed/HiddenTotal%4):(byte)0;
}

public static partial class LocalOperationHope
{
    public const int Gate=77;
    public const uint Dungeon=8523;
    public const byte Difficulty=2,MinimumLevel=95;
    // 由 LocalDungeonCatalog 从 dungeonincountinfo.etc 的 8523 组解析后写入（默认 6/30）。
    public static byte DailyLimit {get;private set;}=6;
    public static byte WeeklyLimit {get;private set;}=30;
    public static void SetEntryLimits(long daily,long weekly)
    {
        if(daily is <=0 or >255||weekly is <=0 or >255)
            throw new InvalidDataException("Operation Hope entry limits are outside 1..255");
        DailyLimit=(byte)daily;WeeklyLimit=(byte)weekly;
    }
    public const ushort Quest=6170,Fatigue=4;
    public const string MissionGrade="op hope mission";
    public static bool Supported(uint id)=>id==Dungeon;
    // 跳过往事只记主线，不补 6170 支线。须已解放黑市且剧情推进到乔斯拉接替，
    // 或满级并完成魔界大战和后续主线。进行中或明确未完成的支线仍由原任务结算。
    public static bool StoryEntrance(LocalCharacter character)
    {
        var quests=character.Gameplay.Quests;
        return character.Gameplay.Initialized&&character.Level>=MinimumLevel
            &&!quests.Active.ContainsKey(Quest)&&!quests.Cleared.ContainsKey(Quest)
            &&quests.Cleared.GetValueOrDefault((ushort)6045)!=0
            &&(quests.Cleared.GetValueOrDefault((ushort)6356)!=0||character.Level==100
                &&quests.Cleared.GetValueOrDefault((ushort)6352)!=0&&quests.Cleared.GetValueOrDefault((ushort)12167)!=0);
    }
    public static bool Allowed(LocalCharacter character)=>character.Gameplay.Initialized&&character.Level>=MinimumLevel
        &&(character.Gameplay.Quests.Cleared.GetValueOrDefault(Quest)!=0||StoryEntrance(character));

    private static LocalOperationHopeCell Cell(LocalDungeonDefinition d,LocalDungeonRoom room)
        =>d is {Id:Dungeon,Hope:{} maze}&&maze.Cells.TryGetValue(room.MapId,out var cell)?cell
            :throw new InvalidDataException("Not a playable Operation Hope map");
    public static byte Area(LocalDungeonDefinition d,LocalDungeonRoom room)=>Cell(d,room).Area;
    public static ushort Mission(LocalDungeonDefinition d,LocalDungeonRoom room)=>Cell(d,room).Mission;
    // 仅 C31 已接的本区任务随一条真实 C39 变更。检查器自身的退场无法证明波次结束。
    internal static LocalCharacter AdvanceMission(LocalCharacter character,ILocalQuestCatalog quests,
        LocalDungeonState after,LocalDungeonMonster killed,string key)
    {
        if(after.Gate!=Gate||after.Definition is not {Id:Dungeon,Hope:not null} d||after.Room is not {} room)return character;
        var cell=Cell(d,room);
        if(!character.Gameplay.Quests.Active.TryGetValue(cell.Mission,out var active)||active.Remaining is not [1]
            ||quests.Get(cell.Mission) is not {Grade:MissionGrade,HopeMission:{} rule} quest||rule.Area!=cell.Area)return character;
        LocalQuestsRules.ValidateActive(quest,active);
        var target=LocalQuestHuntTarget.Read(quest,0);
        if(!target.AppliesTo(d.Id,d.Difficulty))return character;
        if(rule.Arms.IsEmpty)
        {
            if(killed.Code!=target.Code||killed.AiScriptIndex is not null)return character;
        }
        else
        {
            if(!rule.Holds.Contains((int)killed.Code)||!room.Monsters.Any(m=>m.Code==target.Code&&Controller(d,m))
                ||!room.Monsters.Any(m=>rule.Arms.Contains((int)m.Code)))return character;
            ushort first=LocalDungeonNavigation.ActorBase(after);
            for(int i=0;i<room.Monsters.Length;i++)
                if(rule.Holds.Contains((int)room.Monsters[i].Code)&&!after.DeadActors.Contains(checked((ushort)(first+i))))return character;
        }
        return LocalQuestsRules.Set(character,quest.Id,active with {Remaining=[0],Receipts=active.Receipts.Add(key)});
    }
    public static bool Paid(LocalDungeonDefinition d,LocalDungeonRoom room)=>Cell(d,room).Paid;
    public static bool Terminal(LocalDungeonDefinition d,LocalDungeonRoom room)
        =>d is {Id:Dungeon,Hope:{} maze}&&maze.Cells.TryGetValue(room.MapId,out var cell)&&cell.Terminal;

    // N29 必须保留原始下标。G_Z、Hidden 的控制对象和四种 QuestClearCheck
    // 由 ACT 观察对应怪物波次，可能不报告自身退场，不能作为向下一片区域开门的敌人。
    public static bool Controller(LocalDungeonDefinition? d,LocalDungeonMonster monster)
        =>d is {Id:Dungeon,Hope:not null}&&monster is {Type:0,Code:107002930 or 107002931
            or 109006519 or 109006520 or 109006521 or 109006522};


    public static LocalDungeonRoom Destination(LocalDungeonState run,byte x,byte y)
    {
        if(run.Gate!=Gate||run.Definition is not {Id:Dungeon,Difficulty:Difficulty,Hope:not null} d||run.Room is not {} from
            ||run.Visited.Count>=8||run.Visited.Contains((x,y))||!run.Visited.Contains((from.X,from.Y))
            ||!run.ClearedRooms.Contains((from.X,from.Y))||run.DungeonCleared)
            throw new InvalidDataException("Operation Hope requires a cleared room and an unvisited destination");
        var to=d.Rooms.SingleOrDefault(r=>r.X==x&&r.Y==y);
        if(to is null||!Cell(d,from).Exits.Contains(to.MapId))
            throw new InvalidDataException("No Operation Hope exit to that room");
        return to;
    }

    // 每一步都从当前房出发。用已提交的 Visited/ClearedRooms 复验唯一的四区八房路径，
    // 不另存一份可能与副本事务、复活或回滚脱节的路线。
    public static bool Won(LocalDungeonState run)
    {
        if(run.Gate!=Gate||run.Definition is not {Id:Dungeon,Difficulty:Difficulty,Hope:not null} d
            ||run.Room is not {} end||!Terminal(d,end)||run.Visited.Count!=8||!run.Visited.SetEquals(run.ClearedRooms))
            return false;
        var left=d.Rooms.Where(r=>run.Visited.Contains((r.X,r.Y))).ToDictionary(r=>r.MapId);
        var room=d.Start;
        int paid=0;
        for(int step=0;step<8;step++)
        {
            if(!left.Remove(room.MapId))return false;
            var cell=Cell(d,room);
            if(cell.Paid)paid|=1<<cell.Area;
            if(step==7)return room.MapId==end.MapId&&room.X==end.X&&room.Y==end.Y&&left.Count==0
                &&System.Numerics.BitOperations.PopCount((uint)paid)==4;
            LocalDungeonRoom? next=null;
            foreach(uint id in cell.Exits)
                if(left.TryGetValue(id,out var target))
                {
                    if(next is not null)return false;
                    next=target;
                }
            if(next is null)return false;
            room=next;
        }
        return false;
    }
}
