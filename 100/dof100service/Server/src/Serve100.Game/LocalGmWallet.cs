using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public abstract record LocalGmWalletCommand(string Account,ushort Character,long CeraAmount,long GoldAmount,
    Guid OperationId,string Reason) : SessionCommand,ILocalGmTarget
{
    // 网页指定余额时，预读到提交之间玩家可能已买卖。先核对回执，再比较预读余额。
    [System.Text.Json.Serialization.JsonIgnore] public long? ExpectedBalance {get;init;}
}
public sealed record LocalGmWalletGrantCommand(string Account,ushort Character,long CeraAmount,long GoldAmount,
    Guid OperationId,string Reason) : LocalGmWalletCommand(Account,Character,CeraAmount,GoldAmount,OperationId,Reason);
public sealed record LocalGmWalletDecreaseCommand(string Account,ushort Character,long CeraAmount,long GoldAmount,
    Guid OperationId,string Reason) : LocalGmWalletCommand(Account,Character,CeraAmount,GoldAmount,OperationId,Reason);
public sealed record LocalGmWalletDecreaseAuditInput(string Source,string Version,LocalGmWalletDecreaseCommand Intent);
public sealed record LocalGmWalletAuditResult(long CeraBefore,long CeraAfter,long GoldBefore,long GoldAfter,
    Guid Owner,long Epoch,long CharacterRevision,long AccountRevision,Guid ExecutorBuild);
public sealed record LocalGmWalletAuditInput(string Source,string Version,LocalGmWalletGrantCommand Intent);

