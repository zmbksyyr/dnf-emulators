using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    private async Task RestoreTownPartyMembershipAsync(GameSession session)
    {
        if(session.PartyId==0)return;
        await RefreshPartyEndpointsAsync(session,includeHosts:false);
        var members=_parties.Members(session.PartyId);
        if(CurrentPlayer(session)){
            await SendToSessionAsync(session,0,9,NativePartyInfo(session,refresh:true),"appearance-party-restore9");
            session.LastUdpHostSlot=byte.MaxValue;
            await SendPartyHostAsync(session,members);
        }
    }
    private async Task HandlePlayerMenuAsync(Stream stream, GameSession session, byte[] body)
    {
        // Native46A19B0: target U16, kind U8=15, ten reserved zero bytes.
        // NOTI7 handler3090480 reads target U16/kind U8/context U32/party U16.
        // kind15 then calls469F420 ->4696BA0 to open the pending player menu.
        if (body.Length == 11 && body[2] == 1) { await HandleTradeInviteAsync(stream, session, body); return; }
        if (body.Length != 13 || session.Selected == null || session.Phase != "Town") return;
        if(body[2]==0){await HandlePartyInviteAsync(session,body);return;}
        if(body[2]==10){await HandleRaidInviteAsync(session,body);return;}
        if(body[2]!=15)return;
        for (int i = 3; i < body.Length; i++) if (body[i] != 0) return;
        ushort targetId = BitConverter.ToUInt16(body, 0);
        if (!_online.TryGetValue(targetId, out var target) || !CurrentPlayer(session) || !CurrentPlayer(target)) return;
        bool partyMember = SameActiveParty(session,target);
        if (!SharesTown(session,target) && !partyMember) return;
        // Party portrait queries are independent of world-scene visibility.
        if (session.Town == 38 && session.Area == 1 && !partyMember) return;
        if (target.PartyId >= ushort.MaxValue) return;
        // N2 appearance refresh can rebuild actors and drop their party pointer.
        // Rebind native membership before opening the existing teammate menu.
        if(partyMember)await RestoreTownPartyMembershipAsync(session);
        var reply = new List<byte>();
        Wire.PutU16(reply, targetId);
        reply.Add(15);
        Wire.PutU32(reply, 0);
        Wire.PutU16(reply, target.PartyId == 0 ? ushort.MaxValue : (ushort)target.PartyId);
        await SendAsync(stream, session, 0, 7, reply.ToArray(), $"player-menu7 target={targetId}");
    }
}
