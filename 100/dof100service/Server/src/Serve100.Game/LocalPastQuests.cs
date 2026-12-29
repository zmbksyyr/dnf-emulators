using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// Skip eligibility is independent of whether this server implements the normal
// objective/reward. It never authorizes normal completion or a reward claim.
public sealed record LocalPastQuestDefinition(ushort Id,byte Level,int Job,int Grow,int Awakening,bool Epic,
    ushort Parent,ImmutableArray<ushort> Children,ImmutableArray<ImmutableArray<ushort>> Required,
    ImmutableArray<(ushort Quest,byte Answer)> Answers,ImmutableArray<ushort> Collisions,
    ImmutableArray<LocalQuestTarget> Targets,ImmutableArray<LocalQuestTarget> NonTargets,string Hash)
{
    public byte QuestionChoices {get;init;}
    public ImmutableArray<ushort> SceneFlags {get;init;}=[];
}
public interface ILocalPastQuestCatalog
{
    ImmutableArray<LocalPastQuestDefinition> PastQuests {get;}
    ImmutableArray<LocalPastQuestDefinition> SceneParents=>[];
}
public sealed record LocalPastQuestsCommand(bool Preview,uint Target=0) : SessionCommand;

public static partial class LocalPastQuestsRules
{
    public static LocalCharacter Complete(LocalCharacter character,ImmutableArray<LocalPastQuestDefinition> definitions,CancellationToken token)
    {
        if(!character.Gameplay.Initialized||character.Level<17)throw new InvalidDataException("Past quests require initialized gameplay and level17");
        var state=CompleteThrough(character.Job,character.Level-1,character.Gameplay,definitions,token);
        return ReferenceEquals(state,character.Gameplay.Quests)?character:character with {Gameplay=character.Gameplay with {Quests=state}};
    }

    // The GM action includes the current level. The in-game past quest action
    // above keeps its original level threshold and strictly lower level cutoff.
    public static LocalQuestState CompleteForGm(byte job,byte level,LocalGameplayProfile profile,
        ImmutableArray<LocalPastQuestDefinition> definitions,CancellationToken token=default)
    {
        if(!profile.Initialized||profile.Tutorial is {Completed:false}||level<=1)return profile.Quests;
        return CompleteThrough(job,level,profile,definitions,token);
    }

    private static LocalQuestState CompleteThrough(byte job,int maximumLevel,LocalGameplayProfile profile,
        ImmutableArray<LocalPastQuestDefinition> definitions,CancellationToken token)
    {
        if(definitions.IsDefault||definitions.Length>=30000)throw new InvalidDataException("Past quest catalog is unavailable or exceeds native bounds");
        var catalog=definitions.ToDictionary(q=>q.Id);
        var flags=profile.Quests.Cleared.ToBuilder();var removed=new HashSet<ushort>();
        var growType=profile.Progression.GrowType;
        bool Matches(LocalPastQuestDefinition q)=>q.Level<=maximumLevel
            &&(q.Job<0||q.Job==job)&&(q.Grow<0||q.Grow==(growType&15))
            &&(q.Awakening<0||q.Awakening==(growType>>4))
            &&(q.Targets.IsEmpty||q.Targets.Any(t=>t.Matches(job,growType)))&&!q.NonTargets.Any(t=>t.Matches(job,growType));
        bool AddTree(LocalPastQuestDefinition q,Dictionary<ushort,byte> tree,HashSet<ushort> visiting)
        {
            byte Flag(ushort id)=>flags.GetValueOrDefault(id,tree.GetValueOrDefault(id));
            if(q.Id is 0 or >=30000||!Matches(q)||!visiting.Add(q.Id))return false;
            if(q.Collisions.Any(id=>Flag(id)!=0||profile.Quests.Active.ContainsKey(id)))return false;
            if(q.Answers.Any(a=>Flag(a.Quest)!=a.Answer+1))return false;
            if(!q.Required.IsEmpty&&!q.Required.Any(group=>group.All(id=>Flag(id)!=0)))return false;
            foreach(ushort id in q.Children)
            {
                if(Flag(id)!=0)continue;
                if(!catalog.TryGetValue(id,out var child)||child.Parent!=q.Id||!AddTree(child,tree,visiting))return false;
            }
            byte answer=1;
            if(profile.Quests.Active.GetValueOrDefault(q.Id)?.Answer is {} selected)
            {
                if(q.QuestionChoices==0||selected>=q.QuestionChoices)throw new InvalidDataException("Past quest has an invalid saved answer");
                answer=checked((byte)(selected+1));
            }
            visiting.Remove(q.Id);tree.Add(q.Id,answer);return true;
        }
        // Local skip policy: preserve previous choices; an unanswered question
        // takes its first branch (clearflag1). This pass only determines flags.
        bool changed;
        do
        {
            changed=false;
            foreach(var q in definitions)
            {
                token.ThrowIfCancellationRequested();
                if(!q.Epic||q.Parent!=0||flags.GetValueOrDefault(q.Id)!=0||!Matches(q))continue;
                if(!q.Required.IsEmpty&&!q.Required.Any(group=>group.All(id=>flags.GetValueOrDefault(id)!=0)))continue;
                var tree=new Dictionary<ushort,byte>();
                if(!AddTree(q,tree,[]))continue;
                foreach(var pair in tree){flags[pair.Key]=pair.Value;removed.Add(pair.Key);}changed=true;
            }
        }while(changed);
        foreach(var parent in definitions)
            if(!parent.SceneFlags.IsEmpty&&flags.GetValueOrDefault(parent.Id)!=0)
                foreach(ushort flag in parent.SceneFlags)
                    if(flags.GetValueOrDefault(flag)==0){flags[flag]=1;removed.Add(flag);}
        return removed.Count==0?profile.Quests:profile.Quests with
            {Cleared=flags.ToImmutable(),Active=profile.Quests.Active.RemoveRange(removed)};
    }
}

