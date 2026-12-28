using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;

public static class LocalDisguiseModule
{
    public static LocalCharacterView Decorate(RouteContext context,LocalCharacterView view)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var state=context.Session.Snapshot.Get<LocalDisguiseState>();
        var run=context.Session.Snapshot.Get<LocalDungeonState>();
        if(account is null||state is null||!state.Current(account)||account.Phase!=LocalEntryPhase.TownReady
            ||state.Character!=view.Id||!LocalDisguiseRules.Visible(state,view.Town,view.Area)||state.Kind==0||state.EndsAt<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ||!LocalDisguiseRules.Expedition(state.Use.TemplateId)
                &&run is not null&&run.Current(account)&&run.Phase is not (LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting))return view;
        return view with {Disguise=new(state.Kind,state.Form)};
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        BodyProbes.Register(211,new ParseBodyProbe(body=>LocalDisguisePackets.Read(body)));
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:44}
                ?new(route.Key,new Handler(route.Value)):route;
        foreach(ushort opcode in new ushort[]{211,212})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(null));
    }
    private sealed class Handler(IFrameHandler? inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalPotionUseRequest? use=null;SessionCommand command;
            if(packet.Opcode==44)
            {
                use=LocalPotionPackets.Read(packet.Body);
                if(!LocalDisguiseRules.Supported(use.TemplateId))return await inner!.HandleAsync(packet,context,token);
                command=new LocalDisguiseUseCommand(new(packet.Sequence,use.Slot,use.List,use.NativeReference,use.TemplateId,use.Reserved));
            }
            else if(packet.Opcode==211)
            {var request=LocalDisguisePackets.Read(packet.Body);command=new LocalDisguiseApplyCommand(packet.Sequence,request.Kind,request.Form,request.Source);}
            else {LocalDisguisePackets.ReadCancel(packet.Body);command=new LocalDisguiseCancelCommand(packet.Sequence);}
            var effect=await context.Session.SubmitAsync(command,token);
            var outcome=effect.Outcome as LocalDisguiseOutcome??throw new ProtocolException("Disguise owner omitted its result");
            if(outcome.Result==LocalDisguiseStatus.LeaseLost)throw new ProtocolException("Disguise account owner is retired");
            if(use is not null)
            {
                await Send(1,44,outcome.Result==LocalDisguiseStatus.Used?LocalPotionPackets.Accepted(use):LocalPotionPackets.Rejected(use));
                if(outcome.Result is LocalDisguiseStatus.Used or LocalDisguiseStatus.Replay&&outcome.Assets is {} assets)
                    await Send(0,13,LocalAssetsModule.BagPacket(assets));
                if(outcome.Result==LocalDisguiseStatus.Rejected&&LocalDisguiseRules.Expedition(use.TemplateId))
                    await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(LocalUseItemRules.Notice(outcome.Reason)));
            }
            else if(outcome.Result is LocalDisguiseStatus.Applied or LocalDisguiseStatus.Cancelled or LocalDisguiseStatus.Replay)
            {
                var view=LocalEntryModule.View(outcome.Account.Selected!);
                // Native211/212 have no registered ACK. Reuse the proven Mode0 profile consumer;
                // this local projection choice does not claim an original-server packet capture.
                var run=context.Session.Snapshot.Get<LocalDungeonState>();
                if(outcome.Account.Phase==LocalEntryPhase.TownReady
                    &&(outcome.Receipt is {} shape&&LocalDisguiseRules.Expedition(shape.Use.TemplateId)
                        ||run is null||!run.Current(outcome.Account)||run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting))
                {
                    await Send(0,2,LocalActorProjection.Mode0(context,view));
                    // 成品服抓包 20261217-145343 @738/@811/@1735：C211 后 0/2 紧跟 0/1330。
                    if(Serve100.Protocol.Native.NativeGameCodec.Enabled)await Send(0,1330,Convert.FromHexString("01010000000000000000000000000000"));
                    // Mode0 已携带公会和小组编号，N283 同步公会名。
                    if(context.Guilds?.GuildLabelOf(view.Id) is {} label)
                        await Send(0,LocalGuildPackets.ActorGuildNoticeOpcode,label);
                }
            }
            await context.RecordResultAsync("LocalDisguise"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {packet.Opcode,outcome.Reason,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalDisguise"+outcome.Result,outcome.Reason);
            ValueTask Send(byte cls,ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
        }
    }
}
