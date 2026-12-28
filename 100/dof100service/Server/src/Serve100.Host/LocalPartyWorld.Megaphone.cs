using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    private static bool MegaphoneTown(GameSession session,int channelId)
        =>channelId is >0 and <=byte.MaxValue and not (LocalChannelCatalog.WeiyangId or LocalChannelCatalog.EvildomWarId or LocalChannelCatalog.ExileId or LocalChannelCatalog.BlackCrowId)
            &&session.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Town;

    private bool MegaphoneOnline(Peer peer,out ushort actor)
    {
        actor=0;
        var snapshot=peer.Session.Snapshot;
        if(!snapshot.Active||snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} selected} account
            ||!LocalEntryRules.Owns(account,peer.Id,peer.Session.Account))return false;
        actor=selected.Id;
        if(OrdinaryTown(peer.ChannelId))
            return Online(peer)&&FindActor(actor)==peer&&peer.Actor==actor&&peer.Name==selected.Name;
        return MegaphoneTown(peer.Session,peer.ChannelId);
    }

    /// <summary>把角色当前播放的表情发给同场景和同队的其他玩家。</summary>
    internal async ValueTask FaceAsync(GameSession session,byte[] body,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer))return;
            var party=PartyOfCore(peer);
            foreach(var target in _peers.Values.Where(p=>p!=peer&&(SameScene(peer,p)||party?.Members.Contains(p)==true)).ToArray())
                if(target.Current&&SessionCurrent(target))await SendFramesAsync(target,0,[(0,1523,body)],token);
        }
        finally{_gate.Release();}
    }

    internal async ValueTask<bool> MegaphoneAsync(GameSession session,byte mode,ushort slot,byte[] text,byte[] links,
        ushort sequence,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)
                ||!MegaphoneOnline(peer,out var sender)||OrdinaryTown(peer.ChannelId)&&!Usable(peer)||_trades.ContainsKey(peer.Id)
                ||session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} actor} owner
                ||actor.Id!=sender
                // A C35 position save may have advanced the actor revision. Use the
                // displayed UID only as a constraint on the executor's fresh read.
                ||session.Snapshot.Get<LocalAssetsSnapshot>() is not {} inventory||inventory.Owner!=owner.OwnerGuid
                ||inventory.Epoch!=owner.Epoch||inventory.CharacterId!=actor.Id
                ||inventory.Items.SingleOrDefault(r=>r.Location==0&&r.Slot==slot) is not {} item
                ||!LocalMegaphone.Matches(mode,item.Template.TemplateId))return false;
            // Validate the wire identity before any material can be spent.
            try{_=LocalMegaphonePackets.Notice(mode,actor.Id,peer.Channel,peer.Group,actor.Name,text,"本地冒险团",links);}
            catch(Exception ex) when(ex is ProtocolException or System.Text.EncoderFallbackException){return false;}
            int linkCount=links.Length==0?0:links[0];
            var items=ImmutableArray.CreateBuilder<LocalMegaphoneLink>(linkCount);
            for(int i=0;i<linkCount;i++)
            {
                var link=LocalMegaphonePackets.ReadLink(links,i);
                items.Add(new(link.Template,link.Quality,link.Reinforcement,link.Durability));
            }
            var result=await session.SubmitAsync(new LocalMegaphoneCommand(actor.Id,slot,item.InstanceId,sequence,mode,items.MoveToImmutable()),token);
            if(result.Outcome is not LocalAssetsOutcome {Apply:true,Assets:{} after,Megaphone:{} delivery} committed)
                return false;
            // A committed spend is never attempted again because a socket write failed.
            if(!MegaphoneOnline(peer,out var current)||current!=sender||!LocalEntryRules.Owns(committed.Account,session.Id,session.Account)||committed.Account.Selected?.Id!=actor.Id
                ||session.Snapshot.Get<LocalAccountSnapshot>() is not {} live||!after.Current(live))return true;
            var broadcast=LocalMegaphonePackets.Notice(mode,actor.Id,peer.Channel,peer.Group,actor.Name,text,delivery.Team,links);
            ushort notice=links.Length==0?(ushort)118:LocalMegaphonePackets.LinkedNotice;
            ushort ack=links.Length==0?LocalPartyWorldPackets.ChatOpcode:LocalMegaphonePackets.LinkedRequest;
            var remaining=after.Items.Where(r=>r.Location==0&&delivery.SpentSlots.Contains(r.Slot)).ToArray();
            var delta=LocalAssetsPackets.OrdinaryBagDelta(null,[..remaining.Select(row=>LocalAssetsModule.ItemView(row))],
                [..delivery.SpentSlots.Except(remaining.Select(row=>row.Slot))]);
            // Both N118 and N358 can decrement the sender's local stack. Follow with the committed count.
            await SendFramesAsync(peer,sequence,[(0,notice,broadcast),(0,14,delta),(1,ack,LocalMegaphonePackets.Accepted())],token);
            foreach(var target in _peers.Values)
            {
                if(target==peer||mode is LocalMegaphone.ChannelMode or LocalMegaphone.ExpeditionMode&&target.ChannelId!=peer.ChannelId
                    ||!MegaphoneOnline(target,out var recipient)||delivery.BlockedBy.Contains(recipient))continue;
                await SendFramesAsync(target,0,[(0,notice,broadcast)],token);
            }
            return true;
        }
        finally{_gate.Release();}
    }
}
