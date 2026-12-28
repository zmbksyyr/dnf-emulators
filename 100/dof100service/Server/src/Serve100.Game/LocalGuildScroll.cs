using System.Collections.Immutable;

namespace Serve100.Game;

public readonly record struct LocalGuildScrollTotal(uint Guild,long Created,uint Gate,int Count);
public interface ILocalGuildScrollStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareGuildScrollAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalGuildScrollTotal expected,long nowMs,CancellationToken token);
}
public sealed record LocalGuildScrollCommand(ushort Actor,ushort Sequence,ushort Slot,uint Item,LocalGuildScrollTotal Before) : SessionCommand;
public sealed record LocalGuildScrollHistory(Guid Owner,long Epoch,ushort Actor,long Selection,ImmutableArray<ushort> Recent):IModuleState;
public sealed record LocalGuildScrollOutcome(string Status,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,
    LocalGuildScrollHistory? History=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>History==null?[]:[Account!,Assets!,History];
}
public sealed class LocalGuildScrollExecutor(ILocalGuildScrollStore store,ICommandExecutor inner,TimeProvider? clock=null):ICommandExecutor
{
    public static uint Gate(uint item)=>item switch
    {
        10161078=>8504,10161079=>8507,10161080=>8505,10161081=>8503,10161082=>8508,10161083=>8500,_=>0
    };
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalGuildScrollCommand request)return await inner.ExecuteAsync(command,context,token);
        CommandEffect Reject()=>new("GuildScroll",new LocalGuildScrollOutcome("Rejected"));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        if(account?.Selected is not {} actor||actor.Id!=request.Actor||!LocalEntryRules.Owns(account,context.SessionId)
            ||account.Phase!=LocalEntryPhase.TownReady||assets==null||!assets.Current(account)||request.Before.Guild==0
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject();
        var item=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==request.Slot);
        var now=(clock??TimeProvider.System).GetUtcNow();
        if(item==null||item.Count<1||item.Template.TemplateId!=request.Item||request.Before.Gate==0||request.Before.Gate!=Gate(request.Item)
            ||!LocalItemQuickSlots.OpenInventory(item,assets)||!LocalItemRules.OrdinaryNew(item)||item.Attributes.Locked
            ||item.Attributes.ExpiresAt is {} until&&until<=now.ToUnixTimeSeconds())return Reject();
        long selection=context.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0;
        var last=context.Snapshot.Get<LocalGuildScrollHistory>();
        ImmutableArray<ushort> recent=last?.Owner==account.OwnerGuid&&last.Actor==actor.Id&&last.Epoch==account.Epoch
            &&last.Selection==selection?last.Recent:[];
        if(recent.Contains(request.Sequence))return Reject();
        try
        {
            var next=LocalAssetMutations.PlanChange(account,assets,[new(item.InstanceId,1,item)],[],new());
            var write=await store.PrepareGuildScrollAsync(account,assets,next,request.Before,now.ToUnixTimeMilliseconds(),token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,actor,next);
                if(recent.Length==16)recent=recent.RemoveAt(0);
                var history=new LocalGuildScrollHistory(account.OwnerGuid,account.Epoch,actor.Id,selection,recent.Add(request.Sequence));
                var success=new LocalGuildScrollOutcome("Applied",write.ProposedAccount,write.ProposedAssets,history);
                return new("GuildScroll",Prepared:new LocalDungeonPreparedEffect(write,new("GuildScroll",success),Reject()));
            }
            catch{write.Dispose();throw;}
        }
        catch(Exception ex) when(ex is InvalidDataException or LocalEntryLeaseException or LocalEntryPersistenceException){return Reject();}
    }
}
