using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    // 活动地下城的原生通知与 GM 自定义拾取喇叭、邮件奖励相互独立。
    // C43 的 Field5 由客户端上报。品级取自本次实际入账装备的 PVF 记录。
    internal async Task BroadcastDungeonPickupAsync(LocalDungeonPickupOutcome pickup,CancellationToken token)
    {
        if(items is null||pickup is not {Result:LocalDungeonPickupStatus.Accepted,Apply:true,Account.Selected:{} actor,
            Run.Definition:{EventDungeon:true} dungeon,Drop.Reward.Template:{Kind:LocalItemKind.Weapon or LocalItemKind.Equipment} item,
            Granted:{Granted:1} grant}||grant.TemplateId!=item.TemplateId)return;
        try
        {
            if(items.Talismans.EquipmentRarity(item.TemplateId) is not (2 or 3 or 4))return;
            await BroadcastNativeNoticeAsync(pickup.Account,
                LocalEntryPackets.DungeonPickupNotice(actor.Id,item.TemplateId,dungeon.Id),needsActor:true,token);
        }
        catch(Exception error) when(error is InvalidDataException or IOException or ProtocolException)
        {
            // 拾取已经提交，公告资源缺失不能把本次拾取改为失败。
            log.LogWarning(error,"DungeonPickupNoticeSkipped {Item} {Dungeon}",item.TemplateId,dungeon.Id);
        }
    }
}
