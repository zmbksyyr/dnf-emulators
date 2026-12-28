using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalQuestTicketModule(ILocalQuestCatalog quests)
{
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        // 原生 507 线上按加密块补齐；多个模块包装同一 19B 解码体，探针按 opcode 只注册一次。
        BodyProbes.Register(LocalQuestTicketPackets.UseOpcode,new ParseBodyProbe(body=>LocalQuestTicketPackets.Read(body)));
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507 or 1422}
                ?new(route.Key,new Handler(quests,route.Value)):route;
    }

    private sealed class Handler(ILocalQuestCatalog quests,IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool preview=packet.Opcode==LocalQuestTicketPackets.PreviewOpcode;
            LocalQuestTicketDto? dto=null;SessionCommand command;
            if(preview)
            {
                uint target=LocalQuestTicketPackets.ReadPreview(packet.Body);
                if(target==0)return await inner.HandleAsync(packet,context,token);
                command=new LocalQuestTicketPreviewCommand(target);
            }
            else
            {
                dto=LocalQuestTicketPackets.Read(packet.Body);
                if(dto.Action==239)return await inner.HandleAsync(packet,context,token);
                command=new LocalQuestTicketCommand(dto.Slot,dto.List,dto.Reserved,dto.Action,dto.Argument0,dto.Argument1,packet.Sequence);
            }
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalQuestTicketOutcome??throw new ProtocolException("Quest ticket returned an unexpected owner result");
            if(outcome.Result==LocalQuestTicketStatus.LeaseLost)throw new ProtocolException("Quest ticket account lease lost");
            bool success=preview?outcome.Result==LocalQuestTicketStatus.Preview
                :outcome.Result is LocalQuestTicketStatus.Used or LocalQuestTicketStatus.Replay;
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body,bool Compressed)>();
            if(preview)bodies.Add((1,1422,LocalQuestTicketPackets.PreviewResult(success),false));
            else if(success&&Serve100.Protocol.Native.NativeGameCodec.Enabled&&outcome.Replay is {EquipmentUnlock:true})
            {
                // 3060 121438 frames 1068–1074, 1101–1107. The slot delta replaces
                // the legacy ACK debit. Mode 1 carries the committed mask at byte 129.
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Equipment ticket omitted its committed character or assets");
                LocalAssetsRules.Validate(assets,outcome.Account);
                var remaining=LocalItemRules.All(assets).SingleOrDefault(i=>i.Location==0&&i.Slot==dto!.Slot);
                var delta=remaining is null?LocalAssetsPackets.OrdinaryBagDelta(null,[],[dto!.Slot])
                    :LocalAssetsPackets.OrdinaryBagDelta(null,[LocalAssetsModule.ItemView(remaining)],[]);
                bodies.Add((0,14,delta,false));
                bodies.Add((0,2,LocalActorProjection.Mode1(context,LocalEntryModule.View(character),true),false));
                foreach(var projection in LocalQuestsModule.ProjectionPackets(character,assets,quests).OrderBy(p=>p.Opcode==342?0:1))
                    bodies.Add((0,projection.Opcode,projection.Body,false));
                bodies.Add((0,1330,[1,1,..new byte[14]],false));
            }
            else
            {
                bodies.Add((1,507,success?LocalQuestTicketPackets.Accepted(dto!):LocalQuestTicketPackets.Rejected(dto!),false));
                if(!success)bodies.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(LocalUseItemRules.Notice(outcome.Reason)),false));
                if(success)
                {
                    if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                        throw new ProtocolException("Quest ticket omitted its committed character or assets");
                    LocalAssetsRules.Validate(assets,outcome.Account);
                    var actor=LocalEntryModule.View(character);
                    bodies.Add((0,2,LocalActorProjection.Mode0(context,actor),false));
                    bodies.Add((0,2,LocalActorProjection.Mode1(context,actor,true),false));
                    bodies.Add((0,19,LocalSkillsModule.SkillsBody(character),false));
                    foreach(var combo in LocalSkillsModule.ComboProjection(character,context.Skills))
                        bodies.Add((0,combo.Opcode,combo.Body,false));
                    // Publish the committed clear set before rebuilding current
                    // active/available views. Nothing here grants rewards again.
                    foreach(var projection in LocalQuestsModule.ProjectionPackets(character,assets,quests).OrderBy(p=>p.Opcode==356?0:1))
                        bodies.Add((0,projection.Opcode,projection.Body,projection.Opcode==356));
                    foreach(var projection in LocalAssetsModule.GameplayPackets(assets,context.CashPurchaseLimits,outcome.Account.Selected,context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies))
                        bodies.Add((0,projection.Opcode,projection.Body,false));
                }
            }
            // Construct every frame before the first send. Legacy actions keep
            // ACK507 ahead of the source slot refresh.
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,
                packet.Sequence,p.Body,compressed:p.Compressed)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalQuestTicket"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {Preview=preview,Slot=dto?.Slot,Action=dto?.Action,outcome.Reason,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalQuestTicket"+outcome.Result,outcome.Reason);
        }
    }
}
