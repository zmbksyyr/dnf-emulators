using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalWeaponSkinModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        Func<uint,uint,LocalWeaponSkinDefinition> prepare)
    {
        BodyProbes.Register(1591,new ParseBodyProbe(body=>LocalWeaponSkinPackets.ReadMake(body)));
        BodyProbes.Register(1565,new ParseBodyProbe(body=>{if(!LocalAeternaModule.FaceChoice(body,out _))LocalWeaponSkinPackets.ReadSelect(body);}));
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,new Handler(prepare,route.Value)):route;
        foreach(ushort op in new ushort[]{1591,1565})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(prepare));
    }

    private sealed class Handler(Func<uint,uint,LocalWeaponSkinDefinition> prepare,IFrameHandler? inner=null):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=packet.Opcode==507?LocalQuestTicketPackets.Read(packet.Body):null;
            if(use is not null&&use.Action!=203)return await inner!.HandleAsync(packet,context,token);
            await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
            try{return await Apply(packet,context,use,token);}
            finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
        }

        private async ValueTask<RouteResult> Apply(WirePacket packet,RouteContext context,LocalQuestTicketDto? use,CancellationToken token)
        {
            var action=packet.Opcode switch {1591=>LocalWeaponSkinAction.Make,1565=>LocalWeaponSkinAction.Select,_=>LocalWeaponSkinAction.Unlock};
            ushort slot=0;uint recipe=0,weapon=0;Guid source=Guid.Empty;
            ValueTask Send(byte type,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,type,opcode,packet.Sequence,body),token);
            byte[] Ack(bool ok)=>action switch
            {
                LocalWeaponSkinAction.Make=>LocalWeaponSkinPackets.MakeAck(ok),
                LocalWeaponSkinAction.Select=>LocalWeaponSkinPackets.SelectAck(ok,weapon),
                _=>ok?LocalQuestTicketPackets.Accepted(use!):LocalQuestTicketPackets.Rejected(use!)
            };
            LocalWeaponSkinDefinition? definition;
            try
            {
                if(action==LocalWeaponSkinAction.Select)weapon=LocalWeaponSkinPackets.ReadSelect(packet.Body);
                else
                {
                    if(use is null)(recipe,slot)=LocalWeaponSkinPackets.ReadMake(packet.Body);
                    else
                    {
                        if(use.List!=0||use.Reserved!=0)throw new InvalidDataException("Weapon skin use requires the ordinary bag");
                        slot=use.Slot;
                    }
                    var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>()??throw new InvalidDataException("Weapon skin inventory is missing");
                    var item=LocalItemRules.All(assets).SingleOrDefault(a=>a.Location==0&&a.Slot==slot)
                        ??throw new InvalidDataException("Weapon skin source is absent");
                    source=item.InstanceId;
                    if(use is null)weapon=item.Template.TemplateId;
                    else
                    {
                        recipe=LocalWeaponSkinRules.RecipeFor(item.Template.TemplateId);
                        weapon=LocalWeaponSkinRules.Appearance(item);
                        if(weapon==0||recipe==0)throw new InvalidDataException("Weapon skin has no saved appearance");
                    }
                }
                definition=weapon==0?null:await Task.Run(()=>prepare(weapon,recipe),token);
            }
            catch(Exception ex) when(ex is InvalidDataException or IOException or ProtocolException or OverflowException or System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                await Send(1,packet.Opcode,Ack(false));
                await context.RecordResultAsync("LocalWeaponSkinRejected",ex.Message);
                return new("LocalWeaponSkinRejected",ex.Message);
            }
            var response=await context.Session.SubmitAsync(new LocalWeaponSkinCommand(packet.Sequence,action,slot,source,weapon,definition),token);
            var result=response.Outcome as LocalWeaponSkinOutcome??throw new ProtocolException("Weapon skin owner omitted its result");
            if(result.Result==LocalWeaponSkinStatus.LeaseLost)throw new ProtocolException("Weapon skin account owner retired");
            bool ok=result.Result==LocalWeaponSkinStatus.Committed;
            // N1546 updates the wardrobe. Only the native town Mode0 profile carries the visible weapon skin.
            var appearance=ok&&action==LocalWeaponSkinAction.Select&&Serve100.Protocol.Native.NativeGameCodec.Enabled
                ?LocalActorProjection.Mode0(context,LocalEntryModule.View(result.Account.Selected!)):null;
            // ACK507 consumes the old local item. Replace the bag only after the acknowledgement.
            await Send(1,packet.Opcode,Ack(ok));
            if(ok)
            {
                if(action!=LocalWeaponSkinAction.Select)await Send(0,13,LocalAssetsModule.BagPacket(result.Assets!));
                var state=result.Account.Selected!.Gameplay.WeaponSkins;
                if(action==LocalWeaponSkinAction.Unlock)await Send(0,1545,LocalWeaponSkinPackets.Owned(state!.Owned));
                if(action!=LocalWeaponSkinAction.Make)await Send(0,1546,LocalWeaponSkinPackets.Selected(state?.Selected??0));
                if(appearance is not null)await Send(0,2,appearance);
            }
            string name="LocalWeaponSkin"+result.Result;
            await context.RecordResultAsync(name,System.Text.Json.JsonSerializer.Serialize(new
                {action,slot,recipe,weapon,result.Reason,Revision=result.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new(name,result.Reason);
        }
    }
}
