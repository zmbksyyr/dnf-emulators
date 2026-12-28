using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalBattlePassClaimCommand(LocalBattlePassClaim Request):SessionCommand;
public sealed record LocalBattlePassSocialReadCommand(byte Mode=2,byte Tier=0,bool Bootstrap=false):SessionCommand;
public sealed record LocalBattlePassMissionRefreshCommand(bool CountLogin=false):SessionCommand;
public sealed record LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup Group,int MissionId):SessionCommand;
public sealed record LocalBattlePassShopVisitCommand:SessionCommand;
public sealed record LocalBattlePassOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,string? Reason=null):IModuleOutcome
{
    public LocalBattlePassSocial? Social {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>(Status is "SocialApplied" or "Claimed" or "MissionsRefreshed" or "MissionClaimed" or "ShopVisited")&&Assets is not null?[Account,Assets]:[];
}
public sealed class LocalBattlePassExecutor(ILocalAssetsStore store,LocalBattlePassDefinition? definition,ILocalItemTemplates templates,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null,Func<LocalAccountSnapshot,long,int>? guildContribution=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalBattlePassClaimCommand or LocalBattlePassSocialReadCommand or LocalBattlePassMissionRefreshCommand or LocalBattlePassMissionClaimCommand or LocalBattlePassShopVisitCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string status,string? reason=null)=>new("LocalBattlePass",new LocalBattlePassOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("LeaseLost");
        bool refreshAllowed=command is LocalBattlePassMissionRefreshCommand or LocalBattlePassSocialReadCommand {Mode:2,Bootstrap:true}&&LocalEntryRules.CanTownSync(account);
        if(definition is null||!refreshAllowed&&!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject("Rejected","Battle Pass requires active resources and a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);LocalAssetsRules.Validate(assets,account);
            var now=(clock??(()=>DateTimeOffset.UtcNow))();LocalAssetsSnapshot planned;string status;
            LocalBattlePassSocial? social=null;
            IPreparedLocalAssetsWrite write;
            if(command is LocalBattlePassSocialReadCommand request)
            {
                definition.Schedule.RequireActive(now);
                if(store is not ILocalBattlePassSocialStore friends)return Reject("SocialRead");
                social=await friends.ReadBattlePassSocialAsync(account,definition.ResourceHash,LocalBattlePassMissionRules.DailyPeriod(now),token);
                CommandEffect ReadOnly()=>new("LocalBattlePass",new LocalBattlePassOutcome("SocialRead",account,assets){Social=social});
                var (after,experience)=social.Action(request.Mode,request.Tier);
                if(experience==0)return ReadOnly();
                var plan=new LocalBattlePassSocialPlan(social,request.Mode,request.Tier,definition,now);
                planned=plan.Apply(assets);status="SocialApplied";
                try{write=await friends.PrepareBattlePassSocialAsync(account,assets,plan,token);}
                catch(InvalidDataException){return ReadOnly();}
                social=after;
            }
            else if(command is LocalBattlePassMissionRefreshCommand refresh)
            {
                var plan=LocalBattlePassMissionRules.PlanRefresh(account,assets,definition,now,refresh.CountLogin,guildContribution:guildContribution);
                if(LocalItemRules.SameAssets(assets,plan.Assets))return Reject("MissionsCurrent");
                planned=plan.Assets;status="MissionsRefreshed";
                write=await store.PrepareBattlePassMissionAsync(account,assets,plan,token);
            }
            else if(command is LocalBattlePassMissionClaimCommand mission)
            {
                var plan=LocalBattlePassMissionRules.PlanClaim(account,assets,definition,mission.Group,mission.MissionId,now);
                planned=plan.Assets;status="MissionClaimed";
                write=await store.PrepareBattlePassMissionAsync(account,assets,plan,token);
            }
            else if(command is LocalBattlePassShopVisitCommand)
            {
                var plan=LocalBattlePassMissionRules.PlanShopVisit(account,assets,definition,now);
                if(LocalItemRules.SameAssets(assets,plan.Assets))return Reject("ShopVisitCurrent");
                planned=plan.Assets;status="ShopVisited";
                write=await store.PrepareBattlePassMissionAsync(account,assets,plan,token);
            }
            else
            {
                var claim=(LocalBattlePassClaimCommand)command;
                var plan=LocalBattlePassRules.Claim(account,assets,claim.Request,definition,templates,now);
                planned=plan.Assets;status="Claimed";
                write=await store.PrepareBattlePassClaimAsync(account,assets,plan,templates,token);
            }
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,account.Selected!,planned);
                var success=new CommandEffect("LocalBattlePass",new LocalBattlePassOutcome(status,write.ProposedAccount,write.ProposedAssets){Social=social});
                return new("LocalBattlePass",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("PersistenceFailure","Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("LeaseLost");}
        catch(LocalEntryPersistenceException ex){return Reject("PersistenceFailure",ex.Phase);}
        catch(InvalidDataException ex){return Reject("Rejected",ex.Message);}
        catch(OverflowException){return Reject("Rejected","Battle Pass value exceeds native range");}
    }
}
