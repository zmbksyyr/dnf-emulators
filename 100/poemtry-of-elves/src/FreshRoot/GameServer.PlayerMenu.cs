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
    // Recheck on C8. The target can leave the scene after the C10 menu opens.
    private bool TryPlayerMenuTarget(GameSession viewer, ushort id, out GameSession target)
    {
        if (!_online.TryGetValue(id, out target) || viewer == target || viewer.Phase != "Town" ||
            !CurrentPlayer(viewer) || !CurrentPlayer(target) || target.Selected?.Id != id) return false;
        return SharesTown(viewer, target) || SameActiveParty(viewer, target);
    }

    private async Task HandlePlayerInspectionAsync(Stream stream, GameSession viewer, byte[] body)
    {
        // GET_USERINFO on a town portrait is U16 actor + U8 3. A roster N2/2
        // cannot satisfy the pending inspection window and replays login events.
        ushort id = body.Length >= 2 ? BitConverter.ToUInt16(body, 0) : (ushort)0;
        int mode = body.Length >= 3 ? body[2] : -1;
        GameSession target=null;
        if (body.Length==3 && mode==3 && !TryPlayerMenuTarget(viewer,id,out target))
            target=await VisibleRobotAsync(viewer,id);
        if (target==null ||
            target.Selected is not { } row || row.Id != id)
        {
            await SendAsync(stream, viewer, 1, 8, Packets.Fail(20),
                $"player-inspect-rejected target={id} mode={mode} length={body.Length}");
            return;
        }

        // Use one immutable character snapshot even if the other player changes
        // gear or returns to character selection during serialization.
        var snapshot = new GameSession { Selected = row, GamePort = target.GamePort, PremiumDeadlines = target.PremiumDeadlines };
        byte[] profile = CharacterDetailsFor(snapshot, logTown: false, inspection: true);
        if (profile.Length == 0)
        {
            await SendAsync(stream, viewer, 1, 8, Packets.Fail(20), $"player-inspect-layout target={id}");
            return;
        }
        // N2/3 resolves an existing actor by group, channel and ID. A party
        // portrait can still be visible after the viewer changes areas.
        if (!viewer.KnownTownActors.ContainsKey(id))
            await SendAsync(stream, viewer, 0, 2, UserInfo637For(snapshot, 2, peer: true), $"player-inspect-summary target={id}");
        await SendAsync(stream, viewer, 0, 2, profile, $"player-inspect viewer={viewer.Selected?.Id} target={id} mode={mode}");
    }

    private async Task HandlePlayerMenuAsync(Stream stream, GameSession session, byte[] body)
    {
        // Native46A19B0: target U16, kind U8=15, ten reserved zero bytes.
        // NOTI7 handler3090480 reads target U16/kind U8/context U32/party U16.
        // kind15 then calls469F420 ->4696BA0 to open the pending player menu.
        if (body.Length == 11 && body[2] == 1) { await HandleTradeInviteAsync(stream, session, body); return; }
        if (body.Length != 13 || session.Selected == null || session.Phase != "Town") return;
        if(body[2]==0)
        {
            if (IsPartyInvitePayload(body) && await VisibleRobotAsync(session,BitConverter.ToUInt16(body),invite:true)!=null) return;
            await HandlePartyInviteAsync(session,body);
            return;
        }
        if(body[2]==10){await HandleRaidInviteAsync(session,body);return;}
        if(body[2]!=15)return;
        for (int i = 3; i < body.Length; i++) if (body[i] != 0) return;
        ushort targetId = BitConverter.ToUInt16(body, 0);
        if (!TryPlayerMenuTarget(session, targetId, out var target))
        {
            target=await VisibleRobotAsync(session,targetId);
            if(target==null) return;
        }
        bool partyMember = SameActiveParty(session,target);
        if (target.PartyId >= ushort.MaxValue) return;
        // N2 appearance refresh can rebuild actors and drop their party pointer.
        // Rebind native membership before opening the existing teammate menu.
        if(partyMember)await RestoreTownPartyMembershipAsync(session);
        uint context=0;
        if(IsModernRaidChannel(session) && !partyMember && CurrentPlayer(target) && SharesTown(session,target) &&
           !BlockedPair(session,target) && session.Account!=target.Account)
        {
            // Project the recruiting raid before opening the native menu.
            // An invitation or application still requires the normal C11 reply.
            if(session.Anton==null && session.PartyId==0 &&
               target.Anton is {RaidType:2 or 3 or 6 or 7,State:AntonState.Recruiting,InviteMode:0} raid &&
               raid.CharacterId==target.Selected.Id && !RaidGuideMode(target))
            {
                var seats=DisplayRoster(target);
                await SendToSessionAsync(session,0,578,AntonPackets.Modify(raid,target.Selected,0,seats),"raid-menu-roster578");
                session.ViewedRaid=raid;
                context=raid.Id;
            }
            else if(session.Anton is {RaidType:2 or 3 or 6 or 7,State:AntonState.Recruiting,InviteMode:0} own &&
                    own.CharacterId==session.Selected.Id && !RaidGuideMode(session) &&
                    target.Anton==null && target.PartyId==0)
            {
                await BindRaidRosterAsync(session,DisplayRoster(session));
                context=uint.MaxValue;
            }
        }
        var reply = new List<byte>();
        Wire.PutU16(reply, targetId);
        reply.Add(15);
        Wire.PutU32(reply, context);
        Wire.PutU16(reply, target.PartyId == 0 ? ushort.MaxValue : (ushort)target.PartyId);
        await SendAsync(stream, session, 0, 7, reply.ToArray(), $"player-menu7 target={targetId}");
    }
}