internal static class LocalPastQuestsExecutor
{
    internal static async ValueTask<CommandEffect> ExecuteAsync(LocalPastQuestsCommand command,CommandContext context,
        ILocalAssetsStore store,ILocalQuestCatalog quests,Func<uint,LocalItemTemplate?> items,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var old=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus status,string reason)=>new("LocalPastQuests",new LocalGameplayOutcome(status,account,old,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost,"Past quest owner expired");
        if(command.Target!=0||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalGameplayStatus.Rejected,"Past quests require a ready town and the level-based target");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            if(quests is not ILocalPastQuestCatalog catalog)throw new InvalidDataException("Past quest catalog is not prepared");
            var character=LocalPastQuestsRules.Complete(account.Selected!,catalog.PastQuests,token);
            foreach(ushort id in account.Selected!.Gameplay.Quests.Active.Keys.Except(character.Gameplay.Quests.Active.Keys))
                LocalQuestsRules.ValidateActive(quests.Get(id)??throw new InvalidDataException("Active past quest definition is unavailable"),account.Selected.Gameplay.Quests.Active[id]);
            if(command.Preview||ReferenceEquals(character,account.Selected))
                return new("LocalPastQuests",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before,Apply:true));
            var replay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            foreach(ushort id in account.Selected!.Gameplay.Quests.Active.Keys.Except(character.Gameplay.Quests.Active.Keys))replay=replay.Forget(id);
            var grants=LocalPastQuestsRules.PlanStoryMaterials(account.Selected,character,before,quests,items);
            var next=before;
            if(!grants.IsEmpty)
            {
                // 一次跳过一份物品凭据。不写普通 quest:{id} 领奖记录。
                var key=FormattableString.Invariant($"past-quest-items:{character.Id}:{before.Revision+1}");
                var input=JsonSerializer.Serialize(new {Character=character.Id,character.Level,Revision=before.Revision});
                var result=JsonSerializer.Serialize(grants.Select(g=>new {g.Template.TemplateId,g.Count}));
                next=LocalAssetsRules.PlanChange(account,before,[],grants,new(),new(key,input,result),character);
            }
            var write=await store.PrepareGameplayChangeAsync(account,before,character,next,token);
            try{return new("LocalPastQuests",Prepared:new LocalGameplayPrepared(write,account,before,character,next,
                (a,b)=>new LocalGameplayOutcome(LocalGameplayStatus.Completed,a,b,Apply:true){QuestReplay=replay,QuestItemsChanged=!grants.IsEmpty}));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost,"Past quest lease lost");}
        catch(LocalEntryPersistenceException ex){return Reject(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message);}
    }
}
