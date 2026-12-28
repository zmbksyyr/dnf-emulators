using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalMailboxRules
{
    internal static bool CanDeliverSemiRaid(LocalMailboxState box,int count)
        =>count is >0 and <=100&&box.Mails.Count(m=>!m.Deleted)<100
            &&box.Mails.Sum(m=>m.Deleted?0:Math.Max(1,m.Attachments.Count(a=>!a.Claimed)))+count<=255;
    private static LocalSystemMailDraft ClearRewardDraft(string title,ImmutableArray<LocalAssetGrant> grants)
        =>new("冒险家公会",title,"通关时背包空间不足，奖励已随信寄出。请腾出空间再领取。",0,grants);
    internal static LocalMailDeliveryReceipt SemiRaidDelivery(ushort recipient,string key,string title,ImmutableArray<LocalAssetGrant> grants)
        =>DeliveryProof(recipient,key,FreezeDraft(ClearRewardDraft(title,grants)));
    // Use the same challenge/receipt key as the bag path. Mail and both the
    // quota and delivery receipts must be committed by the caller's one write.
    public static (LocalCharacter Character,long MailId) DeliverSemiRaid(LocalCharacter character,string key,string title,
        ImmutableArray<LocalAssetGrant> grants,DateTimeOffset now)
    {
        var before=character.Gameplay.Mailbox;
        if(grants.IsDefaultOrEmpty||!CanDeliverSemiRaid(before,grants.Length))
            throw new InvalidDataException("Semi-raid mail is empty or exceeds the visible attachment limit");
        var delivery=DeliverCore(character.Id,before,key,ClearRewardDraft(title,grants),checked((uint)now.ToUnixTimeSeconds()),false,true);
        if(!delivery.Created)throw new InvalidDataException("Semi-raid mail already delivered");
        return (character with {Gameplay=character.Gameplay with {Mailbox=delivery.Next}},delivery.MailId);
    }
}
