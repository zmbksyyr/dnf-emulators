using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class SharedPassiveObjectTests
{
    internal static byte[] Report(uint code,ushort nonce=1)
    {
        var body=new byte[70];BinaryPrimitives.WriteUInt32LittleEndian(body,code);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),ushort.MaxValue);body[37]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(39),nonce);return NativeDeathReport.Seal(body);
    }
    internal static async Task Run()
    {
        var ledger=new SharedPassiveObjects();var world=Guid.NewGuid();var report=new NativePassiveDeathReport(Report(3));
        Check(SharedPassiveObjects.Capacity(58548,3)==1,"Actual PVF object capacity differs");
        Check(ledger.Report(world,58548,report,false,out _)==null,"Unadmitted reporter created a scene event");
        var fact=ledger.Report(world,58548,report,true,out bool fresh);Check(fact is not null&&fresh,"Host object event absent");
        Check(ledger.Report(world,58548,report,true,out fresh)==fact&&!fresh,"Duplicate report created a new source");
        Check(ledger.Report(world,58548,report,false,out _)==null,"Unadmitted reporter reused a completed source");
        Check(ledger.Report(world,58548,new(Report(3,2)),true,out _)==null,"Object source quota exceeded");
        Check(ledger.Report(Guid.NewGuid(),58548,report,true,out fresh) is not null&&fresh,"A new world inherited the previous world's source quota");
        Check(ledger.Report(world,999999,report,true,out _)==null,"Report changed its current map");
        await Session(false);await Session(true);
        Console.WriteLine(JsonSerializer.Serialize(new{sharedPassiveObjectsPassed=true,pvfSourceBound=true,admittedMemberMayReport=true,
            replayIdempotent=true,monsterAndPassiveFifo=true,ackWaitsForNativeDrain=true,userRosterCannotSatisfyFence=true,
            nativeClearWaitsForEffects=true,survivorWaitsForPassiveDrain=true,publicEnabled=false,nativeExeVerified=false}));
    }
    private static async Task Session(bool disconnect)
    {
        var fixtures=SharedDungeonWorldTests.Fixture();
        var sent=new ConcurrentQueue<(Guid Peer,byte Kind,ushort Op,byte[] Body)>();
        var commands=new ConcurrentQueue<(Guid Peer,ushort Op,byte[] Body)>();
        var barriers=new Dictionary<Guid,ConcurrentQueue<Action>>();int closed=0;
        MirrorPeer Make(ushort actor,uint mid)
        {
            MirrorPeer? p=null;p=new(Guid.NewGuid(),rows=>{foreach(var r in rows)sent.Enqueue((p!.Id,0,r.Opcode,r.Body.ToArray()));return Task.CompletedTask;})
                {Actor=actor,NativeRoutingKey=mid,Disconnect=()=>Interlocked.Increment(ref closed)};
            p.Reply=(op,b)=>{sent.Enqueue((p.Id,1,op,b.ToArray()));return Task.CompletedTask;};barriers[p.Id]=new();return p;
        }
        var a=Make(3,1906110601);var b=Make(5,1906110602);SharedDungeonSession? run=null;
        foreach(var (peer,index) in new[]{(a,0),(b,1)})peer.NativeCommand=(op,body)=>
        {
            commands.Enqueue((peer.Id,op,body.ToArray()));
            void Native(byte kind,ushort code,byte[] value){if(!run!.Native(peer,kind,code,value))throw new IOException("Passive native response escaped session");}
            switch(op)
            {
                case 15:Native(0,27,new byte[8]);break;
                case 16:var info=new byte[48];info[0]=3;Native(1,16,[1]);Native(0,28,info);Native(0,29,fixtures[index].CopyLogical());break;
                case 37:Native(1,37,[1]);Native(0,30,new byte[8]);break;
                case 39:
                    Native(1,39,[1]);
                    if(!NativePassiveDeathReport.IsCandidate(body))
                    {
                        var death=new NativeDeathReport(body);var notice=new byte[9];
                        BinaryPrimitives.WriteUInt16LittleEndian(notice,(ushort)death.Entity);notice[6]=255;Native(0,38,notice);
                    }
                    break;
                case 8:barriers[peer.Id].Enqueue(()=>Native(0,2,[2,..new byte[15]]));break;
                case 42:Native(1,42,[1]);Native(0,24,TownMirrorTests.ActorList(peer.Actor,38,2));break;
            }
            return Task.CompletedTask;
        };
        run=new(a,[(a,0),(b,1)],_=>{},_=>{});
        try
        {
            run.Start(new byte[8]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Selected);
            run.Request(a,16,[3,..new byte[31]]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Loading);
            run.Request(a,37,new byte[16]);run.Request(b,37,new byte[16]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Active);
            var room=new NativeDungeonRoom(sent.Single(s=>s.Peer==a.Id&&s.Op==29).Body);
            Check(room.Map==58548,"Passive fixture map differs");
            run.Request(a,8,[255,255,2,0,0,0,0,0]);await Until(()=>barriers[a.Id].Count==1);
            var passive=Report(3);run.Request(b,39,passive);run.Request(a,39,passive);
            await Until(()=>barriers[a.Id].Count==2&&barriers[b.Id].Count==1);
            Check(Successes()==0,"Passive ACK published before native completion");
            if(disconnect)
            {
                b.Closed=true;run.MemberDisconnected(b);
                Check(!commands.Any(c=>c.Op==42),"Survivor returned before passive drain");
                Release(a);await Until(()=>sent.Any(s=>s.Peer==a.Id&&s.Kind==0&&s.Op==2));
                Check(!commands.Any(c=>c.Op==42),"User roster satisfied passive fence");
                Release(a);await Until(()=>Successes()==1);
                Check(run.CurrentStage==SharedDungeonSession.Stage.Active&&!commands.Any(c=>c.Op==42),"Passive drain returned the surviving member");
                run.Request(a,42,[]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Returned);
                Check(closed==0&&Successes()==1,"Survivor lost its drained receipt");return;
            }
            run.Request(a,39,NativeDeathReport.Diagnostic(room.Actors[0].NativeId,3));
            run.Request(a,42,[]);await Until(()=>sent.Any(s=>s.Kind==1&&s.Op==42&&s.Body is [0,..]));
            Check(commands.Count(c=>c.Op==39)==2,"Monster overtook outstanding passive fence");
            Release(a);await Until(()=>sent.Any(s=>s.Kind==0&&s.Op==2));
            Check(Successes()==0&&commands.Count(c=>c.Op==39)==2,"Old user roster completed an internal fence");
            Release(a);await Until(()=>commands.Count(c=>c.Op==39)==3&&sent.Any(s=>s.Kind==0&&s.Op==38));
            Check(Successes()==0,"First member completed the whole party effect");
            run.Native(a,0,31,[]);run.Native(b,0,31,[]);
            // Marker is ordered after both native clear events in the mailbox.
            run.Native(a,0,246,[59]);await Until(()=>sent.Any(s=>s.Op==246));
            Check(run.CurrentStage==SharedDungeonSession.Stage.Active&&!sent.Any(s=>s.Op==31),"Native clear escaped the effect barrier");
            Release(b);await Until(()=>Successes()==3&&run.CurrentStage==SharedDungeonSession.Stage.Cleared);
            Check(sent.Count(s=>s.Kind==0&&s.Op==2)==1&&commands.Count(c=>c.Op==39)==4,"Internal fence leaked or duplicated C39");
            run.Request(a,39,passive);await Until(()=>Successes()==4);
            Check(commands.Count(c=>c.Op==39)==4,"Completed object replay was dispatched again");
            run.Request(a,39,Report(3,2));run.Request(b,39,Report(109035566));run.Request(a,39,Report(2147483647));
            await Until(()=>sent.Count(s=>s.Kind==1&&s.Op==39&&s.Body is [0,..])==3);
            Check(commands.Count(c=>c.Op==39)==4&&closed==0,"Invalid source reached native storage or disconnected the party");
            run.Request(a,42,[]);await Until(()=>run.CurrentStage==SharedDungeonSession.Stage.Returned);run.Abort("passive test completed");
            await run.Completion;Check(closed==0,"Normal passive retirement disconnected a client");
        }
        finally{run.Abort("passive test cleanup");await run.Completion;}
        int Successes()=>sent.Count(s=>s.Kind==1&&s.Op==39&&s.Body is [1,..]);
        void Release(MirrorPeer peer){if(!barriers[peer.Id].TryDequeue(out var callback))throw new IOException("Missing native roster response");callback();}
    }
    private static async Task Until(Func<bool> done){using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(3));while(!done())await Task.Delay(5,limit.Token);}
    private static void Check(bool value,string message){if(!value)throw new InvalidDataException(message);}
}
