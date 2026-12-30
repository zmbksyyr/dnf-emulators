using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Threading;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>One owner per selected session. This is not a town entity directory or a public purchase service.</summary>
public sealed class Cn115ExpertShopLifecycle(Cn115ExpertShopStore store,IProtocolLog log)
{
    internal sealed class ConnectionState
    {
        internal readonly object Gate=new();
        internal long? Account,Character;internal long Epoch;internal string? Owner;
        internal readonly Dictionary<ushort,VisibleEntity> Visible=new();
        internal TownEntity? Entity;
    }
    internal sealed record TownEntity(byte[] Body,Selection Owner);
    internal sealed record Selection(long Account,long Character,long Epoch,string Owner,string? SessionToken);
    internal sealed record VisibleEntity(WeakReference<GameConnectionState> Target,Selection Observer,Selection Owner,
        byte Server,byte Channel,uint Town,uint Area);
    private readonly ConditionalWeakTable<GameConnectionState,ConnectionState> connections=new();
    public Func<long> Clock {get;init;}=static()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    internal Cn115ExpertShopStore Store=>store;
    internal ConnectionState State(GameConnectionState c)=>connections.GetValue(c,connection=>
    {
        var state=new ConnectionState();connection.Disconnected.Register(()=>ResetState(state));return state;
    });
    internal string Select(ConnectionState state,long account,long character,long epoch)
    {
        if(state.Account!=account||state.Character!=character||state.Epoch!=epoch)
        {
            if(state.Owner!=null)store.CloseOwner(state.Owner,Clock());
            string owner=Guid.NewGuid().ToString("N");
            store.BindSelection(account,character,owner,Clock());
            state.Account=account;state.Character=character;state.Epoch=epoch;
            state.Owner=owner;state.Visible.Clear();state.Entity=null;
        }
        return state.Owner!;
    }
    /// <summary>Call immediately after authenticated character selection. A later reconnect invalidates old owners.</summary>
    public void Selected(GameConnectionState connection)
    {
        if(connection.Disconnected.IsCancellationRequested||connection.Session.State!=Sessions.SessionState.CharacterSelected
            ||connection.Session.AccountId is not long a||connection.Session.SelectedCharacterId is not long c)return;
        var selection=Cn115TitleSync.CaptureSelection(connection);var state=State(connection);
        lock(state.Gate)
        {
            if(selection.Cancellation.IsCancellationRequested||connection.Disconnected.IsCancellationRequested
                ||connection.Session.AccountId!=a||connection.Session.SelectedCharacterId!=c)return;
            Select(state,a,c,selection.Epoch);
        }
    }
    public ExpertShopStateCn115? Snapshot(GameConnectionState connection)
    {
        if(!connections.TryGetValue(connection,out var state))return null;
        var selection=Cn115TitleSync.CaptureSelection(connection);lock(state.Gate)
        {
            if(state.Owner==null||state.Account is not long a||state.Character is not long c
                ||connection.Disconnected.IsCancellationRequested||connection.Session.AccountId!=a
                ||connection.Session.SelectedCharacterId!=c||state.Epoch!=selection.Epoch
                ||selection.Cancellation.IsCancellationRequested)return null;
            return store.Snapshot(a,c,state.Owner);
        }
    }

    internal Selection? CurrentOwner(GameConnectionState connection)
    {
        if(!connections.TryGetValue(connection,out var state))return null;
        var selection=Cn115TitleSync.CaptureSelection(connection);lock(state.Gate)
        {
            if(state.Owner==null||state.Account is not long a||state.Character is not long c
                ||connection.Disconnected.IsCancellationRequested||connection.Session.State!=Sessions.SessionState.CharacterSelected
                ||connection.Session.AccountId!=a||connection.Session.SelectedCharacterId!=c||state.Epoch!=selection.Epoch
                ||selection.Cancellation.IsCancellationRequested||!store.OwnsSelection(a,c,state.Owner))return null;
            return new(a,c,state.Epoch,state.Owner,connection.Session.Token);
        }
    }

