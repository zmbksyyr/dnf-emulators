using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSideEventsCommand(ushort Opcode,ushort Sequence,byte[] Body,bool Pixel=true,bool Air=true,
    uint Supply=0,Guid Instance=default,bool DeferViews=false):SessionCommand;
public sealed record LocalSideNotification(ushort Opcode,byte[] Body);
public sealed record LocalSideEventsOutcome(bool Ok,LocalSideEvents.View? View,ImmutableArray<LocalSideNotification> Updates,
    byte[] Payload,ImmutableArray<string> Messages,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,
    string? Reason=null):IModuleOutcome
{
    public string Status=>Ok?"Applied":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>View==null?[]:Account!=null&&Assets!=null?[View,Account,Assets]:[View];
}

public interface ILocalSideEventsStore
{
    Task<string?> ReadSideEventsAsync(LocalAccountSnapshot account,CancellationToken token);
    Task SaveSideEventsAsync(LocalAccountSnapshot account,string? previous,string next,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareSideEventsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,string? previous,string next,CancellationToken token);
}

public sealed class LocalSideEventsExecutor(ILocalSideEventsStore store,ILocalAssetsStore inventory,ILocalItemTemplates items,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalSideEventsCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        CommandEffect Reject(string reason)=>new("LocalSideEvents",new LocalSideEventsOutcome(false,null,[],request.Body,[],Reason:reason));
        if(account is not {Selected:not null}||!LocalEntryRules.Owns(account,context.SessionId)
            ||request.Opcode!=46&&(account.Phase!=LocalEntryPhase.TownReady||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})
            ||context.Snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel)
            return Reject("Not in town");
        try
        {
            // 单开像素时进城只记会话标记，连账号文档也等真正需要组全表时才读。
            var previous=request is {Opcode:120,DeferViews:true,Air:false}?null:await store.ReadSideEventsAsync(account,token);
            var now=clock?.Invoke()??DateTimeOffset.UtcNow;
            var game=new LocalSideEvents(account,context.Snapshot.Get<LocalSideEvents.View>(),previous,now,
                context.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0);
            var result=game.Run(request,context.Snapshot.ProcessedCommands);
            if(game.ChangedState is not {} next)return new("LocalSideEvents",result);
            if(!game.HasReward&&request.Opcode!=507)
            {
                await store.SaveSideEventsAsync(account,previous,next,token);
                return new("LocalSideEvents",result);
            }
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets==null||!assets.Current(account))assets=await inventory.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(assets,account);
            var actor=account.Selected;
            LocalAssetsSnapshot after;
            if(request.Opcode==507)
            {
                var row=LocalUseItemRules.Source(assets,BitConverter.ToUInt16(request.Body),request.Supply,now.ToUnixTimeMilliseconds());
                if(row.InstanceId!=request.Instance)return Reject("背包内容已变化。");
                after=LocalAssetMutations.PlanChange(account,assets,[new(row.InstanceId,1,row)],[],new());
            }
            else (actor,after)=game.Deliver(account,assets,items,request);
            var write=await store.PrepareSideEventsAsync(account,assets,actor,after,previous,next,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,assets,actor,after,write.ProposedAccount,write.ProposedAssets);
                return new("LocalSideEvents",Prepared:new Prepared(write,
                    result with {Account=write.ProposedAccount,Assets=write.ProposedAssets},Reject("Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Account changed");}
        catch(LocalEntryPersistenceException e){return Reject("Persistence:"+e.Phase);}
        catch(InvalidDataException e){return Reject(e.Message);}
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalSideEventsOutcome published,CommandEffect rejected):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalSideEvents",published);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){write.Dispose();return rejected;}
        }
        public void Dispose()=>write.Dispose();
    }
}
