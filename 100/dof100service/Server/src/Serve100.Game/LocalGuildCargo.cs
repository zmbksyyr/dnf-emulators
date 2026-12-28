using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalGuildStorage(uint Guild,long Created,long Revision,ImmutableArray<LocalItemAsset> Items);
public sealed record LocalGuildTransfer(bool Deposit,ushort BagSlot,ushort Cell,uint Item,uint Count);
public sealed record LocalGuildCargoCommand(ushort Sequence,ushort Actor,LocalGuildStorage Before,ushort Capacity,LocalGuildTransfer Request):SessionCommand;
public sealed record LocalGuildCargoPlan(LocalGuildStorage Storage,LocalAssetsSnapshot Assets,ushort BagSlot,LocalGuildTransfer Transfer);
public sealed record LocalGuildCargoLog(string Name,byte Action,uint At,uint Item,uint Count);
// etc/guild.etc [guild storage upgrade info]。上限 56，但表只给出三个可付费的起始容量。
public sealed record LocalGuildUpgradeCost(uint Gold,uint Points,uint Cubes,ushort Capacity)
{
    public static LocalGuildUpgradeCost? For(ushort size)=>size switch
    {
        8=>new(1_000_000,2000,1800,16),
        16=>new(1_500_000,3000,2700,32),
        32=>new(2_300_000,4000,4000,48),
        _=>null
    };
}
public sealed record LocalGuildUpgrade(uint Guild,long Created,ushort From,string Name,long At);
public sealed record LocalGuildUpgradeCommand(ushort Actor,LocalGuildUpgrade Upgrade):SessionCommand;

