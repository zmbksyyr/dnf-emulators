using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGiftMailItem(uint Template,uint Count);
/// <summary>一份赠礼按附件格数拆成多封，金币仅随首封投递，同一 Key 对同一角色只投递一次。</summary>
public sealed record LocalGiftMailCommand(string Account,ushort Character,string Key,string Title,string Body,uint Gold,
    ImmutableArray<LocalGiftMailItem> Items) : SessionCommand;

/// <summary>兑换邮件的领取标志必须和正常赠送邮件、附件及回执在同一事务提交。</summary>
public interface ILocalCdkMailStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareCdkMailAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalGiftMailCommand gift,CancellationToken token);
}

internal static class LocalGiftMailExecution
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,Func<uint,LocalItemTemplate?> items,
        LocalGiftMailCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGmStatus status,string? reason=null)
            =>new("LocalGm",new LocalGmOutcome(status,account,assets,LocalGmOperation.Item,0,0,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGmStatus.LeaseLost);
        if(command.Account!=account.Account||account.Selected is not {Gameplay.Initialized:true} character||character.Id!=command.Character
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Result(LocalGmStatus.LeaseLost,"角色已不在城镇");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(assets,account);
            string key="gm-gift:"+command.Key;
            if(assets.Receipts.ContainsKey(key))return Result(LocalGmStatus.Replay);
            var now=DateTimeOffset.UtcNow;
            var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
            foreach(var item in command.Items)
            {
                var template=items(item.Template)??throw new InvalidDataException("物品不可发放："+item.Template);
                uint? quality=template.Kind==LocalItemKind.Stackable?null:(uint)Random.Shared.Next(1,999_999_999);
                grants.AddRange(LocalMailboxRules.GmMailAttachments(LocalGiftBoxRules.Grant(template,item.Count,now,quality)));
            }
            var delivery=LocalMailboxRules.DeliverGift(character.Id,character.Gameplay.Mailbox,key,
                new("GM",command.Title,command.Body,command.Gold,grants.ToImmutable()),checked((uint)now.ToUnixTimeSeconds()));
            var next=character with {Gameplay=character.Gameplay with {Mailbox=delivery.Next}};
            var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
                new(key,JsonSerializer.Serialize(command),JsonSerializer.Serialize(new {delivery.MailId})),next);
            var write=command.Key.StartsWith("cdk:",StringComparison.Ordinal)
                ?await (store as ILocalCdkMailStore??throw new InvalidDataException("存档不支持兑换邮件。"))
                    .PrepareCdkMailAsync(account,assets,next,planned,command,token)
                :await store.PrepareGameplayChangeAsync(account,assets,next,planned,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,assets,next,planned,write.ProposedAccount,write.ProposedAssets);
                var success=new CommandEffect("LocalGm",new LocalGmOutcome(LocalGmStatus.Granted,write.ProposedAccount,write.ProposedAssets,
                    LocalGmOperation.Item,0,0,Apply:true));
                return new("LocalGm",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Result(LocalGmStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGmStatus.LeaseLost);}
        catch(LocalEntryPersistenceException error){return Result(LocalGmStatus.PersistenceFailure,error.Phase);}
        catch(Exception error) when(error is InvalidDataException or OverflowException){return Result(LocalGmStatus.Rejected,error.Message);}
    }
}
