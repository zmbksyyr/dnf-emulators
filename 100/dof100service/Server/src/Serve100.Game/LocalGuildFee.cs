using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>公会个人收支：大厅项目扣背包里的公会硬币道具和金币（客户端也是按背包数量判断够不够），
/// 发红包消耗一个 Item，领红包增加 Cera。</summary>
public sealed record LocalGuildFeeCommand(uint Coins,uint Gold) : SessionCommand
{
    public const uint CoinItem=490011648;
    public uint Item { get; init; }
    public uint Cera { get; init; }
    /// <summary>从背包各堆里凑够 coins 个公会硬币，不够返回 null。</summary>
    public static ImmutableArray<LocalAssetDebit>? CoinDebits(LocalAssetsSnapshot assets,uint coins)=>Debits(assets,CoinItem,coins);
    public static ImmutableArray<LocalAssetDebit>? Debits(LocalAssetsSnapshot assets,uint item,uint count)
    {
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();uint left=count;
        foreach(var row in LocalItemRules.All(assets).Where(row=>row.Location==0&&row.Template.TemplateId==item&&!row.Attributes.Locked))
        {
            uint take=Math.Min(left,row.Count);
            if(take==0)break;
            debits.Add(new(row.InstanceId,take,row));left-=take;
        }
        return left==0?debits.ToImmutable():null;
    }
}
public sealed record LocalGuildFeeOutcome(bool Paid,LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) : IModuleOutcome
{
    public string Status=>Paid?"Paid":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Paid?[Account,Assets]:[];
}
public sealed class LocalGuildFeeExecutor(ILocalAssetsStore store,ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalGuildDonationCommand donation)return await donation.PrepareAsync(store,context,token);
        if(command is not LocalGuildFeeCommand fee)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
        var before=context.Snapshot.Get<LocalAssetsSnapshot>()!;
        var rejected=new CommandEffect("LocalGuildFee",new LocalGuildFeeOutcome(false,account,before));
        if(LocalGuildFeeCommand.CoinDebits(before,fee.Coins) is not {} debits
            ||LocalGuildFeeCommand.Debits(before,fee.Item,fee.Item==0?0u:1u) is not {} item||before.Gold<fee.Gold)return rejected;
        var planned=LocalAssetsRules.PlanChange(account,before,[..debits,..item],[],new(Gold:-(long)fee.Gold,Cera:fee.Cera),nextCharacter:account.Selected);
        var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,planned,token);
        return new("LocalGuildFee",Prepared:new LocalDungeonPreparedEffect(write,
            new("LocalGuildFee",new LocalGuildFeeOutcome(true,write.ProposedAccount,write.ProposedAssets)),rejected));
    }
}
