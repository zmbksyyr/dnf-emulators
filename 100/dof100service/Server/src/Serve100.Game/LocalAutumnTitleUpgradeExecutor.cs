using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAutumnTitleUpgradeCommand(ushort Sequence,ushort CubeSlot,ushort TitleSlot,
    uint TitleTemplate=0):SessionCommand;

public sealed record LocalAutumnTitleUpgradeReplay(LocalAutumnTitleUpgradeCommand Request,Guid Owner,long Epoch,
    ushort Character,ushort Town,ushort Area,long SelectionGeneration,long Revision,long AccountRevision,
    LocalItemAsset Title,uint Remaining):IModuleState;

public sealed record LocalAutumnTitleUpgradeOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalAutumnTitleUpgradePlan? Result=null,string? Reason=null,bool LeaseLost=false,bool Replayed=false,
    LocalAutumnTitleUpgradeReplay? Replay=null):IModuleOutcome
{
    public string Status=>LeaseLost?"LeaseLost":Result is null?"Rejected":Replayed?"Replayed":"Upgraded";
    public ImmutableArray<IModuleState> StateChanges=>Result is not null&&!Replayed&&Assets is not null&&Replay is not null
        ?[Account,Assets,Replay]:[];
}

public sealed class LocalAutumnTitleUpgradeExecutor(ILocalAssetsStore store,ILocalItemTemplates templates,
    ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAutumnTitleUpgradeCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string reason,bool lease=false)=>new("LocalAutumnTitleUpgrade",
            new LocalAutumnTitleUpgradeOutcome(account,published,Reason:reason,LeaseLost:lease));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("Title upgrade owner is retired",true);
        var channel=context.Snapshot.Get<LocalChannelState>();
        var run=context.Snapshot.Get<LocalDungeonState>();
        var recovery=context.Snapshot.Get<LocalTownRecovery>();
        if(channel is {Kind:not LocalChannelKind.Town} || run is {Phase:not LocalDungeonPhase.Idle}&&run.Current(account)
            || recovery is not null&&recovery.Current(account))
            return Reject("Title upgrade requires an ordinary town");
        try
        {
            LocalEquipmentCraftRules.RequireTown(account);
            var character=account.Selected!;
            long generation=channel?.SelectionGeneration??0;
            var before=await store.ReadAssetsAsync(account,token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(before,account);
            var target=before.Items.SingleOrDefault(i=>i.Location==0&&i.Slot==use.TitleSlot);
            if(target is null)return Reject("Title upgrade target is absent");
            // A replay now sees the upgraded title instead of the input. Bind the
            // response to both the original request and the committed instance.
            if(context.Snapshot.Get<LocalAutumnTitleUpgradeReplay>() is {} replay && replay.Request==use
                && replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch&&replay.Character==character.Id
                && replay.SelectionGeneration==generation)
            {
                if(replay.Town!=character.Town || replay.Area!=character.Area || replay.Revision!=before.Revision
                    || replay.AccountRevision!=before.AccountRevision || !LocalItemRules.Same(target,replay.Title))
                    return Reject("Title upgrade replay no longer matches the committed title");
                return new("LocalAutumnTitleUpgrade",new LocalAutumnTitleUpgradeOutcome(account,before,
                    new(before,target,use.CubeSlot,replay.Remaining),Replayed:true,Replay:replay));
            }
            if(use.TitleTemplate!=0&&target.Template.TemplateId!=use.TitleTemplate)
                return Reject("Title upgrade target changed");
            var plan=LocalAutumnTitleUpgrade.Plan(account,before,use.CubeSlot,use.TitleSlot,templates);
            var write=await store.PrepareAutumnTitleUpgradeAsync(account,before,plan,templates,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,character,plan.Assets);
                var next=write.ProposedAssets;
                var title=next.Items.Single(i=>i.InstanceId==target.InstanceId);
                var committed=new LocalAutumnTitleUpgradePlan(next,title,use.CubeSlot,plan.Remaining);
                var proof=new LocalAutumnTitleUpgradeReplay(use,account.OwnerGuid,account.Epoch,character.Id,
                    character.Town,character.Area,generation,next.Revision,next.AccountRevision,title,plan.Remaining);
                var success=new CommandEffect("LocalAutumnTitleUpgrade",new LocalAutumnTitleUpgradeOutcome(
                    write.ProposedAccount,next,committed,Replay:proof));
                return new("LocalAutumnTitleUpgrade",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Reject("Title upgrade commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Title upgrade owner is retired",true);}
        catch(LocalEntryPersistenceException ex){return Reject("Title upgrade rolled back: "+ex.Phase);}
        catch(InvalidDataException ex){return Reject(ex.Message);}
        catch(OverflowException){return Reject("Title upgrade exceeds native limits");}
    }
}
