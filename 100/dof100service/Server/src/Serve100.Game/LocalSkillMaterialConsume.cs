using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalSkillMaterialConsumeCommand(ushort Seq,uint List,uint Context,byte State,
    ImmutableArray<LocalInventoryDiscardLine> Rows):LocalCommerceCommand(Seq);

// One native useSkill vector is one task event; the row count is the actual material debit.
public sealed record LocalSkillMaterialConsumePlan(LocalSkillMaterialConsumeCommand Request,LocalDungeonState Run,
    LocalAssetsSnapshot Assets)
{
    public ImmutableArray<LocalBattlePassMissionEvent> Events(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        LocalSkillMaterialConsumeRules.RequireRequest(Request);
        LocalSkillMaterialConsumeRules.RequireRun(account,Run);
        if(!LocalSkillMaterialConsumeRules.SamePlan(Assets,next)||!before.Current(account))
            throw new InvalidDataException("Skill material event lacks its dedicated pending transaction");
        var row=Request.Rows[0];
        var source=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0&&r.Slot==row.Slot)
            ??throw new InvalidDataException("Skill material proof source is absent");
        if(source.Template.TemplateId!=row.Template||!LocalSharedMaterialRules.Plain(source)
            ||!LocalSkillMaterialConsumeRules.SamePlan(next,LocalAssetMutations.PlanChange(account,before,
                [new(source.InstanceId,row.Count,source)],[],new())))
            throw new InvalidDataException("Skill material event differs from the exact frozen debit");
        // Equipment effects pay the same material but are not a skill use.
        return row.Action==2?[new(15,1,3037)]:[];
    }
}

public static class LocalSkillMaterialConsumeRules
{
    internal static bool SamePlan(LocalAssetsSnapshot left,LocalAssetsSnapshot right)
        =>left.Owner==right.Owner&&left.Epoch==right.Epoch&&left.CharacterId==right.CharacterId
            &&left.Revision==right.Revision&&left.LastMove==right.LastMove&&LocalItemRules.SameAssets(left,right);
    // C18 operation2 is a skill cost. 3 is the captured PVF equipment [consume item]
    // debit; 3/5 are both used by the crystal contract effect equipment.
    public static bool IsMaterialOperation(uint action)=>action is 2 or 3 or 5;
    public static void RequireRequest(LocalSkillMaterialConsumeCommand request)
    {
        if(request.List!=0||request.Context!=0||request.Rows.IsDefaultOrEmpty||request.Rows.Length!=1
            ||request.Rows[0] is not {} row||row.Count==0||row.Count>int.MaxValue)
            throw new InvalidDataException("Unsupported native skill material vector");
        bool known=row.Action==2
            ?request.State==1&&row.Slot==367&&row.Template==3037
            :row.Action is 3 or 5&&request.State<=1&&LocalCrystalContractRules.Crystals.Contains(row.Template)
                &&LocalSharedMaterialRules.TrySlot(row.Template,out ushort slot)&&row.Slot==slot;
        if(!known)throw new InvalidDataException("Unsupported native skill material vector");
    }
    public static LocalDungeonRoom RequireRun(LocalAccountSnapshot account,LocalDungeonState? run)
    {
        if(run is null||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.RunId==Guid.Empty
            ||run.Definition is null||run.InCinematicLayer||run.Scene is not {} room
            ||!run.InitializedRooms.Contains((room.X,room.Y))||run.Death is not null
            ||!account.Selected!.Gameplay.Initialized||account.Selected.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Skill materials require a living player in a ready dungeon room");
        return room;
    }
    public static LocalSkillMaterialConsumePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalSkillMaterialConsumeCommand request,LocalDungeonState run,ILocalItemTemplates templates)
    {
        RequireRequest(request);_=RequireRun(account,run);LocalAssetsRules.Validate(before,account);
        var row=request.Rows[0];
        var source=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0&&r.Slot==row.Slot)
            ??throw new InvalidDataException("Cube fragment source is absent");
        if(source.Template.TemplateId!=row.Template||!LocalSharedMaterialRules.IsShared(source)||!LocalSharedMaterialRules.Plain(source)
            ||templates.Get(row.Template) is not {} template||!LocalItemRules.SameBoxSourceTemplate(source.Template,template))
            throw new InvalidDataException("Cube fragment source or resource changed");
        var next=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,row.Count,source)],[],new());
        return new(request,run,next);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalSkillMaterialConsumePlan plan,ILocalItemTemplates templates)
    {
        var expected=Plan(account,before,plan.Request,plan.Run,templates);
        if(!SamePlan(expected.Assets,plan.Assets))
            throw new InvalidDataException("Skill material plan changes assets beyond its frozen debit");
    }
}

