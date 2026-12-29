using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    internal async ValueTask<bool> ProjectItemsAsync(LocalGmItemCommand command,bool shared)
    {
        var session=FindWebOwner(command.Account);
        var snapshot=session?.Snapshot;
        if(snapshot?.Get<LocalAccountSnapshot>() is not {Selected:{Gameplay.Initialized:true} character} live)return true;
        bool current=command.Character==character.Id;
        if(!current&&!shared)return true;
        if(snapshot.Get<LocalAssetsSnapshot>() is not {} assets||!assets.Current(live))return false;
        return await NotifyCommittedAsync(live,async (context,ct)=>
        {
            ValueTask Send(ushort op,byte[] body)
                =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,0,body),ct);
            await LocalAssetsModule.ProjectGameplayAsync(context,0,live,assets,ct);
            // 通用投影省略空的专用栏；删掉最后一件时需要显式清空。
            if(command.Items.Any(x=>x.List==LocalItemRules.CommonInventoryLocation)
                &&!assets.Items.Any(x=>x.Location==LocalItemRules.CommonInventoryLocation))
                await Send(13,LocalAssetsModule.CommonInventoryPacket(assets));
            if(!current)return;
            if(command.Items.Any(x=>x.List==LocalMedalInventory.Location)&&!assets.Items.Any(x=>x.Location==LocalMedalInventory.Location))
                await Send(13,LocalAssetsModule.MedalPacket(assets));
            if(command.Edit?.Products.IsEmpty==false||command.Items.Any(x=>x.List is 1 or 7 or 3))
                foreach(var packet in LocalSpecialAssetsModule.BuildProjection(character,assets,context.PetNames))
                    await Send(packet.Opcode,packet.Body);
            if(command.Items.Any(x=>x.List==3)&&!InDungeon(context))
            {
                var view=LocalEntryModule.View(character);
                await Send(2,LocalActorProjection.Mode0(context,view));
                await Send(2,LocalActorProjection.Mode1(context,view,true));
            }
        },CancellationToken.None,LocalGmLiveAccess.Ready);
    }

    // 已提交的打造结果只播一次。破碎、降级和保护归零时取交易前的装备和等级。
    internal async Task BroadcastEquipmentUpgradeAsync(LocalEquipmentCraftCommand command,LocalEquipmentCraftOutcome outcome,
        CancellationToken token)
    {
        if(craft is null || outcome is not {Apply:true,Replayed:false,Result:{} result,Assets:{} assets}
            || outcome.Account.Selected is not {} actor)return;
        try
        {
            bool forge=command.Method==LocalEquipmentCraftMethod.Forge;
            // 本版独立锻造表没有 [notice]。使用参考服的第 5 阶门槛。
            int threshold=forge?5:craft.UpgradeNoticeLevel(command.Method);
            byte level=result.Succeeded?result.NewLevel:result.PreviousLevel;
            if(result.Succeeded && level<=result.PreviousLevel
                || !result.Succeeded && result.Consumable==LocalEquipmentTicketKind.Forge)return;
            var source=result.Succeeded?assets:outcome.BeforeAssets;
            var target=source is null?null:LocalItemRules.All(source).SingleOrDefault(row=>
                row.Location==command.List && row.Slot==command.Slot && row.Template.TemplateId==command.TemplateId);
            if(target is null)return;
            var view=LocalAssetsModule.ItemView(target);
            var body=forge?LocalEquipmentNoticePackets.Forge(actor.Id,view,level,result.Succeeded)
                :LocalEquipmentNoticePackets.Upgrade(actor.Id,view,command.Method switch
                {
                    LocalEquipmentCraftMethod.Reinforce=>LocalEquipmentNoticePackets.Reinforce,
                    LocalEquipmentCraftMethod.Amplify=>LocalEquipmentNoticePackets.Amplify,
                    LocalEquipmentCraftMethod.Remodel=>LocalEquipmentNoticePackets.Remodel,
                    _=>throw new ProtocolException("Unknown crafting notice method")
                },level,result.Succeeded);
            // 没到全服门槛时，同一条通知只发给本人。
            int sent=await BroadcastNativeNoticeAsync(outcome.Account,body,true,token,ownOnly:threshold<=0 || level<threshold);
            log.LogInformation("EquipmentUpgradeBroadcast Character={Character} Item={Item} Method={Method} Level={Level} Success={Success} Opcode=86 Recipients={Recipients}",
                actor.Id,view.TemplateId,command.Method,level,result.Succeeded,sent);
        }
        catch(Exception error) when(!token.IsCancellationRequested)
        {
            log.LogWarning(error,"EquipmentUpgradeBroadcastSkipped Character={Character} Item={Item}",actor.Id,command.TemplateId);
        }
    }
}
