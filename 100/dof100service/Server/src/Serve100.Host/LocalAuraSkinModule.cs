using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;

public static class LocalAuraSkinModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action prepare,Action<uint>? preparePet=null)
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,857),new Handler(prepare,preparePet));}
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> SkinUseRoutes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        Action<uint> preparePet,Action<uint> prepareAura)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,new SkinUseHandler(route.Value,preparePet,prepareAura)):route;
    }
    private static void PrepareSource(RouteContext context,ushort slot,Action<uint> prepare)
    {
        var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>()??throw new InvalidDataException("Skin owner has no inventory");
        var source=LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==0&&row.Slot==slot)
            ??throw new InvalidDataException(LocalAuraSkinRules.MissingTicketReason);
        prepare(source.Template.TemplateId);
    }
    private sealed class SkinUseHandler(IFrameHandler inner,Action<uint> preparePet,Action<uint> prepareAura):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalQuestTicketPackets.Read(packet.Body);
            if(dto.Action is not (LocalAuraSkinRules.AuraAction or LocalAuraSkinRules.PetAction))
                return await inner.HandleAsync(packet,context,token);
            bool aura=dto.Action==LocalAuraSkinRules.AuraAction;
            if(dto.List!=0||dto.Reserved!=0||dto.Argument0!=0||dto.Argument1!=0)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,507,packet.Sequence,LocalQuestTicketPackets.Rejected(dto)),token);
                return new(aura?"LocalAuraSkinRejected":"LocalPetSkinRejected","Skin use requires its native zero arguments and ordinary source list");
            }
            await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
            try{return await UseAsync(packet,context,token,()=>PrepareSource(context,dto.Slot,aura?prepareAura:preparePet),
                (dto.Slot,aura?(ushort)11:(ushort)33),dto);}
            finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
        }
    }
    private sealed class Handler(Action prepare,Action<uint>? preparePet):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalAuraSkinPackets.Read(packet.Body);
            Action preparation=request.Target==33&&preparePet is not null?()=>PrepareSource(context,request.Source,preparePet):prepare;
            return await UseAsync(packet,context,token,preparation,request,null);
        }
    }
    private static async ValueTask<RouteResult> UseAsync(WirePacket packet,RouteContext context,CancellationToken token,
        Action prepare,(ushort Source,ushort Target) request,LocalQuestTicketDto? dto)
    {
            byte[] Rejected(bool missingTicket=false)=>dto is null?LocalAuraSkinPackets.Rejected(request.Target,missingTicket):LocalQuestTicketPackets.Rejected(dto);
            byte[] Accepted()=>dto is null?LocalAuraSkinPackets.Accepted(request.Target):LocalQuestTicketPackets.Accepted(dto);
            try{await Task.Run(prepare,token);}
            catch(InvalidDataException ex)
            {
                await context.RecordResultAsync("LocalAuraSkinRejected",ex.Message);
                // PrepareSource rejects the native no-ticket sentinel before reading resources.
                bool missingTicket=dto is null&&request.Target==33&&request.Source==ushort.MaxValue;
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,Rejected(missingTicket)),token);
                return new("LocalAuraSkinRejected",ex.Message);
            }
            var result=await context.Session.SubmitAsync(new LocalAuraSkinCommand(packet.Sequence,request.Source,request.Target,dto?.Action??0),token);
            var outcome=result.Outcome as LocalAuraSkinOutcome??throw new ProtocolException("Aura skin owner omitted its result");
            if(outcome.Result==LocalAuraSkinStatus.LeaseLost)throw new ProtocolException("Aura skin account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(outcome.Result==LocalAuraSkinStatus.Used)
            {
                var character=outcome.Account.Selected??throw new ProtocolException("Aura skin committed character is absent");
                var assets=outcome.Assets??throw new ProtocolException("Aura skin committed inventory is absent");
                LocalAssetsRules.Validate(assets,outcome.Account);
                // ACK507 debits its old local source; send it before replacing the authoritative bag.
                if(dto is not null)bodies.Add((1,507,Accepted()));
                // Native03F85FF0/03F85FC0 check bit3/bit5 of the same actor equipment mask.
                // The native equipment reader clears slots omitted from the actor list.
                // Unlocking a slot must retain the complete saved outfit and both pets.
                var view=LocalEntryModule.View(character);
                bodies.Add((0,2,LocalActorProjection.Mode1(context,view,true)));
                if(dto is null)bodies.Add((1,857,Accepted()));
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                foreach(var projection in LocalSpecialAssetsModule.BuildProjection(character,assets,context.PetNames))
                    bodies.Add((0,projection.Opcode,projection.Body));
                bodies.Add((0,2,LocalActorProjection.Mode0(context,view)));
            }
            else bodies.Add((1,packet.Opcode,Rejected(outcome.Result==LocalAuraSkinStatus.Rejected&&request.Source==ushort.MaxValue
                &&outcome.Reason==LocalAuraSkinRules.MissingTicketReason)));
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalAuraSkin"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Source,request.Target,outcome.Reason,Unlocked=request.Target==33?outcome.Account.Selected?.Gameplay.PetSkinUnlocked:outcome.Account.Selected?.Gameplay.AuraSkinUnlocked,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalAuraSkin"+outcome.Result,outcome.Reason);
    }
}