public interface ILocalGuildCargoStore
{
    ValueTask<LocalGuildStorage?> ReadGuildStorageAsync(uint guild,long created,CancellationToken token);
    ValueTask<IReadOnlyList<LocalGuildCargoLog>> ReadGuildCargoHistoryAsync(uint guild,long created,CancellationToken token);
    ValueTask<IReadOnlyList<LocalGuildUpgrade>> ReadGuildUpgradesAsync(CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareGuildUpgradeAsync(LocalAccountSnapshot owner,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalGuildUpgrade upgrade,CancellationToken token);
    ValueTask MoveGuildStorageAsync(LocalGuildStorage storage,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareGuildTransferAsync(LocalAccountSnapshot owner,LocalAssetsSnapshot before,LocalGuildCargoPlan plan,CancellationToken token);
}

public static class LocalGuildCargoRules
{
    public static LocalGuildCargoPlan Plan(LocalAccountSnapshot owner,LocalAssetsSnapshot before,LocalGuildCargoCommand command)
    {
        var request=command.Request;var cargo=command.Before;var items=cargo.Items;
        if(command.Actor!=owner.Selected?.Id||cargo.Guild==0||request.Cell>=command.Capacity||request.Count==0)
            throw new InvalidDataException("Invalid guild storage slot or actor");
        var held=items.SingleOrDefault(item=>item.Slot==request.Cell);
        var source=request.Deposit?LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==request.BagSlot):held;
        // 能不能放由客户端按物品置灰，这里只核对物品、数量、锁定和堆叠上限。
        if(source is null||source.Template.TemplateId!=request.Item||source.Template.Kind!=LocalItemKind.Stackable
            ||source.Count<request.Count||source.Attributes.PinnedForSort||request.Count>LocalItemRules.StackCapacity(source.Template)
            ||!LocalItemRules.SupportedNew(source))
            throw new InvalidDataException("Guild storage requires an unlocked ordinary stack");
        LocalAssetsSnapshot next;ushort slot=request.BagSlot;
        if(request.Deposit)
        {
            if(held is not null&&(!LocalItemRules.Stack(held,source)||held.Count>LocalItemRules.StackCapacity(source.Template)-request.Count))
                throw new InvalidDataException("Guild storage destination is occupied or full");
            var row=held is null?source with {Slot=request.Cell,Count=request.Count,InstanceId=Guid.NewGuid()}
                :held with {Count=checked(held.Count+request.Count)};
            items=held is null?items.Add(row):items.Replace(held,row);
            next=LocalAssetMutations.Consume(owner,before,new LocalAssetDebit(source.InstanceId,request.Count,source));
        }
        else
        {
            items=request.Count==source.Count?items.Remove(source):items.Replace(source,source with {Count=source.Count-request.Count});
            next=LocalAssetMutations.PlanGrant(owner,before,new LocalAssetGrant(source.Template,request.Count,source.Attributes,source.Raw119,source.Detail));
            var added=LocalAssetMutations.Granted(before,next);
            // S248 只编码一个目的格，跨格取出须拆成两次。
            if(added.Length!=1||added[0].Location!=0||added[0].TemplateId!=request.Item||added[0].Granted!=request.Count)throw new InvalidDataException("Withdrawal requires one available bag slot");
            slot=added[0].Slot;
        }
        return new(cargo with {Items=items,Revision=checked(cargo.Revision+1)},next,slot,request);
    }
}
public sealed record LocalGuildCargoReplay(long Epoch,ushort Actor,ushort Sequence,LocalGuildTransfer Request):IModuleState;
public sealed record LocalGuildCargoOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets=null,
    LocalGuildCargoPlan? Plan=null,LocalGuildCargoReplay? Replay=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Replay is null?[]:[Account,Assets!,Replay];
}
public sealed class LocalGuildCargoExecutor(ILocalAssetsStore store,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalGuildCargoCommand or LocalGuildUpgradeCommand))return await inner.ExecuteAsync(command,context,token);
        var owner=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var failed=new CommandEffect("LocalGuildCargo",new LocalGuildCargoOutcome("Rejected",owner));

        if(store is not ILocalGuildCargoStore storage||!LocalEntryRules.Owns(owner,context.SessionId)
            ||!LocalAssetsRules.CanMove(owner,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))return failed;
        try
        {
            var assets=await store.ReadAssetsAsync(owner,token);
            if(command is LocalGuildUpgradeCommand pay)
            {
                var grant=pay.Upgrade;
                if(owner.Selected is not {} actor||pay.Actor!=actor.Id||grant.Name!=actor.Name||grant.Guild==0
                    ||LocalGuildUpgradeCost.For(grant.From) is not {} cost||assets.Gold<cost.Gold
                    ||LocalUpgradeFunds.Crystal(assets) is not {} cube||!LocalSharedMaterialRules.Plain(cube)
                    ||cube.Attributes is not {Binding:0,ExpiresAt:null,Locked:false}||cube.Count<cost.Cubes)return failed;
                var next=LocalAssetsRules.PlanChange(owner,assets,[new(cube.InstanceId,cost.Cubes,cube)],[],new(Gold:-(long)cost.Gold));
                var debit=await storage.PrepareGuildUpgradeAsync(owner,assets,next,grant,token);
                try
                {
                    LocalPreparedGameplayProof.Validate(debit,owner,assets,actor,next);
                    return new("LocalGuildCargo",Prepared:new LocalDungeonPreparedEffect(debit,
                        new("LocalGuildCargo",new LocalGuildFeeOutcome(true,debit.ProposedAccount,debit.ProposedAssets)),failed));
                }
                catch{debit.Dispose();throw;}
            }
            var transfer=(LocalGuildCargoCommand)command;
            var replay=new LocalGuildCargoReplay(owner.Epoch,transfer.Actor,transfer.Sequence,transfer.Request);
            if(context.Snapshot.Get<LocalGuildCargoReplay>()==replay)return failed;
            var plan=LocalGuildCargoRules.Plan(owner,assets,transfer);
            var write=await storage.PrepareGuildTransferAsync(owner,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,owner,assets,owner.Selected!,plan.Assets);
                var outcome=new LocalGuildCargoOutcome("Stored",write.ProposedAccount,write.ProposedAssets,plan,replay);
                return new("LocalGuildCargo",Prepared:new LocalDungeonPreparedEffect(write,new("LocalGuildCargo",outcome),failed));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException){return failed;}
        catch(LocalEntryPersistenceException){return failed;}
        catch(LocalEntryLeaseException){return failed;}
    }
}
