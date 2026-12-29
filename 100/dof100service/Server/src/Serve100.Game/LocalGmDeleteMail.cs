using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalGmDeleteMailCommand(string Account,ushort Character,long Revision,ImmutableArray<long> MailIds)
    :SessionCommand,ILocalGmTarget;

public static class LocalGmDeleteMailRules
{
    public static string? Refusal(LocalMail mail,LocalMailboxPage page)
    {
        if(mail.Deleted)return "已删除";
        if(mail.Saved)return "已收藏";
        if(mail.MailId<=0||mail.Attachments.IsDefault||mail.Attachments.Any(a=>a?.Asset?.Template==null
            ||a.Asset.Count==0||a.Asset.InstanceId==Guid.Empty))return "邮件状态不完整";
        return page.AllowedMessages.Contains(mail.MailId)?null:"不在游戏邮箱当前页";
    }

    internal static async ValueTask<CommandEffect> ExecuteAsync(ILocalGmWebValueStore store,LocalGmWebTarget? target,
        LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGmDeleteMailCommand op,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalGmDeleteMail",new LocalGmOutcome(LocalGmStatus.Rejected,account,assets,Reason:reason));
        if(account.Account!=op.Account||account.Selected is not {} character||character.Id!=op.Character
            ||character.Revision!=op.Revision||op.MailIds.IsDefaultOrEmpty||op.MailIds.Length>100)
            return Reject("角色会话或邮箱已变化，请刷新后重试。");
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
            var next=character with {Gameplay=character.Gameplay with {Mailbox=LocalMailboxRules.Discard(mailbox,op.MailIds)}};
            var write=await store.PrepareWebTargetAsync(target,account,assets,next,assets,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,assets,next,assets,write.ProposedAccount,write.ProposedAssets);
                var success=new CommandEffect("LocalGmDeleteMail",new LocalGmOutcome(LocalGmStatus.Granted,
                    write.ProposedAccount,write.ProposedAssets,Apply:true));
                return new("LocalGmDeleteMail",Prepared:new LocalDungeonPreparedEffect(write,success,
                    new("LocalGmDeleteMail",new LocalGmOutcome(LocalGmStatus.PersistenceFailure,account,assets))));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException){return Reject("邮件状态不完整，请刷新邮箱。");}
    }
}
