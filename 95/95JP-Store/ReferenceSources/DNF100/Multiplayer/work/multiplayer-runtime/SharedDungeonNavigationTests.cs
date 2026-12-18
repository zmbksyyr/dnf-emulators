using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class SharedDungeonNavigationTests
{
    internal static NativeDungeonRoom[][] Fixtures(bool quest=false)
    {
        using var doc=JsonDocument.Parse(typeof(SharedDungeonNavigationTests).Assembly.GetManifestResourceStream(quest?"Dnf100.NativeQuestNavigationFixture":"Dnf100.NativeNavigationFixture")!);
        return doc.RootElement.GetProperty("members").EnumerateArray().Select(m=>m.GetProperty("rooms").EnumerateArray().Select(r=>new NativeDungeonRoom(Convert.FromHexString(r.GetProperty("roomHex").GetString()!))).ToArray()).ToArray();
    }
    internal static async Task Run(bool quest=false)
    {
        CertifiedDungeon3.TestDoors();
        var fixtures=Fixtures(quest);int roomCount=fixtures[0].Length;
        var info=new byte[48];info[0]=3;info[7]=quest?(byte)1:(byte)0;var layout=CertifiedDungeon3.Select(info);
        var sent=new ConcurrentQueue<(Guid Session,byte Class,ushort Opcode,byte[] Body)>();var commands=new ConcurrentQueue<(Guid Session,ushort Opcode,byte[] Body)>();int disconnects=0;
        var withheld=new ConcurrentQueue<Action>();
        MirrorPeer Make(ushort actor,uint mid){MirrorPeer? p=null;p=new MirrorPeer(Guid.NewGuid(),rows=>{foreach(var row in rows)sent.Enqueue((p!.Id,0,row.Opcode,row.Body.ToArray()));return Task.CompletedTask;}){Actor=actor,NativeRoutingKey=mid,Disconnect=()=>Interlocked.Increment(ref disconnects)};p.Reply=(op,body)=>{sent.Enqueue((p.Id,1,op,body.ToArray()));return Task.CompletedTask;};return p;}
        var a=Make(3,1906110601);var b=Make(5,1906110602);SharedDungeonSession? run=null;
        foreach(var (peer,index) in new[]{(a,0),(b,1)}){
            int current=0;var enteredRooms=new HashSet<int>{0};var dead=new HashSet<ushort>();
            peer.NativeCommand=(op,body)=>{
                commands.Enqueue((peer.Id,op,body.ToArray()));void Native(byte classification,ushort opcode,byte[] bytes){if(!run!.Native(peer,classification,opcode,bytes))throw new Exception("Native navigation response escaped its shared owner");}
                switch(op){
                    case 15:Native(0,27,new byte[8]);break;
                    case 16:Native(1,16,[1]);Native(0,28,info);Native(0,29,fixtures[index][0].CopyLogical());break;
                    case 37:Native(1,37,[1]);Native(0,30,new byte[8]);break;
                    case 39:
                        var request=new NativeDeathReport(body);var monster=fixtures[index][current].Actors.Single(m=>m.NativeId==request.Entity);
                        bool cleanup=!quest&&current==roomCount-1&&monster.Type==0&&request.Killer==ushort.MaxValue;
                        if(request.Killer!=peer.Actor&&!cleanup||!dead.Add(monster.NativeId))throw new Exception("A native effect was misrouted or duplicated");
                        var death=new byte[]{0,0,0,0,0,0,255,0,0};BinaryPrimitives.WriteUInt16LittleEndian(death,monster.NativeId);
                        if(quest&&current==roomCount-1&&monster.Type==0){withheld.Enqueue(()=>{Native(1,39,[1]);Native(0,38,death);});break;}
                        Native(1,39,[1]);Native(0,38,death);
                        if(monster.Type==3){var confirmation=new byte[]{1,1,0,0};BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),monster.NativeId);Native(0,115,confirmation);}
                        var definition=CertifiedDungeon3.Check(fixtures[index][current],layout);if(definition.Boss&&(quest?monster.Type==3:fixtures[index][current].Actors.Where(m=>m.Definition<definition.RequiredActors).All(m=>dead.Contains(m.NativeId))))Native(0,31,[]);break;
                    case 46:
                        var row=new byte[16];row[8]=1;BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(9),peer.Actor);
                        Native(0,34,row);Native(0,35,new byte[257]);break;
                    case 45:
                        current=Array.FindIndex(fixtures[index],r=>body[0]==r.X&&body[1]==r.Y);if(current<0)throw new Exception("Native movement target differs");Native(1,45,[1]);if(enteredRooms.Add(current))Native(0,29,fixtures[index][current].CopyLogical());else{var revisit=new byte[16];fixtures[index][current].CopyLogical().AsSpan(0,13).CopyTo(revisit);revisit[15]=255;Native(0,29,revisit);}break;
                    case 42:Native(1,42,[1]);Native(0,23,TownMirrorTests.Placement(peer.Actor,38,2));Native(0,24,TownMirrorTests.ActorList(peer.Actor,38,2));break;
                }return Task.CompletedTask;
            };
        }
        run=new(a,[(a,0),(b,1)],_=>{},_=>{});
        async Task Until(Func<bool> condition){using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(4));while(!condition())await Task.Delay(5,timer.Token);}
        void Check(bool value,string message){if(!value)throw new Exception(message);}
        int reports=0,reloads=0;ushort? lastDeath=null;var seen=new HashSet<ushort>();var previousRooms=new Dictionary<(byte,byte),NativeDungeonRoom>();
        try{
            run.Start(new byte[8]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Selected);var enter=new byte[32];BinaryPrimitives.WriteUInt32LittleEndian(enter,3);run.Request(a,16,enter);
            for(int roomIndex=0;roomIndex<roomCount;roomIndex++){
                await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Loading&&sent.Count(r=>r.Opcode==29)==2*(roomIndex+1+reloads));
                var projections=new[]{a,b}.Select(p=>new NativeDungeonRoom(sent.Last(r=>r.Session==p.Id&&r.Opcode==29).Body)).ToArray();
                Check(projections[0].SameWorld(projections[1])&&projections[0].Seed==projections[1].Seed&&projections[0].Actors.Select(m=>m.NativeId).SequenceEqual(projections[1].Actors.Select(m=>m.NativeId)),"Shared new-room identity differs");
                foreach(var actor in projections[0].Actors)Check(seen.Add(actor.NativeId),"A new room reused an earlier world identity");
                previousRooms.Add((projections[0].X,projections[0].Y),projections[0]);
                run.Request(a,37,new byte[16]);run.Request(b,37,new byte[16]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Active);
                if(lastDeath.HasValue){int nativeBefore=commands.Count(r=>r.Opcode==39);int repliesBefore=sent.Count(r=>r.Class==1&&r.Opcode==39);run.Request(a,39,NativeDeathReport.Diagnostic(lastDeath.Value,3));await Until(()=>sent.Count(r=>r.Class==1&&r.Opcode==39)==repliesBefore+1);Check(commands.Count(r=>r.Opcode==39)==nativeBefore,"An earlier room's death reached the new native room");reports++;}
                if(roomIndex==0){var premature=new byte[112];premature[0]=1;premature[1]=1;run.Request(a,45,premature);await Until(()=>sent.Any(r=>r.Class==1&&r.Opcode==45));Check(!commands.Any(r=>r.Opcode==45),"Uncleared room movement reached native carriers");}
                var definition=CertifiedDungeon3.Check(projections[0],layout);
                bool automatic=!quest&&definition.Boss;
                foreach(var monster in projections[0].Actors.Where(m=>m.Definition<definition.RequiredActors&&(!automatic||m.Type==3))){
                    bool late=quest&&definition.Boss&&monster.Type==0;
                    if(late)await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Cleared&&sent.Count(r=>r.Opcode==31)==2);
                    run.Request(a,39,NativeDeathReport.Diagnostic(monster.NativeId,3));run.Request(b,39,NativeDeathReport.Diagnostic(monster.NativeId,5));
                    if(late){
                        await Until(()=>withheld.Count==2);
                        run.Request(a,46,NativeSettlementProjection.DiagnosticResult(3));run.Request(b,46,NativeSettlementProjection.DiagnosticResult(5));
                        await Task.Delay(25);Check(!commands.Any(r=>r.Opcode==46),"Settlement overtook an accepted late native death");
                        while(withheld.TryDequeue(out var receipt))receipt();
                        await Until(()=>sent.Count(r=>r.Opcode==35)==2);
                    }
                    reports+=2;await Until(()=>sent.Count(r=>r.Class==1&&r.Opcode==39)==reports);lastDeath=monster.NativeId;
                }
                if(roomIndex==1)foreach(var target in new[]{(X:(byte)0,Y:(byte)1),(X:(byte)1,Y:(byte)1)}){
                    int before=sent.Count(r=>r.Opcode==29),nativeDeaths=commands.Count(r=>r.Opcode==39);var movement=new byte[112];movement[0]=target.X;movement[1]=target.Y;run.Request(a,45,movement);
                    await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Loading&&sent.Count(r=>r.Opcode==29)==before+2);reloads++;
                    foreach(var peer in new[]{a,b}){var cached=sent.Last(r=>r.Session==peer.Id&&r.Opcode==29).Body;Check(cached.Length==16&&cached[0]==target.X&&cached[1]==target.Y&&cached[13]==0&&cached[15]==NativeDungeonRoom.AllPartyMembers&&BinaryPrimitives.ReadUInt32LittleEndian(cached.AsSpan(3))==previousRooms[(target.X,target.Y)].Seed,"Cached-room projection recreated actors, seed or room scope");}
                    int loads=commands.Count(r=>r.Opcode==37);run.Request(a,37,new byte[16]);await Task.Delay(20);Check(commands.Count(r=>r.Opcode==37)==loads,"Cached native loading bypassed the second-client barrier");run.Request(b,37,new byte[16]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Active);
                    run.Request(a,39,NativeDeathReport.Diagnostic(lastDeath!.Value,3));reports++;await Until(()=>sent.Count(r=>r.Class==1&&r.Opcode==39)==reports);Check(commands.Count(r=>r.Opcode==39)==nativeDeaths,"Revisiting a cleared room duplicated a native death effect");
                }
                if(roomIndex<roomCount-1){var next=fixtures[0][roomIndex+1];var movement=new byte[112];movement[0]=next.X;movement[1]=next.Y;run.Request(a,45,movement);}
                else{
                    await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Cleared&&sent.Count(r=>r.Class==0&&r.Opcode==31)==2);
                    if(automatic)Check(commands.Count(r=>r.Opcode==39&&new NativeDeathReport(r.Body).Killer==ushort.MaxValue)==14,"Remaining boss-room monsters were not retired exactly once on each carrier");
                    foreach(var target in new[]{a,b}){var confirmation=sent.Single(r=>r.Session==target.Id&&r.Opcode==115);var worldBoss=projections[0].Actors.Single(m=>m.Type==3);Check(BinaryPrimitives.ReadUInt16LittleEndian(confirmation.Body.AsSpan(2))==worldBoss.NativeId,"Boss confirmation leaked a native actor key");}
                    if(!quest){int nativeBefore=commands.Count(r=>r.Opcode==39);var attached=projections[0].Actors.First(m=>m.Attached);run.Request(a,39,NativeDeathReport.Diagnostic(attached.NativeId,3));reports++;await Until(()=>sent.Count(r=>r.Class==1&&r.Opcode==39)==reports);Check(commands.Count(r=>r.Opcode==39)==nativeBefore,"Late attached death reached a completed native run");}
                }
            }
            Check(commands.Count(r=>r.Opcode==45)==(roomCount+1)*2&&commands.Count(r=>r.Opcode==39)==(quest?58:54),"Cross-room native effect/move counts differ");run.Request(a,42,[]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Returned&&sent.Count(r=>r.Opcode==24)==2);Check(disconnects==0,"Normal full-route retirement closed a client");
        }finally{run.Abort("navigation test completed");await run.Completion;}
        Console.WriteLine(JsonSerializer.Serialize(new{sharedDungeonNavigationPassed=true,rooms=roomCount,maze=layout.Id,cachedRoomRevisits=reloads,sharedWorldActors=seen.Count,nativeKillConsumers=quest?58:54,nativeRoomMoves=(roomCount+1)*2,cachedRoomKeepsSeedAndWorldActors=true,cachedRoomLoadingBarrier=true,sceneHighWaterPreserved=true,earlyMoveRejected=true,latePreviousRoomDeathIdempotent=true,lateAttachedDeathAfterClearIsolated=!quest,lateNativeDeathBeforeSettlement=quest,bossConfirmationActorRewritten=true,bothNativeClearReceiptsRequired=true,retirementTownPacketsRetained=true,productionEnabled=false}));
    }
}