/// <summary>Operator-only combined wallet grant, using the current owner and one shared transaction.</summary>
internal static class LocalGmWalletExecution
{
    // The operation identity encodes its immutable receipt owner. Reusing it against another
    // character is rejected even though durable receipts live in the selected character's scope.
    public static bool Targets(Guid operation,ushort character)
    {
        Span<byte> bytes=stackalloc byte[16];operation.TryWriteBytes(bytes);
        return character!=0&&BinaryPrimitives.ReadUInt16LittleEndian(bytes)==character&&bytes[2]==0x57&&bytes[3]==0x31;
    }
    internal static bool IsExactOperatorCredit(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalCharacter? character)
    {
        // Only a complete operator receipt can exceed the ordinary carry table. Other
        // assets, character progression and normal reward transactions remain unchanged.
        if(string.IsNullOrWhiteSpace(account.Account)||account.Selected is not {} selected
            ||character is not null&&!LocalAssetsRules.SameAccountFacts(account,account with {Selected=character,
                Characters=account.Characters.Select(c=>c.Id==character.Id?character:c).ToImmutableArray()})
            ||next.Receipts.Count!=before.Receipts.Count+1
            ||before.Receipts.Any(pair=>!next.Receipts.TryGetValue(pair.Key,out var prior)||!LocalItemRules.SameReceipt(pair.Value,prior))
            ||!LocalItemRules.SameAssets(before,next with {Gold=before.Gold,Cera=before.Cera,Receipts=before.Receipts}))return false;
        var added=next.Receipts.Where(pair=>!before.Receipts.ContainsKey(pair.Key)).ToArray();
        if(added.Length!=1)return false;
        var receipt=added[0].Value;
        try
        {
            var input=JsonSerializer.Deserialize<LocalGmWalletAuditInput>(receipt.Input);
            if(input is null||input.Source!="LocalOperator"||input.Version!="AuthorizedWalletGrant/v1")return false;
            if(input.Intent is not {} intent)return false;
            if(intent.Account!=account.Account||intent.Character!=selected.Id||!Targets(intent.OperationId,intent.Character)
                ||intent.GoldAmount<=0||intent.CeraAmount<0||intent.CeraAmount>int.MaxValue
                ||next.Gold>int.MaxValue||next.Cera>int.MaxValue
                ||checked(before.Gold+intent.GoldAmount)!=next.Gold||checked(before.Cera+intent.CeraAmount)!=next.Cera
                ||string.IsNullOrWhiteSpace(intent.Reason)||intent.Reason.Length>256||intent.Reason.Any(char.IsControl)
                ||receipt.Key!=$"gm-wallet:{intent.OperationId:N}"||added[0].Key!=receipt.Key
                ||receipt.Input!=JsonSerializer.Serialize(input)||receipt.Revision!=0||receipt.Grants.IsDefault||!receipt.Grants.IsEmpty)return false;
            var expected=new LocalGmWalletAuditResult(before.Cera,next.Cera,before.Gold,next.Gold,account.OwnerGuid,
                account.Epoch,before.Revision,before.AccountRevision,typeof(LocalGmExecutor).Assembly.ManifestModule.ModuleVersionId);
            return receipt.Result==JsonSerializer.Serialize(expected);
        }
        catch(Exception error) when(error is JsonException or OverflowException or ArgumentException){return false;}
    }
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,LocalGmPolicy policy,
        LocalGmWalletCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGmStatus status,string? reason=null)=>new("LocalGm",
            new LocalGmOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGmStatus.LeaseLost);
        if(!policy.CanUse(account.Account))return Result(LocalGmStatus.Forbidden,"Account is not authorized for operator wallet grants");
        if(!policy.CanUse(command.Account)||command.Account!=account.Account
            ||account.Selected is not {Gameplay.Initialized:true} character||command.Character!=character.Id)
            return Result(LocalGmStatus.Rejected,"Operator target is not the currently selected local account and character");
        if(!Targets(command.OperationId,command.Character)||command.CeraAmount is <0 or >int.MaxValue
            ||command.GoldAmount is <0 or >int.MaxValue||command.CeraAmount==0&&command.GoldAmount==0
            ||string.IsNullOrWhiteSpace(command.Reason)||command.Reason.Length>256||command.Reason.Any(char.IsControl))
            return Result(LocalGmStatus.Rejected,"Invalid bounded wallet intent or character-bound operation identity");
        if(!LocalGmLiveAccess.Ready(context.Snapshot,account))
            return Result(LocalGmStatus.Rejected,"角色尚未完成初始化，请稍后刷新。");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            var increase=$"gm-wallet:{command.OperationId:N}";
            var decrease=$"gm-wallet-decrease:{command.OperationId:N}";
            bool debit=command is LocalGmWalletDecreaseCommand;
            string key=debit?decrease:increase;
            string input=command switch
            {
                LocalGmWalletGrantCommand grant=>JsonSerializer.Serialize(new LocalGmWalletAuditInput("LocalOperator","AuthorizedWalletGrant/v1",grant)),
                LocalGmWalletDecreaseCommand remove=>JsonSerializer.Serialize(new LocalGmWalletDecreaseAuditInput("LocalOperator","AuthorizedWalletDecrease/v1",remove)),
                _=>throw new InvalidDataException("无效的钱包操作。")
            };
            long goldDelta=debit?-command.GoldAmount:command.GoldAmount,ceraDelta=debit?-command.CeraAmount:command.CeraAmount;
            if(assets.Receipts.TryGetValue(key,out var prior))
            {
                if(prior.Key!=key||prior.Input!=input||prior.Revision<=0||prior.Revision>assets.Revision||prior.Grants.IsDefault||!prior.Grants.IsEmpty)
                    throw new InvalidDataException("Wallet operation conflicts with its committed intent");
                var result=JsonSerializer.Deserialize<LocalGmWalletAuditResult>(prior.Result)??throw new InvalidDataException("Wallet result is absent");
                if(result.CeraBefore is <0 or >int.MaxValue||result.CeraAfter is <0 or >int.MaxValue
                    ||result.GoldBefore is <0 or >int.MaxValue||result.GoldAfter is <0 or >int.MaxValue
                    ||checked(result.CeraBefore+ceraDelta)!=result.CeraAfter||checked(result.GoldBefore+goldDelta)!=result.GoldAfter
                    ||result.Owner==Guid.Empty||result.Epoch<=0||result.CharacterRevision<0||result.AccountRevision<0
                    ||result.ExecutorBuild==Guid.Empty||prior.Revision!=checked(result.CharacterRevision+1)||prior.Result!=JsonSerializer.Serialize(result))
                    throw new InvalidDataException("Wallet receipt has an invalid committed result");
                return Result(LocalGmStatus.Replay);
            }
            if(assets.Receipts.ContainsKey(debit?increase:decrease))
                throw new InvalidDataException("同一个请求编号不能用于相反的钱包操作。");
            if(command.ExpectedBalance is {} expected&&expected!=(command.GoldAmount!=0?assets.Gold:assets.Cera))
                throw new InvalidDataException("钱包余额刚刚变化，请刷新后再调整。");
            long cera=checked(assets.Cera+ceraDelta),gold=checked(assets.Gold+goldDelta);
            if(cera<0||gold<0)throw new InvalidDataException("Wallet decrease exceeds the current balance");
            if(cera>int.MaxValue||gold>int.MaxValue)throw new InvalidDataException("Wallet grant exceeds the native signed limit");
            string audit=JsonSerializer.Serialize(new LocalGmWalletAuditResult(assets.Cera,cera,assets.Gold,gold,
                account.OwnerGuid,account.Epoch,assets.Revision,assets.AccountRevision,typeof(LocalGmExecutor).Assembly.ManifestModule.ModuleVersionId));
            var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(Gold:goldDelta,Cera:ceraDelta),new(key,input,audit),character)
                with {LastMove=assets.LastMove};
            var write=await store.PrepareGameplayChangeAsync(account,assets,character,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,character,planned);
                var success=new CommandEffect("LocalGm",new LocalGmOutcome(LocalGmStatus.Granted,write.ProposedAccount,write.ProposedAssets,Apply:true));
                return new("LocalGm",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGmStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGmStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalGmStatus.Rejected,ex.Message);}
        catch(JsonException){return Result(LocalGmStatus.Rejected,"Wallet receipt JSON is invalid");}
        catch(OverflowException){return Result(LocalGmStatus.Rejected,"Wallet value exceeds its native limit");}
    }
}
