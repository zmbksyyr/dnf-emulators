using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPotionModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,44),new Handler());}
    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=LocalPotionPackets.Read(packet.Body);
            if(use.List==0&&LocalEquipmentCraftRules.BlackCrowVoucher(use.TemplateId))
                return await LocalBlackCrowToolsModule.OpenAsync(packet,context,use,token);
            var command=new LocalPotionUseCommand(packet.Sequence,use.Slot,use.List,use.NativeReference,use.TemplateId,use.Reserved);
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalPotionOutcome??throw new ProtocolException("Potion owner omitted its result");
            if(outcome.Result==LocalPotionStatus.LeaseLost)throw new ProtocolException("Potion account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,44,outcome.Result==LocalPotionStatus.Used?LocalPotionPackets.Accepted(use):LocalPotionPackets.Rejected(use))};
            if(outcome.Result is LocalPotionStatus.Used or LocalPotionStatus.Replay)
            {
                var assets=outcome.Assets??throw new ProtocolException("Potion omitted its committed inventory");
                // Complete the native callback while its old source still exists; effect timing depends on the native item kind.
                // Ordinary use debits only the source stack. Replay still restores the current full bag.
                if(outcome.PetFed)
                {
                    var pet=outcome.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3&&x.Slot==26).Pet!;
                    bodies.Add((0,103,LocalSpecialAssetsPackets.Satiety(pet.NativeSerial,pet.Satiety)));
                    bodies.Add((0,13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets)));
                }
                else if(outcome.Result==LocalPotionStatus.Used)
                {
                    var remaining=assets.Items.SingleOrDefault(row=>row.Location==0&&row.Slot==use.Slot);
                    bodies.Add((0,14,remaining is null?LocalAssetsPackets.OrdinaryBagDelta(null,[],[use.Slot])
                        :LocalAssetsPackets.OrdinaryBagUpdate(null,[LocalAssetsModule.ItemView(remaining)])));
                }
                else bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                if(LocalCargoOwl.Matches(use.TemplateId))bodies.Add((0,13,LocalAssetsModule.CargoPacket(assets,2)));
            }
            // 冷却中的药水会被连续按下，客户端自己有冷却显示，不重复弹字。
            if(outcome.Result==LocalPotionStatus.PersistenceFailure||outcome.Result==LocalPotionStatus.Rejected&&outcome.Reason?.Contains("冷却",StringComparison.Ordinal)!=true)
                bodies.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(LocalUseItemRules.Notice(outcome.Reason))));
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalPotion"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {use.TemplateId,use.Slot,outcome.Reason,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalPotion"+outcome.Result,outcome.Reason);
        }
    }
}
