using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmLevelGrantCommand(string Account,ushort Character,byte Level,Guid OperationId,string Reason) : SessionCommand;
public sealed record LocalGmExperienceGrantCommand(string Account,ushort Character,ulong Experience,Guid OperationId,string Reason) : SessionCommand;
public sealed record LocalGmSetSpCommand(string Account,ushort Character,ushort Sp,Guid OperationId,string Reason) : SessionCommand;
public sealed record LocalGmSetTpCommand(string Account,ushort Character,ushort Tp,Guid OperationId,string Reason) : SessionCommand;
public sealed record LocalGmResetFatigueCommand(string Account,ushort Character,Guid OperationId,string Reason) : SessionCommand;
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

/// <summary>Operator-only progression changes use the selected town owner and the shared gameplay write path.</summary>
internal static class LocalGmProgressionExecution
{
    private const string Source="GameMaster",Version="AuthorizedLocalGmProgression/v1";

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

        string accountName;ushort characterId;Guid operationId;string reason;byte? targetLevel=null;ulong? targetExperience=null;
        ushort? targetSp=null;ushort? targetTp=null;bool resetFatigue=false;
        if(command is LocalGmLevelGrantCommand levelCommand)
        {
            accountName=levelCommand.Account;characterId=levelCommand.Character;operationId=levelCommand.OperationId;
            reason=levelCommand.Reason;targetLevel=levelCommand.Level;
        }
        else if(command is LocalGmExperienceGrantCommand experienceCommand)
        {
            accountName=experienceCommand.Account;characterId=experienceCommand.Character;operationId=experienceCommand.OperationId;
            reason=experienceCommand.Reason;targetExperience=experienceCommand.Experience;
        }
        else if(command is LocalGmSetSpCommand spCommand)
        {
            accountName=spCommand.Account;characterId=spCommand.Character;operationId=spCommand.OperationId;
            reason=spCommand.Reason;targetSp=spCommand.Sp;
        }
        else if(command is LocalGmSetTpCommand tpCommand)
        {
            accountName=tpCommand.Account;characterId=tpCommand.Character;operationId=tpCommand.OperationId;
            reason=tpCommand.Reason;targetTp=tpCommand.Tp;
        }
        else if(command is LocalGmResetFatigueCommand fatigueCommand)
        {
            accountName=fatigueCommand.Account;characterId=fatigueCommand.Character;operationId=fatigueCommand.OperationId;
            reason=fatigueCommand.Reason;resetFatigue=true;
        }
        else throw new InvalidDataException("Unexpected GM progression command");

        if(progression is null||skills is null)return Result(LocalGmStatus.Rejected,"Progression catalogs are unavailable");
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGmStatus.LeaseLost);
        if(!policy.CanUse(account.Account))return Result(LocalGmStatus.Forbidden,"Account is not authorized for GM progression");
        if(accountName!=LocalAccountSnapshot.LocalAccount||accountName!=account.Account
            ||account.Selected is not {Gameplay.Initialized:true} character||characterId!=character.Id)
            return Result(LocalGmStatus.Rejected,"Operator target is not the currently selected local account and character");
        if(operationId==Guid.Empty||string.IsNullOrWhiteSpace(reason)||reason.Length>256||reason.Any(char.IsControl))
            return Result(LocalGmStatus.Rejected,"Invalid bounded GM progression intent");
        if(account.Phase!=LocalEntryPhase.TownReady
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Result(LocalGmStatus.Rejected,"GM progression changes require a ready town owner");
        if(targetLevel is {} requestedLevel)
        {
            if(requestedLevel is <1 or >LocalProgressionRules.MaximumLevel)
                return Result(LocalGmStatus.Rejected,"GM level is outside the supported range");
            if(requestedLevel<character.Level)
                return Result(LocalGmStatus.Rejected,"GM level only supports increasing the current level");
        }
        if(targetExperience is {} requestedExperience&&requestedExperience<character.Gameplay.Progression.Experience)
            return Result(LocalGmStatus.Rejected,"GM experience only supports increasing the current value");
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
            else if(targetSp is {} spTarget)
            {
                if(spTarget==state.Sp)return Result(LocalGmStatus.Unchanged);
                LocalSkillsRules.Validate(character.Gameplay.Skills);
                LocalSkillBuilds.Validate(character.Gameplay);
                nextCharacter=character with {Gameplay=character.Gameplay with {Progression=state with {Sp=spTarget}}};
                result=JsonSerializer.Serialize(new LocalGmProgressionAuditResult(character.Level,state.Experience,spTarget,state.Tp));
            }
            else if(targetTp is {} tpTarget)
            {
                if(tpTarget==state.Tp)return Result(LocalGmStatus.Unchanged);
                LocalSkillsRules.Validate(character.Gameplay.Skills);
                LocalSkillBuilds.Validate(character.Gameplay);
                nextCharacter=character with {Gameplay=character.Gameplay with {Progression=state with {Tp=tpTarget}}};
                result=JsonSerializer.Serialize(new LocalGmProgressionAuditResult(character.Level,state.Experience,state.Sp,tpTarget));
            }
            else
            {
                ulong delta;
                if(targetLevel is {} levelTarget)
                {
                    if(levelTarget==character.Level)return Result(LocalGmStatus.Unchanged);
                    long required=levelTarget==1?0:progression.ThresholdForNext(checked((byte)(levelTarget-1)));
                    if(required<0||(ulong)required<=state.Experience)
                        throw new InvalidDataException("Saved experience does not match the requested level boundary");
                    delta=checked((ulong)required-state.Experience);
                }
                else
                {
                    ulong experienceTarget=targetExperience??throw new InvalidDataException("GM experience target is absent");
                    if(experienceTarget==state.Experience)return Result(LocalGmStatus.Unchanged);
                    delta=experienceTarget-state.Experience;
                }
                byte level=character.Level;
                var stats=character.Stats;
                LocalSkillsRules.Validate(character.Gameplay.Skills);
                LocalSkillBuilds.Validate(character.Gameplay);
                do
                {
                    uint chunk=(uint)Math.Min(delta,(ulong)uint.MaxValue);
                    var change=LocalProgressionRules.AddExperience(character.Job,level,stats,state,chunk,progression);
                    level=change.Level;stats=change.Stats;state=change.Progression;delta-=chunk;
                }
                while(delta!=0);
                var profile=LocalSkillBuilds.ApplyProgression(character.Gameplay,state);
                if(level!=character.Level)
                    profile=LocalSkillsRules.Advance(character.Job,level,profile,state.GrowType,skills);
                nextCharacter=character with {Level=level,Stats=stats,Gameplay=profile};
                result=JsonSerializer.Serialize(new LocalGmProgressionAuditResult(level,state.Experience,state.Sp,state.Tp));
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
