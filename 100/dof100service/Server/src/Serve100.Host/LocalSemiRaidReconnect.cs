using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalSemiRaidReconnect(ILocalAssetsStore store,Func<DateTimeOffset>? clock=null,
    Func<LocalBlackCrowRules?>? crow=null,ILogger<LocalSemiRaidReconnect>? logger=null)
{
    // The clock is only a wake-up hint. The character's ledger, not this
    // process or socket, owns the outstanding check and the delivery receipt.
    private readonly ConcurrentDictionary<Guid,long> _due=new();
    private DateTimeOffset Now=>clock?.Invoke()??DateTimeOffset.UtcNow;
    public bool Due(Guid owner)=>_due.TryGetValue(owner,out long due)&&due<=Now.ToUnixTimeMilliseconds();
    public IConnectionLifecycle Wrap(IConnectionLifecycle inner)=>new Lifecycle(this,inner);

    private static int Gate(int channel)=>channel switch
    {
        LocalChannelCatalog.ExileId=>LocalExileRules.Gate,
        LocalChannelCatalog.EvildomWarId=>LocalEvildomWarRules.Gate,
        LocalChannelCatalog.BlackCrowId=>LocalBlackCrowRules.Gate,
        _=>0
    };

    private sealed class Lifecycle(LocalSemiRaidReconnect owner,IConnectionLifecycle inner):IConnectionLifecycle
    {
        private readonly ConcurrentDictionary<Guid,int> _gates=new();
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            await inner.OpenedAsync(transport,context,token);
            int gate=Gate(context.ChannelId);
            if(transport==TransportKind.Game&&gate!=0)_gates[context.Session.Id]=gate;
        }
        public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
        {
            owner._due.TryRemove(session.Id,out _);
            try
            {
                if(transport==TransportKind.Game&&_gates.TryRemove(session.Id,out int gate)&&session.UncertainCommit is null)
                    await owner.RememberAsync(session,gate);
            }
            finally{await inner.ClosedAsync(transport,session);}
        }
    }

    private async ValueTask RememberAsync(GameSession session,int gate)
    {
        var s=session.Snapshot;
        if(s.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady} a
            ||!LocalEntryRules.Owns(a,session.Id,session.Account)||LocalSemiRaidCheckpoint.Capture(s,a,gate,Now) is not {} hold)return;
        using var scope=LocalAccountContext.Use(session.Account);
        try{await hold.SaveAsync(store,a);}
        catch(Exception e) when(e is InvalidDataException or LocalEntryLeaseException or LocalEntryPersistenceException)
        {logger?.LogWarning("Semi-raid checkpoint skipped: gate={Gate}, failure={Failure}",gate,e.GetType().Name);}
    }

    private async ValueTask<LocalSemiRaidCheckpoint[]> PendingAsync(GameSession session,LocalAccountSnapshot account,CancellationToken token)
    {
        using var scope=LocalAccountContext.Use(account.Account);
        try
        {
            var assets=await store.ReadAssetsAsync(account,token);
            var holds=LocalSemiRaidCheckpoint.Pending(account,assets,Now).OrderBy(t=>t.Due).ToArray();
            if(holds.Length>0)_due[session.Id]=holds[0].Due;
            else _due.TryRemove(session.Id,out _);
            return holds;
        }
        catch(Exception e) when(e is InvalidDataException or LocalEntryLeaseException or LocalEntryPersistenceException)
        {
            _due[session.Id]=Now.AddSeconds(30).ToUnixTimeMilliseconds();
            return [];
        }
    }

    public async ValueTask PulseAsync(RouteContext context,CancellationToken token)
    {
        var session=context.Session;
        if(!Due(session.Id)||session.Snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} c} a
            ||!LocalEntryRules.Owns(a,session.Id,session.Account))return;
        var holds=await PendingAsync(session,a,token);
        if(holds.Length==0)return;
        long now=Now.ToUnixTimeMilliseconds(),next=long.MaxValue;
        foreach(var hold in holds)
        {
            if(hold.Due>now){next=Math.Min(next,hold.Due);continue;}
            var result=await session.SubmitAsync(hold.Retry(a.Account),token);
            if(result.Outcome is LocalSemiRaidRetryOutcome {Status:"Already" or "Rejected"})continue;
            if(result.Outcome is not LocalSemiRaidRetryOutcome {Status:"Delivered",Assets:{} assets} ticket)
            {next=Math.Min(next,now+30000);continue;}
            if(session.Snapshot.Get<LocalAccountSnapshot>() is not {} current||current.Epoch!=a.Epoch||current.Selected?.Id!=c.Id)return;
            if(ticket.MailId!=0)await LocalCommerceModule.ProjectMailAlarmAsync(context,0,ticket.Account,token);
            else await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,0,LocalAssetsModule.BagPacket(assets)),token);
            await LocalSemiRaidParty.SayAsync(context,0,ticket.MailId!=0?"断线补发的入场券已寄到邮箱。":"断线补发的入场券已放入背包。",token);
            await context.RecordResultAsync("LocalSemiRaidRetry",$"gate={hold.Gate}; item={ticket.Item}; mail={ticket.MailId!=0}");
        }
        if(next==long.MaxValue)_due.TryRemove(session.Id,out _);
        else _due[session.Id]=next;
    }

    public async ValueTask<bool> ResumeAsync(RouteContext context,WirePacket packet,LocalPartyWorld? world,CancellationToken token)
    {
        var session=context.Session;var snapshot=session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} c} account
            ||!LocalEntryRules.Owns(account,session.Id,session.Account)
            ||snapshot.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Town} channel)return false;
        // Check every town login for overdue tickets. Only restore the live
        // challenge on its own channel. A different login never cancels it.
        var holds=await PendingAsync(session,account,token);
        if(holds.LastOrDefault(t=>t.Gate==Gate(context.ChannelId)&&t.Due>Now.ToUnixTimeMilliseconds()) is not {} hold)return false;
        var target=new LocalGmSelection(session.Id,account.Account,c.Id,account.Epoch,channel.SelectionGeneration);
        byte type=hold.Gate switch {LocalExileRules.Gate=>7,LocalEvildomWarRules.Gate=>5,_=>8};
        var rollback=world is null?null:await world.ReserveSemiRaidSoloAsync(session,c.Id,hold.Mode,context.ChannelId,type,token);
        if(world is not null&&rollback is null)return false;
        bool restored=false;
        try
        {
            var moved=await session.SubmitAsync(new LocalSemiRaidLobbyCommand(target,hold.Waiting),token);
            if(moved.Outcome is not LocalEntryOutcome {Status:LocalEntryStatus.TownAreaChanged or LocalEntryStatus.TownAreaReplay})return false;
            var resume=await session.SubmitAsync(new LocalSemiRaidReconnectCommand(target,hold.Key),token);
            if(resume.Outcome is not LocalSemiRaidReconnectOutcome {Account.Selected:{} arrived,State:{} state}
                ||!target.Matches(session.Id,session.Snapshot))return false;
            restored=true;
            ValueTask Send(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
            var actor=LocalEntryModule.View(arrived);
            await Send(23,LocalEntryPackets.Area(actor));await Send(24,LocalEntryPackets.Town(actor));
            if(world is not null)await world.UpdateTownAsync(session,actor,token);
            var self=new LocalOculusPartySelfView(9999,c.Id,0,context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0,
                0,c.Id,0,type==7?(byte)7:(byte)5,0,type,hold.Mode,new(0,0,0),new(0,0,1,0,0,0,0,0,0,0,0,0,0,0,0),new(0,0,0,0,0,0,0),new(0,0,0,0,0,0,0,0,0));
            await LocalPartyWorldModule.SendSoloRosterAsync(context,packet.Sequence,arrived,LocalPartyPackets.Self(self),token);
            switch(state)
            {
                case LocalExileState x:
                    await Send(LocalExilePackets.SnapshotOpcode,LocalExileModule.Snapshot(x,Now));
                    await LocalExileModule.ResumeCounts(context,packet,x,token);
                    break;
                case LocalEvildomWarState w:
                    await Send(LocalEvildomWarPackets.SnapshotOpcode,LocalEvildomWarModule.Snapshot(w,Now));
                    await LocalEvildomWarModule.Counts(context,packet,w.Counts,token);
                    break;
                case LocalBlackCrowState:
                    await LocalBlackCrowModule.ReturnedAsync(context,crow?.Invoke(),token);
                    break;
            }
            await context.RecordResultAsync("LocalSemiRaidResumed",$"gate={hold.Gate}; mode={hold.Mode}");
            return true;
        }
        finally{if(!restored&&rollback is not null)await rollback();}
    }
}

public sealed partial class LocalPartyWorld
{
    // Reserve atomically instead of checking then applying a C12 to a potentially
    // different party. Another player's party index must never be replaced.
    internal async ValueTask<Func<ValueTask>?> ReserveSemiRaidSoloAsync(GameSession session,ushort character,ushort mode,int channel,byte type,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||!peer.Current||peer.ChannelId!=channel
                ||peer.Actor!=character||peer.Account!=session.Account||peer.PartyId!=null||peer.Dungeon!=null||_parties.ContainsKey(character))return null;
            var settings=new LocalPartySettings(0,0,1,5,0,0){SemiRaidType=type,SemiRaidMode=mode};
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
