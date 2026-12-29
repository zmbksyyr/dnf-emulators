#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Marriage
{
    private const uint CapsuleItem = 10002910;
    private static byte[] CapsuleBody(SqliteMarriageStore.Capsule state, bool gift = false)
    {
        byte[] body = new byte[7];
        BinaryPrimitives.WriteUInt32LittleEndian(body,(uint)state.Gauge);
        body[4]=(byte)state.Owned;
        body[5]=(byte)Math.Min(255,state.Pending);
        if (gift) body[6]=1;
        return body;
    }

    private async Task CapsuleAsync(GameConnectionState c,long self,ushort op,CancellationToken ct)
    {
        if (Married(self) is not { } pair) { await SendAsync(c,1,op,AckResult(-2),ct); return; }
        int result;
        if (op is 1046 or 1047)
            result = _store.TransferCapsule(pair.Id,self,op==1046);
        else
        {
            if (_store.ReadCapsule(pair.Id,self).Pending<=0) result=-4;
            else if (_store.FindCharacter(self) is not { } hero ||
                _inventory.PlanStackableReward(hero,CapsuleItem,1) is not { } plan) result=-6;
            else
            {
                var res = new SqliteCashShopStore(_database).Purchase(hero.AccountId,self,
                    "WC"+Guid.NewGuid().ToString("N"),CapsuleItem,0,plan.NewItems,0L,plan.Updates,
                    commitCondition:(db,tx)=>SqliteMarriageStore.ClaimCapsule(db,tx,pair.Id,self,DayKey()));
                result=res.Status==CashShopStatus.Applied ? 0 : -7;
            }
        }
        if (result!=0) { await SendAsync(c,1,op,AckResult(result),ct); return; }
        byte[] state = CapsuleBody(_store.ReadCapsule(pair.Id,self));
        byte[] ack = op==1046 ? [..AckResult(0),..state[..5]] : [..AckResult(0),state[op==1047?4:5]];
        await SendAsync(c,1,op,ack,ct);
        await SendAsync(c,0,1006,state,ct);
        if (op==1048) await RefreshBagsAsync(c,self,ct);
        long other=PartnerOf(pair,self);
        if (op==1047 && Peer(c,other) is { } partner && Married(other)?.Id==pair.Id)
            await SendAsync(partner,0,1006,CapsuleBody(_store.ReadCapsule(pair.Id,other),true),ct);
    }

    // Resolve and double-check the live destination. Never accept a town or coordinates from the request.
    private sealed record Visit(long Couple,long Connection,LogicalSession.IdentityStamp Self, LogicalSession.IdentityStamp Partner,
        byte Channel,uint Town,uint Area,ushort X,ushort Y);
    private sealed record Quote(Visit Destination,long Expires);
    private readonly ConditionalWeakTable<GameConnectionState,Quote> _visits=new();
    public Func<GameConnectionState,CharacterRecord,uint,uint,bool>? CanVisit { get; set; }
    private Visit? ResolveVisit(GameConnectionState c,long self)
    {
        if (Married(self) is not { } pair || _store.FindCharacter(self) is not { } hero ||
            Peer(c,PartnerOf(pair,self)) is not { QuestTownId: uint town } peer ||
            town is 0 or 8 or 39 or 101 || _town?.IsPublicTownArea?.Invoke(town,peer.QuestTownArea)!=true ||
            CanVisit?.Invoke(c,hero,town,peer.QuestTownArea)!=true)
            return null;
        return new Visit(pair.Id,peer.ConnectionId,c.Session.ReadIdentity(),peer.Session.ReadIdentity(),
            c.Cn115ChannelNo,town,peer.QuestTownArea,peer.QuestTownX,peer.QuestTownY);
    }

    private async Task VisitAsync(GameConnectionState c,long self,ushort op,CancellationToken ct)
    {
        Visit? dest=ResolveVisit(c,self);
        if (op==1037)
        {
            _visits.Remove(c);
            byte[] body=PartnerCheckAck(dest==null?-1:0);
            if (dest!=null)
            {
                _visits.AddOrUpdate(c,new Quote(dest,Environment.TickCount64+120000));
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(5),dest.Channel);
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7),checked((uint)dest.Partner.Character!.Value));
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(11),dest.Town);
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(15),dest.Area);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(19),dest.X);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(21),dest.Y);
            }
            await SendAsync(c,1,op,body,ct);
            return;
        }
        if (!_visits.Remove(c,out var quote) || quote.Expires<=Environment.TickCount64 ||
            dest==null || dest!=quote.Destination || _store.FindCharacter(self) is not { } hero)
        { await SendAsync(c,1,op,[0],ct); return; }
        await SendAsync(c,1,op,[1],ct);
        if (!c.Session.Owns(dest.Self) || !AtTown(c,self) || ResolveVisit(c,self)!=dest) return;
        await TravelAsync(c,hero,dest.Town,dest.Area,dest.X,dest.Y,ct);
    }

    public long? PrivateGroup(GameConnectionState c,uint town)
    {
        if (c.Session.SelectedCharacterId is not long id || _store.FindByCharacter(id) is not { } pair) return null;
        return (town,pair.State) is (101,4) or (39,2 or 4) ? pair.Id : null;
    }
}

public sealed partial class Cn115QuestAdventure
{
    public bool AllowsPartnerVisit(GameConnectionState c, CharacterRecord hero,uint town,uint area)
    {
        if (c.QuestAdventure!=null || c.QuestDungeonMenu || c.PendingReturnTownCharacterId!=null ||
            c.SceneEntrySent && !c.TutorialReturnSent || _towns==null || _towns.DisablesSavePoint(town) ||
            ChannelOwnsTown(town) || !ChannelAllowsTown(c,town) || Training?.Catalog.Town==town ||
            Oculus?.CanEnterWaitingRoom(c,town,area)==false || Legions?.CanEnterWaitingRoom(c,town,area)==false ||
            Conquest115?.CanEnterWaitingRoom(c,town,area)==false || Odyssey?.Catalog.CanEnterTown(hero,town,area)==false ||
            SpecialChannelTown?.AllowsArrival(c,hero,town)==false) return false;
        var completed = _characters.CompletedQuests(hero.AccountId,hero.Id)
            .Where(q=>q<=ushort.MaxValue).Select(q=>(ushort)q).ToHashSet();
        return _towns.CanEnter(town,area,hero,completed);
    }
}
