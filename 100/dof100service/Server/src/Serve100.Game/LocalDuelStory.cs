using System.Collections.Immutable;

namespace Serve100.Game;

// 单机课程只记录本次接取的通关事实，不写玩家对战段位、积分或胜负记录。
public sealed record LocalDuelStory(ushort Id,string ObjectiveHash,string AcceptanceKey)
{
    public const byte MinimumLevel=35;
    private static string Crown(ushort id)=>"duel-lesson:"+id;

    public static bool HasLesson(LocalCharacter character,ILocalQuestCatalog? quests)=>quests is not null
        &&character.Level>=MinimumLevel&&character.Gameplay.Initialized
        &&character.Gameplay.Quests.Active.Any(row=>row.Key is 4742 or 4744&&row.Value.Remaining is [1]
            &&quests.Get(row.Key) is {Kind:LocalQuestKind.DuelRank} q&&LocalQuestsRules.IsCurrentDungeonCandidate(character,q,quests));

    // Fair_PVP.twn 的普通地区门槛高于史诗课程的 35 级。只在无双大厅移动与
    // 道场按钮两端复核普通门槛下的无条件地图及坐标，角色等级和城镇道路权限不变。
    public static bool AllowsPosition(ILocalTownRoutes towns,LocalCharacter character,LocalChannelKind channel,
        LocalTownPoint point,ILocalQuestCatalog? quests)
    {
        if(character.Level>=LocalDuelEntryRules.MinimumLevel)return towns.AllowsPosition(character,point);
        return channel==LocalChannelKind.RankedDuel&&point is {Town:10,Area:0 or 4}&&HasLesson(character,quests)
            &&towns.AllowsPosition(point.Town,point.Area,LocalDuelEntryRules.MinimumLevel,point.X,point.Y);
    }

    internal static void ValidateActive(LocalQuestDefinition quest,LocalActiveQuest active)
    {
        if(quest.Subtype!=8||(quest.Id,quest.Data) is not ((4742,[1]) or (4744,[2]))
            ||active.Remaining is not [0 or 1]||(active.Remaining[0]==0)!=active.Receipts.Contains(Crown(quest.Id)))
            throw new InvalidDataException("Duel lesson differs from its accepted objective or win evidence");
        _=LocalQuestDuelTraining.AcceptanceKey(active);
    }

    internal static LocalDuelStory? Bind(LocalCharacter character,ILocalQuestCatalog? quests,LocalArcadeDefinition definition)
    {
        if(quests is null||character.Level<MinimumLevel||definition.Index!=definition.Difficulty||definition.Difficulty>2
            ||definition.Rounds!=5+definition.Difficulty||definition.Opponents.IsEmpty
            ||definition.SourceHash.Length!=64||!definition.SourceHash.All(Uri.IsHexDigit))return null;
        LocalDuelStory? bound=null;
        foreach(var (id,active) in character.Gameplay.Quests.Active)
        {
            if(id is not (4742 or 4744)||active.Remaining is not [1])continue;
            if(bound is not null||quests.Get(id) is not {Kind:LocalQuestKind.DuelRank} quest
                ||!LocalQuestsRules.IsCurrentDungeonCandidate(character,quest,quests)||definition.Difficulty+1<quest.Data[0])
                return null;
            bound=new(id,quest.Hash,LocalQuestDuelTraining.AcceptanceKey(active));
        }
        return bound;
    }

    internal static async ValueTask<CommandEffect> CompleteAsync(ILocalAssetsStore store,LocalAccountSnapshot account,
        ILocalQuestCatalog quests,LocalArcadeState room,CommandEffect failure,CancellationToken token)
    {
        var character=account.Selected!;
        ushort id=room.Lesson?.Id??room.TrainingQuestId;
        if(!room.BelongsTo(account)||room.Closed||room.Mode!=LocalArcadeState.ArcadeMode||!room.Finished
            ||room.LastCompletion is not {Won:true}||room.CompletedRounds!=room.Definition.Rounds
            ||quests.Get(id) is not {} quest||!LocalQuestsRules.IsCurrentDungeonCandidate(character,quest,quests))
            throw new InvalidDataException("Duel lesson requires a complete run under its current acceptance");
        var state=character.Gameplay.Quests;
        var active=state.Active[id];
        if(room.Lesson is {} lesson)
        {
            if(lesson!=Bind(character,quests,room.Definition))throw new InvalidDataException("Duel lesson changed during the match");
            active=active with {Remaining=[0],Receipts=active.Receipts.Add(Crown(id))};
            character=character with {Gameplay=character.Gameplay with {Quests=state with {Active=state.Active.SetItem(id,active)}}};
        }
        else
        {
            if(id is <2676 or >2679||!room.QualifiesTraining(account,id,quest.Hash,room.TrainingStage,
                LocalQuestDuelTraining.AcceptanceKey(active)))throw new InvalidDataException("Duel training room changed");
            character=LocalQuestDuelTraining.Advance(character,quest,room.TrainingStage);
        }
        var before=await store.ReadAssetsAsync(account,token);
        token.ThrowIfCancellationRequested();
        LocalAssetsRules.Validate(before,account);
        var write=await store.PrepareGameplayChangeAsync(account,before,character,before,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,before,character,before);
            var saved=write.ProposedAccount.Selected!;
            var activeQuests=saved.Gameplay.Quests.Active.Keys.Order().Select(key=>(key,LocalQuestsRules.Remaining(saved,
                write.ProposedAssets,quests.Get(key)??throw new InvalidDataException("Missing active quest"),quests))).ToImmutableArray();
            var outcome=new LocalArcadeOutcome(LocalArcadeStatus.Completed,write.ProposedAccount,room,true)
                {SavedAssets=write.ProposedAssets,ActiveQuests=activeQuests};
            return new("LocalArcade",Prepared:new Prepared(write,new("LocalArcade",outcome),failure));
        }
        catch{write.Dispose();throw;}
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write,CommandEffect success,CommandEffect failure):IPreparedCommandEffect
    {
        private int _disposed;
        public CommandEffect Success=>success;
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){Dispose();return failure;}
        }
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)write.Dispose();}
    }
}
