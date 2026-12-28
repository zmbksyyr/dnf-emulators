using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmAuctionCommand(string Account,ushort Character,Guid Request,long Revision,string Action,
    uint Item,uint Count,uint UnitPrice,ushort Slot=0,Guid Instance=default,long ListingId=0,uint Quantity=0,uint TotalPrice=0):SessionCommand,ILocalGmTarget;

public interface ILocalGmAuctionStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareWebAuctionAsync(LocalGmWebTarget? target,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalGmAuctionCommand command,LocalRewardReceipt receipt,CancellationToken token);
}

internal static class LocalGmAuction
{
    internal static async ValueTask<CommandEffect> ExecuteAsync(ILocalGmWebValueStore store,LocalGmWebTarget? target,
        LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGmAuctionCommand op,CancellationToken token)
    {
        CommandEffect Result(LocalGmStatus status,string? reason=null)=>new("LocalGmAuction",new LocalGmOutcome(status,account,assets,Reason:reason));
        if(store is not ILocalGmAuctionStore auction)return Result(LocalGmStatus.Rejected,"本服未启用拍卖。");
        var receipt=new LocalRewardReceipt($"gm-auction:{op.Request:N}",JsonSerializer.Serialize(op),op.Action);
        if(assets.Receipts.TryGetValue(receipt.Key,out var prior))
            return prior.Input==receipt.Input&&prior.Result==receipt.Result?Result(LocalGmStatus.Replay):
                Result(LocalGmStatus.Rejected,"同一个请求编号不能用于其他拍卖操作。");
        if(op.Revision!=assets.Revision)return Result(LocalGmStatus.LeaseLost,"角色数据已变化，请重新查询。");
        try
        {
            var write=await auction.PrepareWebAuctionAsync(target,account,assets,op,receipt,token);
            var success=new CommandEffect("LocalGmAuction",new LocalGmOutcome(LocalGmStatus.Granted,
                write.ProposedAccount,write.ProposedAssets,Apply:target==null));
            return new("LocalGmAuction",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure)));
        }
        catch(InvalidDataException ex){return Result(LocalGmStatus.Rejected,ex.Message);}
    }
}
