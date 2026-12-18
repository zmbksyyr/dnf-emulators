using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    internal async ValueTask<bool> MegaphoneAsync(GameSession session,ushort slot,byte[] text,ushort sequence,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||!Usable(peer)||FindActor(peer.Actor)!=peer||_trades.ContainsKey(peer.Id)
                ||session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} actor} owner
                ||!LocalEntryRules.Owns(owner,session.Id)||actor.Id!=peer.Actor||actor.Name!=peer.Name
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
            if(!Usable(peer)||!LocalEntryRules.Owns(committed.Account,session.Id)||committed.Account.Selected?.Id!=actor.Id
                ||session.Snapshot.Get<LocalAccountSnapshot>() is not {} live||!after.Current(live))return true;
            var broadcast=LocalMegaphonePackets.Notice(actor.Id,peer.Channel,peer.Group,actor.Name,text,delivery.Team);
            var remaining=after.Items.SingleOrDefault(r=>r.InstanceId==item.InstanceId);
            var delta=remaining is null?LocalAssetsPackets.OrdinaryBagDelta(null,[],[slot])
                :LocalAssetsPackets.OrdinaryBagUpdate(null,[LocalAssetsModule.ItemView(remaining)]);
            await SendFramesAsync(peer,sequence,[(0,118,broadcast),(0,14,delta),(1,17,LocalMegaphonePackets.Accepted())],token);
            foreach(var target in _peers.Values.Where(p=>p!=peer&&Online(p)&&FindActor(p.Actor)==p
                &&!delivery.BlockedBy.Contains(p.Actor)).ToArray())
            {
                if(target.Session.Snapshot.Get<LocalAccountSnapshot>() is not {} account
                    ||!LocalEntryRules.Owns(account,target.Id)||!Online(target))continue;
                await SendFramesAsync(target,0,[(0,118,broadcast)],token);
            }
            return true;
        }
        finally{_gate.Release();}
    }
}
