using Serve100.Game;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    internal string? WebItemIssue(string account,bool active)
    {
        if(!active)return null;
        var snapshot=FindWebOwner(account)?.Snapshot;
        if(snapshot?.Get<LocalAccountSnapshot>() is not {} current)return "账号正在切换连接，请刷新后重试。";
        return LocalGmLiveAccess.CanEdit(snapshot,current)?null:"角色尚未完成初始化，请稍后刷新。";
    }

    internal async Task<(LocalGmOutcome First,LocalGmOutcome? Read)> RunWebValueAsync<T>(
        T request,CancellationToken token,bool webOperator=true) where T:SessionCommand,ILocalGmTarget
    {
        string account=request.Account;
        ushort character=request.Character;
        static LocalGmOutcome Failure(LocalGmStatus status,string reason)
            =>new(status,LocalAccountSnapshot.Empty(Guid.Empty),null,Reason:reason);

        var owner=FindWebOwner(account);
        bool selected=owner?.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id==character;
        if(owner is null&&webExecutor is null)return (Failure(LocalGmStatus.Rejected,"离线 GM 尚未启用。"),null);

        // Only the registered owner can publish changes to a live account. The short-lived
        // worker never logs in or registers; the store must fence a concurrent login.
        await using var offline=owner is null?new GameSession(1,webExecutor!()) {Account=account}:null;
        var target=owner??offline!;
        SessionCommand command=selected?request:new LocalGmWebValueCommand(request);
        async Task<LocalGmOutcome> Submit()
        {
            var outcome=(await (webOperator?SubmitWebAsync(target,command,token):target.SubmitAsync(command,token))).Outcome;
            return outcome switch
            {
                LocalGmOutcome online when selected=>online,
                LocalGameplayOutcome skills when selected&&request is LocalGmResetSkillsCommand=>LocalGmWebValues.Result(skills),
                LocalGmWebValueOutcome web when !selected=>web.Target,
                _=>throw new InvalidDataException("网页 GM 未收到目标角色操作结果。")
            };
        }
        try
        {
            var first=await Submit();
            if(request is LocalGmResetSkillsCommand or LocalGmDeleteMailCommand or LocalGmQuestBatchCommand or LocalGiftMailCommand
                ||first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))
                return (first,null);
            // 仍用同一账号会话和请求号确认回执，不在切换连接时再次分派。
            var read=await Submit();
            return (first,read.Result==LocalGmStatus.Replay?read:null);
        }
        catch(OperationCanceledException error) when(!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("账号连接已切换，操作结果未确认，请刷新核对。",error);
        }
    }
}
