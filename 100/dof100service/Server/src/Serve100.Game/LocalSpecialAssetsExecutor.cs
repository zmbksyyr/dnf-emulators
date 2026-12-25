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
    public bool RefreshAuras {get;init;}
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
        bool duelLobby=command is LocalSpecialAssetsMoveCommand&&LocalAssetsRules.InDuelLobby(account,context.Snapshot);
        if(!duelLobby&&!LocalAssetsRules.CanProject(account))return Failure(LocalSpecialAssetsStatus.Rejected,"Special assets require a loaded selected character");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            LocalSpecialAssetsRules.Validate(account.Selected!.Gameplay.SpecialAssets);
            if(command is LocalSpecialAssetsReadCommand)return new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Projected,account,before));
            var request=((LocalSpecialAssetsMoveCommand)command).Move;
            var run=context.Snapshot.Get<LocalDungeonState>();
            var recovery=context.Snapshot.Get<LocalTownRecovery>();
            if(!duelLobby&&!LocalAssetsRules.CanMove(account,run,recovery)
                && !(LocalSpecialMoveRules.HasWornEndpoint(request) && LocalAssetsRules.CanExchangeInDungeon(account,run,recovery)))
                return Failure(LocalSpecialAssetsStatus.Rejected,"Special moves require a ready town or equipment exchange in a loaded dungeon room");
            if(context.Snapshot.Get<LocalSpecialMoveReplay>() is {} replay && replay.Request==request && replay.Revision==before.Revision && replay.AccountRevision==before.AccountRevision)
                return new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Replayed,account,before,replay.Result,true,replay));
            // A worn endpoint can be stale in either direction, including a
            // removed skin still shown by the client. Refresh without applying the move.
            if(StaleWornView(request,account.Selected.Gameplay.SpecialAssets) is {} kind)
                return new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Rejected,account,before,
                    Reason:"Worn appearance differs from the current inventory")
                    {RefreshPets=kind==LocalSpecialItemKind.Pet,RefreshAuras=kind==LocalSpecialItemKind.Avatar});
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
    private static LocalSpecialItemKind? StaleWornView(LocalAssetMove move,LocalSpecialAssetsState state)
    {
        if(move.Count>1||move.DestinationStack>1||move.ActorIndex!=uint.MaxValue||move.State0!=0||move.State1!=0)return null;
        static LocalSpecialItemKind? Worn(byte list,ushort slot)=>(list,slot) switch
        {
            (3,26 or 33)=>LocalSpecialItemKind.Pet,
            (3 or 17,9 or 11)=>LocalSpecialItemKind.Avatar,
            _=>null
        };
        var from=Worn(move.SourceList,move.SourceSlot);
        var to=Worn(move.DestinationList,move.DestinationSlot);
        if((from??to) is not {} kind)return null;
        if(from is not null&&to is not null)
        {
            if(from!=to||move.SourceSlot==move.DestinationSlot)return null;
        }
        else
        {
            var bag=LocalSpecialAssetsRules.Bag(kind,state.AvatarExpansion);
            byte list=from is null?move.SourceList:move.DestinationList;
            ushort slot=from is null?move.SourceSlot:move.DestinationSlot;
            if(list!=bag.List||slot!=ushort.MaxValue&&(slot<bag.First||slot>bag.Last))return null;
        }
        uint Actual(ushort slot)=>state.Items.SingleOrDefault(x=>x.Location==3&&x.Slot==slot)?.Template.TemplateId??0;
        return (from is not null&&Actual(move.SourceSlot)!=move.SourceTemplate)
            ||(to is not null&&Actual(move.DestinationSlot)!=move.DestinationTemplate)?kind:null;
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
