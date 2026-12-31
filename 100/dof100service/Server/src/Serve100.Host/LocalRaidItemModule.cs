using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidItemPackets;

namespace Serve100.Host;

public static class LocalRaidItemModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:44 or 507}
                ?new(route.Key,new Handler(route.Value)):route;
        foreach(ushort opcode in new[]{QuestEpic,SealCage,FallenGear})
        {
            BodyProbes.Register(opcode,new ParseBodyProbe(body=>Parse(opcode,0,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(null));
        }
    }

    public static LocalRaidItemCommand? Parse(ushort opcode,ushort sequence,ReadOnlySpan<byte> body)
    {
        switch(opcode)
        {
            case 44:
                LocalPotionUseRequest pattern;
                try{pattern=LocalPotionPackets.Read(body);}
                catch(ProtocolException){return null;}
                if(pattern is not {List:0,TemplateId:>=490021205 and <=490021207})return null;
                return new(LocalRaidItemAction.Inscribe,sequence,[],pattern.Slot,
                    Use:new(sequence,pattern.Slot,pattern.List,pattern.NativeReference,pattern.TemplateId));
            case SealCage:
                var cage=ReadSealCage(body);
                return new(LocalRaidItemAction.SealCage,sequence,[..cage.Gear.Select(s=>new LocalRaidItemPick(s,0))],cage.Ticket,Group:cage.Choice);
            case FallenGear:
                return new(LocalRaidItemAction.FallenGear,sequence,[..ReadFallen(body).Select(r=>new LocalRaidItemPick(r.Slot,r.Item))]);
            case QuestEpic:
                var quest=ReadQuestEpic(body);
                return new(LocalRaidItemAction.QuestEpic,sequence,[new(checked((ushort)Math.Min(quest.Slot,ushort.MaxValue)),quest.Input)],
                    Output:quest.Output,Group:quest.Group);
            default:
                if(body.Length!=19||LocalQuestTicketPackets.Read(body) is not {Action:InscribeAction} use)return null;
                return new(LocalRaidItemAction.Inscribe,sequence,[],use.Slot);
        }
    }

    private sealed class Handler(IFrameHandler? inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalRaidItemCommand? request;
            // 这三个协议的候选长度都已由探测器试过，格式不符也要应答，窗口才不会一直等待。
            try{request=Parse(packet.Opcode,packet.Sequence,packet.Body);}
            catch(ProtocolException ex) when(packet.Opcode is QuestEpic or SealCage or FallenGear)
            {
                await Send(1,packet.Opcode,packet.Opcode switch
                {
                    QuestEpic=>QuestEpicReply(0,7),
                    FallenGear=>LocalEquipmentCraftPackets.Rejected(3),
                    _=>LocalEquipmentCraftPackets.Rejected(20)
                });
                return new("LocalRaidItemInvalid",ex.Message);
            }
            if(request is null)return await inner!.HandleAsync(packet,context,token);
            var effect=await context.Session.SubmitAsync(request,token);
            var result=effect.Outcome as LocalRaidItemOutcome??throw new ProtocolException("Raid item action omitted its result");
            if(result.LeaseLost)throw new ProtocolException("Raid item owner retired");
            if(result.Assets is not {} assets)
            {
                await Send(1,packet.Opcode,packet.Opcode switch
                {
                    44=>LocalPotionPackets.Rejected(LocalPotionPackets.Read(packet.Body)),
                    507=>LocalQuestTicketPackets.Rejected(LocalQuestTicketPackets.Read(packet.Body)),
                    QuestEpic=>QuestEpicReply(request.Group,20),
                    FallenGear=>LocalEquipmentCraftPackets.Rejected(19),
                    _=>LocalEquipmentCraftPackets.Rejected(20)
                });
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(LocalUseItemRules.Notice(result.Reason)));
                return new("LocalRaidItemRejected",result.Reason);
            }
            // 三个变换窗口都在成功应答里按格子读取新装备，所以先发背包变化。
            if(request.Action==LocalRaidItemAction.Inscribe)
                await Send(1,packet.Opcode,packet.Opcode==44?LocalPotionPackets.Accepted(LocalPotionPackets.Read(packet.Body))
                    :LocalQuestTicketPackets.Accepted(LocalQuestTicketPackets.Read(packet.Body)));
            var old=LocalItemRules.All(result.Before!).Where(i=>i.Location==0).ToDictionary(i=>i.Slot);
            var now=LocalItemRules.All(assets).Where(i=>i.Location==0).ToDictionary(i=>i.Slot);
            await Send(0,14,LocalAssetsPackets.OrdinaryBagDelta(checked((uint)assets.Gold),
                now.Values.Where(i=>!old.TryGetValue(i.Slot,out var row)||!LocalItemRules.Same(i,row)).Select(LocalAssetsModule.ItemView).ToArray(),
                old.Keys.Except(now.Keys).ToArray()));
            switch(request.Action)
            {
                case LocalRaidItemAction.SealCage:await Send(1,SealCage,SealCageAccepted(result.Slot,result.Item,(ushort)request.Group));break;
                case LocalRaidItemAction.FallenGear:await Send(1,FallenGear,FallenAccepted(result.Slot,result.Item));break;
                case LocalRaidItemAction.QuestEpic:await Send(1,QuestEpic,QuestEpicReply(request.Group));break;
                case LocalRaidItemAction.Inscribe:
                    var stages=result.Account.Selected!.Gameplay.OzmaPatterns!.Stages;
                    await Send(0,PatternState,[..stages]);
                    if(packet.Opcode==44)
                        await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(
                            $"黑色大地纹样已刻印至第 {stages[(int)(result.Item-490021205)]} 阶段。"));
                    await LocalRaidModule.RefreshRosterAsync(context);
                    break;
            }
            return new("LocalRaidItem"+request.Action);

            ValueTask Send(byte kind,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body),token);
        }
    }
}