    internal static bool InTown(GameConnectionState c)=>c.QuestAdventure==null&&!c.QuestDungeonMenu&&(!c.SceneEntrySent||c.TutorialReturnSent);

    /// <summary>Call only after the observer successfully receives this exact N2 mode0 entity.
    /// No query packet, character ID guess or database shop row can create visibility.</summary>
    public bool TownEntityDelivered(GameConnectionState observer,GameConnectionState target,
        CharacterRecord targetCharacter,ReadOnlyMemory<byte> mode0)
    {
        var viewer=CurrentOwner(observer);var owner=CurrentOwner(target);
        if(viewer==null||owner==null||owner.Account!=targetCharacter.AccountId||owner.Character!=targetCharacter.Id
            ||!InTown(observer)||!InTown(target)||observer.Cn115KeyMaterial is not {Length:334}
            ||target.Cn115KeyMaterial is not {Length:334})return false;
        var body=TownSlayerEntityCn115.Parse(mode0.ToArray());
        uint town=target.QuestTownId??targetCharacter.TownId;
        uint area=target.QuestTownId.HasValue?target.QuestTownArea:targetCharacter.AreaId;
        if(body.Key==0||body.Server!=target.Cn115ServerNo||body.Channel!=target.Cn115ChannelNo
            ||observer.Cn115ServerNo!=body.Server||observer.Cn115ChannelNo!=body.Channel
            ||!body.Name.SequenceEqual(targetCharacter.NameBytes)||body.Appearance[0]!=targetCharacter.Job
            ||body.Appearance[2]!=targetCharacter.Level)return false;
        if(CurrentOwner(observer)!=viewer||CurrentOwner(target)!=owner)return false;
        var state=State(observer);lock(state.Gate)
        {
            if(state.Account!=viewer.Account||state.Character!=viewer.Character||state.Epoch!=viewer.Epoch||state.Owner!=viewer.Owner)return false;
            state.Visible[body.Key]=new(new(target),viewer,owner,body.Server,body.Channel,town,area);return true;
        }
    }

