using Serve100.Game;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    internal async Task<(LocalGmOutcome Result,bool Notified)> EditMarketAsync(LocalGmAuctionCommand op,CancellationToken token)
    {
        var (first,read)=await RunWebValueAsync(op.Account,op.Character,op,token);
        if(first.Result!=LocalGmStatus.Granted||read is null)return (first,first.Result!=LocalGmStatus.Granted);
        bool shown=await RefreshLiveAsync(op.Account,null);
        if(op.Action=="buy"&&IsCharacterOnline(op.Account,op.Character))
            shown&=await NotifyCommittedAsync(read.Account,(ctx,ct)=>LocalCommerceModule.ProjectMailboxAsync(ctx,0,read.Account,ct),CancellationToken.None);
        return (first,shown);
    }
}
