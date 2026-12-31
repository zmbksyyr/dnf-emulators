using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>角色信息窗口的心情（C254，U16 心情编号）。心情随城镇外观 N2 Mode0 显示在头顶。</summary>
public static class LocalMoodModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        LocalPartyWorld? world=null,LocalTitleQuestModule? titles=null)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:4}
                ?new(route.Key,new Handler(route.Value,world,titles)):route;
        BodyProbes.Register(254,new ParseBodyProbe(body=>{if(body.Length!=2)throw new ProtocolException("Mood request must be one U16");}));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,254),new Handler(null,world,titles));
    }
    public static LocalCharacterView Decorate(RouteContext context,LocalCharacterView view)
        =>context.Session.Snapshot.Get<LocalMoodState>() is {} state&&state.Character==view.Id?view with {Mood=state.Id}:view;

    private sealed class Handler(IFrameHandler? inner,LocalPartyWorld? world,LocalTitleQuestModule? titles):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner==null?packet.Body.Length==2:inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalMoodCommand Command(ushort? mood)
            {
                if(titles==null||mood is <=9||context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} hero)
                    return new(mood);
                return new(mood,hero.Id,titles.ImportedQuests(context.Session,hero));
            }
            if(inner!=null)
            {
                var login=await inner.HandleAsync(packet,context,token);
                if(login.Outcome=="LocalEntrySelected")await context.Session.SubmitAsync(Command(null),token);
                return login;
            }
            if(packet.Body.Length!=2)
            {
                await Send(1,254,LocalEntryPackets.Failure(3));
                return new("LocalMoodInvalid");
            }
            var result=(await context.Session.SubmitAsync(Command(BinaryPrimitives.ReadUInt16LittleEndian(packet.Body)),token)).Outcome as LocalMoodOutcome
                ??throw new ProtocolException("Mood owner omitted its result");
            if(result.State is null)
            {
                await Send(1,254,LocalEntryPackets.Failure(result.Error));
                return new("LocalMood"+result.Status);
            }
            await Send(1,254,[1,..packet.Body]);
            var profile=LocalActorProjection.Mode0(context,LocalEntryModule.View(context.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!));
            await Send(0,2,profile);
            if(context.Guilds?.GuildLabelOf(result.State.Character) is {} label)await Send(0,LocalGuildPackets.ActorGuildNoticeOpcode,label);
            if(world!=null)await world.ProfileChangedAsync(context.Session,result.State.Character,profile,token);
            return new("LocalMoodSaved");
            ValueTask Send(byte cls,ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
        }
    }
}
