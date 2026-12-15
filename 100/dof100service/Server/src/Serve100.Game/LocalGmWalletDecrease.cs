using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmWalletDecreaseCommand(string Account,ushort Character,long CeraAmount,long GoldAmount,
    Guid OperationId,string Reason) : SessionCommand;
public sealed record LocalGmWalletDecreaseAuditInput(string Source,string Version,LocalGmWalletDecreaseCommand Intent);

/// <summary>Operator-only wallet decrease, using the same selected town owner and permanent receipts as wallet grants.</summary>
internal static class LocalGmWalletDecreaseExecution
{
    private const string Source="LocalOperator",Version="AuthorizedWalletDecrease/v1";
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,LocalGmPolicy policy,
        LocalGmWalletDecreaseCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGmStatus status,string? reason=null)=>new("LocalGm",
            new LocalGmOutcome(status,account,assets,LocalGmOperation.Cera,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGmStatus.LeaseLost);
        if(!policy.CanUse(account.Account))return Result(LocalGmStatus.Forbidden,"Account is not authorized for operator wallet changes");
        if(command.Account!=LocalAccountSnapshot.LocalAccount||command.Account!=account.Account
            ||account.Selected is not {Gameplay.Initialized:true} character||command.Character!=character.Id)
            return Result(LocalGmStatus.Rejected,"Operator target is not the currently selected local account and character");
        if(!LocalGmWalletExecution.Targets(command.OperationId,command.Character)||command.CeraAmount is <0 or >int.MaxValue
            ||command.GoldAmount is <0 or >int.MaxValue||command.CeraAmount==0&&command.GoldAmount==0
            ||string.IsNullOrWhiteSpace(command.Reason)||command.Reason.Length>256||command.Reason.Any(char.IsControl))
            return Result(LocalGmStatus.Rejected,"Invalid bounded wallet decrease intent or character-bound operation identity");
        if(account.Phase!=LocalEntryPhase.TownReady
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Result(LocalGmStatus.Rejected,"Operator wallet changes require a ready town owner");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            string key=$"gm-wallet-decrease:{command.OperationId:N}";
            string input=JsonSerializer.Serialize(new LocalGmWalletDecreaseAuditInput(Source,Version,command));
            if(assets.Receipts.TryGetValue(key,out var prior))
            {
                if(prior.Key!=key||prior.Input!=input||prior.Revision<=0||prior.Revision>assets.Revision||prior.Grants.IsDefault||!prior.Grants.IsEmpty)
                    throw new InvalidDataException("Wallet decrease conflicts with its committed intent");
                var saved=JsonSerializer.Deserialize<LocalGmWalletAuditResult>(prior.Result)??throw new InvalidDataException("Wallet decrease result is absent");
                if(saved.CeraBefore is <0 or >int.MaxValue||saved.CeraAfter is <0 or >int.MaxValue
                    ||saved.GoldBefore is <0 or >int.MaxValue||saved.GoldAfter is <0 or >int.MaxValue
                    ||checked(saved.CeraBefore-command.CeraAmount)!=saved.CeraAfter
                    ||checked(saved.GoldBefore-command.GoldAmount)!=saved.GoldAfter
                    ||saved.Owner==Guid.Empty||saved.Epoch<=0||saved.CharacterRevision<0||saved.AccountRevision<0
                    ||saved.ExecutorBuild==Guid.Empty||prior.Revision!=checked(saved.CharacterRevision+1)
                    ||prior.Result!=JsonSerializer.Serialize(saved))
                    throw new InvalidDataException("Wallet decrease receipt has an invalid committed result");
                return Result(LocalGmStatus.Replay);
            }
            if(assets.Cera<command.CeraAmount||assets.Gold<command.GoldAmount)
                throw new InvalidDataException("Wallet decrease exceeds the current balance");
            long cera=checked(assets.Cera-command.CeraAmount),gold=checked(assets.Gold-command.GoldAmount);
            string audit=JsonSerializer.Serialize(new LocalGmWalletAuditResult(assets.Cera,cera,assets.Gold,gold,
                account.OwnerGuid,account.Epoch,assets.Revision,assets.AccountRevision,
                typeof(LocalGmExecutor).Assembly.ManifestModule.ModuleVersionId));
            var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(Gold:-command.GoldAmount,Cera:-command.CeraAmount),
                new(key,input,audit),character) with {LastMove=assets.LastMove};
            var write=await store.PrepareGameplayChangeAsync(account,assets,character,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,character,planned);
                var success=new CommandEffect("LocalGm",new LocalGmOutcome(LocalGmStatus.Granted,write.ProposedAccount,
                    write.ProposedAssets,Apply:true));
                return new("LocalGm",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Result(LocalGmStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch
            {
                write.Dispose();
                throw;
            }
        }
        catch(LocalEntryLeaseException){return Result(LocalGmStatus.LeaseLost);}
        catch(LocalEntryPersistenceException error){return Result(LocalGmStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Result(LocalGmStatus.Rejected,error.Message);}
        catch(JsonException){return Result(LocalGmStatus.Rejected,"Wallet decrease receipt JSON is invalid");}
        catch(OverflowException){return Result(LocalGmStatus.Rejected,"Wallet decrease value exceeds its native limit");}
    }
}
