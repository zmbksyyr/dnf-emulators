using System.Collections.Immutable;

namespace Serve100.Game;

// Only the web operator uses this command. The selected character continues to use the online path.
public sealed record LocalGmWebValueCommand(SessionCommand Intent) : SessionCommand;
public sealed record LocalGmWebValueOutcome(LocalGmOutcome Target,ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
{
    public string Status=>Target.Status;
}

public interface ILocalGmWebValueStore
{
    Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> ReadWebTargetAsync(
        LocalGmWebTarget target,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareWebTargetAsync(LocalGmWebTarget? target,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareWebItemsAsync(LocalGmWebTarget? target,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalCharacter character,LocalAssetsSnapshot next,LocalGmItemCommand operation,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareWebCargoAsync(LocalGmWebTarget? target,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalAssetsSnapshot next,LocalGmCargoCommand operation,CancellationToken token);
}

// A planning view for the existing GM rules only. Never log in, select a character, or write
// this view's session identity/phase to the database. Storage fences the real lease in the write transaction.
public sealed class LocalGmWebTarget
{
    internal LocalGmWebTarget(Guid owner,LocalAccountSnapshot? live,ushort character)
        =>(Owner,Live,Character)=(owner,live,character);
    public Guid Owner { get; }
    public LocalAccountSnapshot? Live { get; }
    public ushort Character { get; }

    public LocalAccountSnapshot Project(LocalAccountSnapshot source)
    {
        if(source.Account!=LocalAccountContext.Current||source.Epoch<=0||source.Selected?.Id==Character)
            throw new LocalEntryLeaseException();
        if(Live is null)
        {
            if(source.OwnerGuid!=Guid.Empty||source.Selected!=null||source.Phase!=LocalEntryPhase.Exited)
                throw new LocalEntryLeaseException();
        }
        else if(source.OwnerGuid!=Owner||source.Epoch!=Live.Epoch||source.Phase!=Live.Phase||source.Selected?.Id!=Live.Selected?.Id)
            throw new LocalEntryLeaseException();
        var target=source.Characters.SingleOrDefault(row=>row.Id==Character)??throw new LocalEntryLeaseException();
        return source with {OwnerGuid=Owner,Selected=target,Phase=LocalEntryPhase.TownReady};
    }
}

public static class LocalGmWebValues
{
    internal static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,LocalGmPolicy policy,
        ILocalProgressionCatalog? progression,ILocalSkillCatalog? skills,ILocalQuestCatalog quests,Func<uint,LocalItemTemplate?> items,
        LocalGmWebValueCommand command,
        CommandContext context,CancellationToken token,Func<uint,ImmutableArray<byte>?>? enchantLevels=null)
    {
        var live=context.Snapshot.Get<LocalAccountSnapshot>();
        CommandEffect Refuse(LocalGmStatus status,string reason)=>Wrap(new(status,
            live??LocalAccountSnapshot.Empty(context.SessionId),null,Reason:reason),[]);
        if(!policy.CanUse(command.Intent is LocalGmItemCommand or LocalGmMainQuestCommand?LocalAccountSnapshot.LocalAccount:LocalAccountContext.Current))
            return Refuse(LocalGmStatus.Forbidden,"本机账号未授权。");
        if(command.Intent is not ILocalGmTarget intent||intent.Account!=LocalAccountContext.Current
            ||intent.Character==0||context.SessionId==Guid.Empty||!context.Snapshot.Active||store is not ILocalGmWebValueStore storage)
            return Refuse(LocalGmStatus.Rejected,"角色或存档不可用。");
        ushort id=intent.Character;
        if(live!=null)
        {
            if(!LocalEntryRules.Owns(live,context.SessionId)||live.Selected?.Id==id)
                return Refuse(LocalGmStatus.LeaseLost,"角色状态已变化，请刷新后重试。");
            if(!LocalGmLiveAccess.CanEdit(context.Snapshot,live))
                return Refuse(LocalGmStatus.Rejected,"同账号正在加载角色数据。");
        }
        try
        {
            var target=new LocalGmWebTarget(context.SessionId,live,id);
            var (account,assets)=await storage.ReadWebTargetAsync(target,token);
            var scoped=new TargetStore(storage,target,account,assets);
            var snapshot=new SessionSnapshot(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets));
            var planContext=new CommandContext(context.SessionId,snapshot);
            if(command.Intent is LocalGmResetSkillsCommand resetSkills)
            {
                if(skills is null||progression is null)return Refuse(LocalGmStatus.Rejected,"技能或成长数据尚未加载。");
                if(account.Selected is not {Gameplay.Initialized:true} selected||selected.Revision!=resetSkills.Revision)
                    return Refuse(LocalGmStatus.Rejected,"目标角色或技能页数据已变化，请刷新后再操作。");
            }
            var effect=command.Intent switch
            {
                // Use the same ordinary-page reset and prepared gameplay proof as a selected town owner.
                LocalGmResetSkillsCommand=>await new LocalSkillsExecutor(scoped,skills!,progression!,new FoundationExecutor())
                    .ExecuteAsync(new LocalSkillResetCommand(account.Selected!.Gameplay.SkillStyles?.Active??0,0),planContext,token),
                LocalGmItemCommand edit=>await LocalGmItemRules.ExecuteAsync(storage,target,account,assets,edit,token),
                LocalGmCargoCommand cargo=>await LocalGmCargoRules.ExecuteAsync(storage,target,account,assets,cargo,token),
                LocalGmMainQuestCommand main=>await LocalGmMainQuests.ExecuteAsync(storage,target,account,assets,quests,main,token),
                LocalGmQuestBatchCommand batch=>await LocalGmQuestBatch.ExecuteAsync(scoped,account,assets,quests,batch,token),
                LocalGmAuctionCommand auction=>await LocalGmAuction.ExecuteAsync(storage,target,account,assets,auction,token),
                LocalGmDeleteMailCommand delete=>await LocalGmDeleteMailRules.ExecuteAsync(storage,target,account,assets,delete,token),
                LocalGmMailGrantCommand mail=>await LocalGmMailExecution.ExecuteAsync(scoped,policy,items,mail,planContext,token,enchantLevels),
                LocalGiftMailCommand gift=>await LocalGiftMailExecution.ExecuteAsync(scoped,items,gift,planContext,token),
                LocalPickupRewardCommand pickup=>await LocalPickupRewardExecution.ExecuteAsync(scoped,items,pickup,planContext,token),
                LocalGmCeraGrantCommand cera=>await LocalGmCeraExecution.ExecuteAsync(scoped,policy,cera,planContext,token),
                LocalGmWisdomSupplyCommand supply=>await LocalGmWisdomSupplyExecution.ExecuteAsync(scoped,policy,items,supply,planContext,token),
                LocalGmWalletCommand grant=>await LocalGmWalletExecution.ExecuteAsync(scoped,policy,grant,planContext,token),
                _=>await LocalGmProgressionExecution.ExecuteAsync(scoped,policy,progression,skills,command.Intent,planContext,token)
            };
            if(effect.Prepared is not {} write)return Wrap(Result(effect.Outcome),[]);
            try
            {
                var result=Result(write.Success.Outcome);
                ImmutableArray<IModuleState> publish=[];
                if(live!=null)
                {
                    // Keep the actual player's selection and inventory. Only the roster and shared wallet changed.
                    var updated=live with {Characters=result.Account.Characters,Cera=result.Account.Cera,EventCera=result.Account.EventCera,AccountCargoGold=result.Account.AccountCargoGold,
                        AssetRevision=result.Account.AssetRevision,Premium=result.Account.Premium,Exchange=result.Account.Exchange};
                    publish=[updated];
                    if(live.Selected!=null&&context.Snapshot.Get<LocalAssetsSnapshot>() is {} current)
                    {
                        if(!current.Current(live))throw new LocalEntryLeaseException();
                        var shared=current with {Cera=updated.Cera,EventCera=updated.EventCera,AccountRevision=updated.AssetRevision,
                            Premium=updated.Premium,Exchange=updated.Exchange};
                        // 账号金库由全部角色共用，正在线的角色也要换上新内容。
                        if(command.Intent is LocalGmCargoCommand or LocalGmAuctionCommand or LocalGmItemCommand {Action:LocalGmItemAction.Manage}
                            &&result.Assets is {} edited)
                            shared=LocalItemRules.WithItems(shared,LocalItemRules.All(shared).Where(row=>!Shared(row))
                                .Concat(LocalItemRules.All(edited).Where(Shared))) with {LastMove=current.LastMove,
                                AccountCargoCapacity=edited.AccountCargoCapacity,AccountCargoGold=edited.AccountCargoGold};
                        LocalAssetsRules.Validate(shared,updated);
                        publish=[updated,shared];
                    }
                }
                return new("LocalGmWebValue",Prepared:new Prepared(write,Wrap(result,publish)));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Refuse(LocalGmStatus.LeaseLost,"角色状态已变化，请刷新后重试。");}
        catch(LocalEntryPersistenceException ex){return Refuse(LocalGmStatus.PersistenceFailure,ex.Phase);}
    }

    public static LocalGmOutcome Result(IModuleOutcome? outcome)
    {
        if(outcome is not LocalGameplayOutcome reset)return (LocalGmOutcome)outcome!;
        var status=reset.Result switch
        {
            LocalGameplayStatus.SkillsReset=>LocalGmStatus.Granted,
            LocalGameplayStatus.Unchanged=>LocalGmStatus.Unchanged,
            LocalGameplayStatus.LeaseLost=>LocalGmStatus.LeaseLost,
            LocalGameplayStatus.PersistenceFailure=>LocalGmStatus.PersistenceFailure,
            _=>LocalGmStatus.Rejected
        };
        return new(status,reset.Account,reset.Assets,LocalGmOperation.ResetSkills,Reason:reset.Reason,Apply:status==LocalGmStatus.Granted);
    }

    private static bool Shared(LocalItemAsset row)=>LocalItemRules.SharedLocation(row.Location)||LocalSharedMaterialRules.IsShared(row);
    private static CommandEffect Wrap(LocalGmOutcome result,ImmutableArray<IModuleState> changes)
        =>new("LocalGmWebValue",new LocalGmWebValueOutcome(result with {Apply=false},changes));
    private sealed class Prepared(IPreparedCommandEffect inner,CommandEffect success):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit()=>inner.Commit() is {} failure?Wrap(Result(failure.Outcome),[]):null;
        public void Dispose()=>inner.Dispose();
    }
    private sealed class TargetStore(ILocalGmWebValueStore store,LocalGmWebTarget target,
        LocalAccountSnapshot account,LocalAssetsSnapshot assets) : ILocalAssetsStore,ILocalCdkMailStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
            =>ReferenceEquals(account,expected)?Task.FromResult(assets):throw new LocalEntryLeaseException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>ReferenceEquals(account,expected)&&ReferenceEquals(assets,before)
                ?store.PrepareWebTargetAsync(target,account,assets,character,next,token):throw new LocalEntryLeaseException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareCdkMailAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,LocalGiftMailCommand gift,CancellationToken token,LocalGmWebTarget? webTarget=null)
            =>ReferenceEquals(account,expected)&&ReferenceEquals(assets,before)&&webTarget is null&&store is ILocalCdkMailStore cdks
                ?cdks.PrepareCdkMailAsync(account,assets,character,next,gift,token,target):throw new LocalEntryLeaseException();
    }
}
