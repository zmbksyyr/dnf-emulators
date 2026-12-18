using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class SharedMovementRecoveryTests
{
    internal static async Task Run()
    {
        foreach(int mode in Enumerable.Range(0,4))await Scenario(mode);
        Console.WriteLine(JsonSerializer.Serialize(new{sharedMovementRecoveryPassed=true,allRefusedKeepsWorld=true,oldActorsRemainUsable=true,retrySucceeds=true,mixedOutcomeReturnsTogether=true,differentNativeRoomRefused=true,wrongCoordinatesRefused=true,partialRoomNeverPublished=true,nativeAdmissionBeyondCachedCatalog=true}));
    }

    private static async Task Scenario(int mode)
    {
        var fixtures=SharedDungeonNavigationTests.Fixtures();
        var sent=new ConcurrentQueue<(Guid Peer,byte Kind,ushort Op,byte[] Body)>();
        var commands=new ConcurrentQueue<(Guid Peer,ushort Op,byte[] Body)>();int disconnects=0,round=0;
        Action? releaseSecond=null;SharedDungeonSession? run=null;
        MirrorPeer Make(ushort actor,uint mid)
        {
            MirrorPeer? peer=null;peer=new(Guid.NewGuid(),rows=>{foreach(var row in rows)sent.Enqueue((peer!.Id,0,row.Opcode,row.Body.ToArray()));return Task.CompletedTask;})
                {Actor=actor,NativeRoutingKey=mid,Disconnect=()=>Interlocked.Increment(ref disconnects)};
            peer.Reply=(op,body)=>{sent.Enqueue((peer.Id,1,op,body.ToArray()));return Task.CompletedTask;};return peer;
        }
        var peers=new[]{Make(3,1906110601),Make(5,1906110602)};
        foreach(var (peer,index) in peers.Select((p,i)=>(p,i)))
        {
            void Native(byte kind,ushort op,byte[] body){if(!run!.Native(peer,kind,op,body))throw new Exception("Native test receipt escaped its owner");}
            peer.NativeCommand=(op,body)=>
            {
                commands.Enqueue((peer.Id,op,body.ToArray()));
                switch(op)
                {
                    case 15:Native(0,27,new byte[8]);break;
                    case 16:
                        var info=new byte[48];info[0]=6;Native(1,16,[1]);Native(0,28,info);Native(0,29,fixtures[index][0].CopyLogical());break;
                    case 37:Native(1,37,[1]);Native(0,30,new byte[8]);break;
                    case 39:
                        ushort entity=checked((ushort)new NativeDeathReport(body).Entity);
                        if(entity!=fixtures[index][0].Actors[0].NativeId)throw new Exception("Rejected movement changed the actor's native owner");
                        Native(1,39,[1]);var death=new byte[]{0,0,0,0,0,0,255,0,0};BinaryPrimitives.WriteUInt16LittleEndian(death,entity);Native(0,38,death);break;
                    case 45:
                        if(mode==0&&round==0){Native(1,45,[0,19,0]);break;}
                        if(mode==1&&index==1){Native(1,45,[0,19,0]);break;}
                        var room=fixtures[index][1].CopyLogical();
                        if(mode==2&&index==1)room[19+8]++;
                        if(mode==3&&index==1)room[0]++;
                        void Publish(){Native(1,45,[1]);Native(0,29,room);}
                        if(mode==0&&index==1)releaseSecond=Publish;else Publish();break;
                    case 42:Native(1,42,[1]);Native(0,24,new byte[24]);break;
                }
                return Task.CompletedTask;
            };
        }
        run=new(peers[0],[(peers[0],0),(peers[1],1)],_=>{},_=>{});
        try
        {
            run.Start(new byte[8]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Selected);
            run.Request(peers[0],16,[6,..new byte[31]]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Loading);
            foreach(var peer in peers)run.Request(peer,37,new byte[16]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Active);
            var move=new byte[112];move[0]=fixtures[0][1].X;move[1]=fixtures[0][1].Y;
            run.Request(peers[0],45,move);
            if(mode==0)
            {
                await Until(()=>sent.Any(r=>r.Kind==1&&r.Op==45));
                if(run.CurrentStage!=SharedDungeonSession.Stage.Active||commands.Any(c=>c.Op==42)||sent.Count(r=>r.Op==29)!=2)throw new Exception("All-refused movement did not retain the active scene");
                var original=new NativeDungeonRoom(sent.First(r=>r.Op==29).Body);
                run.Request(peers[0],39,Pad(NativeDeathReport.Diagnostic(original.Actors[0].NativeId,3)));
                await Until(()=>sent.Any(r=>r.Kind==1&&r.Op==39));
                round=1;run.Request(peers[0],45,move);await Until(()=>releaseSecond is not null);
                if(sent.Count(r=>r.Op==29)!=2)throw new Exception("One carrier published the new room before the other accepted");
                releaseSecond!();await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Loading);
                if(sent.Count(r=>r.Op==29)!=4)throw new Exception("Retried movement failed to publish both members");
                foreach(var peer in peers)run.Request(peer,37,new byte[16]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Active);
            }
            else
            {
                await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Returned);
                if(sent.Count(r=>r.Op==29)!=2||commands.Count(r=>r.Op==42)!=2||!sent.Any(r=>r.Kind==1&&r.Op==45&&r.Body[0]==0))throw new Exception("Divergent native transition was not retired before publication");
            }
            if(disconnects!=0)throw new Exception("A recoverable movement outcome disconnected the party");
        }
        finally{run.Abort("test completed");await run.Completion;}
        static byte[] Pad(byte[] body){int length=(body.Length+15)&~15;var result=new byte[length];body.CopyTo(result,0);return result;}
        static async Task Until(Func<bool> predicate){for(int i=0;i<1000;i++){if(predicate())return;await Task.Delay(2);}throw new TimeoutException("Shared movement recovery test did not reach its expected state");}
    }
}
