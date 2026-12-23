using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalGmDeleteMailCommand(string Account,ushort Character,long Revision,ImmutableArray<long> MailIds):SessionCommand;

public static class LocalGmDeleteMailRules
{
    public static bool Ready(SessionSnapshot snapshot,LocalAccountSnapshot account)
        =>snapshot.Active&&account.Phase==LocalEntryPhase.TownReady&&account.Selected is {Gameplay.Initialized:true}
            &&snapshot.Get<LocalChannelState>() is null or {Kind:LocalChannelKind.Town}
            &&snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle}
            &&snapshot.Get<LocalTownRecovery>()?.Current(account)!=true;

    public static string? Refusal(LocalMail mail,LocalMailboxPage page)
    {
        if(mail.Deleted)return "已删除";
        if(mail.Saved)return "已收藏";
        if(mail.MailId<=0||mail.Attachments.IsDefault||mail.Attachments.Any(a=>a?.Asset?.Template==null
            ||a.Asset.Count==0||a.Asset.InstanceId==Guid.Empty))return "邮件状态不完整";
        return page.AllowedMessages.Contains(mail.MailId)?null:"不在游戏邮箱当前页";
    }

    // Executed on the owning session's queue, immediately before the mailbox transaction.
    public static ValueTask<CommandEffect> ExecuteAsync(ICommandExecutor inner,LocalGmDeleteMailCommand op,
        CommandContext context,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        ValueTask<CommandEffect> Reject(string reason)=>ValueTask.FromResult(new CommandEffect("LocalGmDeleteMail",
            new LocalCommerceOutcome(LocalCommerceStatus.Rejected,account,null,Reason:reason)));
        if(!LocalEntryRules.Owns(account,context.SessionId,op.Account)||account.Selected is not {} character
            ||character.Id!=op.Character||character.Revision!=op.Revision||!Ready(context.Snapshot,account))
            return Reject("请用目标角色回到普通城镇并刷新邮箱。");
        var mailbox=character.Gameplay.Mailbox;
        try
        {
            var page=LocalMailboxRules.Project(mailbox);
            // 整批一起提交：有一封不能删就都不删。
            foreach(long id in op.MailIds)
            {
                var mail=mailbox.Mails.SingleOrDefault(m=>m.MailId==id);
                if(mail==null)return Reject("找不到这封邮件。");
                if(Refusal(mail,page) is {} issue)return Reject(issue);
            }
            return inner.ExecuteAsync(new LocalMailDiscardCommand(op.MailIds),context,token);
        }
        catch(InvalidDataException){return Reject("邮件状态不完整，请刷新邮箱。");}
    }
}
