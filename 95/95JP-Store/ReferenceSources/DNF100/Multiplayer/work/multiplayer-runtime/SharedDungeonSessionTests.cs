using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class SharedDungeonSessionTests
{
    internal static async Task Run()
    {
        var rooms=SharedDungeonWorldTests.Fixture();var sent=new ConcurrentQueue<(Guid Session,byte Class,ushort Opcode,byte[] Body)>();var commands=new ConcurrentQueue<(Guid Session,ushort Opcode,byte[] Body)>();int disconnects=0,ended=0;
        var blocked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool failMateWrite=false;
        MirrorPeer Make(ushort actor,uint mid){MirrorPeer? p=null;p=new MirrorPeer(Guid.NewGuid(),async rows=>{foreach(var row in rows){if(failMateWrite&&actor==5&&row.Opcode==37)throw new IOException("diagnostic disconnected recipient");if(row.Opcode==246&&row.Body[0]==1){blocked.TrySetResult();await release.Task;}sent.Enqueue((p!.Id,0,row.Opcode,row.Body.ToArray()));}}){Actor=actor,NativeRoutingKey=mid,Disconnect=()=>Interlocked.Increment(ref disconnects)};p.Reply=(op,body)=>{sent.Enqueue((p.Id,1,op,body.ToArray()));return Task.CompletedTask;};return p;}
        var a=Make(3,1906110601);var b=Make(5,1906110602);SharedDungeonSession? run=null;
        bool holdSecond=true,holdDeath=false,holdRevive=false;Action? publishSecond=null,publishSurvivorDeath=null,publishReviveAck=null,publishReviveState=null;
        foreach(var (peer,index) in new[]{(a,0),(b,1)})peer.NativeCommand=(opcode,body)=>{
            commands.Enqueue((peer.Id,opcode,body.ToArray()));
            void Native(byte kind,ushort op,byte[] bytes){if(!run!.Native(peer,kind,op,bytes))throw new Exception("Shared native response escaped its ordered publisher");}
            switch(opcode){
                case 15:Native(0,27,new byte[8]);break;
                case 16:
                    Native(1,16,[1]);
                    Native(0,3,[1,(byte)peer.Actor,0,1]);var info=new byte[48];info[0]=3;Native(0,28,info);
                    var projection=rooms[index].Project(rooms[index].Seed,0,rooms[index].Actors.ToDictionary(m=>m.NativeId,m=>m.NativeId));projection[rooms[index].SlotOffset]=255;
                    if(index==1&&holdSecond)publishSecond=()=>Native(0,29,projection);else Native(0,29,projection);break;
                case 37:Native(1,37,[1]);Native(0,30,new byte[8]);break;
                case 39:
                    var report=new NativeDeathReport(body);
                    if(holdDeath){if(index==0)publishSurvivorDeath=PublishDeath;}
                    else PublishDeath();
                    break;
                    void PublishDeath(){Native(1,39,[1]);Native(0,38,NativeGroundNoticeTests.Fixture((ushort)report.Entity,3));Native(0,37,new byte[8]);}
                case 40:Native(0,32,[(byte)peer.Actor,0,0,0]);break;
                case 41:
                    if(holdRevive){publishReviveAck=()=>Native(1,41,[1,(byte)peer.Actor,0,0]);publishReviveState=()=>Native(0,32,[(byte)peer.Actor,0,1,0]);}
                    else{Native(0,32,[(byte)peer.Actor,0,1,0]);Native(1,41,[1,(byte)peer.Actor,0,0]);}
                    break;
                case 43:Native(1,43,[1]);var gold=new byte[56];NativeGroundNoticeTests.ObservedGold((ushort)BinaryPrimitives.ReadUInt32LittleEndian(body),peer.Actor,17,0).CopyTo(gold,0);Native(0,39,gold);break;
                case 42:Native(1,42,[1]);Native(0,23,TownMirrorTests.Placement(peer.Actor,38,2));Native(0,24,TownMirrorTests.ActorList(peer.Actor,38,2));break;
            }return Task.CompletedTask;
        };
        var previousPublisher=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);a.NativeDrain=b.NativeDrain=previousPublisher.Task;
        run=new(a,[(a,0),(b,1)],_=>{},_=>Interlocked.Increment(ref ended));
        void Check(bool value,string message){if(!value)throw new Exception(message);}
        async Task Until(Func<bool> predicate){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));while(!predicate())await Task.Delay(5,timeout.Token);}
        try{
            run.Start(new byte[8]);await Task.Delay(25);Check(commands.IsEmpty,"New native admission overtook the previous run's queued town frames");previousPublisher.TrySetResult();await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Selected);
            foreach(var peer in new[]{a,b})Check(sent.Where(r=>r.Session==peer.Id).Select(r=>r.Opcode).SequenceEqual(new ushort[]{15,27}),"Selector must acknowledge and enter on every client");
            var unsupported=new byte[32];BinaryPrimitives.WriteUInt32LittleEndian(unsupported,0);
            run.Request(a,16,unsupported);await ExpectRefusal(16,1);
            Check(run.CurrentStage==SharedDungeonSession.Stage.Selected,"Unsupported selection closed the dungeon selector");
            var enter=new byte[32];BinaryPrimitives.WriteUInt32LittleEndian(enter,3);run.Request(a,16,enter);await Until(()=>publishSecond is not null);
            Check(!sent.Any(r=>r.Opcode is 28 or 29||r is {Class:1,Opcode:16,Body:[1]}),"Partial native entry escaped the room barrier");
            holdSecond=false;publishSecond!();await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Loading&&sent.Count(r=>r.Opcode==29)==2);
            var entryFrames=sent.Where(r=>r.Opcode is 27 or 28 or 29||r is {Class:1,Opcode:16,Body:[1]}).ToArray();
            Check(entryFrames.Where(r=>r.Session==a.Id).Select(r=>r.Opcode).SequenceEqual(new ushort[]{27,16,28,29}),"Leader entry acknowledgement did not precede the validated room");
            Check(entryFrames.Where(r=>r.Session==b.Id).Select(r=>r.Opcode).SequenceEqual(new ushort[]{27,16,28,29}),"Follower did not receive its own admission reply between selector and room");
            Check(Array.FindIndex(entryFrames,r=>r.Session==b.Id&&r.Opcode==27)<Array.FindIndex(entryFrames,r=>r.Opcode==16),"C16 was published before follower selector context");
            Check(Array.FindLastIndex(entryFrames,r=>r.Opcode==28)<Array.FindIndex(entryFrames,r=>r.Opcode==29),"A room reached the client before all maze contexts were published");
            var projections=new[]{a,b}.Select(p=>new NativeDungeonRoom(sent.Single(r=>r.Session==p.Id&&r.Opcode==29).Body)).ToArray();
            Check(projections.All(room=>room.PartySlot==NativeDungeonRoom.AllPartyMembers)&&projections[0].Seed==projections[1].Seed&&projections[0].Actors.Select(m=>m.NativeId).SequenceEqual(projections[1].Actors.Select(m=>m.NativeId)),"Published client worlds or room scopes differ");
            run.Request(a,37,[1]);await ExpectRefusal(37,1);
            run.Request(a,37,new byte[16]);await Task.Delay(30);Check(!commands.Any(r=>r.Opcode==37),"Native loading was committed before the second client receipt");run.Request(b,37,new byte[16]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Active);
            foreach(var peer in new[]{a,b}){var rows=sent.Where(r=>r.Session==peer.Id).ToArray();int lastState=Array.FindLastIndex(rows,r=>r.Opcode==3);int loadFinish=Array.FindIndex(rows,r=>r.Opcode==30);Check(lastState>loadFinish,"Room state was not committed after native loading finished");}
            Check(run.Request(a,121,[1,0,0,0]),"Frozen dungeon leader transfer escaped to the town owner");await Until(()=>sent.Any(r=>r.Class==1&&r.Opcode==121&&r.Body[0]==0));Check(!commands.Any(r=>r.Opcode==121),"Frozen dungeon leader transfer reached native state");
            var monster=projections[0].Actors[0].NativeId;run.Request(a,39,NativeDeathReport.Diagnostic(monster,3));run.Request(b,39,NativeDeathReport.Diagnostic(monster,5));await Until(()=>sent.Count(r=>r.Class==1&&r.Opcode==39)==2);
            Check(commands.Count(r=>r.Opcode==39)==2&&sent.Where(r=>r.Opcode==38).All(r=>BinaryPrimitives.ReadUInt16LittleEndian(r.Body)==monster),"Death fanout duplicated a private effect or leaked a native actor key");
            var privateA=new NativeGroundNotice(sent.Single(r=>r.Session==a.Id&&r.Opcode==38).Body).Keys.Single();var privateB=new NativeGroundNotice(sent.Single(r=>r.Session==b.Id&&r.Opcode==38).Body).Keys.Single();Check(privateA!=privateB&&privateA!=monster&&privateB!=monster,"Private member item identities alias");
            run.Request(a,43,[1]);await ExpectRefusal(43,1);
            var pickup=new byte[24];BinaryPrimitives.WriteUInt32LittleEndian(pickup,privateA);run.Request(b,43,pickup);await Until(()=>sent.Any(r=>r.Session==b.Id&&r.Class==1&&r.Opcode==43&&r.Body[0]==0));Check(!commands.Any(r=>r.Opcode==43),"Foreign private pickup reached native storage");
            BinaryPrimitives.WriteUInt32LittleEndian(pickup,privateB);run.Request(b,43,pickup);await Until(()=>sent.Any(r=>r.Session==b.Id&&r.Class==0&&r.Opcode==39));Check(commands.Count(r=>r.Opcode==43)==1&&BinaryPrimitives.ReadUInt32LittleEndian(commands.Single(r=>r.Opcode==43).Body)==3,"Private pickup did not route only to its native owner");Check(sent.Single(r=>r.Session==b.Id&&r.Class==0&&r.Opcode==39).Body.SequenceEqual(NativeGroundNoticeTests.ObservedGold((ushort)privateB,5,17,1)),"Private currency did not target the actual party slot");
            run.Request(a,45,[1]);await ExpectRefusal(45,1);
            run.Request(a,45,new byte[112]);await ExpectRefusal(45,2);
            run.Request(a,42,[1]);await ExpectRefusal(42,1);
            run.Request(a,42,[]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Returned&&sent.Count(r=>r.Opcode==24)==2);Check(commands.Count(r=>r.Opcode==42)==2&&disconnects==0,"Normal shared retirement lost town packets or closed a member");
            Check(run.Native(a,0,246,[1]),"Returned native event escaped before detach");await blocked.Task.WaitAsync(TimeSpan.FromSeconds(3));Check(run.Native(b,0,246,[2]),"Queued returned native event escaped before detach");
            run.Abort("normal party leave");Check(!a.NativeDrain.IsCompleted&&!b.NativeDrain.IsCompleted,"Native bypass was released before queued town frames drained");Check(!run.Native(a,0,246,[3]),"Detached owner kept consuming native traffic");
            release.TrySetResult();await a.NativeDrain.WaitAsync(TimeSpan.FromSeconds(3));Check(sent.Where(r=>r.Opcode==246).Select(r=>r.Body[0]).SequenceEqual(new byte[]{1,2}),"Normal detach lost or reordered queued native town frames");
        }finally{previousPublisher.TrySetResult();release.TrySetResult();run.Abort("unit fixture completed");await run.Completion;}
        Check(ended==1&&disconnects==0,"A normal returned party detached by disconnecting another player");
        int nativeEntries=commands.Count(r=>r.Opcode==16);
        run=new(a,[(a,0),(b,1)],_=>{},_=>Interlocked.Increment(ref ended));
        try
        {
            run.Start(new byte[8]);
            await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Selected);
            Check(run.TryCloseUnenteredSelection("member left before entering"),"Open dungeon selector did not detach");
            await run.Completion.WaitAsync(TimeSpan.FromSeconds(3));
            Check(disconnects==0&&ended==2&&commands.Count(r=>r.Opcode==16)==nativeEntries,"Leaving an open selector disconnected a player or entered a dungeon");
            Check(!run.Request(a,16,new byte[32]),"Closed selector retained control of the native route");
        }
        finally{run.Abort("selector fixture completed");await run.Completion;}
        sent.Clear();commands.Clear();
        run=new(a,[(a,0),(b,1)],_=>{},_=>Interlocked.Increment(ref ended));
        try
        {
            run.Start(new byte[8]);
            await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Selected);
            run.Request(a,16,[3,..new byte[31]]);
            await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Loading);
            run.Request(a,37,new byte[16]);run.Request(b,37,new byte[16]);
            await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Active);
            a.Closed=true;
            run.MemberDisconnected(a);
            run.Request(b,39,NativeDeathReport.Diagnostic(new NativeDungeonRoom(sent.Single(r=>r.Session==b.Id&&r.Opcode==29).Body).Actors[0].NativeId,5));
            await Until(()=>sent.Any(r=>r.Session==b.Id&&r.Class==1&&r.Opcode==39&&r.Body is [1]));
            Check(disconnects==0&&run.CurrentStage==SharedDungeonSession.Stage.Active&&!commands.Any(r=>r.Opcode==42),"Leader disconnect returned the survivor or blocked another kill");
            run.Request(b,42,[]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Returned);
            Check(commands.Where(r=>r.Opcode==42).Select(r=>r.Session).SequenceEqual([b.Id]),"The remaining player did not inherit retirement control");
        }
        finally{run.Abort("disconnect fixture completed");await run.Completion;}
        a.Closed=false;
        sent.Clear();commands.Clear();
        holdDeath=true;
        run=new(a,[(a,0),(b,1)],_=>{},_=>Interlocked.Increment(ref ended));
        try
        {
            run.Start(new byte[8]);
            await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Selected);
            run.Request(a,16,[3,..new byte[31]]);
            await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Loading);
            run.Request(a,37,new byte[16]);run.Request(b,37,new byte[16]);
            await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Active);
            var room=new NativeDungeonRoom(sent.Single(r=>r.Session==a.Id&&r.Opcode==29).Body);
            run.Request(a,39,NativeDeathReport.Diagnostic(room.Actors[0].NativeId,3));
            await Until(()=>publishSurvivorDeath is not null&&commands.Count(r=>r.Opcode==39)==2);
            failMateWrite=true;
            Check(run.Native(b,0,37,new byte[8]),"Dropped recipient's queued packet escaped the session");
            await Until(()=>disconnects==1);
            Check(run.CurrentStage==SharedDungeonSession.Stage.Active&&!commands.Any(r=>r.Opcode==42),"A failed write forced the remaining member out of the room");
            publishSurvivorDeath!();
            await Until(()=>sent.Any(r=>r.Class==1&&r.Opcode==39&&r.Body is [1]));
            run.Request(a,42,[]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Returned&&sent.Any(r=>r.Opcode==24));
            var survivor=sent.Where(r=>r.Session==a.Id).ToArray();
            int deathNotice=Array.FindIndex(survivor,r=>r.Class==0&&r.Opcode==38);
            int deathAck=Array.FindIndex(survivor,r=>r.Class==1&&r.Opcode==39&&r.Body is [1]);
            int returnAck=Array.FindIndex(survivor,r=>r.Class==1&&r.Opcode==42);
            Check(deathNotice>=0&&deathAck>deathNotice&&returnAck>deathAck,"Native death receipts did not drain before return");
            Check(disconnects==1&&commands.Where(r=>r.Opcode==42).Select(r=>r.Session).SequenceEqual([a.Id])&&
                survivor.Any(r=>r.Class==0&&r.Opcode==24),"Pending effects prevented the survivor's native return");
        }
        finally{run.Abort("in-flight effect fixture completed");await run.Completion;}
        b.Closed=false;failMateWrite=false;holdDeath=false;holdRevive=true;
        sent.Clear();commands.Clear();
        run=new(a,[(a,0),(b,1)],_=>{},_=>Interlocked.Increment(ref ended));
        try
        {
            run.Start(new byte[8]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Selected);
            run.Request(a,16,[3,..new byte[31]]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Loading);
            run.Request(a,37,new byte[16]);run.Request(b,37,new byte[16]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Active);
            run.Request(a,40,new byte[16]);await Until(()=>sent.Count(r=>r.Class==0&&r.Opcode==32&&r.Body[2]==0)==2);
            run.Request(a,40,new byte[16]);run.Request(a,41,[3,..new byte[7]]);await Until(()=>publishReviveAck is not null);
            run.Request(a,41,[3,..new byte[7]]);b.Closed=true;run.MemberDisconnected(b);
            run.Native(a,0,246,[7]);await Until(()=>sent.Any(r=>r.Opcode==246));
            Check(commands.Count(r=>r.Opcode==40)==1&&commands.Count(r=>r.Opcode==41)==1&&!commands.Any(r=>r.Opcode==42),"Duplicate life operation committed or survivor retired before revival");
            publishReviveAck!();await Until(()=>sent.Any(r=>r.Class==1&&r.Opcode==41));
            Check(!commands.Any(r=>r.Opcode==42),"Revival acknowledgement bypassed pending native alive state");
            publishReviveState!();await Until(()=>sent.Any(r=>r.Opcode==32&&r.Body[2]==1));
            Check(run.CurrentStage==SharedDungeonSession.Stage.Active&&!commands.Any(r=>r.Opcode==42),"Completing a revival after departure returned the survivor");
            run.Request(a,42,[]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Returned);
            var survivor=sent.Where(r=>r.Session==a.Id).ToArray();
            int alive=Array.FindIndex(survivor,r=>r.Class==0&&r.Opcode==32&&r.Body[2]==1);
            int returned=Array.FindIndex(survivor,r=>r.Class==1&&r.Opcode==42);
            Check(alive>=0&&returned>alive&&commands.Count(r=>r.Opcode==42)==1&&disconnects==1,"Revival receipts did not drain before survivor return");
        }
        finally{run.Abort("in-flight revival fixture completed");await run.Completion;}
        b.Closed=false;sent.Clear();commands.Clear();
        run=new(a,[(a,0),(b,1)],_=>{},_=>Interlocked.Increment(ref ended));
        try
        {
            run.Start(new byte[8]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Selected);
            run.Request(a,16,[3,..new byte[31]]);await Until(()=>sent.Count(r=>r.Opcode==29)==2);
            run.Request(a,37,new byte[16]);
            Check(run.Request(b,132,[]),"Cancelling loading escaped the shared room owner");
            await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Returned&&sent.Count(r=>r.Opcode==24)==2);
            Check(disconnects==1&&!commands.Any(r=>r.Opcode==37)&&commands.Where(r=>r.Opcode==42).Select(r=>r.Session).SequenceEqual([a.Id,b.Id]),
                "Cancelling a partial load did not return both members to town without disconnecting them");
        }
        finally{run.Abort("loading cancellation fixture completed");await run.Completion;}
        Console.WriteLine(JsonSerializer.Serialize(new{sharedDungeonLifePassed=true,deathBroadcast=true,duplicateLifeCommandsSuppressed=true,revivalAckWaitsForNativeAliveState=true,survivorWaitsForRevival=true}));
        bool rejected=false;var outsider=Make(7,42);try{_ =new SharedDungeonSession(a,[(a,0),(outsider,1)],_=>{},_=>{});}catch(InvalidDataException){rejected=true;}Check(rejected,"Ordinary player entered reserved-account shared diagnostics");
        Console.WriteLine(JsonSerializer.Serialize(new{sharedDungeonSessionPassed=true,orderedNativePublisher=true,entryBarrier=true,clientAndNativeLoadBarriers=true,sharedActorRewrite=true,duplicatePrivateEffectsRejected=true,privateDropAndPickup=true,foreignPrivatePickupRejected=true,actualGoldPartySlot=true,unsupportedNavigationBlocked=true,retirementTownPacketsRetained=true,normalDetachKeepsPlayersConnected=true,queuedTownFramesDrainedBeforeBypass=true,nextAdmissionWaitsForPreviousPublisher=true,dungeonLeaderFrozen=true,rejectedRequestsKeepPartyConnected=true,survivorContinuesAfterLeaderDisconnect=true,survivorWaitsForInFlightDeath=true,reservedAccountsOnly=true,publicEnabled=false}));

        async Task ExpectRefusal(ushort opcode,int count){
            await Until(()=>sent.Count(r=>r.Session==a.Id&&r.Class==1&&r.Opcode==opcode&&r.Body is [0, ..])==count);
            Check(disconnects==0&&!commands.Any(r=>r.Opcode==opcode),"Rejected request disconnected the party or reached native gameplay");
        }
    }
}
