using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class FissureWatcherTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("FissureWatcher EV143 daily, weekly and accumulated missions",Rules);
        yield return("FissureWatcher EV143 captured claim bytes, players storage and next-day reset",Flow);
        yield return("FissureWatcher EV143 reselect without C143 and tutorial return restore daily claim",ShortLogin);
        yield return("Native town bootstrap queued C143 owns N538 and the next C120-only selection restores it",QueuedBootstrap);
    }
    private const string RequestHex="01000000000000000000000000000000";
    private const string ReplyHex="012F2A351D0500000000000000000000";
    private const string UnclaimedHex=
        "070101000000010000000002000000000000000000030000000000000000000400000000000000000005000000000000000000060000000000000000000700000000000000000000";
    private const string ClaimedHex=
        "070101000000000100000002000000000000000000030000000000000000000400000000000000000005000000000000000000060000000000000000000700000000000000000000";

    private static Task Rules()
    {
        DateTimeOffset At(int day)=>new(2026,12,day,12,0,0,TimeSpan.FromHours(8));
        ImmutableArray<LocalActivityFact> clears=[new(18,10,LocalFissureWatcherRules.Dungeon),new(18,1,1),new(5,9)];
        var state=LocalFissureWatcherRules.Visit(new(),At(22));
        foreach(int id in new[]{2,3,4,5,6,7,8,0})Check.Throws<InvalidDataException>(()=>LocalFissureWatcherPlan.Create(state,id,100));
        foreach(var mission in LocalFissureWatcherRules.Missions)
        {
            var done=state with {Progress=state.Progress.Clear().Add(mission.Id,mission.Goal)};
            Check.Throws<InvalidDataException>(()=>LocalFissureWatcherPlan.Create(done,mission.Id,99));
            var claimed=LocalFissureWatcherPlan.Create(done,mission.Id,100).After;
            Check.Bytes(LocalFissureWatcherModule.State(claimed,100),LocalFissureWatcherModule.State(claimed,99));
        }
        state=LocalFissureWatcherRules.Apply(state,clears);
        int P(int id)=>state.Progress.GetValueOrDefault(id);
        Check.Equal((1,5,10,10,1,1,10),(P(1),P(2),P(3),P(4),P(5),P(6),P(7)));
        foreach(int id in new[]{1,2,3})state=LocalFissureWatcherPlan.Create(state,id,100).After;
        Check.Throws<InvalidDataException>(()=>LocalFissureWatcherPlan.Create(state,2,100));
        // 同一天再打不重复累计天数。
        state=LocalFissureWatcherRules.Apply(state,clears);Check.Equal((1,20),(P(5),P(7)));
        state=LocalFissureWatcherRules.Visit(state,At(23));
        Check.Equal((1,0,0,20,1,20),(P(1),P(2),P(3),P(4),P(5),P(7)));Check.True(state.Claimed.IsEmpty);
        for(int day=23;day<=26;day++)state=LocalFissureWatcherRules.Apply(LocalFissureWatcherRules.Visit(state,At(day)),clears);
        // 24 日是周四，每周任务重新计数。
        Check.Equal((30,5,60),(P(4),P(5),P(7)));
        Check.Equal(2u,LocalFissureWatcherPlan.Create(state,5,100).Mission.Count);
        return Task.CompletedTask;
    }
    private static async Task SetLevel(ActivityFixture f,byte level)
    {
        using var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Level=level},f.Assets,default);
        save.Commit();await f.Reseed(save.ProposedAccount);
    }
    private sealed class EntryReply:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult(packet.Opcode switch
                {4=>"LocalEntrySelected",36=>"LocalEntryTutorialReturnEcho",_=>"LocalEntryTownReady"}));
    }
    private sealed class QueuedEntry : IFrameHandler,ICommandExecutor
    {
        public readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("UnrelatedProjection"));
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==120)
            {
                await Release.Task.WaitAsync(token);
                return new("LocalEntryTownReady");
            }
            if(packet.Opcode==4)return new("LocalEntrySelected");
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,143,packet.Sequence,
                LocalEntryPackets.BootstrapAccepted()),token);
            return new("LocalEntryAlreadyTownReady");
        }
    }
    private static async Task QueuedBootstrap()
    {
        var entry=new QueuedEntry();
        await using var f=await ActivityFixture.New("fissure-queued",(store,_,clock)=>
            new LocalFissureWatcherExecutor(store,store,new ActivityFixture.Templates(_=>false),entry,clock.GetUtcNow));
        await SetLevel(f,100);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            // 组装原生进城路由，使用回环明文帧，实际经过连接接收和分发队列。
            NativeGameCodec.Enabled=true;
            var routes=new RouteRegistry(NativeFinishedModule.Routes([
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,4),entry),
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),entry),
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,143),entry)]));
            NativeGameCodec.Enabled=false;
            var sink=new MemorySink();
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},routes,sink,NullLogger.Instance,()=>f.Session);
            await server.StartAsync();
            using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            await client.ConnectAsync(IPAddress.Loopback,server.GamePort);
            await LocalEntryTests.Send(client,4,[0,0],1);
            await LocalEntryTests.Send(client,120,[],2);
            // 真实客户端在 C120 已开始建城后才发 C143，不能在构造上下文时取一次队列快照。
            await Check.Eventually(()=>sink.Count("DispatchStarted")==2);
            await LocalEntryTests.Send(client,143,[0,31,0,0,0,1],3);
            await Check.Eventually(()=>sink.Count("Received")==3);
            // 后续独立接收证明前一批 C143 已经入队，此时才允许 C120 发活动状态。
            await LocalEntryTests.Send(client,4,[0,0],4);
            await LocalEntryTests.Send(client,120,[],5);
            await Check.Eventually(()=>sink.Count("Received")==5);
            entry.Release.SetResult();
            await Check.Eventually(()=>sink.Count("DispatchCompleted")==5);
            var frames=sink.Traces.Where(t=>t.Outcome=="SendEnqueued"&&t.Opcode is 538 or 143)
                .Select(t=>PacketCodec.Decode(t.Raw,TransportKind.Game,PacketDirection.ServerToClient)).ToArray();
            Check.True(frames.Select(p=>(p.Class,p.Opcode,p.Sequence)).SequenceEqual(
                new (byte,ushort,ushort)[]{(0,538,3),(1,143,3),(0,538,5)}));
            foreach(var frame in frames.Where(p=>p.Opcode==538))Check.Bytes(Convert.FromHexString(UnclaimedHex),frame.Body);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static async Task ShortLogin()
    {
        await using var f=await ActivityFixture.New("fissure-login",(store,inner,clock)=>
            new LocalFissureWatcherExecutor(store,store,new ActivityFixture.Templates(_=>false),inner,clock.GetUtcNow));
        await SetLevel(f,100);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var entry=new EntryReply();
            var routes=NativeFinishedModule.Routes([
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,4),entry),
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,36),entry),
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),entry)])
                .ToDictionary(row=>row.Key.Opcode,row=>row.Value);
            async Task Enter(ushort op,string? expected=null)
            {
                f.Frames.Clear();
                await routes[op].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,op,1,false,[],[]),f.Context,default);
                var seen=f.Frames.Where(p=>p.Opcode==538).ToArray();
                if(expected is null)Check.Equal(0,seen.Length);
                else Check.Bytes(Convert.FromHexString(expected),seen.Single().Body);
            }
            // 首次选角（包括切频道后的新连接），客户端直接两次 C120 就绪，不发 C143。
            await Enter(4);await Enter(120,UnclaimedHex);await Enter(120);
            await Enter(4);await Enter(36,UnclaimedHex);
            var result=await f.Session.SubmitAsync(new LocalFissureWatcherCommand(1));
            Check.True(result.Outcome is LocalFissureWatcherOutcome {Result:LocalFissureWatcherStatus.Changed});
            await Enter(4);await Enter(120,ClaimedHex);await Enter(120);
            f.Time.Now=f.Time.Now.AddDays(1);
            await Enter(4);await Enter(120,UnclaimedHex);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static async Task Flow()
    {
        await using var f=await ActivityFixture.New("fissure",(store,inner,clock)=>
            new LocalFissureWatcherExecutor(store,store,new ActivityFixture.Templates(_=>false),inner,clock.GetUtcNow));
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var request=Convert.FromHexString(RequestHex);
            var route=LocalFissureWatcherModule.Routes([]).Single().Value;
            foreach(var bad in new[]{new byte[0],new byte[15],new byte[16],new byte[32],[8,..new byte[15]]})
                Check.Throws<ProtocolException>(()=>LocalFissureWatcherPackets.ReadClaim(bad));
            var probe=BodyProbes.For(LocalFissureWatcherPackets.ClaimOpcode)!;
            WirePacket Packet(byte[] body)=>new(TransportKind.Game,PacketDirection.ClientToServer,1,614,312,false,body,[]);
            Check.True(probe.Accepts(Packet(request))&&!probe.Accepts(Packet(request[..15])));
            var push=NativeFinishedTemplates.AfterBootstrap.Single(row=>row.Opcode==538);
            await SetLevel(f,99);
            var underLevel=Convert.FromHexString(UnclaimedHex);underLevel[6]=0;
            Check.Bytes(underLevel,await LocalFissureWatcherModule.Bootstrap(f.Session,push.Body,default));
            var original=f.Document("spec_event");
            await route.HandleAsync(Packet(request),f.Context,default);
            Check.Equal((ushort)538,f.Frames.Single().Opcode);
            Check.Bytes(underLevel,f.Frames.Single().Body);
            Check.True(original==f.Document("spec_event"));
            Check.True(!LocalItemRules.All(f.Assets).Any(row=>row.Template.TemplateId==490023471));
            f.Frames.Clear();
            await SetLevel(f,100);
            Check.Bytes(Convert.FromHexString(UnclaimedHex),await LocalFissureWatcherModule.Bootstrap(f.Session,push.Body,default));

            await route.HandleAsync(Packet(request),f.Context,default);
            Check.True(f.Frames.Select(p=>(p.Class,p.Opcode)).SequenceEqual([((byte)1,(ushort)614),((byte)0,(ushort)14),((byte)0,(ushort)538)]));
            Check.Bytes(Convert.FromHexString(ReplyHex),f.Frames[0].Body);
            Check.Equal(156,f.Frames[1].Body.Length);
            Check.Bytes(Convert.FromHexString(ClaimedHex),f.Frames[2].Body);
            Check.Equal(5u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==490023471).Count);

            f.Frames.Clear();await route.HandleAsync(Packet(request),f.Context,default);
            Check.Equal((ushort)538,f.Frames.Single().Opcode);
            var doc=JsonNode.Parse(f.Document("spec_event")!)!;
            Check.Equal((20261222L,20261217L),(doc["DailyDay"]!.GetValue<long>(),doc["WeeklyWeek"]!.GetValue<long>()));

            f.Time.Now=f.Time.Now.AddDays(1);f.Frames.Clear();
            await route.HandleAsync(Packet(request),f.Context,default);
            Check.Equal(10u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==490023471).Count);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
