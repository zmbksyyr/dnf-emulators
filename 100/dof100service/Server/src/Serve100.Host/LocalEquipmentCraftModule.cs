using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalEquipmentCraftModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort opcode in new ushort[]{80,430,272})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(opcode));
    }
    private sealed class Handler(ushort opcode) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalEquipmentCraftCommand command;
            try{command=Parse(packet);}catch(ProtocolException ex)
            {await Send(1,opcode,LocalEquipmentCraftPackets.Rejected());return new("LocalEquipmentCraftRejected",ex.Message);}
            var effect=await context.Session.SubmitAsync(command,token);
            var outcome=effect.Outcome as LocalEquipmentCraftOutcome??throw new ProtocolException("Crafting owner omitted its result");
            await context.RecordResultAsync("LocalEquipmentCraft"+outcome.Status,System.Text.Json.JsonSerializer.Serialize(new
                {Opcode=opcode,Method=command.Method.ToString(),command.List,command.Slot,command.TemplateId,command.MaterialSlot,command.Npc,
                    outcome.Reason,Character=outcome.Account.Selected?.Id,
                    Revision=outcome.Assets?.Revision,Result=outcome.Result,ClientUI="NOT_OBSERVED"}));
            if(outcome.LeaseLost)throw new ProtocolException("Equipment crafting account owner is retired");
            if(outcome.Result is not {} result || outcome.Assets is not {} assets)
            {await Send(1,opcode,LocalEquipmentCraftPackets.Rejected());return new("LocalEquipmentCraftRejected",outcome.Reason);}
            byte[] ack;
            if(opcode==80)
            {
                var receipt=assets.Receipts[$"equipment-craft:{assets.CharacterId}:{assets.Revision}"];
                ack=LocalEquipmentCraftPackets.Upgraded(new(command.Method==LocalEquipmentCraftMethod.Reinforce?(byte)0:(byte)1,
                    command.List,command.Slot,result.MaterialSlot,result.MaterialRemaining,-1,0,result.PreviousLevel,result.ResultCode,result.NewLevel)
                {Rewards=result.ResultCode==3?receipt.Grants.Select(grant=>new LocalEquipmentUpgradeReward(checked((short)grant.Slot),grant.TemplateId,grant.Granted)).ToArray():[]});
            }
            else ack=opcode==430?LocalEquipmentCraftPackets.Forged(command.List,command.Slot,result.MaterialSlot,result.MaterialRemaining,
                result.PreviousLevel,result.Succeeded,result.NewLevel):LocalEquipmentCraftPackets.BeadSucceeded(command.List,command.Slot);
            // Prepare every projection before sending; no post-commit retry may draw
            // another outcome or charge the click again if a socket write fails.
            if(opcode==80)
            {
                var before=outcome.BeforeAssets??throw new ProtocolException("Upgrade omitted its committed inventory input");
                var oldRows=LocalItemRules.All(before).Where(row=>row.Location==0)
                    .ToDictionary(row=>row.Slot,row=>LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row)));
                var current=LocalItemRules.All(assets).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
                var changes=current.Values.Select(LocalAssetsModule.ItemView)
                    .Where(row=>!oldRows.TryGetValue(row.Slot,out var old) || !old.AsSpan().SequenceEqual(LocalAssetsPackets.ItemRow(row))).ToArray();
                byte[] delta=LocalAssetsPackets.OrdinaryBagDelta(checked((uint)assets.Gold),changes,oldRows.Keys.Except(current.Keys).ToArray());
                byte[]? wornDelta=null,actorDelta=null,appearanceDelta=null;
                if(command.List==3)
                {
                    var target=assets.Worn.SingleOrDefault(row=>row.Slot==command.Slot);
                    wornDelta=LocalAssetsPackets.OrdinaryWornUpdate(command.Slot,target is null?null:LocalAssetsModule.ItemView(target));
                    actorDelta=LocalEntryPackets.Mode1(LocalEntryModule.View(outcome.Account.Selected!),true);
                    if(command.Slot==12)appearanceDelta=LocalEntryPackets.Mode0(LocalDisguiseModule.Decorate(context,LocalEntryModule.View(outcome.Account.Selected!)));
                }
                // ACK80 changes the existing native item. NOTI13 would destroy
                // that object and invalidate the still-open upgrade window.
                await Send(1,opcode,ack);await Send(0,14,delta);
                if(wornDelta is not null)await Send(0,14,wornDelta);
                if(actorDelta is not null)await Send(0,2,actorDelta);
                if(appearanceDelta is not null)await Send(0,2,appearanceDelta);
                return new("LocalEquipmentCrafted");
            }
            byte[] bag=LocalAssetsModule.BagPacket(assets),worn=LocalAssetsModule.WornPacket(assets);
            byte[] actor=LocalEntryPackets.Mode1(LocalEntryModule.View(outcome.Account.Selected!),true);
            byte[]? appearance=command.List==3 && command.Slot==12?LocalEntryPackets.Mode0(LocalDisguiseModule.Decorate(context,LocalEntryModule.View(outcome.Account.Selected!))):null;
            if(opcode!=272)await Send(1,opcode,ack);
            await Send(0,13,bag);await Send(0,14,worn);await Send(0,2,actor);
            if(appearance is not null)await Send(0,2,appearance);
            if(opcode==272)await Send(1,opcode,ack);
            return new("LocalEquipmentCrafted");
            ValueTask Send(byte @class,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,@class,op,packet.Sequence,body),token);
        }
        private LocalEquipmentCraftCommand Parse(WirePacket packet)
        {
            if(opcode==80)
            {
                var r=LocalEquipmentCraftPackets.ReadUpgrade(packet.Body);
                if(r.Method>1)throw new ProtocolException("Advanced upgrade method is not supported");
                return new(packet.Sequence,r.Method==0?LocalEquipmentCraftMethod.Reinforce:LocalEquipmentCraftMethod.Amplify,
                    r.List,r.Slot,r.TemplateId,r.MaterialSlot,r.ProtectionSlot,r.Npc,r.NpcMaterialSlot,DisplayName:r.DisplayName);
            }
            if(opcode==430)
            {
                var r=LocalEquipmentCraftPackets.ReadForge(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Forge,r.List,r.Slot,r.TemplateId,r.MaterialSlot,DisplayName:r.DisplayName,Mode:r.Mode);
            }
            var bead=LocalEquipmentCraftPackets.ReadBead(packet.Body);
            return new(packet.Sequence,LocalEquipmentCraftMethod.Enchant,bead.TargetList,bead.TargetSlot,0,
                SourceList:bead.SourceList,SourceSlot:bead.SourceSlot,Selection:bead.Selection);
        }
    }
}
