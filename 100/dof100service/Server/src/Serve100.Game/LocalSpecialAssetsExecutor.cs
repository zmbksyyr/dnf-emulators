using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSpecialAssetsReadCommand : SessionCommand;
public sealed record LocalSpecialAssetsMoveCommand(LocalAssetMove Move) : SessionCommand;
public enum LocalSpecialAssetsStatus { Projected,Moved,Replayed,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalSpecialMoveReplay(LocalAssetMove Request,long Revision,long AccountRevision,LocalAssetMoveResult Result) : IModuleState;
public sealed record LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalAssetMoveResult? Move=null,bool Apply=false,LocalSpecialMoveReplay? Replay=null,string? Reason=null) : IModuleOutcome
{
    public bool RefreshPets {get;init;}
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>!Apply || Assets is null?[]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}
/// <summary>The existing account owner commits complete special profile state with ordinary wallets and inventory.</summary>
public sealed class LocalSpecialAssetsExecutor(ILocalAssetsStore store,ICommandExecutor inner,ILocalAvatarCloneCatalog? clones=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalSpecialAssetsReadCommand or LocalSpecialAssetsMoveCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Failure(LocalSpecialAssetsStatus status,string? reason=null)=>new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(status,account,published,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalSpecialAssetsStatus.LeaseLost);
        if(!LocalAssetsRules.CanProject(account))return Failure(LocalSpecialAssetsStatus.Rejected,"Special assets require a loaded selected character");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            LocalSpecialAssetsRules.Validate(account.Selected!.Gameplay.SpecialAssets);
            if(command is LocalSpecialAssetsReadCommand)return new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Projected,account,before));
            var request=((LocalSpecialAssetsMoveCommand)command).Move;
            var run=context.Snapshot.Get<LocalDungeonState>();
            var recovery=context.Snapshot.Get<LocalTownRecovery>();
            if(!LocalAssetsRules.CanMove(account,run,recovery)
                && !(LocalSpecialMoveRules.HasWornEndpoint(request) && LocalAssetsRules.CanExchangeInDungeon(account,run,recovery)))
                return Failure(LocalSpecialAssetsStatus.Rejected,"Special moves require a ready town or equipment exchange in a loaded dungeon room");
            if(context.Snapshot.Get<LocalSpecialMoveReplay>() is {} replay && replay.Request==request && replay.Revision==before.Revision && replay.AccountRevision==before.AccountRevision)
                return new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Replayed,account,before,replay.Result,true,replay));
            // 旧客户端视图可能把已穿宠物报成空槽。拒绝本次交换，使用同一已校验快照恢复两端。
            if(request is {SourceList:7,SourceSlot:<=159,DestinationList:3,DestinationSlot:26 or 33,DestinationTemplate:0,
                Count:1,DestinationStack:0,ActorIndex:uint.MaxValue,State0:0,State1:0}
                && account.Selected.Gameplay.SpecialAssets.Items.Any(x=>x.Location==7 && x.Slot==request.SourceSlot
                    && x.Pet is not null && x.Template.TemplateId==request.SourceTemplate)
                && account.Selected.Gameplay.SpecialAssets.Items.Any(x=>x.Location==3 && x.Slot==request.DestinationSlot && x.Pet is not null))
                return new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Rejected,account,before,
                    Reason:"Occupied creature slot reported empty"){RefreshPets=true});
            bool allowPremium=context.Snapshot.Get<LocalChannelState>() is null or {Kind:LocalChannelKind.Town};
            var clonePlan=clones is null?null:LocalAvatarCloneMoveRules.Plan(account,request,clones,allowPremium);
            var plan=clonePlan is null?LocalSpecialMoveRules.Plan(account,account.Selected.Gameplay,request,allowPremium)
                :(Next:clonePlan.Character.Gameplay,Result:clonePlan.Result);
            if(LocalSpecialAssetsRules.SameState(account.Selected.Gameplay.SpecialAssets,plan.Next.SpecialAssets))
                return new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Moved,account,before,plan.Result));
            var character=account.Selected with {Gameplay=plan.Next};
            var write=clonePlan is null?await store.PrepareGameplayChangeAsync(account,before,character,before,token)
                :await store.PrepareAvatarCloneMoveAsync(account,before,clonePlan,token);
            try{return new("LocalSpecialAssets",Prepared:new Prepared(write,account,before,character,request,plan.Result));}catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failure(LocalSpecialAssetsStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Failure(LocalSpecialAssetsStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Failure(LocalSpecialAssetsStatus.Rejected,ex.Message);}
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        public CommandEffect Success {get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot beforeAccount,LocalAssetsSnapshot before,
            LocalCharacter planned,LocalAssetMove request,LocalAssetMoveResult move)
        {
            _write=write;var account=write.ProposedAccount;var assets=write.ProposedAssets;
            var expected=LocalAssetsRules.ProposedGameplayAccount(beforeAccount,before,planned,assets);
            if(!LocalAssetsRules.MatchesMaterialization(before,before,assets) || !LocalAssetsRules.SameAccountFacts(expected,account)
                || !LocalSpecialAssetsRules.MatchesSpecialMaterialization(planned.Gameplay,account.Selected!.Gameplay))
                throw new InvalidDataException("Prepared special move differs from its complete frozen plan");
            LocalAssetsRules.Validate(assets,account);LocalSpecialAssetsRules.Validate(account.Selected!.Gameplay.SpecialAssets);
            Success=new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Moved,account,assets,move,true,
                new(request,assets.Revision,assets.AccountRevision,move)));
            _failure=new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.PersistenceFailure,beforeAccount,before,Reason:"Commit"));
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
