using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class SharedAdmissionRecoveryTests
{
    internal static async Task Run()
    {
        foreach(int mode in new[]{0,1,2,3,4,5}){
            bool differentQuestMaze=mode==0;int expectedNativeReturns=mode==3?0:mode==2?1:2;
            var fixture=SharedDungeonWorldTests.Fixture();
            var sent=new ConcurrentQueue<(ushort Actor,byte Class,ushort Op,byte[] Body)>();
            var commands=new ConcurrentQueue<(ushort Actor,ushort Op)>();int disconnected=0;
            var delayedRoom=new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
            MirrorPeer Make(ushort actor,uint mid)=>new(Guid.NewGuid(),rows=>{foreach(var r in rows)sent.Enqueue((actor,0,r.Opcode,r.Body));return Task.CompletedTask;}){
                Actor=actor,NativeRoutingKey=mid,Reply=(op,b)=>{sent.Enqueue((actor,1,op,b));return Task.CompletedTask;},Disconnect=()=>Interlocked.Increment(ref disconnected)
            };
            var peers=new[]{Make(3,1906110601),Make(5,1906110602)};SharedDungeonSession? run=null;
            foreach(var (peer,index) in peers.Select((p,i)=>(p,i)))peer.NativeCommand=(op,body)=>{
                commands.Enqueue((peer.Actor,op));void Native(byte kind,ushort opcode,byte[] b)=>run!.Native(peer,kind,opcode,b);
                switch(op){
                    case 15:Native(0,27,new byte[8]);break;
                    case 16:
                        if(mode is 2 or 3&&(index==1||mode==3)){Native(1,16,[0,20,0]);break;}
                        Native(1,16,[1]);var info=new byte[48];info[0]=3;if(differentQuestMaze)info[7]=(byte)index;
                        if(mode!=5||index!=0)Native(0,28,info);
                        var room=fixture[index].CopyLogical();
                        if(mode==1)BinaryPrimitives.WriteUInt32LittleEndian(room.AsSpan(14),999999);
                        if(mode==4&&index==0)room=room.AsSpan(0,18).ToArray();
                        if(mode==4&&index==1)delayedRoom.SetResult(()=>Native(0,29,room));else Native(0,29,room);
                        break;
                    case 42:Native(1,42,[1]);Native(0,33,[0]);Native(0,23,TownMirrorTests.Placement(peer.Actor,38,2));Native(0,24,TownMirrorTests.ActorList(peer.Actor,38,2));break;
                }
                return Task.CompletedTask;
            };
            run=new(peers[0],[(peers[0],0),(peers[1],1)],_=>{},_=>{});
            async Task Until(Func<bool> predicate){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));while(!predicate())await Task.Delay(5,timeout.Token);}
            try{
                run.Start(new byte[8]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Selected);
                var entry=new byte[32];BinaryPrimitives.WriteUInt32LittleEndian(entry,3);run.Request(peers[0],16,entry);
                if(mode==4)
                {
                    var finish=await delayedRoom.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    await Task.Delay(30);
                    if(run.CurrentStage!=SharedDungeonSession.Stage.Entering||commands.Any(r=>r.Op==42))throw new Exception("A malformed room retired another carrier before its entry finished");
                    finish();
                }
                await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Returned&&sent.Count(r=>r.Op==24)==expectedNativeReturns);
                var returned=commands.Where(r=>r.Op==42).Select(r=>r.Actor).ToArray();
                var replies=sent.Where(r=>r.Class==1&&r.Op==16).ToArray();
                byte[] expectedFailure=mode is 2 or 3?[0,20,0]:[0,19,0];
                if(disconnected!=0||!returned.SequenceEqual(peers.Take(expectedNativeReturns).Select(p=>p.Actor))||
                    commands.Any(r=>r.Op is 37 or 39 or 71)||replies.Length!=1||replies[0].Actor!=peers[0].Actor||
                    !replies[0].Body.SequenceEqual(expectedFailure)||sent.Any(r=>r.Class==0&&r.Op is 28 or 29 or 33)||
                    sent.Count(r=>r.Actor==peers[1].Actor&&r.Op==27)!=1)throw new Exception("Failed shared admission did not restore native carriers without exposing an invalid scene");
            }finally{run.Abort("recovery fixture completed");await run.Completion;}
            if(disconnected!=0)throw new Exception("Admission recovery disconnected a party member");
        }
        Console.WriteLine(JsonSerializer.Serialize(new{sharedAdmissionRecoveryPassed=true,differentQuestMaze=true,unsupportedNativeMap=true,truncatedRoom=true,missingMazeInfo=true,oneNativeParticipantRefused=true,bothNativeParticipantsRefused=true,noExitSentToUnadmittedCarrier=true,nativeCarriersReturned=true,noInvalidScenePublished=true,onlyLeaderReceivesEntryReply=true,noLoadOrRewardCommitted=true,playersRemainConnected=true,publicEnabled=false}));
    }
}
