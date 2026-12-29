using System.Text.Json.Serialization;

namespace Serve100.Game;

// 每个角色只保留最近一次普通攻坚的本人记录。换图更新 Run，退图、续团仍按 Instance 累计。
public sealed record LocalTitleRaidVisit(Guid Instance,Guid Run,uint Dungeon,bool FirstPhase,
    bool EnteredOzmaDetour=false,bool Died=false,bool SpentCoin=false,bool ClearedMap=false)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint FiendCoinAreas {get;init;}
}

// 小队编号和顺序由攻坚队目录决定，首位且实际有队员才认定为队长。
public sealed record LocalRaidTitleOfficers(Guid Instance,ushort Commander,ushort Squad1,ushort Squad2,ushort Squad3,ushort Squad4)
{
    public bool LeadsSquad(ushort id)=>id!=0&&(id==Squad1||id==Squad2||id==Squad3||id==Squad4);
    public LocalRaidTitleOfficers? Retained(LocalRaidTitleOfficers current)
    {
        static ushort Same(ushort a,ushort b)=>a==b?a:(ushort)0;
        return current.Instance!=Instance?null:new(Instance,Same(Commander,current.Commander),Same(Squad1,current.Squad1),
            Same(Squad2,current.Squad2),Same(Squad3,current.Squad3),Same(Squad4,current.Squad4));
    }
}

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalTitleRaidVisit? TitleRaidVisit {get;init;}
}

// 只随实际扣除消耗品的事务发布，跨房间保留，不跨局。技能耗晶不会产生此记录。
public sealed record LocalTitleConsumable(Guid Run):IModuleState
{
    public static LocalTitleConsumable? Used(LocalDungeonState? run,LocalAssetsSnapshot before,ushort slot)
    {
        if(run is not {Phase:LocalDungeonPhase.Ready,Definition:{} dungeon}||run.RunId==Guid.Empty)return null;
        if(dungeon.Id is >=62 and <=67)return new(run.RunId);
        if(dungeon.Id!=11000)return null;
        var source=before.Items.Single(r=>r.Location==0&&r.Slot==slot);
        string prefix=$"dungeon-pickup:{run.RunId:N}:";
        return before.Receipts.Values.Any(r=>r.Key.StartsWith(prefix,StringComparison.Ordinal)
            &&r.Grants.Any(g=>g.InstanceId==source.InstanceId))?new(run.RunId):null;
    }
}

public static class LocalTitleDungeon
{
    // 新增通关事实时调用，重放死亡收据和单纯进入楼层不走这里。
    public static LocalCharacter Cleared(LocalCharacter character,LocalDungeonState run,LocalAssetsSnapshot assets,bool usedConsumable=false)
    {
        if(!run.DungeonCleared||run.TitleGmKill||run.CharacterId!=character.Id||run.Definition is not {} map||LocalRaid.IsGate(run.Gate))
            return character;
        foreach(var rule in LocalTitleQuestRules.Catalog)
        {
            if(rule.Type!="condition under clear")continue;
            bool earned=rule.SubType switch
            {
                0 when rule.Data is [var id,-1,>0 and var seconds]=>map.Id==id
                    &&run.ClearElapsedMilliseconds>0&&run.ClearElapsedMilliseconds<=seconds*1000L,
                4 when rule.Quest==6556=>rule.DungeonLimits.Contains((int)map.Id)&&NoCoin(assets,run.RunId),
                13 when rule.Quest==6548=>!usedConsumable&&rule.Data is [var tower,-1,-1,-1]&&map.Id==tower,
                13 when rule.Quest==6557=>!usedConsumable&&rule.DungeonLimits.Contains((int)map.Id),
                6 when rule.Data is [var id,var floor]&&map.Id==id=>rule.Quest switch
                {
                    >=7012 and <=7016=>map.Abaddon&&run.AbaddonEntry?.Run==run.RunId,
                    >=7017 and <=7026=>map.GraveFloor==floor&&run.GraveEntry?.Run==run.RunId,
                    // 6559 还要求指定房间的莫盖拉没有复活，普通通关不能证明。
                    _=>floor==-1&&(rule.Category==3||rule.Quest==6649)
                },
                _=>false
            };
            if(earned)character=LocalTitleQuestRules.Credit(character,rule);
        }
        return character;
    }

    public static LocalCharacter EnterRaid(LocalCharacter character,LocalRaidState raid,LocalDungeonState run)
    {
        if(LocalTitleQuestRules.Catalog.IsDefaultOrEmpty||raid.Instance==Guid.Empty||run.RunId==Guid.Empty
            ||run.CharacterId!=character.Id||run.Definition is not {} map||run.Gate!=raid.Gate
            ||!PaidClassic(raid)&&raid is not ({ValidSiroco:true,Siroco.Single:false} or {ValidOzma:true,Guide.Normal:true}))return character;
        var visit=character.Gameplay.TitleRaidVisit;
        if(visit?.Instance!=raid.Instance)visit=new(raid.Instance,run.RunId,map.Id,false);
        visit=visit with
        {
            Run=run.RunId,Dungeon=map.Id,
            FirstPhase=visit.FirstPhase||raid.BoardPhase==0,
            EnteredOzmaDetour=visit.EnteredOzmaDetour||map.Id is 100000593 or 100000605
        };
        return character with {Gameplay=character.Gameplay with {TitleRaidVisit=visit}};
    }

