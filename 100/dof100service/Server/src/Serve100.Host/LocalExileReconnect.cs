using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>One server, 300s. Only solo/guide runs can be recovered without reclaiming somebody else's party.</summary>
public sealed class LocalExileReconnect(Func<DateTimeOffset>? clock=null)
{
    private sealed record Ticket(LocalExileState State,DateTimeOffset Disconnected);
    private readonly Dictionary<(string Account,ushort Character),Ticket> _waiting=[];
    private readonly object _gate=new();
    private DateTimeOffset Now=>clock?.Invoke()??DateTimeOffset.UtcNow;
    public IConnectionLifecycle Wrap(IConnectionLifecycle inner)=>new Lifecycle(this,inner);

    private sealed class Lifecycle(LocalExileReconnect owner,IConnectionLifecycle inner):IConnectionLifecycle
    {
        private readonly HashSet<Guid> _exile=[];
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            await inner.OpenedAsync(transport,context,token);
            if(transport==TransportKind.Game&&context.ChannelId==LocalExileModule.ChannelId)
                lock(_exile)_exile.Add(context.Session.Id);
        }
        public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
        {
            bool track;
            lock(_exile)track=_exile.Remove(session.Id);
            // TcpServer has already joined the owner; its last published snapshot is stable.
            try{if(track&&transport==TransportKind.Game&&session.UncertainCommit is null)owner.Remember(session);}
            finally{await inner.ClosedAsync(transport,session);}
        }
    }

    private void Remember(GameSession session)
    {
        var now=Now;
        var snapshot=session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} c} account
            ||!LocalEntryRules.Owns(account,session.Id,session.Account)
            ||snapshot.Get<LocalExileState>() is not {} state||!state.Current(account,snapshot.Get<LocalChannelState>())
            ||!LocalExileReconnectCommand.CanReturn(state,now,now))return;
        // A confirmed boss kill can be waiting for C117 when the socket closes.
        // Never offer the finished final room a second time.
        if(snapshot.Get<LocalDungeonState>() is {DungeonCleared:true,Gate:LocalExileRules.Gate} run&&state.ActiveRun==run.RunId
            &&state.ActiveRun!=Guid.Empty&&state.Nodes.FirstOrDefault(n=>n.Dungeon==state.ActiveDungeon) is {} node)
        {
            if(node.Kind==2)return;
            state=state with {Nodes=state.Nodes.Replace(node,node with {Cleared=true})};
        }
        lock(_gate)
        {
            var key=(account.Account,c.Id);
            if(_waiting.TryGetValue(key,out var prior)&&prior.State.Epoch>=state.Epoch)return;
            foreach(var stale in _waiting.Where(p=>!LocalExileReconnectCommand.CanReturn(p.Value.State,p.Value.Disconnected,now)).Select(p=>p.Key).ToArray())
                _waiting.Remove(stale);
            if(_waiting.Count>=1024&&!_waiting.ContainsKey(key))_waiting.Remove(_waiting.MinBy(p=>p.Value.Disconnected).Key);
            _waiting[key]=new(state,now);
        }
    }

    public async ValueTask<bool> ResumeAsync(RouteContext context,WirePacket packet,LocalPartyWorld? world,CancellationToken token)
    {
        var session=context.Session;var snapshot=session.Snapshot;
        if(context.ChannelId!=LocalExileModule.ChannelId||snapshot.Get<LocalAccountSnapshot>() is not
            {Phase:LocalEntryPhase.TownReady,Selected:{} c} account||!LocalEntryRules.Owns(account,session.Id,session.Account)
            ||snapshot.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Town} channel)return false;
        var target=new LocalGmSelection(session.Id,account.Account,c.Id,account.Epoch,channel.SelectionGeneration);
        var key=(account.Account,c.Id);Ticket ticket;
        lock(_gate)
        {
            if(!_waiting.TryGetValue(key,out ticket!)||ticket.State.Epoch>=account.Epoch)return false;
            if(!LocalExileReconnectCommand.CanReturn(ticket.State,ticket.Disconnected,Now)){_waiting.Remove(key);return false;}
        }
        var rollback=world is null?null:await world.ReserveExileSoloAsync(session,c.Id,ticket.State.Mode,token);
        if(world is not null&&rollback is null)return false;
        bool restored=false;
        try
        {
            var moved=await session.SubmitAsync(new LocalSemiRaidLobbyCommand(target,LocalExileReconnectCommand.Waiting),token);
            if(moved.Outcome is not LocalEntryOutcome {Status:LocalEntryStatus.TownAreaChanged or LocalEntryStatus.TownAreaReplay})return false;
            var resume=await session.SubmitAsync(new LocalExileReconnectCommand(target,ticket.State,ticket.Disconnected),token);
            if(resume.Outcome is not LocalExileOutcome {Status:"Resumed",State:{} state,Account.Selected:{} arrived}
                ||!target.Matches(session.Id,session.Snapshot))return false;
            restored=true;
            lock(_gate)if(_waiting.TryGetValue(key,out var current)&&ReferenceEquals(current,ticket))_waiting.Remove(key);
            ValueTask Send(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
            var actor=LocalEntryModule.View(arrived);
            await Send(23,LocalEntryPackets.Area(actor));await Send(24,LocalEntryPackets.Town(actor));
            if(world is not null)await world.UpdateTownAsync(session,actor,token);
            var self=new LocalOculusPartySelfView(9999,c.Id,0,context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0,
                0,c.Id,0,7,0,7,state.Mode,new(0,0,0),new(0,0,1,0,0,0,0,0,0,0,0,0,0,0,0),new(0,0,0,0,0,0,0),new(0,0,0,0,0,0,0,0,0));
            await Send(9,LocalPartyPackets.Self(self));
            await Send(LocalExilePackets.SnapshotOpcode,LocalExileModule.Snapshot(state,Now));
            await LocalExileModule.ResumeCounts(context,packet,state,token);
            await context.RecordResultAsync("LocalExileResumed",$"mode={state.Mode}; cleared={state.Nodes.Count(n=>n.Cleared)}");
            return true;
        }
        finally
        {
            if(!restored&&rollback is not null)await rollback();
        }
    }
}

public sealed partial class LocalPartyWorld
{
    // Reserve atomically instead of checking then applying a C12 to a potentially
    // different party. Another player's party index must never be replaced.
    internal async ValueTask<Func<ValueTask>?> ReserveExileSoloAsync(GameSession session,ushort character,ushort mode,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||!peer.Current||peer.ChannelId!=LocalExileModule.ChannelId
                ||peer.Actor!=character||peer.Account!=session.Account||peer.PartyId!=null||peer.Dungeon!=null||_parties.ContainsKey(character))return null;
            var settings=new LocalPartySettings(0,0,1,5,0,0){SemiRaidType=7,SemiRaidMode=mode};
            var party=new Party(character,peer,settings,false);
            RetirePendingFor(peer);party.Slots[0]=peer;peer.PartyId=character;_parties.Add(character,party);
            // Roll back this reservation only; a replacement party in the
            // same slot or a new membership must survive a failed restore.
            return async ()=>
            {
                await _gate.WaitAsync();
                try
                {
                    if(_parties.GetValueOrDefault(character)!=party||party.Leader!=peer.Id||party.Slots[0]!=peer
                        ||party.Settings!=settings||party.Slots.Skip(1).Any(p=>p!=null))return;
                    if(peer.PartyId==character)peer.PartyId=null;
                    _parties.Remove(character);_relay?.Remove(character);
                }
                finally{_gate.Release();}
            };
        }
        finally{_gate.Release();}
    }
}
