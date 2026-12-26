using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalDazzlementCommand(ImmutableArray<LocalDazzlementChoice> Choices=default):SessionCommand;
public sealed record LocalDazzlementOutcome(LocalDazzlementBoard? Board,LocalDazzlementPage? Page=null,
    LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,string? Reason=null):IModuleOutcome
{
    public string Status=>Board is null?"Rejected":Assets is null?"Viewed":"Claimed";
    public ImmutableArray<IModuleState> StateChanges=>Page is null?[]:Assets is null?[Page]:[Account!,Assets,Page];
}

public sealed class LocalDazzlementExecutor(ILocalAssetsStore store,ICommandExecutor inner,ILocalItemTemplates templates):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDazzlementCommand request)return await inner.ExecuteAsync(command,context,token);
        static CommandEffect No(string reason)=>new("LocalDazzlement",new LocalDazzlementOutcome(null,Reason:reason));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{Level:>=95} actor}||!LocalEntryRules.Owns(account,context.SessionId))
            return No("眩惑之塔需要95级角色");
        var now=DateTimeOffset.UtcNow;
        int day=LocalDazzlement.Day(now);
        var history=await store.ReadAbaddonHistoryAsync(account,token);
        var board=LocalDazzlement.Board(history,actor.Id,day);
        var page=board.Page(actor.Id);
        if(request.Choices.IsDefault)return new("LocalDazzlement",new LocalDazzlementOutcome(board,page));
        if(context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle} run&&run.Current(account)
            ||context.Snapshot.Get<LocalDazzlementPage>()?.Matches(actor.Id,board)!=true)
            return No("请在城镇重新查看贮藏箱");
        try
        {
            var claim=LocalDazzlement.Select(board,request.Choices,out var prizes);
            var before=await store.ReadAssetsAsync(account,token);
            var grants=prizes.Select(p=>LocalGiftBoxRules.Grant(templates.Get(p.Item)
                ??throw new InvalidDataException("贮藏箱奖励道具不在资源表中"),p.Count,now)).ToImmutableArray();
            var after=LocalAssetMutations.PlanChange(account,before,[],grants,new(),claim);
            var revised=history.Select(h=>h.Character==actor.Id?h with {Receipts=after.Receipts}:h).ToImmutableArray();
            var next=LocalDazzlement.Board(revised,actor.Id,day);
            // C1584 不含周次。领完上一周后，下一只可领的箱子须重新打开，避免连续点击跨周误领。
            bool closed=board.Box.Week!=next.Box.Week&&next.Box.CanTake(day);
            var shown=closed?next with {Box=new(LocalDazzlement.Week(day),0,0,[])}:next;
            var write=await store.PrepareGameplayChangeAsync(account,before,actor,after,token);
            var success=new CommandEffect("LocalDazzlement",new LocalDazzlementOutcome(shown,shown.Page(actor.Id),write.ProposedAccount,write.ProposedAssets));
            return new("LocalDazzlement",Prepared:new LocalDungeonPreparedEffect(write,success,No("贮藏箱未保存")));
        }
        catch(InvalidDataException e){return No(e.Message);}
        catch(LocalEntryPersistenceException e){return No(e.Message);}
    }
}
