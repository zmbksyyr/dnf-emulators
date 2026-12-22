using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalMythConversionPool(ImmutableHashSet<uint> Inputs,ImmutableArray<LocalWeiyangWeighted> Outputs);
public interface ILocalMythConversionCatalog
{
    /// <summary>凭证的 [transformation mythology info]；不是变换凭证时返回空。</summary>
    ImmutableArray<LocalMythConversionPool> Pools(uint ticket);
    /// <summary>生成一件全新的神话装备，专属属性重新抽取。</summary>
    LocalAssetGrant Create(uint template);
}
public sealed record LocalMythConversionCommand(ushort Slot,uint Template,ushort Ticket):SessionCommand;
public sealed record LocalMythConversionOutcome(string Status,string? Reason=null,ushort Slot=0,uint Template=0,
    LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Account is not null&&Assets is not null?[Account,Assets]:[];
}

/// <summary>神话变换：凭证和原装备一起消耗，换成同组里另一件。原装备的强化、增幅、附魔和徽章不保留。</summary>
public sealed class LocalMythConversionExecutor(ILocalAssetsStore store,ILocalMythConversionCatalog catalog,ICommandExecutor inner,
    Func<int,int>? random=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalMythConversionCommand request)return await inner.ExecuteAsync(command,context,token);
        static CommandEffect Fail(string status,string reason)=>new("LocalMythConversion",new LocalMythConversionOutcome(status,reason));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{Gameplay.Initialized:true} character}
            ||!LocalEntryRules.Owns(account,context.SessionId)||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return Fail("Scene","请回到城镇后再变换神话装备。");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);
            var ticket=before.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==request.Ticket);
            var source=before.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==request.Slot&&x.Template.TemplateId==request.Template);
            if(ticket is null||source is null)return Fail("Invalid","请重新放入神话装备和变换凭证。");
            if(ticket.Attributes.Locked||source.Attributes.Locked)return Fail("Invalid","装备或凭证已锁定。");
            if(source.Attributes.ExpiresAt is not null)return Fail("Invalid","限时装备不能变换。");
            var pool=catalog.Pools(ticket.Template.TemplateId).FirstOrDefault(x=>x.Inputs.Contains(request.Template));
            if(pool is null)return Fail("Invalid","该装备不能使用这张凭证变换。");
            var choices=pool.Outputs.Where(x=>x.Item!=request.Template).ToArray();
            int roll=(random??Random.Shared.Next)(choices.Sum(x=>x.Weight)),index=0;
            while((roll-=choices[index].Weight)>=0)index++;
            var grant=catalog.Create(choices[index].Item);
            string input=JsonSerializer.Serialize(new {Source="MythConversion/v1",Item=source.InstanceId,source.Template.TemplateId,Ticket=ticket.Template.TemplateId});
            // 原装备只能消耗一次，用它的实例编号作收据键。
            var next=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source),new(ticket.InstanceId,1,ticket)],[grant],new(),
                new($"myth-conversion:{source.InstanceId:N}",input,choices[index].Item.ToString()),preferQuickSlots:false);
            var write=await store.PrepareGameplayChangeAsync(account,before,character,next,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,character,next);
                var made=LocalAssetMutations.Granted(before,write.ProposedAssets).Single(x=>x.TemplateId==choices[index].Item);
                return new("LocalMythConversion",Prepared:new Prepared(write,new("Applied",null,made.Slot,made.TemplateId,write.ProposedAccount,
                    write.ProposedAssets),Fail("Commit","保存失败，物品未变更。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryPersistenceException){return Fail("Persistence","保存失败，物品未变更。");}
        catch(LocalEntryLeaseException){return Fail("Lease","角色状态已变化，请重新登录。");}
        catch(InvalidDataException){return Fail("Invalid","物品状态有变化，请重新打开窗口。");}
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalMythConversionOutcome outcome,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalMythConversion",outcome);
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){return failure;}}
        public void Dispose()=>write.Dispose();
    }
}
