using System.Text.Json;

namespace Serve100.Game;

public abstract record LocalGmProgressionCommand(string Account,ushort Character,Guid OperationId,string Reason) : SessionCommand,ILocalGmTarget;
public sealed record LocalGmLevelGrantCommand(string Account,ushort Character,byte Level,Guid OperationId,string Reason)
    : LocalGmProgressionCommand(Account,Character,OperationId,Reason);
public sealed record LocalGmExperienceGrantCommand(string Account,ushort Character,ulong Experience,Guid OperationId,string Reason)
    : LocalGmProgressionCommand(Account,Character,OperationId,Reason);
public sealed record LocalGmSetSpCommand(string Account,ushort Character,ushort Sp,Guid OperationId,string Reason)
    : LocalGmProgressionCommand(Account,Character,OperationId,Reason);
public sealed record LocalGmSetTpCommand(string Account,ushort Character,ushort Tp,Guid OperationId,string Reason)
    : LocalGmProgressionCommand(Account,Character,OperationId,Reason);
public sealed record LocalGmResetFatigueCommand(string Account,ushort Character,Guid OperationId,string Reason)
    : LocalGmProgressionCommand(Account,Character,OperationId,Reason);
public sealed record LocalGmProgressionAuditInput(string Source,string Version,string Kind,string Account,ushort Character,
    Guid OperationId,byte Level,ulong Experience,string Reason);
public sealed record LocalGmSpAuditInput(string Source,string Version,string Account,ushort Character,Guid OperationId,
    ushort Sp,string Reason);
public sealed record LocalGmTpAuditInput(string Source,string Version,string Account,ushort Character,Guid OperationId,
    ushort Tp,string Reason);
public sealed record LocalGmFatigueAuditInput(string Source,string Version,string Account,ushort Character,Guid OperationId,
    string Reason);
public sealed record LocalGmFatigueAuditResult(ushort Fatigue,ushort FatigueLimit);
public sealed record LocalGmProgressionAuditResult(byte Level,ulong Experience,ushort Sp,ushort Tp);

/// <summary>Online and offline GM progression use the same gameplay transaction and receipts.</summary>
internal static class LocalGmProgressionExecution
{
    private const string Source="GameMaster",Version="AuthorizedLocalGmProgression/v1";

    private static LocalCharacter ChangeExperience(LocalCharacter character,byte? targetLevel,ulong? targetExperience,
        ILocalProgressionCatalog progression,ILocalSkillCatalog skills)
    {
        ulong Minimum(byte level)
        {
            long threshold=level==1?0:progression.ThresholdForNext(checked((byte)(level-1)));
            return threshold<0?throw new InvalidDataException("Invalid experience threshold"):(ulong)threshold;
        }
        byte level=character.Level;
        var stats=character.Stats;
        var state=character.Gameplay.Progression;
        ulong destination=targetLevel is {} requested?Minimum(requested)
            :targetExperience??throw new InvalidDataException("GM experience target is absent");
        if(targetLevel is {} lower&&lower<level)
        {
            level=lower;
            stats=progression.Growth(character.Job,level,state.GrowType,stats);
            state=state with {Experience=destination};
        }
        else if(destination<=state.Experience)
        {
            if(targetLevel!=null)throw new InvalidDataException("Saved experience does not match the requested level boundary");
            if(destination<Minimum(level))throw new InvalidDataException("Experience target is below the current level minimum");
            state=state with {Experience=destination};
        }
        else
        {
            while(state.Experience<destination)
            {
                uint chunk=(uint)Math.Min(destination-state.Experience,(ulong)uint.MaxValue);
                var change=LocalProgressionRules.AddExperience(character.Job,level,stats,state,chunk,progression);
                level=change.Level;stats=change.Stats;state=change.Progression;
                if(level==LocalProgressionRules.MaximumLevel)state=state with {Experience=destination};
            }
        }
        var profile=LocalSkillBuilds.ApplyProgression(character.Gameplay,state);
        if(level>character.Level)profile=LocalSkillsRules.Advance(character.Job,level,profile,state.GrowType,skills);
        return character with {Level=level,Stats=stats,Gameplay=profile};
    }

    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,LocalGmPolicy policy,
        ILocalProgressionCatalog? progression,ILocalSkillCatalog? skills,SessionCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        LocalGmOperation operation=command switch
        {
            LocalGmLevelGrantCommand=>LocalGmOperation.Level,
            LocalGmSetSpCommand=>LocalGmOperation.Sp,
            LocalGmSetTpCommand=>LocalGmOperation.Tp,
            LocalGmResetFatigueCommand=>LocalGmOperation.Fatigue,
            _=>LocalGmOperation.Experience
        };
        CommandEffect Result(LocalGmStatus status,string? reason=null)=>new("LocalGm",
            new LocalGmOutcome(status,account,assets,operation,Reason:reason));