public sealed class LocalSkillMaterialConsumeExecutor(ILocalAssetsStore store,ILocalItemTemplates templates):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var request=(LocalSkillMaterialConsumeCommand)command;
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Failure(LocalCommerceStatus status,string? reason=null)=>new("LocalCommerce",new LocalCommerceOutcome(status,account,published,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalCommerceStatus.LeaseLost);
        try
        {
            LocalSkillMaterialConsumeRules.RequireRequest(request);
            var run=context.Snapshot.Get<LocalDungeonState>();var room=LocalSkillMaterialConsumeRules.RequireRun(account,run);
            if(context.Snapshot.Get<LocalTownRecovery>() is {} recovery&&recovery.Current(account)
                ||context.Snapshot.Get<LocalDungeonSettlementState>() is {} settlement&&settlement.Current(account,run!))
                throw new InvalidDataException("Skill materials are unavailable during recovery or settlement");
            string scene=$"skill:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{run!.RunId:N}:{room.X}:{room.Y}:{room.MapId}:{run.DeathCycle}:{run.Definition!.ResourceHash}";
            string frozen=JsonSerializer.Serialize(request);
            var replay=context.Snapshot.Get<LocalCommerceReplay>();
            if(replay is not null&&(replay.Scene!=scene||replay.Request!=frozen))replay=null;
            // Prepare revalidates the owner, account and complete inventory in its write transaction.
            // Replays and absent stacks can finish without a write, so read the durable state first.
            var cost=request.Rows[0];
            var before=published;
            if(replay is not null||before is null||!before.Current(account)||before.AccountRevision!=account.AssetRevision
                ||!before.Items.Any(item=>item.Location==0&&item.Slot==cost.Slot&&item.Template.TemplateId==cost.Template&&item.Count>=cost.Count))
                before=await store.ReadAssetsAsync(account,token);
            token.ThrowIfCancellationRequested();
            if(replay is not null&&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
            {
                LocalAssetsRules.Validate(before,account);
                return new("LocalCommerce",replay.Result with {Result=LocalCommerceStatus.Replayed,Account=account,Assets=before,Apply=true,Replay=replay});
            }
            var plan=LocalSkillMaterialConsumeRules.Plan(account,before,request,run,templates);
            var write=await store.PrepareSkillMaterialConsumeAsync(account,before,plan,templates,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,LocalTitleQuestRules.SkillCost(account.Selected!,request),plan.Assets);
                var after=write.ProposedAssets;
                var result=new LocalCommerceOutcome(LocalCommerceStatus.SkillMaterialConsumed,write.ProposedAccount,after,Apply:true)
                    {PremiumChanged=after.Premium!=before.Premium};
                result=result with {Replay=new(frozen,after.Revision,after.AccountRevision,result){Scene=scene}};
                return new("LocalCommerce",Prepared:new LocalDungeonPreparedEffect(write,new("LocalCommerce",result),Failure(LocalCommerceStatus.PersistenceFailure,"Skill material COMMIT rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failure(LocalCommerceStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Failure(LocalCommerceStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Failure(LocalCommerceStatus.Rejected,ex.Message);}
        catch(OverflowException){return Failure(LocalCommerceStatus.Rejected,"Skill material value overflow");}
    }
}
