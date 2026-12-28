using Serve100.Game;
using Serve100.Protocol;
using Packets=Serve100.Protocol.LocalAccountFriendPackets;

namespace Serve100.Host;

public sealed partial class LocalFriendService : IFrameHandler
{
    private static byte[] Requests(LocalAccountFriendView view)=>Packets.RequestList(view.Rows
        .Where(r=>r.Contact.State!=LocalAccountFriendState.Friend)
        .OrderBy(r=>r.Contact.State)
        .Select(r=>(r.Contact.State==LocalAccountFriendState.Outgoing,r.Name,r.Contact.Message,checked((uint)r.Contact.Expires))).ToArray());

    private async ValueTask<byte[]> AccountRowsAsync(LocalAccountFriendView view,CancellationToken token)
    {
        var rows=view.Rows.Where(r=>r.Contact.State==LocalAccountFriendState.Friend).ToArray();
        var channels=await world.OnlineChannelsAsync(rows.Select(r=>r.Character.Id),token);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return Packets.FriendList(rows.Select(row=>
        {
            var c=row.Character;
            byte channel=channels.GetValueOrDefault(c.Id);
            uint seconds=channel==0&&row.OfflineSince>0?(uint)Math.Max(0,now-row.OfflineSince):0;
            return new Packets.Row(row.Name,c.Name,c.Level,c.Job,c.GrowType,channel,row.Contact.Memo,row.Contact.Group,seconds);
        }).ToArray());
    }

    // N1690 直接访问社交窗口。仅在打开窗口和修改分组时发送。
    public async ValueTask SendAccountListAsync(RouteContext context,ushort actor,CancellationToken token,ushort operation=0)
    {
        if(await store.ReadAccountFriendsAsync(actor,false,token) is not {} view)return;
        if(operation==Packets.Accept)await world.RefreshFriendRosterAsync(actor,store,token,book:view);
        if(operation is 0 or Packets.UpdateGroups)
            await Send(Packets.Groups,Packets.GroupList(view.Groups.Select(g=>(g.Icon,g.Name))));
        if(operation is 0 or Packets.Accept or Packets.Update)
            await Send(Packets.List,await AccountRowsAsync(view,token));
        if(operation is 0 or Packets.Add or Packets.Accept or Packets.RefuseCancel)
            await Send(Packets.Requests,Requests(view));
        ValueTask Send(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,0,body),token);
    }

    private async ValueTask AccountPresenceAsync(ushort actor,bool online,LocalAccountFriendView view,CancellationToken token)
    {
        if(online&&view.Rows.Length>0)
        {
            await world.SendToActorAsync(actor,0,Packets.List,await AccountRowsAsync(view,token),token);
            await world.SendToActorAsync(actor,0,Packets.Requests,Requests(view),token);
        }
        var peers=await world.OnlineChannelsAsync(view.Rows.Where(r=>r.Contact.State==LocalAccountFriendState.Friend)
            .Select(r=>r.Character.Id),token);
        foreach(ushort peer in peers.Keys)
            if(await store.ReadAccountFriendsAsync(peer,false,token) is {} other)
                await world.SendToActorAsync(peer,0,Packets.List,await AccountRowsAsync(other,token),token);
    }

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        ushort op=packet.Opcode;
        var request=Packets.Read(op,packet.Body);
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if(account is not {Selected:{} actor,Phase:LocalEntryPhase.TownReady}||!LocalEntryRules.Owns(account,context.Session.Id,context.Session.Account))
        {
            await Ack(context,op,packet.Sequence,LocalFriendPackets.Failure(3),token);
            return new("LocalAccountFriendUnavailable");
        }
        var edit=new LocalAccountFriendEdit(op,request.Name,request.Group,request.Memo,request.Message,request.Action,
            request.Groups?.Select(g=>new LocalFriendGroup(g.Icon,g.Name)).ToArray());
        var result=await store.EditAccountFriendsAsync(account,edit,token);
        if(result.Error!=0)
        {
            await Ack(context,op,packet.Sequence,LocalFriendPackets.Failure(result.Error),token);
            return new("LocalAccountFriendRejected",$"op={op}; error={result.Error}");
        }
        await Ack(context,op,packet.Sequence,Packets.Accepted(op,result.Name,request),token);
        if(op==Packets.Delete)
        {
            await world.RefreshFriendRosterAsync(actor.Id,store,token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,Packets.Deleted,0,Packets.Removed(result.Name)),token);
        }
        else await SendAccountListAsync(context,actor.Id,token,op);
        if(result.PeerAccount.Length>0&&await world.OnlineSocialActorAsync(result.PeerAccount,token) is {} peer)
        {
            if(op==Packets.Delete)
            {
                await world.RefreshFriendRosterAsync(peer,store,token);
                await world.SendToActorAsync(peer,0,Packets.Deleted,Packets.Removed(result.OwnerName),token);
            }
            else if(await store.ReadAccountFriendsAsync(peer,false,token) is {} view)
            {
                if(op==Packets.Accept)
                {
                    await world.RefreshFriendRosterAsync(peer,store,token,book:view);
                    await world.SendToActorAsync(peer,0,Packets.List,await AccountRowsAsync(view,token),token);
                }
                await world.SendToActorAsync(peer,0,Packets.Requests,Requests(view),token);
            }
        }
        return new("LocalAccountFriendChanged",$"op={op}; actor={actor.Id}");
    }
}
