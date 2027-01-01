using System.Collections.Immutable;

namespace Serve100.Game;

// 队列只在最后一格首次达成时与角色进度一同落库。登录只重试已排队的邮件。
public sealed record LocalTitleSection(ushort Legacy,ImmutableArray<uint> Members,LocalItemTemplate Item,
    string Sender,string Subject,string Body)
{
    private string Key=>$"title-section:{Legacy}";
    private bool Complete(LocalGameplayProfile profile)
        =>Members.Length==6&&Members.Distinct().Count()==6
            &&Members.All(q=>profile.TitleQuestRemaining?.TryGetValue(q,out ushort left)==true
                ?left==0:profile.Quests.Cleared.ContainsKey(checked((ushort)q)));

    internal LocalCharacter Queue(LocalCharacter hero,uint quest)
    {
        var profile=hero.Gameplay;
        if(!Members.Contains(quest)||profile.Quests.Cleared.ContainsKey(Legacy)
            ||profile.Mailbox.DeliveryReceipts.ContainsKey(Key)||!Complete(profile))return hero;
        var pending=profile.PendingTitleSections??ImmutableHashSet<ushort>.Empty;
        return hero with {Gameplay=profile with {PendingTitleSections=pending.Add(Legacy)}};
    }

    public static LocalCharacter Deliver(LocalCharacter hero,DateTimeOffset now)
    {
        var profile=hero.Gameplay;
        if(profile.PendingTitleSections is not {Count:>0} pending)return hero;
        var mailbox=profile.Mailbox;
        var remaining=pending;
        foreach(ushort id in pending.Order())
        {
            if(LocalTitleQuestRules.Catalog.FirstOrDefault(r=>r.SectionMail?.Legacy==id)?.SectionMail is not {} page)
                continue;
            if(!mailbox.DeliveryReceipts.ContainsKey(page.Key)&&!profile.Quests.Cleared.ContainsKey(id))
            {
                if(!page.Complete(profile)||LocalMailboxRules.ActiveCount(mailbox)>=100)continue;
                var grant=LocalGiftBoxRules.Grant(page.Item,1,now);
                mailbox=LocalMailboxRules.Deliver(hero.Id,mailbox,page.Key,
                    new(page.Sender,page.Subject,page.Body,0,[grant]),checked((uint)now.ToUnixTimeSeconds())).Next;
            }
            remaining=remaining.Remove(id);
        }
        return remaining==pending?hero:hero with {Gameplay=profile with
            {Mailbox=mailbox,PendingTitleSections=remaining.IsEmpty?null:remaining}};
    }
}