    public static LocalCharacter RaidFailure(LocalCharacter character,LocalRaidState? raid,LocalDungeonState run,bool spentCoin)
    {
        if(character.Gameplay.TitleRaidVisit is not {} visit||visit.Instance!=raid?.Instance||visit.Run!=run.RunId
            ||run.CharacterId!=character.Id)return character;
        if(spentCoin&&raid?.Classic is {Prey:false,Single:false})
            visit=visit with {FiendCoinAreas=visit.FiendCoinAreas|(1u<<LocalClassicRaidRun.FiendArea(visit.Dungeon))};
        return character with {Gameplay=character.Gameplay with
            {TitleRaidVisit=visit with {Died=true,SpentCoin=visit.SpentCoin||spentCoin}}};
    }

    private static bool PaidClassic(LocalRaidState raid)
        =>raid.ValidClassic&&raid.Classic is {Single:false} route&&raid.PaidEntry==route.Ticket;

    // 只受理本版 ACT 指向该格的 C33。首领还活着时上报反击，死亡包和通用称号上报均不能代替。
    internal static bool FiendCounter(LocalTitleRule rule,LocalCharacter hero,LocalRaidState? raid,LocalDungeonState run)
    {
        if(rule.CounterBosses.IsDefaultOrEmpty||!LocalTitleQuestRules.Catalog.Contains(rule)||run.TitleGmKill
            ||run.CharacterId!=hero.Id||run.Definition is not {} map||run.Scene is not {} room
            ||!run.InitializedRooms.Contains((room.X,room.Y)))return false;
        // 旧 QST 的通关限制 4953/4978 在本版没有入口。只有普通模式的光暗怪物 ACT
        // 仍直接向最后攻击者触发旧反击事件，MAP 中它们是普通怪，不是漩涡兵营的首领。
        bool normal=rule is {Type:"condition under clear",SubType:25};
        if(normal)
        {
            if(run.Gate!=201||map is not {Id:LocalNormalFiend.Dungeon,EntryMaterialId:LocalNormalFiend.Ticket,EntryMaterialCount:1}
                ||!map.Rooms.Any(r=>r.X==room.X&&r.Y==room.Y&&r.MapId==room.MapId))return false;
        }
        else if(raid is not {Classic:{Prey:false,LostAt:0} route,Finished:false,TitleGmClear:false,Timer:{Running:true} clock}
            ||!PaidClassic(raid)||clock.Reported>=raid.Limit||run.Gate!=raid.Gate
            ||LocalClassicRaidRun.FiendArea(map.Id) is <27 or >29
            ||route.Cleared.Contains(map.Id)||!map.IsBossRoom(room)
            ||hero.Gameplay.TitleRaidVisit is not {} visit||visit.Run!=run.RunId
            ||visit.Instance!=raid.Instance||visit.Dungeon!=map.Id)return false;
        int first=LocalDungeonNavigation.ActorBase(run);
        for(int i=0;i<room.Monsters.Length;i++)
            if(room.Monsters[i] is {Dummy:false,BlocksRoom:true,AiScriptIndex:null} boss&&boss.Type==(normal?0:3)
                &&rule.CounterBosses.Contains(boss.Code)&&!run.DeadActors.Contains((ushort)(first+i)))return true;
        return false;
    }

    // 仅普通漩涡在本人已进的战场记实杀。死亡重放、友军和脚本退场已在战斗执行器剔除。
    public static LocalCharacter FiendKill(LocalCharacter hero,LocalRaidState? raid,LocalDungeonState run)
    {
        if(raid is not {Classic.Prey:false,Finished:false,TitleGmClear:false}||!PaidClassic(raid)
            ||run.TitleGmKill||run.CharacterId!=hero.Id||run.Definition is not {} map
            ||hero.Gameplay.TitleRaidVisit is not {} visit||visit.Run!=run.RunId
            ||visit.Instance!=raid.Instance||visit.Dungeon!=map.Id)return hero;
        foreach(var rule in LocalTitleQuestRules.Catalog)
            if(rule is {Type:"hunt monster",Data:[-1,-1,-5,1]}&&rule.DungeonLimits.Contains((int)map.Id))
                hero=LocalTitleQuestRules.Credit(hero,rule);
        return hero;
    }

