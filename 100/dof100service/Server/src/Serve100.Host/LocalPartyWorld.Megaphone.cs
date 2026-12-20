using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    private readonly Dictionary<Guid,Peer> _megaphonePeers=new();
    private static bool MegaphoneTown(GameSession session,int channelId)
        =>channelId is >0 and <=byte.MaxValue and not (LocalChannelCatalog.WeiyangId or LocalChannelCatalog.EvildomWarId)
            &&session.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Town;

    private bool MegaphoneOnline(Peer peer,out ushort actor)
    {
        actor=0;
        var snapshot=peer.Session.Snapshot;
        if(!snapshot.Active||snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} selected} account
            ||!LocalEntryRules.Owns(account,peer.Id,peer.Session.Account))return false;
        actor=selected.Id;
        if(peer.ChannelId==TownChannelId)
            return Online(peer)&&FindActor(actor)==peer&&peer.Actor==actor&&peer.Name==selected.Name;
        return MegaphoneTown(peer.Session,peer.ChannelId);
    }

    internal async ValueTask<bool> MegaphoneAsync(GameSession session,ushort slot,byte[] text,ushort sequence,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if((!_peers.TryGetValue(session.Id,out var peer)&&!_megaphonePeers.TryGetValue(session.Id,out peer))
                ||!MegaphoneOnline(peer,out var sender)||peer.ChannelId==TownChannelId&&!Usable(peer)||_trades.ContainsKey(peer.Id)
                ||session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} actor} owner
                ||actor.Id!=sender
                // A C35 position save may have advanced the actor revision. Use the
                // displayed UID only as a constraint on the executor's fresh read.
                ||session.Snapshot.Get<LocalAssetsSnapshot>() is not {} inventory||inventory.Owner!=owner.OwnerGuid
                ||inventory.Epoch!=owner.Epoch||inventory.CharacterId!=actor.Id
                ||inventory.Items.SingleOrDefault(r=>r.Location==0&&r.Slot==slot) is not {} item
                ||item.Template.TemplateId!=LocalMegaphone.ServerItem)return false;
            // Validate the wire identity before any material can be spent.
            try{_=LocalMegaphonePackets.Notice(actor.Id,peer.Channel,peer.Group,actor.Name,text,"本地冒险团");}
            catch(Exception ex) when(ex is ProtocolException or System.Text.EncoderFallbackException){return false;}
            var result=await session.SubmitAsync(new LocalMegaphoneCommand(actor.Id,slot,item.InstanceId,sequence),token);
            if(result.Outcome is not LocalAssetsOutcome {Apply:true,Assets:{} after,Megaphone:{} delivery} committed)
                return false;
            // A committed spend is never attempted again because a socket write failed.
            if(!MegaphoneOnline(peer,out var current)||current!=sender||!LocalEntryRules.Owns(committed.Account,session.Id,session.Account)||committed.Account.Selected?.Id!=actor.Id
                ||session.Snapshot.Get<LocalAccountSnapshot>() is not {} live||!after.Current(live))return true;
            var broadcast=LocalMegaphonePackets.Notice(actor.Id,peer.Channel,peer.Group,actor.Name,text,delivery.Team);
            var remaining=after.Items.SingleOrDefault(r=>r.InstanceId==item.InstanceId);
            var delta=remaining is null?LocalAssetsPackets.OrdinaryBagDelta(null,[],[slot])
                :LocalAssetsPackets.OrdinaryBagUpdate(null,[LocalAssetsModule.ItemView(remaining)]);
            await SendFramesAsync(peer,sequence,[(0,118,broadcast),(0,14,delta),(1,17,LocalMegaphonePackets.Accepted())],token);
            foreach(var target in _peers.Values.Concat(_megaphonePeers.Values))
            {
                if(target==peer||!MegaphoneOnline(target,out var recipient)||delivery.BlockedBy.Contains(recipient))continue;
                await SendFramesAsync(target,0,[(0,118,broadcast)],token);
            }
            return true;
        }
        finally{_gate.Release();}
    }
}
