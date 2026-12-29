namespace Serve100.Game;

// 阿文图斯的实际战斗顺序为基座首领、内层受害者、返回原场景后的剧情清场。
// 只有最后一个格子需要两张地图的死亡凭据，不能将此条件施加到前四个房间。
public static class LocalChaosStory
{
    public const ushort Quest=12424;
    public const uint Dungeon=100002484,Outer=100003323,Inner=100003348;

    public static bool IsInner(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:Dungeon,MazeIndex:0,BossX:0,BossY:0}
            &&definition.QuestConnections.SetEquals([Quest])
            &&room is {MapId:Inner,X:0,Y:0,IndependentStage:true,Companions.Length:0,
                Monsters:[{Code:109013004,Type:0,Dummy:false,BlocksRoom:true},{Code:75099,Type:0,BlocksRoom:false}]};

    public static bool IsRoom(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>room is {MapId:Outer,X:0,Y:0,Companions.Length:0,TransitionDeaths:[0],CinematicLayer:{} layer,
                Monsters:[{Code:109012976,Type:3,BlocksRoom:true,Dummy:false},
                    {Code:109012883,Type:0,BlocksRoom:true},{Code:109012884,Type:0,BlocksRoom:true},
                    {Code:109012887,Type:0,BlocksRoom:true},{Code:109012888,Type:0,BlocksRoom:true},
                    {Code:109013064,Type:0,BlocksRoom:false},{Code:75099,Type:3,BlocksRoom:false,Dummy:true}]}
            &&IsInner(definition,layer)&&room.CinematicDestroys.Length==5
            &&room.CinematicDestroys.All(r=>r is {Movie:12976,TriggerIndex:0,Hash.Length:64})
            &&room.CinematicDestroys.Select(r=>r.Index).SequenceEqual(new byte[]{1,2,3,4,6});

    public static bool Returned(LocalDungeonState run)
        =>run is {Phase:LocalDungeonPhase.Ready,InCinematicLayer:false,TransitionMode:2,LastLayerSequence:not null,Room:{} room}
            &&IsRoom(run.Definition,room)&&run.InitializedRooms.Contains((room.X,room.Y))
            &&run.InitializedLayers.Contains((room.X,room.Y));

    private static ushort First(LocalDungeonState run,LocalDungeonRoom room)
        =>LocalDungeonNavigation.ActorBase(run with {Room=room});

    // 两层各自的第 0 行才是真实战斗。用已有读回路径检查完整输入、奖励和 actor 的归属。
    private static long Battle(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom room)
    {
        ushort actor=First(run,room);
        var result=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor,false);
        if(result.Actor!=actor||result.RoomCleared||result.DungeonCleared)
            throw new InvalidDataException("Aventus battle death must precede the return scene");
        return assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,actor)].Revision;
    }

    public static bool MayTransfer(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!run.Current(account)||!assets.Current(account)||run is not {Phase:LocalDungeonPhase.Ready,Room:{} room,Death:null}
            ||!IsRoom(run.Definition,room)||run.DungeonCleared||!run.InitializedRooms.Contains((room.X,room.Y))
            ||run.InCinematicLayer!=run.InitializedLayers.Contains((room.X,room.Y)))return false;
        if(!run.DeadActors.Contains(First(run,room)))return false;
        long first=Battle(account,assets,run,room);
        if(!run.InCinematicLayer)return true;
        var layer=room.CinematicLayer!;
        return run.DeadActors.Contains(First(run,layer))&&Battle(account,assets,run,layer)>first;
    }

    public static void ValidateReturn(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!Returned(run)||!run.Current(account)||!assets.Current(account))
            throw new InvalidDataException("Aventus requires a loaded return from its combat layer");
        ValidateBattles(account,assets,run,run.Room!,long.MaxValue);
    }

    private static void ValidateBattles(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,long before)
    {
        long first=Battle(account,assets,run,room);
        long second=Battle(account,assets,run,room.CinematicLayer!);
        if(first>=second||second>=before)throw new InvalidDataException("Aventus return death sequence is invalid");
    }

    // 12974 和 12976 都可删除代理，12976 还会再次删除首领。回显没有游戏事实。
    public static bool AcknowledgeProxy(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonDeathCommand report)
    {
        if(run is not {Room:{} room,Phase:LocalDungeonPhase.Ready or LocalDungeonPhase.Loading,Death:null}
            ||!IsRoom(run.Definition,room)||!run.Current(account)||!assets.Current(account)
            ||!run.InitializedRooms.Contains((room.X,room.Y))||report.GmAuthorized
            ||report.ReportedOwnerKey!=ushort.MaxValue||report.CompleteBody.Length!=74
            ||!LocalDungeonCombatRules.BodyMatches(report)||report.CompleteBody[30]!=0)return false;
        ushort first=First(run,room);
        if(!run.DeadActors.Contains(first))return false;
        bool proxy=report.ActorKey==first+5&&(report.CompleteBody[68]==7
            ||!run.InCinematicLayer&&run.Phase==LocalDungeonPhase.Ready&&report.CompleteBody[68]==0);
        bool repeated=report.ActorKey==first&&report.CompleteBody[68]==7&&Returned(run);
        if(!proxy&&!repeated)return false;
        if(Returned(run))ValidateReturn(account,assets,run);
        else _=Battle(account,assets,run,room);
        return true;
    }

    public static bool AllowDeath(LocalDungeonState run,LocalDungeonRoom room,int index,LocalDungeonDeathCommand report)
    {
        if(run.Definition?.Id!=Dungeon||room.MapId is not (Outer or Inner))return true;
        if(run.Phase!=LocalDungeonPhase.Ready||run.Death is not null||report.GmAuthorized
            ||!run.InitializedRooms.Contains((room.X,room.Y))||!LocalDungeonCombatRules.BodyMatches(report)
            ||report.ActorKey!=First(run,room)+index)return false;
        if(index==0)
        {
            bool current=IsInner(run.Definition,room)?run.InCinematicLayer&&run.InitializedLayers.Contains((room.X,room.Y))
                :IsRoom(run.Definition,room)&&!run.InCinematicLayer&&!run.InitializedLayers.Contains((room.X,room.Y));
            // 普通战斗仍由通用战斗校验归属、伤害和奖励，禁止零行的无主清场替代。
            return current&&(report.ReportedOwnerKey!=ushort.MaxValue||report.CompleteBody[30]>0);
        }
        return IsRoom(run.Definition,room)&&Returned(run)&&index is 1 or 2 or 3 or 4 or 6
            &&(LocalDungeonCinematicDestroy.Matches(report)||LocalDungeonCinematicDestroy.Killed(report));
    }

    public static void ValidateCommitted(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result,LocalRewardReceipt receipt)
    {
        if(run.Definition?.Id!=Dungeon||room.MapId is not (Outer or Inner))return;
        if(!IsRoom(run.Definition,room)&&!IsInner(run.Definition,room)
            ||receipt.Key!=LocalDungeonCombatRules.DeathKey(run,room,input.Actor)||result.Actor!=input.Actor)
            throw new InvalidDataException("Aventus combat layer is not bound to its quest");
        int index=input.Actor-First(run,room);
        if(index==0)
        {
            if(input.Source!=LocalDungeonCombatRules.Source||input.Version==LocalDungeonCombatRules.UnattributedVersion
                ||input.CleanupBossActor!=0||input.ScriptTerminal is not null||input.StormCleanup is not null
                ||result.RoomCleared||result.DungeonCleared)
                throw new InvalidDataException("Aventus requires a combat death for each real actor");
            return;
        }
        if(room.MapId!=Outer||index is not (1 or 2 or 3 or 4 or 6)
            ||input.ScriptTerminal is not {QuestId:Quest,Cinematic:{Movie:12976,TriggerIndex:0} rule}
            ||rule.Index!=index||rule!=LocalDungeonCinematicDestroy.Rule(room,index))
            throw new InvalidDataException("Aventus ending requires a bound movie removal");
        ValidateBattles(account,assets,run,room,receipt.Revision);
    }
}
