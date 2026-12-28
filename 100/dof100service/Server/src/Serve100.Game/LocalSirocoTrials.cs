namespace Serve100.Game;

// 8736 的七个子目标并行生效。前六项来自各机制的 ACT TRIGGER QUESTEVENT，
// 第七项只由攻坚结算提交。每个子项均无物品和经验，完成标记与本次进度一起保存。
public static class LocalSirocoTrials
{
    public const ushort Parent=8736;

    internal static LocalCharacter Attach(LocalCharacter character,LocalAssetsSnapshot assets,
        LocalQuestDefinition parent,ILocalQuestCatalog quests)
    {
        if(character.Gameplay.Quests.Active[Parent].GmReady)return character;
        foreach(ushort id in parent.Children)
        {
            if(character.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0)continue;
            if(quests.Get(id) is not {Parent:Parent,Grade:"sub",UnsupportedReason:null,AcceptItems.IsEmpty:true,
                Kind:LocalQuestKind.SirocoTrial or LocalQuestKind.RaidClear} child)
                throw new InvalidDataException("Siroco mission has an unavailable trial");
            character=LocalQuestsRules.Accept(character,assets,child,quests,advanceTownRange:false);
        }
        return character;
    }

    private static bool Active(LocalCharacter character,ushort id)
    {
        var state=character.Gameplay.Quests;
        return character.Level>=100&&state.Cleared.GetValueOrDefault((ushort)12312)!=0
            &&state.Cleared.GetValueOrDefault(Parent)==0&&state.Cleared.GetValueOrDefault(id)==0
            &&state.Active.GetValueOrDefault(Parent) is {GmReady:false}
            &&state.Active.GetValueOrDefault(id) is {GmReady:false,Remaining:[>0]};
    }

    private static LocalCharacter Count(LocalCharacter character,ushort id,string key)
    {
        var state=character.Gameplay.Quests;
        var step=state.Active[id];
        if(step.Receipts.Contains(key))return character;
        uint left=step.Remaining[0]-1;
        state=left==0?state with {Active=state.Active.Remove(id),Cleared=state.Cleared.SetItem(id,1)}
            :state with {Active=state.Active.SetItem(id,step with {Remaining=[left],Receipts=step.Receipts.Add(key)})};
        return character with {Gameplay=character.Gameplay with {Quests=state}};
    }

    // 调用点已验证引导终局、当次结算号和非 GM 通关。队友投递与自结算按同一局去重。
    internal static LocalCharacter FinishRaid(LocalCharacter character,Guid run)
        =>Active(character,8743)?Count(character,8743,$"quest-raid:{run:N}"):character;

    public static LocalCharacter Report(LocalCharacter character,LocalQuestDefinition quest,
        LocalQuestTriggerCommand report,ILocalQuestCatalog quests,LocalDungeonState? run,LocalRaidState? raid)
    {
        if(quest is not {Kind:LocalQuestKind.SirocoTrial,Parent:Parent}||report.Id!=quest.Id
            ||report is not {Trigger:0,Increment:0,Sequence:{} sequence}
            ||!Active(character,quest.Id)||quests.Get(Parent) is not {} parent
            ||!LocalQuestsRules.IsCurrentDungeonCandidate(character,parent,quests)
            ||!LocalQuestsRules.IsCurrentDungeonCandidate(character,quest,quests)
            ||run is not {Gate:LocalSirocoRun.Gate,Phase:LocalDungeonPhase.Ready,Death:null,DungeonCleared:false,
                TitleGmKill:false,PartyMemberCount:1,InCinematicLayer:false,Definition:{} dungeon,Room:{} room}
            ||run.RunId==Guid.Empty||run.CharacterId!=character.Id||character.Gameplay.Progression.Hp==0
            ||!run.InitializedRooms.Contains((room.X,room.Y))||room.X!=dungeon.BossX||room.Y!=dungeon.BossY
            ||raid is not {ValidSiroco:true,TitleGmClear:false,Finished:false,Siroco:{Single:true} route,Timer:{Running:true} timer}
            ||raid.Instance==Guid.Empty||route.Phase!=(quest.Id<8740?0:1)
            ||!route.Available(timer.Elapsed(TimeProvider.System)).Contains(dungeon.Id))
            throw new InvalidDataException("Trial requires a live Siroco guide room and its accepted mission");
        // 真理之棺的三种形态共用 109012005，只认各自 ACT 发来的任务号。
        uint code=(quest.Id,dungeon.Id,room.MapId) switch
        {
            (8737,100000391,100001547)=>109012001,
            (8738,100000394,100001570)=>109012010,
            (8739,100000401,100001593)=>109012049,
            (8740 or 8741 or 8742,100000411,100001690)=>109012005,
            _=>0
        };
        ushort first=LocalDungeonNavigation.ActorBase(run);
        if(code==0||!room.Monsters.Select((m,i)=>(m,i)).Any(row=>row.m is {Type:3,Dummy:false,BlocksRoom:true}
            &&row.m.Code==code&&!run.DeadActors.Contains(checked((ushort)(first+row.i)))))
            throw new InvalidDataException("Trial callback does not match a living encounter actor");
        return Count(character,quest.Id,$"siroco-trial:{raid.Instance:N}:{dungeon.Id}:{quest.Id}:{sequence}");
    }
}
