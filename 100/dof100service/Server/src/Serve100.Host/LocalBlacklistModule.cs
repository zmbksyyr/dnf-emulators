using System.Text;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>黑名单 C118/C119/C1530，以及在 C120 进城应答里带回整表。屏蔽效果在 <see cref="LocalPartyWorld"/> 的私聊、聊天和邀请里判断。</summary>
public static class LocalBlacklistModule
{
    private static readonly Encoding Names=CreateNames();
    private static Encoding CreateNames()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ReplacementFallback,DecoderFallback.ReplacementFallback);
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        LocalPartyWorld? world,ILocalSocialStore? store)
    {
        if(store is null)
        {
            foreach(var route in inner)yield return route;
            yield break;
        }
        if(world is not null)world.BlockedBy=store.BlockedByAsync;
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:LocalBlacklistPackets.ListOpcode}
                ?new(route.Key,new ListHandler(route.Value,store)):route;
        foreach(ushort op in new[]{LocalBlacklistPackets.AddOpcode,LocalBlacklistPackets.RemoveOpcode,LocalBlacklistPackets.NoteOpcode})
        {
            BodyProbes.Register(op,op==LocalBlacklistPackets.NoteOpcode?new ParseBodyProbe(body=>LocalBlacklistPackets.ReadNote(body))
                :new ParseBodyProbe(body=>LocalBlacklistPackets.ReadEdit(body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new EditHandler(store,world));
        }
    }

    private static LocalBlacklistPackets.Row? Row(LocalBlockedAccount row)
    {
        byte[] name=Names.GetBytes(row.Character.Name),group=Names.GetBytes(row.Group),note=Names.GetBytes(row.Note);
        return name.Length is <1 or >LocalBlacklistPackets.NameMaximumBytes||group.Length is <1 or >LocalBlacklistPackets.GroupMaximumBytes
            ?null:new(name,row.Character.Job,row.Character.GrowType,LocalChannelInformationPackets.ServerGroup,group,
                note.Length>LocalBlacklistPackets.NoteMaximumBytes?[]:note,
                DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(row.Created).ToOffset(TimeSpan.FromHours(8)).Date));
    }
    private static async ValueTask<byte[]> ListAsync(ILocalSocialStore store,ushort owner,CancellationToken token)
        =>LocalBlacklistPackets.List((await store.ListBlockedAsync(owner,token)).Select(Row).OfType<LocalBlacklistPackets.Row>().ToArray());
    private static ushort? Selected(RouteContext context)
        =>context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id is {} id and not 0?id:null;

    private sealed class ListHandler(IFrameHandler inner,ILocalSocialStore store):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>inner.HandleAsync(packet,context with {SendAsync=async(frame,ct)=>
            {
                // 只替换这次请求的成功应答；名单为空时一个字节都不变。
                if(frame.Length>2&&frame[0]==1&&(frame[1]|frame[2]<<8)==LocalBlacklistPackets.ListOpcode&&Selected(context) is {} owner
                    &&await ListAsync(store,owner,ct) is {Length:>3} rows)
                    frame=PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalBlacklistPackets.ListOpcode,packet.Sequence,rows);
                await context.SendAsync(frame,ct);
            }},token);
    }

    private sealed class EditHandler(ILocalSocialStore store,LocalPartyWorld? world):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalBlacklistResult result;
            bool note=packet.Opcode==LocalBlacklistPackets.NoteOpcode;
            if(note)
            {
                var (group,text)=LocalBlacklistPackets.ReadNote(packet.Body);
                result=Selected(context) is {} owner?await store.NoteBlockedAsync(owner,Text(group),Text(text),token):new("Unavailable");
            }
            else
            {
                var edit=LocalBlacklistPackets.ReadEdit(packet.Body);
                result=Selected(context) is not {} owner?new("Unavailable"):packet.Opcode==LocalBlacklistPackets.AddOpcode
                    ?await store.BlockAsync(owner,Text(edit.Name),Text(edit.Group),token):await store.UnblockAsync(owner,Text(edit.Name),Text(edit.Group),token);
            }
            var row=result.Row is {} found?Row(found):null;
            if(!note)
                await Send(1,packet.Opcode,row is null?LocalBlacklistPackets.Rejected():packet.Opcode==LocalBlacklistPackets.AddOpcode
                    ?LocalBlacklistPackets.Added(row):LocalBlacklistPackets.Removed(row.Group));
            if(!note&&result.Row is {} changed&&world is not null&&Selected(context) is {} viewer)
            {
                await world.RefreshFriendRosterAsync(viewer,store,token);
                if(await world.OnlineSocialActorAsync(changed.Account,token) is {} other)
                    await world.RefreshFriendRosterAsync(other,store,token);
            }
            if(row is null)
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(result.Status switch
                {
                    "Self"=>"不能把自己账号的角色加入黑名单。",
                    "Present"=>"对方已经在黑名单中。",
                    "Full"=>$"黑名单已满 {LocalBlockedAccount.Maximum} 人，请先移除不需要的记录。",
                    _=>packet.Opcode==LocalBlacklistPackets.AddOpcode?"没有找到这个角色或冒险团。":"黑名单中没有找到对应记录。"
                }));
            return new("LocalBlacklist"+result.Status);

            static string Text(byte[] bytes)=>Names.GetString(bytes).Trim();
            ValueTask Send(byte kind,ushort op,byte[] body)
                =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,op,packet.Sequence,body),token);
        }
    }
}
