using System.Buffers.Binary;
using System.Threading.Channels;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class NativeAssetHandoffTests
{
    internal static async Task Run()
    {
        await Scenario(false);await Scenario(true);await Scenario(false,hold:true);await Cancellation();await FailedPreflight();
        Console.WriteLine(JsonSerializer.Serialize(new{nativeAssetHandoffPassed=true,inflightFramesPreserved=true,reloadFramesHidden=true,mainInventoryInstalledOnce=true,clientCommandsFrozen=true,sceneMismatchDisconnects=true,disconnectCancelsBeforeReload=true,preflightTimeoutCannotReachPayment=true}));
    }
    private static async Task Scenario(bool wrongScene,bool hold=false)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var commands=Channel.CreateUnbounded<(ushort Opcode,byte[] Body)>();var delivered=new List<ushort>();bool disconnected=false,released=false;
        var mirror=new TownMirror(["38/0"],_=>{},enableInvitations:true,enableSharedDungeonDiagnostics:true);
        var peer=new MirrorPeer(Guid.NewGuid(),rows=>{delivered.AddRange(rows.Select(r=>r.Opcode));return Task.CompletedTask;})
        {NativeRoutingKey=1906110601,SelectionSlot=1,SelectionGeneration=4,NativeCommand=(op,body)=>{commands.Writer.TryWrite((op,body));return Task.CompletedTask;},Disconnect=()=>disconnected=true};
        await mirror.Add(peer);await mirror.Server(peer,0,2,TownMirrorTests.Profile(3));await mirror.Server(peer,0,23,TownMirrorTests.Placement(3,38,0));await mirror.Server(peer,0,24,TownMirrorTests.ActorList(3,38,0));
        byte[]? invitationReply=null;
        var other=new MirrorPeer(Guid.NewGuid(),_=>Task.CompletedTask){Reply=(op,body)=>{if(op==10)invitationReply=body;return Task.CompletedTask;}};
        await mirror.Add(other);await mirror.Server(other,0,2,TownMirrorTests.Profile(5));await mirror.Server(other,0,23,TownMirrorTests.Placement(5,38,0));await mirror.Server(other,0,24,TownMirrorTests.ActorList(5,38,0));delivered.Clear();
        ushort x=peer.X,y=peer.Y;byte direction=peer.Direction;
        var handoff=await mirror.BeginReservedAssetHandoff(peer,_=>{released=true;return Task.CompletedTask;},publishInventory:!hold);
        await Command(8);
        var invite=new byte[11];invite[0]=3;invite[2]=1;
        if(!await mirror.Request(other,10,invite)||invitationReply is null||!invitationReply.SequenceEqual(new byte[]{0,19,0})||delivered.Count!=0)
            throw new Exception("Another invitation entered a frozen native handoff");
        if(mirror.FilterNative(peer,1,19,[1]))throw new Exception("In-flight native acknowledgement was hidden before the drain boundary");
        if(!await mirror.Request(peer,19,new byte[32]))throw new Exception("Client asset command was not frozen");
        Push(0,2,Roster());await Command(7);Push(1,7,[1]);
        if(!(await Command(4)).AsSpan().SequenceEqual(new byte[]{1,0}))throw new Exception("Handoff did not replay its frozen native slot");
        if(!released)throw new Exception("Native release callback was skipped");
        Push(0,2,PeerProjectionTests.Binding(3));
        var inventory=new byte[8];Push(0,13,inventory);Push(0,24,Place(3,38,1,450,234,5));
        await Command(8);Push(0,13,[3,0,0,0,0,0,0,0]);Push(0,2,Roster());
        var travel=await Command(36);
        if(!travel.SequenceEqual(NativeAssetHandoff.TownTravel(38,1,38,0,670,212,5,6)))
            throw new Exception("Native restore did not use the authored portal coordinates");
        Push(0,24,Place(3,38,wrongScene?(byte)5:(byte)0,670,212,5));
        if(wrongScene)
        {
            try{await handoff.Completion.WaitAsync(timeout.Token);throw new Exception("Scene mismatch accepted");}catch(InvalidDataException){}
            if(!disconnected||delivered.Count!=0)throw new Exception("Failed handoff published an inventory or retained the connection");
        }
        else
        {
            var move=await Command(35);
            if(BinaryPrimitives.ReadUInt16LittleEndian(move)!=x||BinaryPrimitives.ReadUInt16LittleEndian(move.AsSpan(2))!=y)
                throw new Exception("Handoff did not restore walking position after portal admission");
            await Command(8);Push(0,2,Roster());await handoff.Completion.WaitAsync(timeout.Token);
            if(disconnected||!delivered.SequenceEqual(hold?Array.Empty<ushort>():new ushort[]{13})||peer.Town!=38||peer.Area!=0||peer.X!=x||peer.Y!=y||!peer.Ready||handoff.FrozenCommands!=1)
                throw new Exception("Handoff changed public scene or published hidden frames");
            if(hold)
            {
                if(!handoff.Native(0,2,TownMirrorTests.Profile(5))||handoff.PublicationReleased.IsCompleted||!await mirror.Request(peer,8,new byte[8]))
                    throw new Exception("Early completed participant escaped the joint publication barrier");
                handoff.ReleasePublication();
            }
            if(handoff.Native(0,708,new byte[8]))throw new Exception("Completed handoff suppressed a late native notification");
            handoff.Abort("late shutdown callback");if(disconnected)throw new Exception("Completed handoff was disconnected by late cleanup");
            while(peer.AssetHandoff is not null)await Task.Delay(1,timeout.Token);
            if(mirror.FilterNative(peer,0,24,Place(3,38,0,x,y,direction)))throw new Exception("Completed handoff still quarantines native frames");
        }
        await mirror.Remove(peer);await mirror.Remove(other);
        void Push(byte kind,ushort op,byte[] body){if(!mirror.FilterNative(peer,kind,op,body))throw new Exception("Internal native frame escaped isolation");}
        async Task<byte[]> Command(ushort op){var value=await commands.Reader.ReadAsync(timeout.Token);if(value.Opcode!=op)throw new Exception($"Expected native {op}, got {value.Opcode}");return value.Body;}
    }
    private static async Task Cancellation()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var commands=Channel.CreateUnbounded<ushort>();var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);bool disconnected=false,installed=false;
        var peer=new MirrorPeer(Guid.NewGuid(),_=>Task.CompletedTask){Actor=3,NativeRoutingKey=1906110601,SelectionSlot=0,Town=38,Area=0,Ready=true,Located=true,
            NativeCommand=(op,_)=>{commands.Writer.TryWrite(op);return Task.CompletedTask;},Disconnect=()=>disconnected=true};
        var handoff=new NativeAssetHandoff(peer,async token=>{entered.SetResult();await Task.Delay(Timeout.Infinite,token);},(_,_)=>{installed=true;return Task.CompletedTask;},_=>{});
        handoff.Start();await commands.Reader.ReadAsync(timeout.Token);handoff.Native(0,2,Roster());await commands.Reader.ReadAsync(timeout.Token);handoff.Native(1,7,[1]);
        await entered.Task.WaitAsync(timeout.Token);handoff.Abort("diagnostic disconnect");
        try{await handoff.Completion.WaitAsync(timeout.Token);throw new Exception("Cancelled handoff completed");}catch(OperationCanceledException){}
        if(!disconnected||installed||commands.Reader.TryRead(out _))throw new Exception("Disconnected handoff reloaded or installed stale state");
    }

    private static async Task FailedPreflight()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var commands=Channel.CreateUnbounded<ushort>();
        bool paid=false,installed=false,disconnected=false;
        var peer=new MirrorPeer(Guid.NewGuid(),_=>Task.CompletedTask){Actor=3,NativeRoutingKey=1906110601,
            SelectionSlot=0,Town=38,Area=1,Ready=true,Located=true,
            NativeCommand=(op,_)=>{commands.Writer.TryWrite(op);return Task.CompletedTask;},Disconnect=()=>disconnected=true};
        var handoff=new NativeAssetHandoff(peer,_=>{paid=true;return Task.CompletedTask;},
            (_,_)=>{installed=true;return Task.CompletedTask;},_=>{},verifyRaidReselectBeforeCommit:true);
        handoff.Start();
        if(await commands.Reader.ReadAsync(timeout.Token)!=8||!handoff.Native(0,2,Roster())||
           await commands.Reader.ReadAsync(timeout.Token)!=7||!handoff.Native(1,7,[1])||
           await commands.Reader.ReadAsync(timeout.Token)!=4)
            throw new InvalidDataException("Preflight did not verify reselect after the native lease release");
        handoff.Abort("No native selection acknowledgement");
        try{await handoff.Completion.WaitAsync(timeout.Token);throw new InvalidOperationException("A silent preflight cannot complete");}
        catch(OperationCanceledException)when(!timeout.IsCancellationRequested){}
        if(paid||installed||!disconnected||commands.Reader.TryRead(out _))
            throw new InvalidDataException("The failed preflight changed assets or continued to publish");
    }
    private static byte[] Roster(){var b=new byte[16];b[0]=2;b[13]=1;return b;}
    private static byte[] Place(ushort actor,uint town,byte area,ushort x,ushort y,byte direction){var b=TownMirrorTests.ActorList(actor,town,area);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(9),x);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(11),y);b[13]=direction;return b;}
}