        if(command is not LocalGmProgressionCommand changeIntent)throw new InvalidDataException("Unexpected GM progression command");
        string accountName=changeIntent.Account,reason=changeIntent.Reason;
        ushort characterId=changeIntent.Character;
        Guid operationId=changeIntent.OperationId;
        byte? targetLevel=(command as LocalGmLevelGrantCommand)?.Level;
        ulong? targetExperience=(command as LocalGmExperienceGrantCommand)?.Experience;
        ushort? targetSp=(command as LocalGmSetSpCommand)?.Sp;
        ushort? targetTp=(command as LocalGmSetTpCommand)?.Tp;
        bool resetFatigue=command is LocalGmResetFatigueCommand;

        if(progression is null||skills is null)return Result(LocalGmStatus.Rejected,"Progression catalogs are unavailable");
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGmStatus.LeaseLost);
        if(!policy.CanUse(account.Account))return Result(LocalGmStatus.Forbidden,"Account is not authorized for GM progression");
        if(!policy.CanUse(accountName)||accountName!=account.Account
            ||account.Selected is not {Gameplay.Initialized:true} character||characterId!=character.Id)
            return Result(LocalGmStatus.Rejected,"Operator target is not the currently selected local account and character");
        if(operationId==Guid.Empty||string.IsNullOrWhiteSpace(reason)||reason.Length>256||reason.Any(char.IsControl))
            return Result(LocalGmStatus.Rejected,"Invalid bounded GM progression intent");
        if(!LocalGmLiveAccess.Ready(context.Snapshot,account))
            return Result(LocalGmStatus.Rejected,"角色尚未完成初始化，请稍后刷新。");
        if(targetLevel is {} requestedLevel)
        {
            if(requestedLevel is <1 or >LocalProgressionRules.MaximumLevel)
                return Result(LocalGmStatus.Rejected,"GM level is outside the supported range");
        }
        try
        {
            assets=await store.ReadAssetsAsync(account,token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(assets,account);
            string key=resetFatigue?$"gm-fatigue:{operationId:N}":targetSp is not null?$"gm-sp:{operationId:N}":targetTp is not null?$"gm-tp:{operationId:N}":$"gm-progression:{operationId:N}";
            string input=resetFatigue
                ?JsonSerializer.Serialize(new LocalGmFatigueAuditInput(Source,Version,accountName,characterId,operationId,reason))
                :targetSp is {} spAudit
                ?JsonSerializer.Serialize(new LocalGmSpAuditInput(Source,Version,accountName,characterId,operationId,spAudit,reason))
                :targetTp is {} tpAudit
                ?JsonSerializer.Serialize(new LocalGmTpAuditInput(Source,Version,accountName,characterId,operationId,tpAudit,reason))
                :JsonSerializer.Serialize(new LocalGmProgressionAuditInput(Source,Version,targetLevel is null?"experience":"level",
                    accountName,characterId,operationId,targetLevel??0,targetExperience??0,reason));
            if(assets.Receipts.TryGetValue(key,out var prior))
            {
                if(prior.Key!=key||prior.Input!=input||prior.Revision<=0||prior.Revision>assets.Revision)
                    throw new InvalidDataException("GM progression operation conflicts with its committed intent");
                return new("LocalGm",new LocalGmOutcome(LocalGmStatus.Replay,account,assets,operation));
            }
            var state=character.Gameplay.Progression;
            LocalCharacter nextCharacter;
            string result;
            if(resetFatigue)
            {
                var nextState=state with {Fatigue=state.FatigueLimit,
                    FatigueDay=Math.Max(state.FatigueDay,LocalProgressionRules.DayKey(DateTimeOffset.UtcNow))};
                if(nextState==state)return Result(LocalGmStatus.Unchanged);
                nextCharacter=character with {Gameplay=character.Gameplay with {Progression=nextState}};
                result=JsonSerializer.Serialize(new LocalGmFatigueAuditResult(nextState.Fatigue,nextState.FatigueLimit));
            }
            else
            {
                LocalSkillsRules.Validate(character.Gameplay.Skills);
                LocalSkillBuilds.Validate(character.Gameplay);
                if(targetSp.HasValue||targetTp.HasValue)
                {
                    var points=state with {Sp=targetSp??state.Sp,Tp=targetTp??state.Tp};
                    if(points==state)return Result(LocalGmStatus.Unchanged);
                    nextCharacter=character with {Gameplay=character.Gameplay with {Progression=points}};
                }
                else
                {
                    if(targetLevel==character.Level||targetExperience==state.Experience)return Result(LocalGmStatus.Unchanged);
                    nextCharacter=ChangeExperience(character,targetLevel,targetExperience,progression,skills);
                }
                var next=nextCharacter.Gameplay.Progression;
                result=JsonSerializer.Serialize(new LocalGmProgressionAuditResult(nextCharacter.Level,next.Experience,next.Sp,next.Tp));
            }
            var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new(key,input,result),nextCharacter);
            var write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,planned);
                var success=new CommandEffect("LocalGm",new LocalGmOutcome(LocalGmStatus.Granted,write.ProposedAccount,
                    write.ProposedAssets,operation,Apply:true));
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
        catch(JsonException){return Result(LocalGmStatus.Rejected,"GM progression audit result is invalid");}
        catch(OverflowException){return Result(LocalGmStatus.Rejected,"GM progression value exceeds native limits");}
    }
}
