namespace Serve100.Game;

public static partial class LocalMailboxRules
{
    // Only the GM owner can create this mail. The PVF grant factory derives the expiry
    // and raw core together from the same timestamp as the mail, never from web input.
    internal static (LocalMailboxState Next,long MailId,bool Created) DeliverGmGift(ushort recipient,
        LocalMailboxState before,string key,string reason,LocalItemTemplate template,uint count,uint quality,uint created)
    {
        if(!template.PvfGiftItem&&!template.CashPackage&&!template.CashPackageReward)
            throw new InvalidDataException("GM gift mail requires a prepared PVF gift source");
        var grant=LocalGiftBoxRules.Grant(template,count,DateTimeOffset.FromUnixTimeSeconds(created),quality);
        return DeliverCore(recipient,before,key,new("S7 GM","GM 发放",reason,0,[grant]),created,false,true);
    }
}
