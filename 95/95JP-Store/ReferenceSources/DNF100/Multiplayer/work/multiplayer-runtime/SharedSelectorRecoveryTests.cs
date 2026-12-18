using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class SharedSelectorRecoveryTests
{
    internal static async Task Run()
    {
        await Scenario(allRefuse:true);
        await Scenario(allRefuse:false);
        Console.WriteLine(JsonSerializer.Serialize(new{sharedSelectorRecoveryPassed=true,otherTownAccepted=true,splitLocationRefused=true,nonleaderRefused=true,allRefusedKeepsParty=true,mixedRefusalKeepsParty=true,retryWithoutReconnect=true,noDungeonEntryOrExitOnSelectionFailure=true}));
    }

    private static async Task Scenario(bool allRefuse)
    {
        var packets=new ConcurrentQueue<(Guid Peer,byte Kind,ushort Op,byte[] Body)>();
        var commands=new ConcurrentQueue<(Guid Peer,ushort Op)>();
        int disconnects=0,round=0;
        var hub=new TownMirror(["40/4","39/5","40/5"],_=>{},enablePeerMenu:true,enableInvitations:true,enableParties:true,enableSharedDungeonDiagnostics:true);
        MirrorPeer Make(uint mid)
        {
            MirrorPeer? p=null;
            p=new(Guid.NewGuid(),rows=>{foreach(var row in rows)packets.Enqueue((p!.Id,0,row.Opcode,row.Body.ToArray()));return Task.CompletedTask;})
                {NativeRoutingKey=mid,Disconnect=()=>Interlocked.Increment(ref disconnects)};
            p.Reply=(op,body)=>{packets.Enqueue((p.Id,1,op,body.ToArray()));return Task.CompletedTask;};
            p.NativeCommand=(op,body)=>
            {
                commands.Enqueue((p.Id,op));
                if(op==132)
                {
                    if(!hub.FilterNative(p,1,132,[1]))throw new Exception("Individual selector cancellation escaped the cohort owner");
                    return Task.CompletedTask;
                }
                if(op!=15)throw new Exception("Selection failure entered or exited a dungeon");
                bool reject=round==0&&(allRefuse||mid==1906110602);
                if(!hub.FilterNative(p,reject?(byte)1:(byte)0,reject?(ushort)15:(ushort)27,reject?[0,23,0]:[4,0,0,0,0,0,0,0]))
                    throw new Exception("Selector receipt escaped the cohort owner");
                return Task.CompletedTask;
            };
            return p;
        }
        var a=Make(1906110601);var b=Make(1906110602);
        await hub.Add(a);await hub.Add(b);
        await hub.Server(a,0,2,TownMirrorTests.Profile(3));await hub.Server(b,0,2,TownMirrorTests.Profile(5));
        await Scene(a,3,40,4);await Scene(b,5,40,4);
        await hub.Request(a,10,[5,0,..new byte[11]]);await hub.Request(b,11,[3,0,..new byte[5]]);
        if(!packets.Any(r=>r.Peer==b.Id&&r.Kind==1&&r.Op==11&&r.Body[0]==1))throw new Exception("Test party did not form");
        await hub.Request(b,15,new byte[8]);
        if(!commands.IsEmpty||!packets.Any(r=>r.Peer==b.Id&&r.Kind==1&&r.Op==15&&r.Body[0]==0))throw new Exception("Nonleader reached native selection");
        foreach(var location in new[]{(Town:39u,Area:(byte)5),(Town:40u,Area:(byte)5)})
        {
            await Scene(b,5,location.Town,location.Area);
            await hub.Request(a,15,new byte[8]);
            if(!commands.IsEmpty)throw new Exception("A party split across locations reached native selection");
        }
        await Scene(b,5,40,4);
        int failedBefore=packets.Count(r=>r.Peer==a.Id&&r.Kind==1&&r.Op==15);
        await hub.Request(a,15,new byte[8]);
        await Until(()=>packets.Count(r=>r.Peer==a.Id&&r.Kind==1&&r.Op==15)>failedBefore);
        if(commands.Count!=2||packets.Any(r=>r.Op==27)||packets.Last(r=>r.Peer==a.Id&&r.Kind==1&&r.Op==15).Body is not [0,23,0])throw new Exception("Native selector refusal was not retained for the whole party");
        // Late redundant selector responses must never open a stale selection.
        hub.FilterNative(a,0,27,new byte[8]);hub.FilterNative(b,1,15,[0,23,0]);
        round=1;await hub.Request(a,15,new byte[8]);
        await Until(()=>packets.Count(r=>r.Kind==0&&r.Op==27)==2);
        if(commands.Count!=4||!packets.Where(r=>r.Op==27).Select(r=>r.Peer).SequenceEqual([a.Id,b.Id])||disconnects!=0)
            throw new Exception("Retry did not keep the same connected party");
        await hub.Request(b,13,[]);
        await Until(()=>packets.Any(r=>r.Peer==b.Id&&r.Kind==1&&r.Op==132&&r.Body[0]==1));
        if(!packets.Any(r=>r.Peer==b.Id&&r.Kind==1&&r.Op==13&&r.Body[0]==1)||disconnects!=0||commands.Where(c=>c.Op!=15).Single()!=(b.Id,(ushort)132))throw new Exception("Leaving the recovered selection cancelled another player's selector");
        async Task Scene(MirrorPeer p,ushort actor,uint town,byte area){await hub.Server(p,0,23,TownMirrorTests.Placement(actor,town,area));await hub.Server(p,0,24,TownMirrorTests.ActorList(actor,town,area));}
        static async Task Until(Func<bool> predicate){for(int i=0;i<1000;i++){if(predicate())return;await Task.Delay(2);}throw new TimeoutException("Shared selector recovery did not finish");}
    }
}
