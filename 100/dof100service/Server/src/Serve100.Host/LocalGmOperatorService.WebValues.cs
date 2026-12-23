using Serve100.Game;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    internal Task<(LocalGmOutcome First,LocalGmOutcome? Read)> RunWebItemsAsync(LocalGmItemCommand command,CancellationToken token)
        =>RunWebValueAsync(command.Account,command.Character,command,token);

    internal string? WebItemIssue(string account,ushort character,bool active)
    {
        if(!LocalGmEnabled)return "本机账号未获 GM 权限。";
        if(!active)return null;
        foreach(var session in _sessions.Values)
        {
            var snapshot=session.Snapshot;
            if(!snapshot.Active||snapshot.Get<LocalAccountSnapshot>() is not {} current
                ||!LocalEntryRules.Owns(current,session.Id,account))continue;
            if(current.Selected==null&&LocalEntryRules.CanManageRoster(current))return null;
            return LocalGmItemRules.Ready(snapshot,current)?null:"请回到普通城镇后再修改（不需要下线）。";
        }
        return "账号正在切换连接，请刷新后重试。";
    }

    internal Task<(LocalGmOutcome First,LocalGmOutcome? Read)> RunWebCargoAsync(LocalGmCargoCommand command,CancellationToken token)
        =>RunWebValueAsync(command.Account,command.Character,command,token);

    internal Task<(LocalGmOutcome First,LocalGmOutcome? Read)> RunWebMainQuestsAsync(LocalGmMainQuestCommand command,CancellationToken token)
        =>RunWebValueAsync(command.Account,command.Character,command,token);

    public async Task<LocalGmOperatorReply> GrantWebCeraAsync(LocalGmWalletGrantCommand intent,CancellationToken token)
    {
        if(intent.GoldAmount!=0||intent.CeraAmount is <1 or >int.MaxValue)
            return new("Rejected",intent.OperationId,"仅支持正整数点券增量。");
        var (first,read)=await RunWebValueAsync(intent.Account,intent.Character,intent,token);
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))
            return new(first.Status,intent.OperationId,first.Reason);
        if(read?.Assets is not {} assets)
            return new(first.Status,intent.OperationId,"未能确认点券余额，请刷新核对。");
        return ConfirmedWallet(intent,first.Status,assets);
    }

    public async Task<LocalGmProgressionReply> GrantWebLevelAsync(LocalGmLevelGrantCommand intent,CancellationToken token)
    {
        var (first,read)=await RunWebValueAsync(intent.Account,intent.Character,intent,token);
        if(first.Result==LocalGmStatus.Unchanged)return ProgressionReply(first,intent.OperationId,false);
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))
            return new(first.Status,intent.OperationId,first.Reason);
        if(read is null)return new(first.Status,intent.OperationId,"未能确认角色等级，请刷新核对。");
        return ProgressionReply(read,intent.OperationId,true) with {Status=first.Status};
    }

    internal async Task<LocalGmProgressionReply> GrantOfflineExperienceAsync(LocalGmExperienceGrantCommand intent,CancellationToken token)
    {
        var (first,read)=await RunWebValueAsync(intent.Account,intent.Character,intent,token);
        if(first.Result==LocalGmStatus.Unchanged)return ProgressionReply(first,intent.OperationId,false);
        return read is null?new(first.Status,intent.OperationId,first.Reason)
            :ProgressionReply(read,intent.OperationId,true) with {Status=first.Status};
    }

    internal async Task<LocalGmOperatorReply> ResetOfflineSkillsAsync(LocalGmResetSkillsCommand intent,CancellationToken token)
    {
        var (first,_)=await RunWebValueAsync(intent.Account,intent.Character,intent,token);
        return new(first.Result==LocalGmStatus.Granted?"SkillsReset":first.Status,Guid.Empty,first.Reason);
    }

    private async Task<(LocalGmOutcome First,LocalGmOutcome? Read)> RunWebValueAsync(
        string account,ushort character,SessionCommand intent,CancellationToken token)
    {
        static LocalGmOutcome Failure(LocalGmStatus status,string reason)
            =>new(status,LocalAccountSnapshot.Empty(Guid.Empty),null,Reason:reason);
        if(!policy.CanUse(intent is LocalGmItemCommand or LocalGmMainQuestCommand?LocalAccountSnapshot.LocalAccount:account))
            return (Failure(LocalGmStatus.Forbidden,"本地账号未获 GM 权限。"),null);

        GameSession? owner=null;
        bool selected=false;
        foreach(var session in _sessions.Values)
        {
            var snapshot=session.Snapshot;
            if(!snapshot.Active||snapshot.Get<LocalAccountSnapshot>() is not {} current
                ||current.Account!=account||!LocalEntryRules.Owns(current,session.Id,account))continue;
            if(owner!=null)return (Failure(LocalGmStatus.LeaseLost,"账号正在重新连接，请刷新页面后重试。"),null);
            owner=session;
            selected=current.Selected?.Id==character;
        }
        if(owner is null&&webExecutor is null)return (Failure(LocalGmStatus.Rejected,"离线 GM 尚未启用。"),null);
        if(selected&&intent is LocalGmResetSkillsCommand or LocalGmExperienceGrantCommand)
            return (Failure(LocalGmStatus.LeaseLost,"角色刚刚上线，请刷新后重试。"),null);

        // Only the registered owner can publish changes to a live account. The short-lived
        // worker never logs in or registers; the store must fence a concurrent login.
        await using var offline=owner is null?new GameSession(1,webExecutor!()) {Account=account}:null;
        var target=owner??offline!;
        SessionCommand command=selected?intent:new LocalGmWebValueCommand(intent);
        async Task<LocalGmOutcome> Submit()
        {
            var outcome=(await target.SubmitAsync(command,token)).Outcome;
            return outcome switch
            {
                LocalGmOutcome online when selected=>online,
                LocalGmWebValueOutcome web when !selected=>web.Target,
                _=>throw new InvalidDataException("网页 GM 未收到目标角色操作结果。")
            };
        }
        try
        {
            var priorLevel=selected&&intent is LocalGmLevelGrantCommand?target.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Level:null;
            var first=await Submit();
            // A skill reset is guarded by the original character revision, not a replay receipt.
            if(intent is LocalGmResetSkillsCommand)return (first,null);
            if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))return (first,null);
            // Keep both owner and intent pinned: never reroute a readback after a switch.
            var read=await Submit();
            if(priorLevel.HasValue&&first.Result==LocalGmStatus.Granted&&read.Result==LocalGmStatus.Replay
                &&first.Account.Selected?.Level!=priorLevel)
                await NotifySkillChangeAsync(first.Account,levelChanged:true);
            return (first,read.Result==LocalGmStatus.Replay?read:null);
        }
        catch(OperationCanceledException error) when(!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("账号连接已切换，操作结果未确认，请刷新核对。",error);
        }
    }
}
