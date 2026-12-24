using System.Text.Json.Serialization;

namespace Serve100.Game;

// 每个角色只保留最近一次普通攻坚的本人记录。换图更新 Run，退图、续团仍按 Instance 累计。
public sealed record LocalTitleRaidVisit(Guid Instance,Guid Run,uint Dungeon,bool FirstPhase,
    bool EnteredOzmaDetour=false,bool Died=false,bool SpentCoin=false,bool ClearedMap=false);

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
            ||raid is not ({ValidSiroco:true,Siroco.Single:false} or {ValidOzma:true,Guide.Normal:true}))return character;
        var visit=character.Gameplay.TitleRaidVisit;
        if(visit?.Instance!=raid.Instance)visit=new(raid.Instance,run.RunId,map.Id,false);
        visit=visit with
        {
            Run=run.RunId,Dungeon=map.Id,
            FirstPhase=visit.FirstPhase||(raid.Siroco?.Phase??raid.Guide.Phase)==0,
            EnteredOzmaDetour=visit.EnteredOzmaDetour||map.Id is 100000593 or 100000605
        };
        return character with {Gameplay=character.Gameplay with {TitleRaidVisit=visit}};
    }

    public static LocalCharacter RaidFailure(LocalCharacter character,LocalRaidState? raid,LocalDungeonState run,bool spentCoin)
    {
        if(character.Gameplay.TitleRaidVisit is not {} visit||visit.Instance!=raid?.Instance||visit.Run!=run.RunId
            ||run.CharacterId!=character.Id)return character;
        return character with {Gameplay=character.Gameplay with
            {TitleRaidVisit=visit with {Died=true,SpentCoin=visit.SpentCoin||spentCoin}}};
    }

    // 地图计数只给同局参战者。全团结束时，已经随本人小队打通过其他图的角色也能获得阶段进度。
    public static LocalCharacter RaidCleared(LocalCharacter character,LocalRaidState raid,uint dungeon)
    {
        if(raid.TitleGmClear||raid.LastRun==Guid.Empty||character.Gameplay.TitleRaidVisit is not {} visit
            ||visit.Instance!=raid.Instance)return character;
        bool sameRun=visit.Dungeon==dungeon&&visit.Run==raid.LastRun;
        if(!sameRun&&!(raid.Finished&&visit.ClearedMap))return character;
        bool siroco=raid is {ValidSiroco:true,Siroco.Single:false}&&raid.Siroco.Cleared.Contains(dungeon);
        bool ozma=raid is {ValidOzma:true,Guide.Normal:true}&&raid.Guide.Cleared.Contains(dungeon);
        if(!siroco&&!ozma)return character;
        var roles=raid.TitleOfficers?.Instance==raid.Instance?raid.TitleOfficers:null;
        bool final=raid.Finished&&(siroco?dungeon is >=100000269 and <=100000271:LocalOzmaRun.IsThrone(dungeon));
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
