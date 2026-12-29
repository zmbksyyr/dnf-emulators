using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalDungeonCinematicDestroyRule(byte Index,uint Movie,byte? TriggerIndex,string Hash)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public uint? ActionTarget {get;init;}
}
public sealed class LocalCinematicAwaitingBossException : Exception;

public static class LocalDungeonCinematicDestroy
{
    public const string Version="TrustedLocalClientCinematicDestroy/v1";
    public static bool Matches(LocalDungeonDeathCommand report)=>!report.GmAuthorized
        &&LocalDungeonCombatRules.BodyMatches(report)&&report.ReportedOwnerKey==ushort.MaxValue
        &&report.CompleteBody.Length==74&&report.CompleteBody[30]==0&&report.CompleteBody[68]==7;
    // 3171 的电影 105/106 对行 0、1 指定 SHOW DIE 1，客户端可发普通死亡原因 0。
    // 行 7 是隐藏销毁，仍要求原因 7；行 1 仍必须等 59521 的死亡收据。
    public static bool Matches(LocalDungeonDeathCommand report,uint dungeon,uint map,uint code,LocalDungeonCinematicDestroyRule rule)
        =>Matches(report)||dungeon==13&&map==57926
            &&(code,rule.Movie,rule.Index,rule.TriggerIndex) is (33,105,0,null) or (50094,106,1,2)
            &&!report.GmAuthorized&&LocalDungeonCombatRules.BodyMatches(report)&&report.ReportedOwnerKey==ushort.MaxValue
            &&report.CompleteBody.Length==74&&report.CompleteBody[30]==0&&report.CompleteBody[68]==0;
    // 占位怪和剧情层演员可被全屏伤害抢先打死，客户端随后不再补报电影销毁。
    // 带归属或伤害统计的死亡同样算退场，奖励仍为零。无统计的无主死亡不算。
    public static bool Killed(LocalDungeonDeathCommand report)
        =>!report.GmAuthorized&&LocalDungeonCombatRules.BodyMatches(report)
            &&(report.ReportedOwnerKey!=ushort.MaxValue||report.CompleteBody[30]>0)
            &&report.CompleteBody[68+14*report.CompleteBody[30]] is 0 or 7;
    public static bool SceneActor(LocalDungeonRoom room,LocalDungeonMonster monster)=>monster.Dummy||room.IndependentStage||room.MapId==LocalChaosStory.Outer;
    public static LocalDungeonCinematicDestroyRule? Rule(LocalDungeonRoom room,int index)
        =>room.CinematicDestroys.SingleOrDefault(r=>r.Index==index);
    // 独立清图支线可只声明地图。接取时已验证本局迷宫连接，冷读时仍须命中同一张目标图。
    public static void ValidateQuest(LocalQuestDefinition quest,ushort id,string hash,uint dungeon,uint map)
    {
        if(quest.Id!=id||quest.Hash!=hash||hash.Length!=64||!hash.All(Uri.IsHexDigit)
            ||dungeon==LocalWeiyangStory.Dungeon&&(id!=LocalWeiyangStory.Quest||!ResourcePins.Matches(hash,LocalWeiyangStory.QuestHash,"quest#8720"))
            ||!LocalQuestRoute.AllowsMovie(quest,dungeon,map)||id==3275&&!LocalNoireCinematic.Quest(quest))
            throw new InvalidDataException("Cinematic destruction has no matching frozen accepted quest");
    }
    public static LocalScriptTerminalProof Prepare(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,ushort actor,LocalDungeonDeathCommand report,ILocalQuestCatalog quests)
    {
        var definition=run.Definition??throw new InvalidDataException("Cinematic destruction has no dungeon");
        int index=actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
        var rule=Rule(room,index)??throw new InvalidDataException("No frozen cinematic DESTROY for this generated actor");
        if(LocalNoireCinematic.SharedLayer(definition,room)&&!LocalNoireCinematic.Loaded(run))
            throw new InvalidDataException("Noire destruction requires its loaded final movie layer");
        if(!Matches(report,definition.Id,room.MapId,room.Monsters[index].Code,rule)&&!(SceneActor(room,room.Monsters[index])&&Killed(report))
            ||report.ActorKey!=actor||!run.Current(account)||!assets.Current(account)
            ||run.Phase!=LocalDungeonPhase.Ready||run.Death is not null||!run.InitializedRooms.Contains((room.X,room.Y))
            ||account.Selected is not {Gameplay.Initialized:true} character||character.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Cinematic destruction requires its current loaded living owner");
        bool InRoute(LocalQuestDefinition q)=>LocalQuestRoute.AllowsMovie(q,definition.Id,room.MapId)
            ||LocalQuestRoute.MapOnly(q)&&!definition.IsBossRoom(room)&&definition.Rooms.Contains(room)
                &&definition.Rooms.Any(r=>definition.IsBossRoom(r)&&LocalQuestRoute.ContainsMap(r,(uint)q.Data[0]));
        var quest=definition.QuestConnections.Order().Select(quests.Get).FirstOrDefault(q=>q is not null&&InRoute(q)
            &&character.Gameplay.Quests.Active.TryGetValue(q.Id,out var active)&&active.ObjectiveHash==q.Hash
            &&character.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)==0&&LocalQuestsRules.IsCurrentDungeonCandidate(character,q,quests))
            ??throw new InvalidDataException("Cinematic destruction requires an accepted current quest maze");
        uint target=LocalQuestRoute.MapOnly(quest)?(uint)quest.Data[0]:room.MapId;
        ValidateQuest(quest,quest.Id,quest.Hash,definition.Id,target);
        if(LocalNoireCinematic.SharedLayer(definition,room)&&(!LocalNoireCinematic.Quest(quest)
            ||rule is not {Index:0,Movie:426,TriggerIndex:null}))
            throw new InvalidDataException("Noire destruction requires quest3275 and movie426");
        ImmutableArray<ushort> actors=[];
        if(rule.TriggerIndex is {} trigger)
        {
            ushort dependency=checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room=room})+trigger));
            if(!run.DeadActors.Contains(dependency)&&!assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(run,room,dependency)))
                throw new LocalCinematicAwaitingBossException();
            var result=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,dependency,false);
            if(room.Monsters[trigger] is not {Type:3,Dummy:false}||result.Actor!=dependency)
                throw new InvalidDataException("Cinematic trigger boss has not durably died");
            actors=[dependency];
        }
        return new(quest.Id,quest.Hash,actors){Cinematic=rule};
    }
    public static void ValidateCommitted(LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result,LocalRewardReceipt receipt,
        Func<ushort,(LocalDungeonDeathReceiptInput Input,LocalDungeonDeathReceiptResult Result,LocalRewardReceipt Receipt)> readDependency)
    {
        var proof=input.ScriptTerminal??throw new InvalidDataException("Missing cinematic proof");
        var rule=proof.Cinematic??throw new InvalidDataException("Missing cinematic binding");
        if(input.Dungeon==LocalWeiyangStory.Dungeon&&(input is not {MazeIndex:0,RoomX:6,RoomY:1,MapId:400000708,
                Code:407000676,Level:95,Type:3,BlocksRoom:true,Dummy:false}
            ||proof is not {QuestId:LocalWeiyangStory.Quest,QuestHash:LocalWeiyangStory.QuestHash}
            ||rule is not {Index:0,Movie:400000065,TriggerIndex:null}||!result.RoomCleared||!result.DungeonCleared))
            throw new InvalidDataException("Weiyang destruction differs from its quest and layer");
        if(input is {Dungeon:239,MazeIndex:2,MapId:70168})LocalNoireCinematic.ValidateSource(input);
        var body=Convert.FromBase64String(input.Body).ToImmutableArray();
        ushort owner=body.Length<6?ushort.MaxValue:System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]);
        var report=new LocalDungeonDeathCommand(input.Actor,owner,body);
        if(input.Source!=LocalDungeonCombatRules.Source||input.Version!=Version||input.Class!=1||input.Opcode!=39
            ||input.AiScriptIndex is not null||!Matches(report,input.Dungeon,input.MapId,input.Code,rule)&&!Killed(report)
            ||(rule.Movie==0?rule.ActionTarget!=input.Code||rule.TriggerIndex!=null:rule.ActionTarget!=null)
            ||rule.Hash.Length!=64||!rule.Hash.All(Uri.IsHexDigit)
            ||proof.QuestId==0||proof.QuestHash.Length!=64||!proof.QuestHash.All(Uri.IsHexDigit)
            ||input.Actor<402+rule.Index||input.CleanupBossActor!=0||input.CompanionActor!=0
            ||input.ExperienceAward!=0||result.ExperienceAward!=0||!result.Drops.IsEmpty||result.DropRuleHash.Length!=0||result.QuestDrop is not null
            ||!receipt.Grants.IsEmpty||proof.PrerequisiteActors.IsDefault||proof.PrerequisiteActors.Length!=(rule.TriggerIndex is null?0:1))
            throw new InvalidDataException("Cinematic receipt differs from its strict zero-reward source");
        if(rule.TriggerIndex is {} trigger)
        {
            ushort actor=checked((ushort)(input.Actor-rule.Index+trigger));
            if(trigger==rule.Index||proof.PrerequisiteActors[0]!=actor)throw new InvalidDataException("Cinematic trigger actor changed");
            var dependency=readDependency(actor);var before=dependency.Input;
            if(before.Type!=3||before.Dummy||before.ScriptTerminal is not null||before.CleanupBossActor!=0
                ||before.Actor!=actor||before.Dungeon!=input.Dungeon||before.MazeIndex!=input.MazeIndex
                ||before.RunId!=input.RunId||before.OwnerGuid!=input.OwnerGuid||before.Epoch!=input.Epoch||before.Character!=input.Character
                ||before.RoomX!=input.RoomX||before.RoomY!=input.RoomY||before.MapId!=input.MapId||!before.Maps.SequenceEqual(input.Maps)
                ||before.ResourceHash!=input.ResourceHash||dependency.Receipt.Revision>=receipt.Revision||dependency.Receipt.Revision<=0)
                throw new InvalidDataException("Cinematic destruction lacks its earlier real boss death");
        }
    }
}
