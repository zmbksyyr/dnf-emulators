using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAvatarPresetModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
        {
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,
                Opcode:120 or 143 or 19 or 99 or 201 or 202 or 206 or 451 or 490 or 507 or 1113 or 1787})
            {yield return route;continue;}
            var projection=new Projection(route.Value);
            yield return new(route.Key,route.Key.Opcode==507?new Handler(projection):projection);
        }
        foreach(ushort op in new ushort[]{1585,1586,1587})
        {
            BodyProbes.Register(op,new ParseBodyProbe(body=>LocalAvatarPresetPackets.Read(op,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(null));
        }
    }

    private static LocalAvatarPresetView View(LocalGameplayProfile profile,LocalAvatarPresetPage page,bool active,DateTimeOffset now)
    {
        var pieces=active?LocalAvatarPresetRules.Wearing(profile,now.ToUnixTimeSeconds())
            :LocalAvatarPresetRules.Resolve(profile,page,now.ToUnixTimeSeconds()).Pieces;
        var rows=profile.SpecialAssets.Items;
        return new(page.Id,page.Name,pieces.Select(piece=>
        {
            var row=rows.Single(x=>x.InstanceId==piece.InstanceId);
            var look=piece.AppearanceId is {} id?rows.Single(x=>x.InstanceId==id):null;
            var body=LocalSpecialAssetsModule.EquipmentView(row with {Location=3,Slot=piece.Slot},now);
            return body with {LinkedTemplateId=look?.Template.TemplateId??0,
                AvatarColors=piece.Slot>7?[]:look?.Avatar?.Colors.ToArray()??body.AvatarColors};
        }).ToArray());
    }
    public static byte[] List(LocalGameplayProfile profile,DateTimeOffset now)
    {
        var state=LocalAvatarPresetRules.Read(profile);
        return LocalAvatarPresetPackets.List(state.Active,state.Pages.Select(p=>View(profile,p,p.Id==state.Active,now)).ToArray());
    }
    private static ValueTask Send(RouteContext context,ushort sequence,byte kind,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,sequence,body),token);

    private sealed class Projection(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            var result=await inner.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} c||before?.Id!=c.Id)return result;
            var now=DateTimeOffset.UtcNow;
            if(packet.Opcode is 120 or 143)
            {
                if(result.Outcome is "LocalEntryTownLoading" or "LocalEntryOculusLoading")
                    await Send(context,packet.Sequence,0,1585,List(c.Gameplay,now),token);
                return result;
            }
            if(account.Phase!=LocalEntryPhase.TownReady||before.Gameplay.SpecialAssets.Items==c.Gameplay.SpecialAssets.Items)return result;
            var state=LocalAvatarPresetRules.Read(c.Gameplay);
            // Compare only rendered rows. Pet moves, bag sorting and unused inventory rows do not change a page.
            foreach(var page in state.Pages)
            {
                bool active=page.Id==state.Active;
                var old=LocalAvatarPresetPackets.Update(View(before.Gameplay,page,active,now));
                var current=LocalAvatarPresetPackets.Update(View(c.Gameplay,page,active,now));
                if(!old.AsSpan().SequenceEqual(current))await Send(context,packet.Sequence,0,1587,current,token);
            }
            return result;
        }
    }

    private sealed class Handler(IFrameHandler? inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Reply(byte[] bytes)=>Send(context,packet.Sequence,1,packet.Opcode,bytes,token);
            ValueTask Notice(ushort op,byte[] bytes)=>Send(context,packet.Sequence,0,op,bytes,token);
            LocalAvatarPresetCommand command;
            LocalQuestTicketDto? use=null;
            if(packet.Opcode==507)
            {
                use=LocalQuestTicketPackets.Read(packet.Body);
                if(use.Action!=LocalAvatarPresetPackets.Expand)return await inner!.HandleAsync(packet,context,token);
                if(use is not {List:0,Reserved:0,Argument0:0,Argument1:0})
                {
                    await Reply(LocalQuestTicketPackets.Rejected(use));
                    return new("LocalAvatarPresetRejected","Invalid preset expansion request");
                }
                command=new(packet.Sequence,LocalAvatarPresetAction.Expand,Slot:use.Slot);
            }
            else
            {
                try
                {
                    var dto=LocalAvatarPresetPackets.Read(packet.Opcode,packet.Body);
                    var action=packet.Opcode switch
                    {
                        1585=>LocalAvatarPresetAction.Rename,
                        1586=>LocalAvatarPresetAction.Apply,
                        1587=>LocalAvatarPresetAction.Swap,
                        _=>throw new ProtocolException("Unknown preset request")
                    };
                    command=new(packet.Sequence,action,dto.Page,dto.Other,dto.Name);
                }
                catch(ProtocolException ex){await Reply([0,3,0]);return new("LocalAvatarPresetRejected",ex.Message);}
            }
            var effect=await context.Session.SubmitAsync(command,token);
            var result=effect.Outcome as LocalAvatarPresetOutcome??throw new ProtocolException("Missing preset transaction");
            if(result.Result==LocalAvatarPresetStatus.LeaseLost)throw new ProtocolException("Avatar preset owner retired");
            bool ok=result.Result==LocalAvatarPresetStatus.Saved;
            var c=result.Account.Selected;
            var now=DateTimeOffset.UtcNow;
            if(use is not null)
            {
                if(ok)await Notice(1585,List(c!.Gameplay,now));
                await Reply(ok?LocalQuestTicketPackets.Accepted(use):LocalQuestTicketPackets.Rejected(use));
                if(ok||result.Result==LocalAvatarPresetStatus.Replay)
                {
                    var source=LocalItemRules.All(result.Assets!).SingleOrDefault(x=>x.Location==0&&x.Slot==use.Slot);
                    await Notice(14,source is null?LocalAssetsPackets.OrdinaryBagDelta(null,[],[use.Slot])
                        :LocalAssetsPackets.OrdinaryBagDelta(null,[LocalAssetsModule.ItemView(source)],[]));
                }
            }
            else
            {
                await Reply(ok?[1,..packet.Body]:[0,3,0]);
                if(command.Action==LocalAvatarPresetAction.Apply&&(ok||result.Result==LocalAvatarPresetStatus.Replay))
                {
                    var view=LocalEntryModule.View(c!);
                    var projection=LocalSpecialAssetsModule.BuildProjection(c!,result.Assets!,context.PetNames);
                    await Notice(2,LocalActorProjection.Mode1(context,view,true));
                    await Notice(13,projection[0].Body);
                    await Notice(14,projection[5].Body);
                    await Notice(2,LocalActorProjection.Mode0(context,view));
                }
            }
            if(c is not null&&result.Account.Phase==LocalEntryPhase.TownReady&&(!ok||command.Action==LocalAvatarPresetAction.Apply))
                await Notice(1585,List(c.Gameplay,now));
            if(!ok&&result.Reason is {} reason&&reason.Any(ch=>ch is >='\u4e00' and <='\u9fff'))
                await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(reason));
            await context.RecordResultAsync("LocalAvatarPreset"+result.Result,$"Action={command.Action} Page={command.Page} Slot={command.Slot}");
            return new("LocalAvatarPreset"+result.Result,result.Reason);
        }
    }
}
