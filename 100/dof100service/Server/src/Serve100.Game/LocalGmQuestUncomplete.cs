using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmQuestUncompleteCommand(string Account,ushort Character,ushort QuestId,Guid OperationId,string Reason)
    : SessionCommand;
public sealed record LocalGmQuestUncompleteAuditInput(string Source,string Version,string Account,ushort Character,ushort QuestId,
    Guid OperationId,string Reason,string QuestHash);
public sealed record LocalGmQuestUncompleteAuditResult(ushort QuestId,byte Cleared);

/// <summary>Administrative removal of a completed-quest flag. Rewards, materials, growth and account facts are not rolled back.</summary>
internal static class LocalGmQuestUncompleteExecution
{
    private const string Source="GameMaster",Version="AuthorizedLocalGmQuestUncomplete/v1";

    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,LocalGmPolicy policy,ILocalQuestCatalog quests,
        LocalGmQuestUncompleteCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGmStatus status,string? reason=null)=>new("LocalGm",
            new LocalGmOutcome(status,account,assets,LocalGmOperation.QuestUncomplete,command.QuestId,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGmStatus.LeaseLost);
        if(!policy.CanUse(account.Account))
            return Result(LocalGmStatus.Forbidden,"Account is not authorized for GM quest changes");
        if(command.Account!=account.Account
            ||account.Selected is not {Gameplay.Initialized:true} character||command.Character!=character.Id)
            return Result(LocalGmStatus.Rejected,"Operator target is not the currently selected local account and character");
        if(command.QuestId is 0 or >=30000)return Result(LocalGmStatus.Rejected,"Quest id is outside the supported range");
        if(command.OperationId==Guid.Empty||string.IsNullOrWhiteSpace(command.Reason)||command.Reason.Length>256
            ||command.Reason.Any(char.IsControl))
            return Result(LocalGmStatus.Rejected,"Invalid bounded GM quest intent");
        if(account.Phase!=LocalEntryPhase.TownReady
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Result(LocalGmStatus.Rejected,"GM quest changes require a ready town owner");
        try
        {
            var quest=quests.Get(command.QuestId)??throw new InvalidDataException("Unknown quest");
            if(quest.Id!=command.QuestId)throw new InvalidDataException("Prepared quest identity differs from the requested task");
            LocalGmQuestRules.RequireBranch(character,quest);
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            string key=$"gm-quest-uncomplete:{command.OperationId:N}";
            string input=JsonSerializer.Serialize(new LocalGmQuestUncompleteAuditInput(Source,Version,command.Account,character.Id,
                command.QuestId,command.OperationId,command.Reason,quest.Hash));
            string result=JsonSerializer.Serialize(new LocalGmQuestUncompleteAuditResult(command.QuestId,0));
            if(assets.Receipts.TryGetValue(key,out var prior))
            {
                if(prior.Key!=key||prior.Input!=input||prior.Revision<=0||prior.Revision>assets.Revision||prior.Result!=result)
                    throw new InvalidDataException("GM quest uncomplete operation conflicts with its committed intent");
                return new("LocalGm",new LocalGmOutcome(LocalGmStatus.Replay,account,assets,LocalGmOperation.QuestUncomplete,
                    command.QuestId,Apply:true));
            }
            var nextCharacter=Remove(character,quest);
            if(ReferenceEquals(nextCharacter,character))return Result(LocalGmStatus.Unchanged);
            var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new(key,input,result),nextCharacter);
            var write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,planned);
                var replay=LocalQuestAcceptReplay.For(write.ProposedAccount,context.Snapshot.Get<LocalQuestAcceptReplay>())
                    .Forget(command.QuestId);
                var success=new CommandEffect("LocalGm",new LocalGmOutcome(LocalGmStatus.Granted,write.ProposedAccount,
                    write.ProposedAssets,LocalGmOperation.QuestUncomplete,command.QuestId,Apply:true){QuestReplay=replay});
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
        catch(InvalidOperationException error){return Result(LocalGmStatus.Rejected,error.Message);}
        catch(JsonException){return Result(LocalGmStatus.Rejected,"GM quest uncomplete audit result is invalid");}
    }
    internal static LocalCharacter Remove(LocalCharacter character,LocalQuestDefinition quest)
    {
        LocalGmQuestRules.RequireBranch(character,quest);
        var state=character.Gameplay.Quests;
        if(state.Active.ContainsKey(quest.Id))throw new InvalidDataException("Quest is still active");
        if(state.Cleared.GetValueOrDefault(quest.Id)==0)return character;
        return character with {Gameplay=character.Gameplay with {Quests=state with {Cleared=state.Cleared.Remove(quest.Id)}}};
    }
}
