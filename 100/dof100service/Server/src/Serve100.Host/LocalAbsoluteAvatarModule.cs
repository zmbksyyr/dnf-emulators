using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAbsoluteAvatarModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<byte,uint,IEnumerable<uint>> prepare)
    {
        BodyProbes.Register(1113,new ParseBodyProbe(body=>LocalAbsoluteAvatarPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1113),new Handler(prepare));
    }
    private sealed class Handler(Action<byte,uint,IEnumerable<uint>> prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalAbsoluteAvatarRequest dto;
            LocalAbsoluteAvatarCompoundCommand request;
            try
            {
                dto=LocalAbsoluteAvatarPackets.Read(packet.Body);
                request=new LocalAbsoluteAvatarCompoundCommand(packet.Sequence,dto.Source,dto.Product,dto.Ability,dto.Inputs.Select(x=>new LocalAbsoluteAvatarInput(x.Slot,x.TemplateId)).ToImmutableArray());
                var snapshot=context.Session.Snapshot;
                var character=snapshot.Get<LocalAccountSnapshot>()?.Selected??throw new InvalidDataException("Absolute compound has no selected character");
                var assets=snapshot.Get<LocalAssetsSnapshot>()??throw new InvalidDataException("Absolute compound has no source bag");
                var item=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==dto.Source);
                if(item is not null)
                    await Task.Run(()=>prepare(character.Job,item.Template.TemplateId,dto.Inputs.Select(x=>x.TemplateId)),token);
                // 最后一件已消耗时仅相同请求可以送到 owner 复核回执、租约和版本。
                else if(snapshot.Get<LocalAbsoluteAvatarReplay>() is not {} replay||!LocalAbsoluteAvatarRules.SameRequest(replay.Request,request))
                    throw new InvalidDataException("Avatar craft source is absent");
            }
            catch(Exception ex)when(ex is ProtocolException or InvalidDataException)
            {
                return await LocalAvatarCompoundModule.RejectAsync(context,packet,token,1113,"LocalAbsoluteAvatarRejected",ex.Message);
            }
            var effect=await context.Session.SubmitAsync(request,token);
            var result=effect.Outcome as LocalAbsoluteAvatarOutcome??throw new ProtocolException("Absolute compound omitted its owner result");
            if(result.Result==LocalAvatarCompoundStatus.LeaseLost)throw new ProtocolException("Absolute compound owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,1113,result.Result==LocalAvatarCompoundStatus.Used?LocalAbsoluteAvatarPackets.Accepted(dto,result.Product!.Slot):LocalAbsoluteAvatarPackets.Rejected())};
            if(result.Result is LocalAvatarCompoundStatus.Used or LocalAvatarCompoundStatus.Replay)
            {
                bodies.Add((0,13,LocalAssetsModule.BagPacket(result.Assets!)));
                var c=result.Account.Selected!;
                bodies.Add((0,13,LocalSpecialAssetsPackets.AvatarBag(c.Gameplay.SpecialAssets.Items.Where(x=>x.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),c.Gameplay.SpecialAssets.AvatarExpansion)));
            }
            var frames=bodies.Select(x=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,x.Class,x.Opcode,packet.Sequence,x.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            if(result.Result is LocalAvatarCompoundStatus.Rejected or LocalAvatarCompoundStatus.PersistenceFailure)await LocalAvatarCompoundModule.NoticeAsync(context,packet,token,result.Reason);
            await context.RecordResultAsync("LocalAbsoluteAvatar"+result.Result,result.Reason??"Committed authoritative result; ClientUI NOT_OBSERVED");
            return new("LocalAbsoluteAvatar"+result.Result,result.Reason);
        }
    }
}
