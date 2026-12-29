using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalFavorHistory(Guid Owner,long Epoch,ushort Character,long Selection,ImmutableArray<ushort> Recent):IModuleState;
public sealed record LocalFavorOutcome(string Status,string Day,ImmutableArray<LocalFavorRelation> Rows,byte Error=0,string? Reason=null,
    LocalFavorPlan? Plan=null,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,LocalFavorHistory? History=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>History is null?[]:[Account!,Assets!,History];
}
public sealed class LocalFavorExecutor(ILocalFavorStore store,Lazy<LocalFavorRules> rules,ILocalTownRoutes towns,
    ICommandExecutor inner,TimeProvider? clock=null,Func<int,int>? draw=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalFavorCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var now=(clock??TimeProvider.System).GetUtcNow();string day=LocalFavorRules.Day(now);
        ImmutableArray<LocalFavorRelation> rows=default;
        CommandEffect Fail(string status,string reason,byte code=1)=>new("LocalFavor",new LocalFavorOutcome(status,day,rows,code,reason));
        if(account?.Selected is not {} actor||!LocalEntryRules.Owns(account,context.SessionId))return Fail("Lease","角色已切换。");
        bool restore=request.Npc==0;
        if(!restore&&(account.Phase!=LocalEntryPhase.TownReady||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())))
            return Fail("Rejected","请在城镇内赠礼。");
        try
        {
            var data=await store.ReadFavorAsync(account,!restore,token);rows=data.Rows;
            if(restore)return new("LocalFavor",new LocalFavorOutcome("Restored",day,rows));
            var history=context.Snapshot.Get<LocalFavorHistory>();
            long selection=context.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0;
            ImmutableArray<ushort> recent=history?.Owner==account.OwnerGuid&&history.Epoch==account.Epoch
                &&history.Character==actor.Id&&history.Selection==selection?history.Recent:[];
            if(recent.Contains(request.Sequence))return Fail("Replay","该次操作已处理。");
            var plan=rules.Value.Plan(account,data,request,towns,now,draw??System.Security.Cryptography.RandomNumberGenerator.GetInt32);
            var write=await store.PrepareFavorAsync(account,data.Assets!,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,data.Assets!,actor,plan.Assets);
                if(recent.Length==16)recent=recent.RemoveAt(0);
                var applied=new LocalFavorOutcome("Applied",day,rows,Plan:plan,Account:write.ProposedAccount,Assets:write.ProposedAssets,
                    History:new(account.OwnerGuid,account.Epoch,actor.Id,selection,recent.Add(request.Sequence)));
                return new("LocalFavor",Prepared:new LocalDungeonPreparedEffect(write,new("LocalFavor",applied),
                    Fail("PersistenceFailure","赠礼保存失败。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Fail("Lease","角色已切换。");}
        catch(LocalEntryPersistenceException){return Fail("PersistenceFailure","好感记录保存失败。");}
        catch(LocalFavorRejected ex){return Fail("Rejected",ex.Message,ex.Code);}
        catch(InvalidDataException ex){return Fail("Rejected",ex.Message);}
    }
}
