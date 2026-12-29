using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalLevelTicketDefinition(LocalItemTemplate Template,byte MaximumLevel,uint CooldownMilliseconds)
{
    // Quest grades the ticket's own description promises to auto-complete:
    // 外传 -> side, 主线 -> epic, 普通任务 -> normal. Default keeps side only.
    public ImmutableArray<string> QuestGrades {get;init;}=["side"];
    public bool QuestGold {get;init;}
    // [booster info]/[etc] 的区间只保留有权重的等级增量。
    public ImmutableArray<(byte Levels,int Weight)> LevelWeights {get;init;}=[];
    public byte Roll(Func<int,int>? random=null)
    {
        if(LevelWeights.IsEmpty)return 1;
        if(LevelWeights.Length==1)return LevelWeights[0].Levels;
        int pick=(random??RandomNumberGenerator.GetInt32)(LevelWeights.Sum(option=>option.Weight));
        foreach(var option in LevelWeights)
            if((pick-=option.Weight)<0)return option.Levels;
        throw new InvalidDataException("Level ticket roll is outside its resource weights");
    }
}
public interface ILocalLevelTicketCatalog {LocalLevelTicketDefinition? GetLevelTicket(uint template);}
public sealed record LocalLevelTicketCommand(ushort Sequence,ushort Slot,byte List):SessionCommand;
public sealed record LocalLevelTicketReplay(string Scene,long Selection,ImmutableArray<LocalLevelTicketCommand> Recent):IModuleState;
public sealed record LocalLevelTicketOutcome(LocalExperienceItemStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,LocalLevelTicketReplay? Replay=null,uint Experience=0,ushort Sp=0,ushort Tp=0,
    LocalQuestAcceptReplay? QuestReplay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalExperienceItemStatus.Used&&Assets is not null&&Replay is not null
        ?[Account,Assets,Replay,QuestReplay??LocalQuestAcceptReplay.For(Account,null)]:[];
}

public sealed class LocalLevelTicketExecutor(ILocalAssetsStore store,ILocalLevelTicketCatalog catalog,
    ILocalQuestTicketCatalog quests,ILocalProgressionCatalog progression,ILocalSkillCatalog skills,ILocalTownRoutes towns,
    ICommandExecutor inner,Func<long>? clock=null,Func<int,int>? random=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalLevelTicketCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalExperienceItemStatus result,string? reason=null)=>new("LocalLevelTicket",new LocalLevelTicketOutcome(result,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalExperienceItemStatus.LeaseLost);
        try
        {
            var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
            var settlement=context.Snapshot.Get<LocalDungeonSettlementState>();
            if(!LocalAssetsRules.CanMove(account,run,recovery)||!LocalPotionRules.CanUse(account,run,recovery,settlement))
                throw new InvalidDataException("Level ticket requires a living character in a ready town");
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            string scene=LocalExperienceItemRules.Scene(account);
            long selection=context.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0;
            var history=context.Snapshot.Get<LocalLevelTicketReplay>();
            ImmutableArray<LocalLevelTicketCommand> recent=history?.Scene==scene&&history.Selection==selection?history.Recent:[];
            if(recent.Contains(use))return Reject(LocalExperienceItemStatus.Replay);
            if(recent.Length>=16)recent=recent.RemoveAt(0);
            var source=LocalItemRules.All(assets).SingleOrDefault(i=>i.Location==use.List&&i.Slot==use.Slot)
                ??throw new InvalidDataException("Level ticket source is empty");
            var definition=catalog.GetLevelTicket(source.Template.TemplateId)??throw new InvalidDataException("Level ticket resource is not supported");
            var character=account.Selected!;
            if(character.Level>=LocalProgressionRules.MaximumLevel)
                throw LocalUseItemRules.Refuse("角色已满级，无法使用该道具。");
            byte target=(byte)Math.Min(LocalProgressionRules.MaximumLevel,character.Level+definition.Roll(random));
            long threshold=progression.ThresholdForNext((byte)(target-1));
            ulong saved=character.Gameplay.Progression.Experience;
            if(threshold<=0||saved>=(ulong)threshold||(ulong)threshold-saved>uint.MaxValue)
                throw new InvalidDataException("Level ticket experience delta is outside its native range");
            uint award=(uint)((ulong)threshold-saved);
            var expDefinition=new LocalExperienceItemDefinition(definition.Template,LocalExperienceItemKind.LevelTicket,award,[],
                definition.MaximumLevel,definition.CooldownMilliseconds,null,["village","seria room"]);
            // Reuse the complete consumable source, lifetime, cooldown and growth
            // validation. The native reference is an internal adapter, not C410 data.
            var plan=LocalExperienceItemRules.Plan(account,assets,new(use.Sequence,use.Slot,use.List,1,source.Template.TemplateId),
                expDefinition,progression,skills,towns,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))(),token,run,recovery,settlement);
            if(plan.Character.Level!=target||plan.Character.Gameplay.Progression.Experience!=(ulong)threshold)
                throw new InvalidDataException("Level ticket must reach its rolled level");
            // 使用资格按原等级，任务只覆盖升级前经过的等级，保留新等级的任务。
            var questPlan=LocalQuestTicketRules.Complete(character,new(definition.Template.TemplateId,LocalQuestTicketKind.LevelUp,
                definition.Template.ResourceHash,definition.Template.MinimumLevel,definition.MaximumLevel,definition.Template.UsableJobs,
                [],0,[],false,39){LevelUpGrades=definition.QuestGrades,LevelUpTarget=target,LevelUpGold=definition.QuestGold},
                quests.TicketQuests,skills,token);
            var profile=plan.Character.Gameplay with {Quests=questPlan.Character.Gameplay.Quests};
            var next=plan.Character with {Gameplay=profile};
            ushort sp=checked((ushort)(next.Gameplay.Progression.Sp-character.Gameplay.Progression.Sp));
            ushort tp=checked((ushort)(next.Gameplay.Progression.Tp-character.Gameplay.Progression.Tp));
            var planned=LocalAssetsRules.PlanChange(account,assets,[new(source.InstanceId,1,source)],[],new(Gold:questPlan.Gold),nextCharacter:next);
            var questReplay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            foreach(ushort id in questPlan.Completed)questReplay=questReplay.Forget(id);
            var write=await store.PrepareGameplayChangeAsync(account,assets,next,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,next,planned);
                var committed=write.ProposedAssets;
                var success=new CommandEffect("LocalLevelTicket",new LocalLevelTicketOutcome(LocalExperienceItemStatus.Used,
                    write.ProposedAccount,committed,Replay:new(scene,selection,recent.Add(use)),
                    Experience:award,Sp:sp,Tp:tp,QuestReplay:questReplay));
                return new("LocalLevelTicket",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalExperienceItemStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalExperienceItemStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalExperienceItemStatus.PersistenceFailure,ex.Phase);}
        catch(LocalSkillRuleException ex){return Reject(LocalExperienceItemStatus.Rejected,ex.Message);}
        catch(InvalidDataException ex){return Reject(LocalExperienceItemStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalExperienceItemStatus.Rejected,"Level ticket values exceed native bounds");}
    }
}
