using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Only a successfully sent notification baseline; authoritative mail stays in Gameplay.Mailbox.</summary>
public sealed record LocalMailAlarmState(Guid Owner,long Epoch,ushort CharacterId,ImmutableHashSet<long> ObservedUnread,bool Positive)
    : IModuleState;
public sealed record LocalMailAlarmPlan(LocalMailAlarmState? ExpectedPrevious,LocalMailAlarmState Next,long Revision,string UnreadStamp,int? Count);
public sealed record LocalMailAlarmCommand(bool SuppressPositive=false,bool Reset=false) : SessionCommand;
public sealed record LocalMailAlarmSentCommand(LocalMailAlarmPlan Plan) : SessionCommand;
public sealed record LocalMailAlarmOutcome(LocalMailAlarmPlan? Plan,bool Applied=false) : IModuleOutcome
{
    public int? Count=>Plan?.Count;
    public string Status=>Applied?"MailAlarmSent":Plan is null?"MailAlarmStale":"MailAlarmPlanned";
    public ImmutableArray<IModuleState> StateChanges=>Applied && Plan is not null?[Plan.Next]:[];
}

public static class LocalMailAlarmRules
{
    public static LocalMailAlarmPlan Plan(LocalAccountSnapshot account,LocalMailAlarmState? previous,bool suppressPositive,bool reset)
    {
        var character=account.Selected??throw new LocalEntryLeaseException();var page=LocalMailboxRules.Project(character.Gameplay.Mailbox);
        bool fresh=reset || previous is null || previous.Owner!=account.OwnerGuid || previous.Epoch!=account.Epoch || previous.CharacterId!=character.Id;
        bool positive=!fresh && previous!.Positive;int? count=null;
        if(page.Unread==0){if(fresh || positive)count=0;positive=false;}
        // 跨账号新信在入队时已向在线收件人推 N99。C96 首次合并邮件并成功显示
        // 未读列表后，需要记住还有未读提醒待清零，但不能再弹一次正数 N99。
        else if(suppressPositive)positive=true;
        else if(fresh || page.UnreadIds.Except(previous!.ObservedUnread).Any()){count=page.Unread;positive=true;}
        return new(previous,new(account.OwnerGuid,account.Epoch,character.Id,page.UnreadIds,positive),character.Revision,page.UnreadStamp,count);
    }

    public static bool CanPublish(LocalAccountSnapshot account,LocalMailAlarmState? previous,LocalMailAlarmPlan plan)
    {
        if(!ReferenceEquals(previous,plan.ExpectedPrevious) || account.Selected is not {} character || account.OwnerGuid!=plan.Next.Owner
            || account.Epoch!=plan.Next.Epoch || character.Id!=plan.Next.CharacterId || character.Revision!=plan.Revision)return false;
        var page=LocalMailboxRules.Project(character.Gameplay.Mailbox);
        return page.UnreadStamp==plan.UnreadStamp && page.UnreadIds.SetEquals(plan.Next.ObservedUnread);
    }
}

/// <summary>Plans outside network I/O and publishes only after Host confirms the complete projection was sent.</summary>
public sealed class LocalMailboxPresentationExecutor(ICommandExecutor inner) : ICommandExecutor
{
    public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalGmDeleteMailCommand delete)
            return LocalGmDeleteMailRules.ExecuteAsync(inner,delete,context,token);
        if(command is not (LocalMailAlarmCommand or LocalMailAlarmSentCommand))return inner.ExecuteAsync(command,context,token);
        token.ThrowIfCancellationRequested();var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is null || !LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var previous=context.Snapshot.Get<LocalMailAlarmState>();
        LocalMailAlarmOutcome outcome=command switch
        {
            LocalMailAlarmCommand request=>new(LocalMailAlarmRules.Plan(account,previous,request.SuppressPositive,request.Reset)),
            LocalMailAlarmSentCommand sent when LocalMailAlarmRules.CanPublish(account,previous,sent.Plan)=>new(sent.Plan,true),
            _=>new(null)
        };
        return ValueTask.FromResult(new CommandEffect("LocalMailboxPresentation",outcome));
    }
}
