#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Marriage
{
    // Proposals are consent prompts, not relationships. A response belongs to both exact sessions.
    private sealed record Invite(long Connection, LogicalSession.IdentityStamp Sender, LogicalSession.IdentityStamp Target,
        long Couple, byte Op, byte Type, byte Time, long Expires);
    private readonly ConditionalWeakTable<GameConnectionState, Invite> _pending = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long,byte> _ceremonies = new();
    // A persisted state=2 with no live timer must be confirmable again, not stuck in the waiting UI.
    private byte VisibleState(MarriageRelation pair) =>
        pair.State == 2 && !_ceremonies.ContainsKey(pair.Id) ? (byte)1 : pair.State;
    private const int HallArea = 6;
    private const int DelaySeconds = 300;
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    private static bool AtTown(GameConnectionState c, long id) =>
        c.Session.State == SessionState.CharacterSelected && c.Session.SelectedCharacterId == id &&
        c.Cn115KeyMaterial is { Length:334 } && c.QuestAdventure == null && !c.QuestDungeonMenu &&
        !c.StreamBroken && !c.Disconnected.IsCancellationRequested;

    private GameConnectionState? Peer(GameConnectionState c, long id) =>
        _town?.GetChannelPeers(c).FirstOrDefault(p => AtTown(p,id));

    private async Task<bool> EndRelationshipAsync(GameConnectionState c,long self,MarriageRelation relation,byte op,CancellationToken ct)
    {
        long other = PartnerOf(relation,self);
        if (!AtTown(c,self) || !_store.Delete(relation.Id)) return false;
        await ResetAsync(c,self);
        if (Peer(c,other) is { } peer) await ResetAsync(peer,other);
        return true;

        async Task ResetAsync(GameConnectionState conn,long id)
        {
            var stamp = conn.Session.ReadIdentity();
            if (stamp.Character != id) return;
            await SendAsync(conn,0,NotiWeddingDivorce,[op],ct);
            if (!conn.Session.Owns(stamp)) return;
            await SendAsync(conn,0,NotiWeddingInfo,Info(0,0,0,0,0),ct);
            if (!conn.Session.Owns(stamp)) return;
            await SendAsync(conn,0,NotiCoupleRoom,RoomInfo(0),ct);
            if (conn.Session.Owns(stamp)) await SendActorRefreshAsync(conn,id,ct);
        }
    }

    private async Task HandleProposalAsync(GameConnectionState c,long self,byte[] body,CancellationToken ct)
    {
        if (body.Length < 8) { await SendAsync(c,1,CmdProposal,RequestAck(-3,0,0,0,0),ct); return; }
        uint target = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1));
        byte op=body[5], type=body[6], time=body[7];
        var own = _store.FindByCharacter(self);
        Task Ack(int result) => SendAsync(c,1,CmdProposal,RequestAck(result,target,op,type,time),ct);
        if (op is 5 or 6 or 7)
        {
            if (own == null || (target != 0 && target != PartnerOf(own,self)) || (op == 5) == (own.State == 4))
            { await Ack(-3); return; }
            await Ack(await EndRelationshipAsync(c,self,own,op,ct) ? 0 : -3);
            return;
        }
        if (target == 0 || target == self || op is not (1 or 2) || type > 2 ||
            Peer(c,target) is not { } peer ||
            (op == 1 && (own != null || _store.FindByCharacter(target) != null)) ||
            (op == 2 && (own is not { State:1 or 2 } || _ceremonies.ContainsKey(own.Id) || PartnerOf(own,self) != target)))
        { await Ack(-2); return; }

        var invitation = new Invite(c.ConnectionId,c.Session.ReadIdentity(),peer.Session.ReadIdentity(),
            own?.Id ?? 0,op,type,time,Environment.TickCount64 + 60000);
        bool accepted;
        lock (_pending)
        {
            accepted = !_pending.TryGetValue(peer,out var old) || old.Expires <= Environment.TickCount64 ||
                !peer.Session.Owns(old.Target) || old.Connection == c.ConnectionId;
            if (accepted) _pending.AddOrUpdate(peer,invitation);
        }
        await Ack(accepted ? 0 : -2);
        if (!accepted || !peer.Session.Owns(invitation.Target) || !c.Session.Owns(invitation.Sender)) return;
        byte[] notice = ResponseResult(0,checked((uint)self),op,0,type,time)[..11];
        await SendAsync(peer,0,988,notice,ct);
    }

    private async Task HandleResponseAsync(GameConnectionState c,long self,byte[] body,CancellationToken ct)
    {
        if (body.Length < 9) { await SendAsync(c,1,CmdResponse,ResponseAck(-3,0,0,0,0,0),ct); return; }
        uint from=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1));
        byte op=body[5], response=body[8];
        var sender = Peer(c,from);
        Invite? invite;
        lock (_pending)
        {
            if (_pending.TryGetValue(c,out invite) && sender != null && invite.Connection == sender.ConnectionId &&
                invite.Expires > Environment.TickCount64 && op == invite.Op &&
                invite.Target.Character == self && invite.Sender.Character == from &&
                c.Session.Owns(invite.Target) && sender.Session.Owns(invite.Sender))
                _pending.Remove(c);
            else invite = null;
        }
        if (invite == null || sender == null)
        { await SendAsync(c,1,CmdResponse,ResponseAck(-2,from,op,response,0,0),ct); return; }
        MarriageRelation? pair = null;
        (long At,byte Type)? booking = null;
        if (response == 0)
        {
            if (op == 1)
                pair = _store.Engage(from,self,Clock.GetUtcNow().ToUnixTimeSeconds());
            else if (_store.FindByCharacter(self) is { State:1 or 2 } engaged && engaged.Id == invite.Couple &&
                     PartnerOf(engaged,self) == from && _ceremonies.TryAdd(engaged.Id,0))
            {
                try
                {
                    booking=_store.BeginCeremony(engaged,invite.Type,Clock.GetUtcNow().ToUnixTimeSeconds(),DelaySeconds);
                    if (booking.HasValue) pair=engaged with { State=2 };
                }
                finally { if (!booking.HasValue) _ceremonies.TryRemove(engaged.Id,out _); }
            }
        }
        int result = response == 0 && pair == null ? -2 : 0;
        try
        {
            await SendAsync(c,1,CmdResponse,ResponseAck(result,from,op,response,invite.Type,invite.Time),ct);
            if (!sender.Session.Owns(invite.Sender) || !c.Session.Owns(invite.Target)) return;
            await SendAsync(sender,0,NotiResponse,ResponseResult(result,(uint)self,op,response,invite.Type,invite.Time),ct);
            if (pair == null) return;
            await PublishStateAsync(c,self,pair,false,ct);
            await PublishStateAsync(sender,from,pair,false,ct);
            if (op == 1) return;
            var first = _store.FindCharacter(from);
            var second = _store.FindCharacter(self);
            if (first == null || second == null) return;
            var (when,tier)=booking!.Value;
            var schedule = BuildCeremony(checked((int)pair.Id),HallArea,when,c.Cn115ChannelNo,tier,first,second);
            await SendAsync(c,0,995,schedule,ct);
            await SendAsync(sender,0,995,schedule,ct);
            if (!sender.Session.Owns(invite.Sender) || !c.Session.Owns(invite.Target) ||
                !AtTown(sender,from) || !AtTown(c,self)) return;
            await TravelAsync(c,second,39,HallArea,323,332,ct);
            await TravelAsync(sender,first,39,HallArea,323,332,ct);
            _ = FinishCeremonyAsync(sender,c,first,second,invite,pair,when);
            pair = null; // scheduler now owns cleanup
        }
        finally
        {
            if (pair is { State:2 })
            {
                try { _store.UpdateState(pair.Id,2,1,0); }
                finally { _ceremonies.TryRemove(pair.Id,out _); }
            }
        }
    }

    private async Task FinishCeremonyAsync(GameConnectionState a,GameConnectionState b,CharacterRecord first,
        CharacterRecord second,Invite invite,MarriageRelation pair,long when)
    {
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(a.Disconnected,b.Disconnected);
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(0,when-Clock.GetUtcNow().ToUnixTimeSeconds())),Clock,stop.Token);
            if (!InHall(a,invite.Sender) || !InHall(b,invite.Target) || a.Cn115ServerNo != b.Cn115ServerNo ||
                a.Cn115ChannelNo != b.Cn115ChannelNo || !_store.UpdateState(pair.Id,2,4,when)) return;
            var married = pair with { State=4, MarriedAt=when };
            byte[] begin = new byte[68];
            BinaryPrimitives.WriteUInt32LittleEndian(begin,ContextOf(pair));
            BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(4),HallArea);
            WriteName(begin,8,first);
            WriteName(begin,38,second);
            await Task.WhenAll(Notify(a,invite.Sender), Notify(b,invite.Target));

            async Task Notify(GameConnectionState conn,LogicalSession.IdentityStamp owner)
            {
                if (!conn.Session.Owns(owner)) return;
                await PublishStateAsync(conn,owner.Character!.Value,married,false,stop.Token);
                if (conn.Session.Owns(owner)) await SendAsync(conn,0,998,begin,stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _log.Write(ProtocolLogLevel.Warn,"WEDDING",$"Ceremony interrupted: {ex.GetType().Name}",0); }
        finally
        {
            try
            {
                _store.UpdateState(pair.Id,2,1,0);
                _ceremonies.TryRemove(pair.Id,out _);
                if (_store.FindByContext(ContextOf(pair)) is { State:1 or 2 })
                {
                    foreach (var (conn,owner) in new[] { (a,invite.Sender), (b,invite.Target) })
                        if (conn.Session.Owns(owner) && AtTown(conn,owner.Character!.Value))
                            await PublishStateAsync(conn,owner.Character.Value,pair with { State=1 },false,conn.Disconnected);
                }
            }
            catch (Exception ex)
            {
                _ceremonies.TryRemove(pair.Id,out _);
                _log.Write(ProtocolLogLevel.Warn,"WEDDING",$"Ceremony refresh: {ex.GetType().Name}",0);
            }
        }
    }

    private static bool InHall(GameConnectionState c,LogicalSession.IdentityStamp owner) =>
        c.Session.Owns(owner) && AtTown(c,owner.Character!.Value) && c.QuestTownId == 39 && c.QuestTownArea == HallArea;

    private async Task TravelAsync(GameConnectionState connection, CharacterRecord character, uint town,
        uint destination, ushort x, ushort y, CancellationToken ct)
    {
        var owner = connection.Session.ReadIdentity();
        if (owner.Character!=character.Id || !AtTown(connection,character.Id)) return;
        byte[] area = Convert.FromHexString("000026000000000000008d06de000503ed91e0433f0000000000000000000000");
        byte[] users = Convert.FromHexString("2600000000000000010000008d06de00050300ad2db3bb35");
        BinaryPrimitives.WriteUInt16LittleEndian(area, (ushort)character.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(10), (ushort)character.Id);
        BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(2), town);
        BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(6), destination);
        BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(10), x);
        BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(12), y);
        area[14] = character.TownState;
        BinaryPrimitives.WriteUInt32LittleEndian(users, town);
        BinaryPrimitives.WriteUInt32LittleEndian(users.AsSpan(4), destination);
        BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(12), x);
        BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(14), y);
        users[16] = character.TownState;
        connection.QuestTownId = town;
        connection.QuestTownArea = destination;

        connection.QuestTownX = x;
        connection.QuestTownY = y;
        await SendAsync(connection,0,23,area,ct);
        if (connection.Session.Owns(owner)) await SendAsync(connection,0,24,users,ct);
    }
    private static void WriteName(byte[] buffer, int offset, CharacterRecord? character)
    {
        if (character == null)
        {
            return;
        }
        byte[] name = character.NameBytes ?? Encoding.GetEncoding(936).GetBytes(character.Name ?? string.Empty);
        int count = Math.Min(29, Math.Min(30, name.Length));
        Array.Copy(name, 0, buffer, offset, count);
    }

    internal static byte[] BuildCeremony(int context, int hallArea, long startAt, int channel, int weddingType, CharacterRecord? first, CharacterRecord? second, int remaining = 10)
    {
        byte[] body = new byte[79];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0), (uint)context);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), (uint)hallArea);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), (uint)Math.Max(0, startAt));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12), (uint)channel);
        body[16] = (byte)weddingType;
        WriteName(body, 17, first);
        WriteName(body, 47, second);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(77), (ushort)Math.Clamp(remaining, 0, 65535));
        return body;
    }

}