    // FreshRoot RaidTitleProgress.Finish。旧团本的称号按本人参战地图计算，不共享旁队终点。
    private static LocalCharacter ClassicClear(LocalCharacter hero,LocalClassicRaidRun route,LocalTitleRaidVisit visit)
    {
        uint dungeon=visit.Dungeon;
        if(!route.Cleared.Contains(dungeon))return hero;
        bool final=route.Finished&&(route.Prey?route.Phase==2&&dungeon==5003:dungeon is 291100339 or 291100364);
        foreach(var rule in LocalTitleQuestRules.Catalog)
        {
            if(route.Towers?.LastIntercept==route.LastRun)break; // 援军不重复发放初次阻击进度
            if(rule is {Type:"raid phase clear",SubType:0,Data:[0,3,var limit,13]})
            {
                if(final&&route is {Prey:true,Single:false,Towers:{} towers}&&towers.Owner==hero.Id
                    &&towers.Intercepts>=rule.Goal&&towers.Encounters<=limit)
                    hero=LocalTitleQuestRules.Credit(hero,rule,rule.Goal);
                continue;
            }
            bool earned=rule switch
            {
                {Type:"clear a dungeon",SubType:6}=>Listed(rule,dungeon)&&(route.Prey&&dungeon!=5003||final),
                {Type:"condition under clear",SubType:4}=>!route.Prey&&final&&rule.DungeonLimits.Contains((int)dungeon)
                    &&(visit.FiendCoinAreas&(1u<<LocalClassicRaidRun.FiendArea(dungeon)))==0,
                {Type:"raid phase clear",Data:[0,2,_,12]}=>!route.Prey&&final&&!route.BaseAlert&&route.LostAt==0,
                {Type:"raid phase clear",Data:[0,2,_,11]}=>!route.Prey&&final
                    &&!route.Cleared.Contains(291100349u)&&!route.Cleared.Contains(291100351u),
                {Type:"raid phase clear",Data:[2,3,_,2]}=>route.Prey&&final,
                {Type:"raid phase clear",Data:[1,3,_,14]}=>route.Prey&&final&&!route.Cleared.Contains(5002u),
                {Type:"raid phase clear",Data:[0,3,_,15]}=>route.Prey&&final&&!visit.Died,
                _=>false
            };
            if(earned)hero=LocalTitleQuestRules.Credit(hero,rule);
        }
        return hero with {Gameplay=hero.Gameplay with
            {TitleRaidVisit=route.Finished?null:visit with {Run=Guid.Empty,ClearedMap=true}}};
    }

    // 地图计数只给同局参战者。全团结束时，已经随本人小队打通过其他图的角色也能获得阶段进度。
    public static LocalCharacter RaidCleared(LocalCharacter character,LocalRaidState raid,uint dungeon)
    {
        if(raid.TitleGmClear||raid.LastRun==Guid.Empty||character.Gameplay.TitleRaidVisit is not {} visit
            ||visit.Instance!=raid.Instance)return character;
        bool sameRun=visit.Dungeon==dungeon&&visit.Run==raid.LastRun;
        if(raid.Classic is {} classic)return sameRun&&PaidClassic(raid)?ClassicClear(character,classic,visit):character;
        if(!sameRun&&!(raid.Finished&&visit.ClearedMap))return character;
        bool siroco=raid is {ValidSiroco:true,Siroco.Single:false}&&raid.Siroco.Cleared.Contains(dungeon);
        bool ozma=raid is {ValidOzma:true,Guide.Normal:true}&&raid.Guide.Cleared.Contains(dungeon);
        if(!siroco&&!ozma)return character;
        var roles=raid.TitleOfficers?.Instance==raid.Instance?raid.TitleOfficers:null;
        bool final=raid.Finished&&(siroco?LocalSirocoRun.IsCoffin(dungeon):LocalOzmaRun.IsThrone(dungeon));
        foreach(var rule in LocalTitleQuestRules.Catalog)
        {
            bool earned=rule.Quest switch
            {
                7032=>sameRun&&ozma&&rule.Type=="clear a dungeon"&&rule.SubType==6&&Listed(rule,dungeon),
                _ when !final||rule.Type!="raid phase clear"=>false,
                8728=>siroco,
                8729=>siroco&&roles?.Commander==character.Id,
                8730=>siroco&&roles?.LeadsSquad(character.Id)==true,
                8731=>siroco&&!raid.Siroco!.Cleared.Overlaps([100000243,100000244,100000355,100000356]),
                8732=>siroco&&!raid.Siroco!.Cleared.Overlaps([100000274,100000372]),
                8733=>siroco&&visit.FirstPhase&&!visit.Died,
                7028=>ozma&&visit.FirstPhase&&!visit.EnteredOzmaDetour,
                7029=>ozma&&LocalRaidAuction.Chaos(raid)>=2,
                7030=>ozma,
                7031=>ozma&&roles?.Commander==character.Id,
                7033=>ozma&&visit.FirstPhase&&!visit.SpentCoin,
                _=>false
            };
            if(earned)character=LocalTitleQuestRules.Credit(character,rule);
        }
        return character with {Gameplay=character.Gameplay with
            {TitleRaidVisit=raid.Finished?null:visit with {Run=Guid.Empty,ClearedMap=true}}};
    }

    private static bool Listed(LocalTitleRule rule,uint dungeon)
    {
        for(int i=0;i+1<rule.Data.Length;i+=2)
            if(rule.Data[i]==dungeon&&rule.Data[i+1]==-1)return true;
        return false;
    }

    private static bool NoCoin(LocalAssetsSnapshot assets,Guid run)
    {
        string prefix=$"revive:{run:N}:";
        return !assets.Receipts.Keys.Any(k=>k.StartsWith(prefix,StringComparison.Ordinal));
    }
}
