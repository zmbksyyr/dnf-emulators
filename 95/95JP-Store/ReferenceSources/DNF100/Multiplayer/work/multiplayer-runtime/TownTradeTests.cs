using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class TownTradeTests
{
    internal static async Task Run()
    {
        await Offers();await ItemOffers();await NativeChange();await Reselection();await Settlement(0);await Settlement(1);await Settlement(2);
        await Settlement(0,crossArea:true);
        Console.WriteLine(JsonSerializer.Serialize(new{reservedTradePassed=true,originalInvitationToken=true,native153ByteGoldRow=true,incrementalOfferAndWithdrawal=true,overdraftRejected=true,
            twoLocksBeforeConfirmation=true,registerFinish642=true,duplicateLockIdempotent=true,ownConfirmationStatePublished=true,duplicateConfirmationRejected=true,lockedOfferImmutable=true,nativeWalletChangeCancels=true,
            finishBeforeNativeInventory=true,knownRejectionCancels=true,unknownCommitDisconnectsBoth=true,selectionChangeCancels=true,oldConfirmationRejected=true,publicTradeEnabled=false}));
    }
    private static async Task ItemOffers()
    {
        var f=await Fixture.Create(0,true);try{
            await f.Open();await f.Call(f.A,19,NativeTradeOfferBookTests.Move(9,12348,1));
            if(f.LastAck(3,19)[0]!=1||f.LastAck(3,19)[9]!=3||f.Frames.Last(x=>x.Peer==5&&x.Op==15).Body[100]!=203)throw new Exception("Game item quote did not preserve the full native row");
            await f.Call(f.A,19,NativeTradeOfferBookTests.Move(3,12349,1,true,10));if(f.LastAck(3,19)[0]!=0)throw new Exception("Game item withdrawal accepted a different item");
            await f.Call(f.A,19,NativeTradeOfferBookTests.Move(3,12348,1,true,10));if(f.LastAck(3,19)[0]!=1||f.LastAck(3,19)[9]!=9||U32(f.Frames.Last(x=>x.Peer==5&&x.Op==15).Body,2)!=uint.MaxValue)throw new Exception("Game withdrawal did not clear the peer quote");
            await f.Call(f.A,19,NativeTradeOfferBookTests.Move(9,12348,1));await f.Call(f.A,24,State(5));
            await f.Call(f.A,19,NativeTradeOfferBookTests.Move(3,12348,1,true,9));if(f.LastAck(3,19)[0]!=0)throw new Exception("Locked game item quote changed");
            await f.Call(f.B,24,State(0));
            var cancelled=f.Frames.Last(x=>x.Peer==3&&x.Op==16).Body;
            if(cancelled.Length!=7||cancelled[0]!=1||cancelled[2]!=3||cancelled[4]!=0||cancelled[5]!=9||f.Commits!=0)throw new Exception("Game cancellation did not restore its original item slot");
            var refresh=f.Frames.Last(x=>x.Peer==3&&x.Op==13).Body;
            if(BinaryPrimitives.ReadUInt16LittleEndian(refresh.AsSpan(3))!=3||U32(refresh,11)!=100)throw new Exception("Game cancellation lost the native inventory refresh");
            await f.Open();await f.Call(f.A,19,NativeTradeOfferBookTests.Move(65,77,14));
            var changed=NativeTradeOfferBookTests.Bag(3);changed[5+153+100]++;
            await f.Mirror.Server(f.A,0,13,changed);
            if(f.Frames.Count(x=>x.Peer==3&&x.Op==16)!=2||f.Commits!=0||f.Frames.Last(x=>x.Peer==3&&x.Op==13).Body[5+153+100]!=204)
                throw new Exception("Native item mutation did not cancel the old quote with the new authoritative row");
        }finally{await f.Close();}
    }
    private static async Task Offers()
    {
        var f=await Fixture.Create(0);try
        {
            await f.Open();
            if(await f.Mirror.Request(f.A,1270,[])||await f.Mirror.Request(f.B,1715,new byte[24])||
                f.Frames.Any(x=>x.Op==16))throw new Exception("Stock heartbeat was intercepted or cancelled the open trade");
            var accepted=f.Frames.Last(x=>x.Peer==3&&x.Kind==0&&x.Op==8).Body;
            if(accepted.Length!=12||U32(accepted,3)!=0x12345678||accepted[2]!=1)throw new Exception("Trade acceptance lost original invite token");
            await f.Call(f.A,19,Move(101));if(f.LastAck(3,19)[0]!=0)throw new Exception("Gold overdraft accepted");
            await f.Call(f.A,19,Move(11));await f.Call(f.A,19,Move(4,true));
            var offered=f.Frames.Last(x=>x.Peer==5&&x.Kind==0&&x.Op==15).Body;
            if(offered.Length!=153||U32(offered,6)!=7||f.Commits!=0)throw new Exception("Trade gold offer differs or committed before confirmation");
            await f.Call(f.A,24,State(1));if(f.LastAck(3,24)[0]!=0)throw new Exception("Unlocked trade was confirmed");
            await f.Call(f.A,24,State(5));await f.Call(f.A,19,Move(1));if(f.LastAck(3,19)[0]!=0)throw new Exception("Locked offer changed");
            await f.Call(f.B,24,State(5));await f.Call(f.B,24,State(5));
            if(f.Frames.Count(x=>x.Op==642&&x.Kind==0)!=2||f.Frames.Any(x=>x.Op==655))throw new Exception("100 lock registration opcode or duplicate behavior differs");
            await f.Call(f.A,24,State(1));
            var own=f.Frames.Where(x=>x.Peer==3).ToArray();int ackIndex=Array.FindLastIndex(own,x=>x.Kind==1&&x.Op==24&&x.Body[0]==1);
            if(ackIndex<0||ackIndex+1>=own.Length||own[ackIndex+1].Kind!=0||own[ackIndex+1].Op!=17||!own[ackIndex+1].Body.AsSpan().SequenceEqual(new byte[]{3,0,1}))throw new Exception("Own trade confirmation state did not follow its ACK");
            int confirmations=f.Frames.Count(x=>x.Kind==0&&x.Op==17&&x.Body[2]==1);
            if(confirmations!=2)throw new Exception("Trade confirmation was not delivered to both participants");
            await f.Call(f.A,24,State(1));
            if(f.LastAck(3,24)[0]!=0||f.Frames.Count(x=>x.Kind==0&&x.Op==17&&x.Body[2]==1)!=confirmations||f.Commits!=0)throw new Exception("Duplicate trade confirmation changed state or submitted assets");
            await f.Call(f.B,24,State(0));
            if(f.Commits!=0||f.Frames.Count(x=>x.Op==16&&x.Kind==0)!=2||f.Frames.Any(x=>x.Op==18))throw new Exception("Cancelled trade reached settlement");
            var corrected=f.Frames.Last(x=>x.Peer==3&&x.Kind==0&&x.Op==14).Body;
            if(U32(corrected,9)!=100)throw new Exception("Cancel did not restore native gold display");
            await f.Open();await f.Mirror.Request(f.A,7,[]);
            if(f.Frames.Count(x=>x.Op==16&&x.Kind==0)!=4)throw new Exception("Leaving character retained trade state");
        }finally{await f.Close();}
    }
    private static async Task NativeChange()
    {
        var f=await Fixture.Create(0);try
        {
            await f.Open();await f.Call(f.A,19,Move(10));await f.Mirror.Server(f.A,0,13,Bag(95));
            if(f.Frames.Count(x=>x.Op==16&&x.Kind==0)!=2||f.Commits!=0||U32(f.Frames.Last(x=>x.Peer==3&&x.Op==14).Body,9)!=95)
                throw new Exception("Native balance change did not cancel stale quote using current balance");
        }finally{await f.Close();}
    }
    private static async Task Reselection()
    {
        var f=await Fixture.Create(0);
        try
        {
            await f.Open();
            await f.Call(f.A,24,State(5));await f.Call(f.B,24,State(5));await f.Call(f.A,24,State(1));
            ulong generation=f.B.SelectionGeneration;
            if(await f.Mirror.Request(f.B,4,[1,0])||f.B.SelectionGeneration!=generation+1||f.B.SelectionSlot!=1||
                f.Frames.Count(x=>x.Op==16&&x.Kind==0)!=2)
                throw new Exception("Reselecting the same slot did not retire the old trade selection");
            await f.Call(f.B,24,State(1));
            if(f.LastAck(5,24)[0]!=0||f.Commits!=0)
                throw new Exception("An old confirmation survived reselection");
        }
        finally{await f.Close();}
    }
    private static async Task Settlement(int mode,bool crossArea=false)
    {
        var f=await Fixture.Create(mode,crossArea:crossArea);try
        {
            await f.Open();await f.Call(f.A,19,Move(7));await f.Call(f.B,19,Move(2));
            await f.Call(f.A,24,State(5));await f.Call(f.B,24,State(5));await f.Call(f.A,24,State(1));await f.Call(f.B,24,State(1));
            await f.Settled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if(f.Commits!=1)throw new Exception("Trade confirmation did not call one atomic commit");
            if(mode==2)
            {
                if(!f.Disconnected.ContainsKey(3)||!f.Disconnected.ContainsKey(5)||f.Frames.Any(x=>x.Op is 16 or 18))
                    throw new Exception("Unknown committed result was published as success or cancellation");
                if(f.Balances[3]!=95||f.Balances[5]!=205)throw new Exception("Unknown result was compensated without authoritative recovery");
                return;
            }
            ushort result=mode==0?(ushort)18:(ushort)16;
            foreach(ushort actor in new ushort[]{3,5})
            {
                var rows=f.Frames.Where(x=>x.Peer==actor&&x.Kind==0).ToArray();int end=Array.FindIndex(rows,r=>r.Op==result);
                if(end<0||end+1>=rows.Length||rows[end+1].Op!=13||rows.Count(r=>r.Op==result)!=1||rows.Any(r=>r.Op is 23 or 24))
                    throw new Exception("Trade result did not precede exactly one hidden native inventory refresh");
                uint expected=mode==0?(actor==3?95u:205u):(actor==3?100u:200u);
                if(U32(rows[end+1].Body,11)!=expected)throw new Exception("Trade refreshed wrong native gold");
            }
            if(mode==0)
            {
                await f.Open();
                await f.Call(f.A,24,State(0));
            }
        }finally{await f.Close();}
    }
    private sealed class Fixture
    {
        internal readonly ConcurrentQueue<(ushort Peer,byte Kind,ushort Op,byte[] Body)> Frames=new();
        internal readonly ConcurrentDictionary<ushort,bool> Disconnected=new();
        private readonly List<LauncherLoginBinding> logins=[];
        internal readonly ConcurrentDictionary<ushort,uint> Balances=new();
        internal readonly TaskCompletionSource Settled=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TownMirror Mirror=null!;internal MirrorPeer A=null!,B=null!;internal int Commits;
        internal static async Task<Fixture> Create(int mode,bool items=false,bool crossArea=false)
        {
            var f=new Fixture();f.Balances[3]=100;f.Balances[5]=200;
            f.Mirror=new(["38/0","38/2"],Log,enableInvitations:true,enableSharedDungeonDiagnostics:true,reservedGoldTradeCommit:Commit,
                openItemTrade:items?(a,b,_)=>Task.FromResult(NativeTradeOfferBookTests.Book(NativeTradeOfferBookTests.Inventory(a.Actor),NativeTradeOfferBookTests.Inventory(b.Actor),a.TradeInventory,b.TradeInventory)):null,
                townDirectory:crossArea?new NativeTownDirectory():null);
            f.A=Make(3,1906110601);f.B=Make(5,1906110602);
            foreach(var peer in new[]{f.A,f.B})
            {
                await f.Mirror.Add(peer);await f.Mirror.Server(peer,0,2,TownMirrorTests.Profile(peer==f.A?(ushort)3:(ushort)5));
                byte area=crossArea&&peer==f.B?(byte)2:(byte)0;
                await f.Mirror.Server(peer,0,23,TownMirrorTests.Placement(peer.Actor,38,area));await f.Mirror.Server(peer,0,24,TownMirrorTests.ActorList(peer.Actor,38,area));
                await f.Mirror.Server(peer,0,13,BagFor(peer.Actor));
            }
            f.Frames.Clear();return f;
            byte[] BagFor(ushort actor)=>items?NativeTradeOfferBookTests.Bag(actor,f.Balances[actor]):Bag(f.Balances[actor]);
            MirrorPeer Make(ushort actor,uint mid)
            {
                MirrorPeer? peer=null;
                peer=new(Guid.NewGuid(),rows=>{foreach(var row in rows)f.Frames.Enqueue((actor,0,row.Opcode,row.Body.ToArray()));return Task.CompletedTask;})
                {NativeRoutingKey=mid,SelectionSlot=(ushort)(actor==3?0:1),SelectionGeneration=1,Reply=(op,body)=>{f.Frames.Enqueue((actor,1,op,body.ToArray()));return Task.CompletedTask;},Disconnect=()=>f.Disconnected[actor]=true,
                 NativeCommand=(op,body)=>
                 {
                     if(op==8){var roster=new byte[16];roster[0]=2;Push(0,2,roster);}
                     else if(op==7)Push(1,7,[1]);
                     else if(op==4){Push(0,2,PeerProjectionTests.Binding(actor));Push(0,13,BagFor(actor));Push(0,24,TownMirrorTests.ActorList(actor,38,1));}
                     else if(op==36)
                     {
                         var place=TownMirrorTests.ActorList(actor,U32(body,0),body[4]);body.AsSpan(5,4).CopyTo(place.AsSpan(9));place[13]=body[9];Push(0,24,place);
                     }
                     else if(op==35)Push(1,35,[1]);
                     else throw new Exception("Unexpected injected trade command");
                     return Task.CompletedTask;
                     void Push(byte kind,ushort opcode,byte[] payload){if(!f.Mirror.FilterNative(peer!,kind,opcode,payload))throw new Exception("Trade lifecycle notification was not quarantined");}
                 }};
                if(crossArea)
                {
                    var binding=new LauncherLoginBinding(mid,[1],(_,_)=>Task.FromResult<LauncherSession?>(null));
                    binding.CheckClientIdentity(1,new byte[]{10,0,0,0}.Concat(System.Text.Encoding.ASCII.GetBytes(mid.ToString())).ToArray());
                    var success=new byte[13];success[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(success.AsSpan(5),mid);
                    binding.CheckNativeLogin(success);
                    peer.SharedDungeonLogin=binding;
                    f.logins.Add(binding);
                }
                return peer;
            }
            Task<bool> Commit(ReservedGoldTradeTicket ticket,CancellationToken token)
            {
                Interlocked.Increment(ref f.Commits);
                if(ticket.First.Actor!=3||ticket.Second.Actor!=5||ticket.First.Slot!=0||ticket.Second.Slot!=1||
                   ticket.First.Offered!=7||ticket.Second.Offered!=2)throw new Exception("Frozen trade ticket differs");
                if(mode!=1){f.Balances[3]=95;f.Balances[5]=205;}
                if(mode==2)throw new IOException("Simulated unknown commit outcome");
                return Task.FromResult(mode==0);
            }
            void Log(object message)
            {
                string kind=JsonSerializer.SerializeToElement(message).GetProperty("kind").GetString()!;
                if(kind is "reserved-trade-committed" or "reserved-trade-rejected" or "reserved-trade-disconnected")f.Settled.TrySetResult();
            }
        }
        internal async Task Open()
        {
            var invite=new byte[16];invite[0]=5;invite[2]=1;BinaryPrimitives.WriteUInt32LittleEndian(invite.AsSpan(3),0x12345678);
            await Call(A,10,invite);if(LastAck(3,10)[0]!=1)throw new Exception("Trade invitation refused");
            var accept=new byte[8];accept[0]=3;accept[2]=1;await Call(B,11,accept);if(LastAck(5,11)[0]!=1)throw new Exception("Trade acceptance refused");
        }
        internal async Task Call(MirrorPeer peer,ushort op,byte[] body){if(!await Mirror.Request(peer,op,body))throw new Exception("Trade command leaked to native backend");}
        internal byte[] LastAck(ushort actor,ushort opcode)=>Frames.Last(x=>x.Peer==actor&&x.Kind==1&&x.Op==opcode).Body;
        internal async Task Close(){await Mirror.Remove(A);await Mirror.Remove(B);foreach(var login in logins)login.Dispose();}
    }
    internal static byte[] Move(uint amount,bool withdraw=false){var b=new byte[32];b[0]=withdraw?(byte)4:(byte)0;b[11]=withdraw?(byte)0:(byte)4;BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(7),amount);return b;}
    internal static byte[] State(byte value){var body=new byte[4];body[0]=value;return body;}
    internal static byte[] Bag(uint amount){var b=new byte[160];b[3]=1;BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(11),amount);return b;}
    private static uint U32(byte[] body,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset));
}