    /// <summary>Publish an already delivered self mode0 to current peers in the same town.
    /// Each peer binding is established only after its guarded N2 delivery succeeds.</summary>
    public async Task TownEntityReadyAsync(GameConnectionState connection,CharacterRecord character,
        byte[] mode0,ICharacterStore characters,CancellationToken ct)
    {
        var owner=CurrentOwner(connection);
        if(owner==null||!TownEntityDelivered(connection,connection,character,mode0))return;
        var own=new TownEntity((byte[])mode0.Clone(),owner);var state=State(connection);
        lock(state.Gate)
        {
            if(state.Owner!=owner.Owner||state.Epoch!=owner.Epoch)return;
            state.Entity=own;
        }
        foreach(var pair in connections)
        {
            var peer=pair.Key;if(ReferenceEquals(peer,connection))continue;
            TownEntity? other;lock(pair.Value.Gate)other=pair.Value.Entity;
            if(other==null)continue;
            await Deliver(peer,connection,own).ConfigureAwait(false);
            await Deliver(connection,peer,other).ConfigureAwait(false);
        }
        async Task Deliver(GameConnectionState observer,GameConnectionState target,TownEntity entity)
        {
            var viewer=CurrentOwner(observer);var provider=CurrentOwner(target);
            if(viewer==null||provider!=entity.Owner||observer.Cn115KeyMaterial is not {Length:334} keys)return;
            var recipientSelection=Cn115TitleSync.CaptureSelection(observer);
            var targetSelection=Cn115TitleSync.CaptureSelection(target);
            using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct,observer.Disconnected,target.Disconnected,
                recipientSelection.Cancellation,targetSelection.Cancellation);
            bool Current()
            {
                if(lifetime.IsCancellationRequested||CurrentOwner(observer)!=viewer||CurrentOwner(target)!=provider
                    ||!ReferenceEquals(observer.Cn115KeyMaterial,keys)||!InTown(observer)||!InTown(target)
                    ||observer.Cn115ServerNo!=target.Cn115ServerNo||observer.Cn115ChannelNo!=target.Cn115ChannelNo)return false;
                var a=characters.Find(viewer.Account,viewer.Character);var b=characters.Find(provider.Account,provider.Character);
                return a!=null&&b!=null&&(observer.QuestTownId??a.TownId)==(target.QuestTownId??b.TownId)
                    &&(observer.QuestTownId.HasValue?observer.QuestTownArea:a.AreaId)==(target.QuestTownId.HasValue?target.QuestTownArea:b.AreaId);
            }
            if(!Current())return;
            byte[] packet=Cn115PacketCipher.BuildOp2(keys,entity.Body,compressed:true);
            try
            {
                bool sent;
                if(observer.Sink is IGuardedPacketSink guarded)
                    sent=await guarded.SendGuardedAsync(packet,"CN115 selected peer town mode0",Current,lifetime.Token).ConfigureAwait(false);
                else
                {
                    if(!Current())return;
                    await observer.Sink.SendAsync(packet,"CN115 selected peer town mode0",lifetime.Token).ConfigureAwait(false);sent=true;
                }
                if(sent&&Current()&&characters.Find(provider.Account,provider.Character) is { } current
                    &&TownEntityDelivered(observer,target,current,entity.Body))
                    log.Write(ProtocolLogLevel.Info,"EXPERT-VISIBILITY",$"delivered observer={viewer.Character} provider={provider.Character}",observer.ConnectionId);
            }
            catch(OperationCanceledException)when(!ct.IsCancellationRequested){}
        }
    }

    internal sealed record ServiceBinding(ExpertShopStateCn115 Shop,Selection Viewer,Selection Provider,GameConnectionState Target);
    internal ExpertShopStateCn115? Query(GameConnectionState observer,ushort entity,ICharacterStore characters)
        => QueryService(observer,entity,characters)?.Shop;
    internal ServiceBinding? QueryService(GameConnectionState observer,ushort entity,ICharacterStore characters)
    {
        var viewer=CurrentOwner(observer);if(viewer==null||!InTown(observer))return null;
        VisibleEntity? visible;var state=State(observer);lock(state.Gate)state.Visible.TryGetValue(entity,out visible);
        if(visible==null||visible.Observer!=viewer||!visible.Target.TryGetTarget(out var target)
            ||CurrentOwner(target)!=visible.Owner||!InTown(target)||target.Cn115KeyMaterial is not {Length:334}
            ||observer.Cn115ServerNo!=visible.Server||target.Cn115ServerNo!=visible.Server
            ||observer.Cn115ChannelNo!=visible.Channel||target.Cn115ChannelNo!=visible.Channel)return null;
        var buyer=characters.Find(viewer.Account,viewer.Character);var seller=characters.Find(visible.Owner.Account,visible.Owner.Character);
        if(buyer==null||seller==null)return null;
        uint buyerTown=observer.QuestTownId??buyer.TownId,buyerArea=observer.QuestTownId.HasValue?observer.QuestTownArea:buyer.AreaId;
        uint sellerTown=target.QuestTownId??seller.TownId,sellerArea=target.QuestTownId.HasValue?target.QuestTownArea:seller.AreaId;
        if(buyerTown!=visible.Town||sellerTown!=visible.Town||buyerArea!=visible.Area||sellerArea!=visible.Area)return null;
        var shop=store.Available(visible.Owner.Account,visible.Owner.Character,visible.Owner.Owner);
        return shop==null?null:new(shop,viewer,visible.Owner,target);
    }
    public void Reset(GameConnectionState connection)
    {
        if(connections.TryGetValue(connection,out var state))ResetState(state);
    }
    private void ResetState(ConnectionState state)
    {
        lock(state.Gate)
        {
            try{if(state.Owner!=null)store.CloseOwner(state.Owner,Clock());}
            catch(Exception ex){log.Write(ProtocolLogLevel.Warn,"EXPERT-SHOP","Lifecycle close failed: "+ex.Message,0L);}
            state.Account=null;state.Character=null;state.Owner=null;state.Visible.Clear();state.Entity=null;
        }
    }
}
