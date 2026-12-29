using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>在线账号的存档改动：数据库已写好但未提交，附带从同一事务重读的账号与背包。</summary>
public interface ILocalGmLiveWrite:IDisposable
{
    LocalGmLiveEditOutcome Outcome {get;}
    void Commit();
}

/// <summary>GM 改库在账号自己的会话里排队执行，和玩家操作不会互相覆盖，不需要下线。</summary>
public sealed record LocalGmLiveEditCommand(string Account,
    Func<LocalAccountSnapshot,CancellationToken,ValueTask<ILocalGmLiveWrite>> Prepare):SessionCommand
{
    /// <summary>只检查会与本次改动冲突的玩法，例如当前攻坚使用的入场券。</summary>
    public Func<SessionSnapshot,string?>? Busy {get;init;}
}
public sealed record LocalGmLiveEditOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets=null,object? Result=null,
    bool Refreshed=false,Exception? Error=null):IModuleOutcome
{
    public LocalAccountSnapshot? Previous {get;init;}
    public LocalTalismanState? Talismans {get;init;}
    public LocalWeiyangOutcome? Weiyang {get;init;}
    public string Status=>Error is null?"LiveEdited":"LiveEditRejected";
    public ImmutableArray<IModuleState> StateChanges=>Error is not null?[]:Assets is null?[Account]:
        Talismans is null?[Account,Assets]:[Account,Assets,Talismans];
}

internal static class LocalGmLiveEdits
{
    public static async ValueTask<CommandEffect> ExecuteAsync(LocalGmPolicy policy,LocalGmLiveEditCommand command,
        CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(Exception error)=>new("LocalGmLiveEdit",new LocalGmLiveEditOutcome(account,Error:error));
        if(!policy.CanUse(LocalAccountSnapshot.LocalAccount))return Reject(new InvalidDataException("当前账号未获 GM 权限。"));
        if(!LocalEntryRules.Owns(account,context.SessionId,command.Account))
            return Reject(new InvalidDataException("账号正在切换连接，请刷新后重试。"));
        if(!LocalGmLiveAccess.CanEdit(context.Snapshot,account))
            return Reject(new InvalidDataException("角色正在切换场景，请稍后重试。"));
        if(command.Busy?.Invoke(context.Snapshot) is {} busy)return Reject(new InvalidDataException(busy));
        try
        {
            var write=await command.Prepare(account,token);
            try
            {
                var success=new CommandEffect("LocalGmLiveEdit",write.Outcome with {Previous=account});
                return new("LocalGmLiveEdit",Prepared:new Prepared(write,success,
                    Reject(new InvalidDataException("存档正忙，改动已撤回，请重试。"))));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(new InvalidDataException("角色状态刚刚变化，请刷新后重试。"));}
        catch(Exception error) when(error is not OperationCanceledException){return Reject(error);}
    }

    private sealed class Prepared(ILocalGmLiveWrite write,CommandEffect success,CommandEffect rolledBack):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){write.Dispose();return rolledBack;}
        }
        public void Dispose()=>write.Dispose();
    }
}
