using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
    private static async Task FinishFeedbackTcp(bool watcher)
    {
        foreach(byte exitOption in new byte[]{0,1,2})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var store=new SqliteStateStore(Path.Combine(Program.Work,"wisdom-finish-"+Guid.NewGuid().ToString("N")+".db"));
            await store.InitializeLocalEntryAsync(deadline.Token);
            var room=new LocalDungeonRoom(0,0,100,watcher?[new(109013255,5,0),new(109013254,5,0),new(109013264,5,0),
                    new(LocalWisdomRules.WatcherMarker,5,3,false){Dummy=true}]
                :[new(1,5,0){HellPhase=1},new(2,5,3){HellPhase=3},new(109010702,5,0){HellPhase=8}]);
            var definition=new LocalDungeonDefinition(watcher?LocalWisdomRules.Watcher:LocalWisdomRules.Dungeon,1,0,0,0,room)
                {Rooms=[room],EntryTicketCount=watcher?27U:18U,EntryFatigueCost=8,RoomFatigueCost=0,ResourceHash=new('A',64),DisableClearReward=true,
                    WatcherCap=300000,WatcherPoints=new Dictionary<uint,int>{{109013254,210},{109013255,210},{109013264,1800}}.ToImmutableDictionary(),
                    WisdomReward=new(LocalWisdomRules.Policy,new('D',64),999999,0,null)};
            await using var owner=new GameSession(8,new EntryExecutor(store,definition,false,false));
            foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"FINISHCHECK"),
                new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new FundEntry(35),
                new LocalDungeonSelectCommand(0),new LocalDungeonEnterCommand(definition.Id,true,0),new LocalDungeonLoadedCommand()})
                await owner.SubmitAsync(command,deadline.Token);
            ushort character=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
            ushort first=LocalDungeonNavigation.ActorBase(owner.Snapshot.Get<LocalDungeonState>()!);
            // Fixture commits ordinary phase and boss facts; terminal C39 and
            // result/exit projection below travel through the real TCP routes.
            for(int i=0;i<2;i++)
            {
                // 领主死前被脚本移除的小怪先挂起，领主死亡后补记并通关。
                bool removed=watcher&&exitOption==2&&i==0;ushort by=removed?ushort.MaxValue:character;
                var body=DeathBody((ushort)(first+i),by);if(removed)body[68]=7;
                var death=await owner.SubmitAsync(new LocalDungeonDeathCommand((uint)(first+i),by,body.ToImmutableArray()),deadline.Token);
                Check.Equal(removed?LocalDungeonCombatStatus.Deferred:LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)death.Outcome!).Result);
            }
            using var entry=new LocalEntryModule(store,[1],()=>0);
            var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),new LocalGameplayRulesTests.QuestCatalog([]))));
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),new MemorySink(),NullLogger.Instance,()=>owner);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var cancellation=deadline.Token.Register(socket.Dispose);
            await server.StartAsync(deadline.Token);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
            var prior=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,deadline.Token);
            if(watcher)
            {
                var removal=DeathBody((ushort)(first+2),ushort.MaxValue);removal[68]=7;
                var denied=await owner.SubmitAsync(new LocalDungeonDeathCommand((uint)(first+2),ushort.MaxValue,removal.ToImmutableArray()),deadline.Token);
                Check.True(denied.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Rejected});
                Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
            }
            await LocalEntryTests.Send(socket,39,DeathBody((ushort)(first+2),watcher?character:ushort.MaxValue),10);
            await LocalEntryTests.ReadExpected(socket,0,38,10);
            int light=exitOption==2?2010:2220;
            if(watcher)Check.Bytes(LocalFissureWatcherPackets.MemberBalance(character,light),(await LocalEntryTests.ReadExpected(socket,0,2087,10)).Body);
            if(watcher)await LocalEntryTests.ReadExpected(socket,0,37,10);
            if(watcher&&exitOption==2)await LocalEntryTests.ReadExpected(socket,0,38,10);
            Check.Bytes([0],(await LocalEntryTests.ReadExpected(socket,0,31,10)).Body);
            var run=owner.Snapshot.Get<LocalDungeonState>()!;Check.True(run.DungeonCleared);
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var before=await store.ReadAssetsAsync(account,deadline.Token);
            // 占位目标随后被脚本销毁：不发死亡通知、不改收据，也不拒绝。
            if(watcher)await LocalEntryTests.Send(socket,39,DeathBody((ushort)(first+3),ushort.MaxValue),24);
            var play=new byte[42];play[10]=42;
            await LocalEntryTests.Send(socket,46,play,11);
            var result=await LocalEntryTests.ReadExpected(socket,0,34,11);
            Check.Equal(16,result.Body.Length);Check.Equal((byte)42,result.Body[6]);
            Check.Equal(character,BinaryPrimitives.ReadUInt16LittleEndian(result.Body.AsSpan(9)));
            Check.Equal(run.ClearElapsedMilliseconds,BinaryPrimitives.ReadUInt32LittleEndian(result.Body.AsSpan(1)));
            var growth=await LocalEntryTests.ReadExpected(socket,0,37,11);
            Check.Equal(account.Selected!.Gameplay.Progression.Experience,BinaryPrimitives.ReadUInt64LittleEndian(growth.Body.AsSpan(1)));
            var noCards=new byte[261];noCards[139]=1;noCards[195]=1;
            Check.Bytes(noCards,(await LocalEntryTests.ReadExpected(socket,0,35,11)).Body);
            await LocalEntryTests.ReadExpected(socket,0,36,11);
            await LocalEntryTests.Send(socket,46,play,12);
            await LocalEntryTests.Send(socket,120,[],13);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,13)).Body);
            Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>()!.ResultSent);
            Check.Equal(account.Selected.Revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            Check.Equal(JsonSerializer.Serialize(before),JsonSerializer.Serialize(await store.ReadAssetsAsync(account,deadline.Token)));
            Check.True(!before.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run)));
            if(watcher)
            {
                var facts=LocalActivityFacts.Collect(account,prior,account.Selected!,before,null,null);
                Check.Equal(1,facts.Count(LocalFissureWatcherRules.Counts));
                Check.True(!LocalActivityFacts.Collect(account,before,account.Selected!,before,null,null).Any(LocalFissureWatcherRules.Counts));
                // 按最后一笔战斗提交前的状态回放战令；本人击杀走 CombatProof，仅清理收尾要补目的地。
                var key=LocalDungeonCombatRules.DeathKey(run,room,exitOption==2?first:(ushort)(first+2));
                var previous=before with {Revision=before.Revision-1,Receipts=before.Receipts.Remove(key)};
                var pending=previous with {Receipts=previous.Receipts.Add(key,before.Receipts[key] with {Revision=0})};
                var events=LocalBattlePassGameplayEvents.Events(account,previous,account.Selected!,pending);
                Check.Equal(exitOption==2?1:0,events.Count(f=>f is {EventType:8,Parameter:95}));
            }
            await LocalEntryTests.Send(socket,69,[],14);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,69,14)).Body);
            await LocalEntryTests.Send(socket,70,[],15);Check.Equal(17,(await LocalEntryTests.ReadExpected(socket,1,70,15)).Body.Length);
            // 剩 17 个引导石不够再打一局：菜单只留离开，硬按也只拒绝，不断线。
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,0,261,15)).Body);
            if(exitOption==0)
            {
                foreach(byte action in new byte[]{2,1})
                {
                    await LocalEntryTests.Send(socket,72,new byte[]{action,0,1},22);
                    Check.Bytes([0,22,0,0],(await LocalEntryTests.ReadExpected(socket,1,72,22)).Body);
                }
                Check.Equal(run.RunId,owner.Snapshot.Get<LocalDungeonState>()!.RunId);
                await owner.SubmitAsync(new FundEntry(19),deadline.Token);
                await LocalEntryTests.Send(socket,70,[],23);await LocalEntryTests.ReadExpected(socket,1,70,23);
                Check.Bytes([9],(await LocalEntryTests.ReadExpected(socket,0,261,23)).Body);
            }
            await LocalEntryTests.Send(socket,72,new byte[]{2,exitOption,1},16);
            Check.Bytes(new byte[]{1,2,exitOption},(await LocalEntryTests.ReadExpected(socket,1,72,16)).Body);
            await LocalEntryTests.Send(socket,72,new byte[]{1,exitOption,1},17);
            if(exitOption==0)await LocalEntryTests.ReadExpected(socket,0,36,17);
            Check.Bytes(new byte[]{1,1,exitOption},(await LocalEntryTests.ReadExpected(socket,1,72,17)).Body);
            if(exitOption==0){await DirectRetry(socket,owner,store,definition,run,17,deadline.Token);continue;}
            await LocalEntryTests.ReadExpected(socket,0,23,17);await LocalEntryTests.ReadExpected(socket,0,24,17);
            if(watcher)Check.Equal(light,BinaryPrimitives.ReadInt32LittleEndian((await LocalEntryTests.ReadExpected(socket,0,2086,17)).Body));
            Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        }
        static byte[] DeathBody(ushort actor,ushort owner)
        {var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);return body;}
    }

    private static async Task DirectRetry(Socket socket,GameSession owner,SqliteStateStore store,
        LocalDungeonDefinition definition,LocalDungeonState original,ushort sequence,CancellationToken token)
    {
        bool watcher=definition.Id==LocalWisdomRules.Watcher;
        var body=Convert.FromHexString((watcher?"CFEAF505":"97E1F505")+"0000000100FFFF00000000000000000000");
        await RetryFrames(socket,sequence,0,pillar:!watcher);
        var retry=owner.Snapshot.Get<LocalDungeonState>()!;
        Check.True(retry.Phase==LocalDungeonPhase.Loading&&retry.RunId!=original.RunId&&retry.RunId!=Guid.Empty);
        Check.Equal(LocalDungeonSettlementState.Empty,owner.Snapshot.Get<LocalDungeonSettlementState>()!);
        Check.Equal((ushort)140,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        await LocalEntryTests.Send(socket,16,body,21);
        Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,1,16,21)).Body[0]);
        Check.Equal(retry.RunId,owner.Snapshot.Get<LocalDungeonState>()!.RunId);
        await store.ReleaseOwnerAsync(owner.Id,token);
        await using var login=new GameSession(8,new EntryExecutor(store,definition,false,false));
        foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalSelectCommand(0),
            new LocalTownSyncCommand(),new LocalTownSyncCommand()})await login.SubmitAsync(command,token);
        var denied=await login.SubmitAsync(new LocalDungeonEnterCommand(definition.Id,true,0),token);
        Check.True(denied.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected});
        var restored=login.Snapshot.Get<LocalAccountSnapshot>()!;
        var assets=await store.ReadAssetsAsync(restored,token);
        Check.Equal((ushort)140,restored.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(watcher?0L:18L,LocalItemRules.All(assets).Where(row=>row.Template.TemplateId==LocalWisdomRules.Ticket).Sum(row=>(long)row.Count));
        Check.Equal(2,assets.Receipts.Keys.Count(key=>key.StartsWith("wisdom-entry:",StringComparison.Ordinal)));
    }
    // 再次挑战不回城：服务端进读图场景后直接给出新一局。
    private static async Task RetryFrames(Socket socket,ushort sequence,byte difficulty,bool member=true,bool pillar=true)
    {
        await LocalEntryTests.ReadExpected(socket,0,27,sequence);if(member)await LocalEntryTests.ReadExpected(socket,0,9,sequence);
        Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,1,16,sequence)).Body[0]);
        foreach(ushort op in member?new ushort[]{13,5,2,2,28,1774,29,36,2,9,120}:[13,5,2,2,28,1774,29,36,2,120])
        {
            if(op==1774&&!pillar)continue;
            var packet=await LocalEntryTests.ReadExpected(socket,0,op,sequence);
            if(op==28)Check.Equal(difficulty,packet.Body[4]);
        }
    }
    private static async Task AdmissionFeedbackTcp()
    {
        foreach(byte difficulty in new byte[]{0,1})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var store=new SqliteStateStore(Path.Combine(Program.Work,"wisdom-admission-"+Guid.NewGuid().ToString("N")+".db"));
            await store.InitializeLocalEntryAsync(deadline.Token);
            var room=new LocalDungeonRoom(0,0,100,[new(1,5,0){HellPhase=1}]);
            var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,1,0,0,0,room)
                {Rooms=[room],Difficulty=difficulty,SelectableDifficulties=[0,1],EntryTicketCount=18,EntryFatigueCost=8,
                    RoomFatigueCost=0,ResourceHash=new('A',64),DisableClearReward=true,
                    WisdomReward=new(LocalWisdomRules.Policy,new('D',64),999999,0,null)};
            await using var owner=new GameSession(8,new EntryExecutor(store,definition,false,false));
            foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"ENTRYCHECK"),
                new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()})
                await owner.SubmitAsync(command,deadline.Token);
            using var entry=new LocalEntryModule(store,[1],()=>0);
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(entry.Routes(),false),
                new MemorySink(),NullLogger.Instance,()=>owner,nativePartyNotices:true);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var cancellation=deadline.Token.Register(socket.Dispose);
            await server.StartAsync(deadline.Token);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await LocalEntryTests.Send(socket,15,new byte[4],10);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,10)).Body);
            foreach(ushort op in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(socket,0,op,10);
            byte[] body=Convert.FromHexString(difficulty==0?"97E1F5050000000100FFFF00000000000000000000":"97E1F5050100000100FFFF00000000000000000000");
            // Independent text/length expectation; do not reuse the notice builder.
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            var message=System.Text.Encoding.GetEncoding(936).GetBytes("时间引导石不足，进入智慧的引导需要18个，请补足材料或使用有效通行证。");
            var expected=new byte[5+message.Length];expected[0]=2;BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(1),(uint)message.Length);message.CopyTo(expected,5);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,488,10)).Body);
            var beforeTarget=await Facts();var target=new byte[4];BinaryPrimitives.WriteUInt32LittleEndian(target,LocalWisdomRules.Dungeon);
            await LocalEntryTests.Send(socket,15,target,20);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,20)).Body);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,488,20)).Body);
            Check.Equal(beforeTarget,await Facts());
            var malformed=body.ToArray();malformed[7]=2;
            await LocalEntryTests.Send(socket,16,malformed,22);
            Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,22)).Body);
            await LocalEntryTests.Send(socket,120,[],23);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,23)).Body);
            Check.Equal(beforeTarget,await Facts());
            foreach(ushort sequence in new ushort[]{11,12,13})
            {
                if(sequence==12)await owner.SubmitAsync(new FundEntry(17),deadline.Token);
                var before=await Facts();
                await LocalEntryTests.Send(socket,16,body,sequence);
                Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,sequence)).Body);
                Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,488,sequence)).Body);
                Check.Equal(before,await Facts());Check.Equal(LocalDungeonPhase.Selecting,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            }
            await owner.SubmitAsync(new FundEntry(18),deadline.Token);var funded=await Facts();
            await LocalEntryTests.Send(socket,15,new byte[4],18);
            await LocalEntryTests.ReadExpected(socket,1,15,18);
            foreach(ushort op in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(socket,0,op,18);
            await LocalEntryTests.Send(socket,15,target,21);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,21)).Body);
            await LocalEntryTests.Send(socket,120,[],19);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,19)).Body);Check.Equal(funded,await Facts());
            ushort actor=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
            await LocalEntryTests.Send(socket,16,body,14);
            Check.Bytes([1,3,(byte)actor,(byte)(actor>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,14)).Body);
            foreach(ushort op in new ushort[]{13,5,2,2,28,1774,29,36,2,120})
            {
                var packet=await LocalEntryTests.ReadExpected(socket,0,op,14);
                if(op==28)Check.Equal(difficulty,packet.Body[4]);
            }
            var admitted=await Facts();Check.Equal(funded.Stones-18,admitted.Stones);
            Check.Equal((ushort)(funded.Fatigue-8),admitted.Fatigue);Check.Equal(funded.Receipts+1,admitted.Receipts);
            await LocalEntryTests.Send(socket,16,body,15);
            Check.Bytes([1,3,(byte)actor,(byte)(actor>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,15)).Body);
            Check.Equal(admitted,await Facts());
            await LocalEntryTests.Send(socket,37,new byte[8],16);
            foreach(var (cls,op) in new (byte,ushort)[]{(1,37),(0,37),(0,30),(0,120),(0,36),(0,3)})
                await LocalEntryTests.ReadExpected(socket,cls,op,16);
            await LocalEntryTests.Send(socket,120,[],17);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,17)).Body);
            Check.Equal(LocalDungeonPhase.Ready,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            async Task<(long Revision,ushort Fatigue,uint Stones,int Receipts)> Facts()
            {
                var current=owner.Snapshot.Get<LocalAccountSnapshot>()!;
                var cold=await store.ReadLocalEntryAsync(owner.Id,current.Epoch,deadline.Token);
                var assets=await store.ReadAssetsAsync(cold,deadline.Token);
                return(cold.Selected!.Revision,cold.Selected.Gameplay.Progression.Fatigue,
                    checked((uint)LocalItemRules.All(assets).Where(item=>item.Template.TemplateId==LocalWisdomRules.Ticket).Sum(item=>(long)item.Count)),
                    assets.Receipts.Keys.Count(key=>key.StartsWith("wisdom-entry:",StringComparison.Ordinal)));
            }
        }
    }

    private static async Task EndGuideAdmissionTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));var token=deadline.Token;
        var store=new SqliteStateStore(Path.Combine(Program.Work,"end-guide-"+Guid.NewGuid().ToString("N")+".db"));
        await store.InitializeLocalEntryAsync(token);
        var room=new LocalDungeonRoom(0,0,100,[new(109013262,135,0)]);
        var epic=new LocalDungeonDropReward(0,new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('B',64)),123,45);
        var definition=new LocalDungeonDefinition(LocalWisdomRules.EndGuide,100,0,0,0,room)
            {Rooms=[room],SelectableDifficulties=[0],EntryTicketCount=27,EntryFatigueCost=8,RoomFatigueCost=0,ResourceHash=new('A',64),
                DisableClearReward=true,WatcherGaugeCost=100000,WatcherCap=300000,WisdomReward=new(LocalWisdomRules.Policy,new('D',64),600,2,epic)};
        await using var owner=new GameSession(8,new EntryExecutor(store,definition,false,false));
        foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"ENDGUIDE"),
            new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new FundEntry(53,99999)})
            await owner.SubmitAsync(command,token);
        using var entry=new LocalEntryModule(store,[1],()=>0);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(entry.Routes(),false),
            new MemorySink(),NullLogger.Instance,()=>owner,nativePartyNotices:true);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=token.Register(socket.Dispose);
        await server.StartAsync(token);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,token);
        await LocalEntryTests.Send(socket,15,new byte[4],10);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,10)).Body);
        foreach(ushort op in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(socket,0,op,10);
        // 按同类引导图的模式位构造 25 字节 C16，末尾为谋略战未选择的 -1。
        var enter=Convert.FromHexString("D0EAF5050000000100FFFF00000000000000000000FFFFFFFF");
        var request=RequestParser.Enter(enter);
        Check.True(LocalDungeonPackets.SupportedOptions(request));
        Check.True(LocalDungeonPackets.SupportedOptions(RequestParser.Enter(enter.AsSpan(0,21))));
        foreach(var invalid in new[]{request with {Field8=1},request with {Difficulty=1},request with {NativeExtension=1},
            request with {Dungeon=100002576}})Check.True(!LocalDungeonPackets.SupportedOptions(invalid));
        var before=await Facts();
        Check.Equal((99999,53L,0,false),(before.Gauge,before.Stones,before.Receipts,before.Retry));
        await LocalEntryTests.Send(socket,16,enter,11);
        Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,11)).Body);
        var notice=(await LocalEntryTests.ReadExpected(socket,0,488,11)).Body;
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        Check.True(System.Text.Encoding.GetEncoding(936).GetString(notice.AsSpan(5)).Contains("凝视之光"));
        Check.Equal(before,await Facts());
        Check.Equal(LocalDungeonPhase.Selecting,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        await owner.SubmitAsync(new FundEntry(1,100000),token);
        var funded=await Facts();Check.True(funded.Retry);
        await LocalEntryTests.Send(socket,16,enter,12);
        var accepted=(await LocalEntryTests.ReadExpected(socket,1,16,12)).Body;
        Check.Equal((byte)1,accepted[0]);
        Check.Bytes([0,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,2086,12)).Body);
        foreach(ushort op in new ushort[]{13,5,2,2,28,29,36,2,120})
        {
            var packet=await LocalEntryTests.ReadExpected(socket,0,op,12);
            if(op==28)Check.Equal(100002512U,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body));
        }
        var run=owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal(LocalDungeonPhase.Loading,run.Phase);
        var admitted=await Facts();
        Check.Equal((0,27L,(ushort)(funded.Fatigue-8),1,false),
            (admitted.Gauge,admitted.Stones,admitted.Fatigue,admitted.Receipts,admitted.Retry));
        var paid=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,token);
        LocalWisdomRules.RequireEntry(paid,run);
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireEntry(paid,run with {Definition=run.Definition! with {WatcherGaugeCost=0}}));
        await LocalEntryTests.Send(socket,16,enter,13);
        Check.Bytes(accepted,(await LocalEntryTests.ReadExpected(socket,1,16,13)).Body);
        await LocalEntryTests.Send(socket,37,new byte[8],14);
        await LocalEntryTests.ReadExpected(socket,1,37,14);
        foreach(ushort op in new ushort[]{37,30,120,36,3})await LocalEntryTests.ReadExpected(socket,0,op,14);
        Check.Bytes(LocalFissureWatcherPackets.MemberBalance(run.CharacterId,0),(await LocalEntryTests.ReadExpected(socket,0,2087,14)).Body);
        Check.Equal(run.RunId,owner.Snapshot.Get<LocalDungeonState>()!.RunId);
        Check.Equal(LocalDungeonPhase.Ready,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal(admitted,await Facts());

        async Task<(long Revision,int Gauge,long Stones,ushort Fatigue,int Receipts,bool Retry)> Facts()
        {
            var account=await store.ReadLocalEntryAsync(owner.Id,owner.Snapshot.Get<LocalAccountSnapshot>()!.Epoch,token);
            var assets=await store.ReadAssetsAsync(account,token);var actor=account.Selected!;
            return(actor.Revision,actor.Gameplay.Progression.WatcherGauge,
                LocalItemRules.All(assets).Where(item=>item.Template.TemplateId==LocalWisdomRules.Ticket).Sum(item=>(long)item.Count),
                actor.Gameplay.Progression.Fatigue,assets.Receipts.Keys.Count(key=>key.StartsWith("wisdom-entry:",StringComparison.Ordinal)),
                LocalWisdomRules.CanRetry(account,assets,definition,DateTimeOffset.UtcNow));
        }
    }

    private sealed record FundEntry(uint Count=36,int? Gauge=null) : SessionCommand;
    private sealed record EntryFunded(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status=>"EntryFunded";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class EntryFunding(IPreparedLocalAssetsWrite write) : IPreparedCommandEffect
    {
        public CommandEffect Success=>new("Fixture",new EntryFunded(write.ProposedAccount,write.ProposedAssets));
        public CommandEffect? Commit(){write.Commit();return null;}
        public void Dispose()=>write.Dispose();
    }
    private sealed class EntryTemplates : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)=>new LocalEntryTests.SyntheticTemplates().Get(job) is {} template
            ?template with {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)}:null;
    }
    private sealed class EntryExecutor(SqliteStateStore store,LocalDungeonDefinition definition,bool gm,bool unavailable,
        ILocalDungeonCatalog? routes=null,ILocalDungeonDropCatalog? loot=null) : ICommandExecutor
    {
        private readonly ICommandExecutor inner=new LocalGmExecutor(store,new LocalGameplayRulesTests.QuestCatalog([]),_=>null,new LocalGmPolicy(["local"]),new LocalDungeonSettlementExecutor(store,store,new LocalDungeonCombatExecutor(store,new LocalGameplayRulesTests.QuestCatalog([]),
            new LocalGameplayRulesTests.ProgressionCatalog(),new WisdomExperience(),new LocalRevivalExecutor(store,new LocalDungeonExecutor(store,new WisdomTowns(),routes??(unavailable?new UnavailableWisdomDungeon():new WisdomDungeon(definition)),
            new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new EntryTemplates(),new WisdomTowns())),store,clientDelegatedCombat:true)),true,loot??new EntryPillarDrops())));
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            // Independent authorized-GM fixture: production authorization remains
            // in its existing GM owner; the native C39 bytes are not a GM grant.
            if(gm&&command is LocalDungeonDeathCommand report&&context.Snapshot.Get<LocalDungeonState>() is {Room:{} room} run
                &&!run.DeadActors.Contains(checked((ushort)report.ActorKey))
                &&room.Monsters.Select((m,i)=>(m,i)).Any(row=>row.m.HellPhase==3&&report.ActorKey==checked((uint)(LocalDungeonNavigation.ActorBase(run)+row.i))))
                command=new LocalGmKillActorCommand(run.RunId,checked((ushort)report.ActorKey));
            if(command is LocalDungeonPickupCommand)return await new LocalDungeonPickupExecutor(store,inner).ExecuteAsync(command,context,token);
            if(command is not FundEntry fund)return await inner.ExecuteAsync(command,context,token);
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var assets=await store.ReadAssetsAsync(account,token);
            var stone=new LocalItemTemplate(LocalWisdomRules.Ticket,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('C',64));
            var actor=account.Selected!;
            if(fund.Gauge is {} gauge)actor=actor with {Gameplay=actor.Gameplay with {Progression=actor.Gameplay.Progression with {WatcherGauge=gauge}}};
            var plan=LocalAssetMutations.PlanChange(account,assets,[],[new(stone,fund.Count,new(0,0))],new(),nextCharacter:actor);
            return new("Fixture",Prepared:new EntryFunding(await store.PrepareGameplayChangeAsync(account,assets,actor,plan,token)));
        }
    }
    private sealed class UnavailableWisdomDungeon:ILocalDungeonCatalog
    {
        // Retain an independently synthesized stale selector permission. The
        // production resource catalog additionally hides the unavailable map.
        public ImmutableArray<uint> Available(int gate,byte level)=>[LocalWisdomRules.Dungeon];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>throw new InvalidDataException(LocalWisdomRules.RewardsUnavailable);
    }
    private sealed class EntryPillarDrops:ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>monster.EndGuideGuest?[run.Definition!.WisdomReward!.EndGuideGuest!.Reward]
                :monster.HellPhase==0?[new(1)]:monster.HellPhase==3?LocalWisdomRules.PhaseRewards(run.Definition!.WisdomReward!,run.Definition.Difficulty,3).Insert(0,new(5))
                :LocalWisdomRules.PhaseRewards(run.Definition!.WisdomReward!,run.Definition.Difficulty,monster.HellPhase);
    }
    private static Task NativeEntryOptionsTcp()=>NativeEntryOptionsTcp(false);
    private static async Task NativeEntryOptionsTcp(bool unavailable)
    {
        foreach(bool gm in unavailable?new[]{false}:new[]{false,true})
        foreach(byte difficulty in new byte[]{0,1})
        foreach(byte exitOption in unavailable?new byte[]{2}:new byte[]{0,1,2})
        {
            string folder=Path.Combine(Program.Work,"wisdom-native-entry-"+difficulty+"-"+gm+"-"+unavailable+"-"+exitOption);Directory.CreateDirectory(folder);
            var store=new SqliteStateStore(Path.Combine(folder,"isolated.db"));await store.InitializeLocalEntryAsync(default);
            var room=new LocalDungeonRoom(gm?(byte)1:(byte)0,0,100,[new(1,5,0){HellPhase=1},new(2,5,3){HellPhase=3},
                new(109010702,5,0){HellPhase=8},new(4,5,0),new(5,5,0){HellPhase=2}]);
            var stoneTemplate=new LocalItemTemplate(LocalWisdomRules.Ticket,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('C',64));
            var fragmentTemplate=stoneTemplate with {TemplateId=10313459,ResourceHash=new('F',64)};
            var gear=new LocalDungeonDropReward(0,new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('B',64)),123,45);
            var startRoom=gm?new LocalDungeonRoom(0,0,99,[]):room;
            var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,1,0,room.X,0,startRoom)
                {Rooms=gm?[startRoom,room]:[room],Difficulty=difficulty,SelectableDifficulties=[0,1],EntryTicketCount=18,EntryFatigueCost=8,RoomFatigueCost=0,
                    ResourceHash=new('A',64),DisableClearReward=true,WisdomReward=new(LocalWisdomRules.Policy,new('D',64),600,2,gear)
                        {PillarRewards=true,NormalMaterials=[new(0,fragmentTemplate){StackCount=7,PvfDungeonReward=true},new(0,stoneTemplate){StackCount=1,PvfDungeonReward=true}],
                            AdventureMaterials=[new(0,fragmentTemplate){StackCount=10,PvfDungeonReward=true},new(0,stoneTemplate){StackCount=3,PvfDungeonReward=true}]}};
            await using var owner=new GameSession(8,new EntryExecutor(store,definition,gm,unavailable));
            foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"WISDOMWIRE"),
                new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new FundEntry()})
            {
                var result=await owner.SubmitAsync(command);
                Check.True(result.Outcome is LocalEntryOutcome or EntryFunded,"Wisdom TCP fixture initialization failed");
            }
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;Check.Equal(LocalEntryPhase.TownReady,account.Phase);
            ushort id=account.Selected!.Id;
            await using var diagnostics=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));
            using var entry=new LocalEntryModule(store,[1],()=>0);
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),new LocalGameplayRulesTests.QuestCatalog([]))),false),
                diagnostics,NullLogger.Instance,()=>owner,nativePartyNotices:true,nativeChannelInformation:true);
            await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
            await LocalEntryTests.Send(socket,15,new byte[4],10);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,10)).Body);
            foreach(ushort op in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(socket,0,op,10);
            // Independently copied from the observed 21-byte C16, not produced
            // by the request parser or the supported-options implementation.
            byte[] body=Convert.FromHexString(difficulty==0?"97E1F5050000000100FFFF00000000000000000000":"97E1F5050100000100FFFF00000000000000000000");
            var before=await Facts();var invalid=body.ToArray();invalid[7]=2;
            await LocalEntryTests.Send(socket,16,invalid,11);
            Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,11)).Body);Check.Equal(before,await Facts());
            if(unavailable)
            {
                foreach(ushort rejectedSequence in new ushort[]{12,13})
                {
                    await LocalEntryTests.Send(socket,16,body,rejectedSequence);
                    Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,rejectedSequence)).Body);
                    Check.Equal(before,await Facts());
                }
                Check.Equal(LocalDungeonPhase.Selecting,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
                continue;
            }
            await LocalEntryTests.Send(socket,16,body,12);
            Check.Bytes([1,3,(byte)id,(byte)(id>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,12)).Body);
            foreach(ushort op in new ushort[]{13,5,2,2,28,1774,29,36,2,120})
            {
                var packet=await LocalEntryTests.ReadExpected(socket,0,op,12);
                if(op==28){Check.Equal(difficulty,packet.Body[4]);Check.Equal((byte)0,packet.Body[7]);}
                if(op==1774)Check.Bytes([3,3],packet.Body);
                if(op==29)Check.Equal(gm?(byte)0:(byte)5,packet.Body[18]);
            }
            var admitted=await Facts();Check.Equal(before.Stones-18,admitted.Stones);Check.Equal((ushort)(before.Fatigue-8),admitted.Fatigue);
            Check.Equal(before.Receipts+1,admitted.Receipts);Check.Equal(LocalDungeonPhase.Loading,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            await LocalEntryTests.Send(socket,16,body,13);
            Check.Bytes([1,3,(byte)id,(byte)(id>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,13)).Body);Check.Equal(admitted,await Facts());
            await LocalEntryTests.Send(socket,37,new byte[8],14);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,37,14)).Body);
            foreach(ushort op in new ushort[]{37,30,120,36,3})await LocalEntryTests.ReadExpected(socket,0,op,14);
            Check.Equal(LocalDungeonPhase.Ready,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            if(gm)
            {
                // Match the production topology: an empty entrance followed
                // by a newly created pillar room. Verify1774 precedes N29
                // here too, and a repeated C45 does not reset presentation.
                var move=new byte[100];move[0]=1;
                await LocalEntryTests.Send(socket,45,move,100);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,45,100)).Body);
                Check.Bytes([3,3],(await LocalEntryTests.ReadExpected(socket,0,1774,100)).Body);
                Check.Equal((byte)5,(await LocalEntryTests.ReadExpected(socket,0,29,100)).Body[18]);
                await LocalEntryTests.ReadExpected(socket,0,36,100);
                await LocalEntryTests.Send(socket,45,move,101);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,45,101)).Body);
                await LocalEntryTests.Send(socket,37,new byte[8],102);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,37,102)).Body);
                foreach(ushort op in new ushort[]{37,30,120,36,3})await LocalEntryTests.ReadExpected(socket,0,op,102);
                var moved=await Facts();Check.Equal(admitted.Stones,moved.Stones);Check.Equal(admitted.Fatigue,moved.Fatigue);
                Check.Equal(admitted.Receipts,moved.Receipts);
            }
            else Check.Equal(admitted,await Facts());
            var loaded=owner.Snapshot.Get<LocalDungeonState>()!;ushort first=LocalDungeonNavigation.ActorBase(loaded);
            // A living ordinary blocker must prevent every pillar stage,
            // including an unattributed cleanup marker. Rejection changes no
            // durable facts, pending reports, rewards or progression.
            foreach(int target in new[]{0,4,1,2})await RejectEarly(target,id);
            await RejectEarly(2,ushort.MaxValue);
            byte[] ordinary=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(ordinary,(uint)(first+3));
            BinaryPrimitives.WriteUInt16LittleEndian(ordinary.AsSpan(4),id);await LocalEntryTests.Send(socket,39,ordinary,16);
            Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian((await LocalEntryTests.ReadExpected(socket,0,38,16)).Body.AsSpan(2)));
            await LocalEntryTests.ReadExpected(socket,0,37,16);
            var ordinaryDrop=owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.Values.Single();
            Check.Equal(1U,ordinaryDrop.Reward.Gold);var ordinaryPickup=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(ordinaryPickup,ordinaryDrop.ObjectKey);
            Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)(await owner.SubmitAsync(
                new LocalDungeonPickupCommand(ordinaryDrop.ObjectKey,ordinaryPickup.ToImmutableArray()))).Outcome!).Result);
            await RejectEarly(4,id);await RejectEarly(1,id);await RejectEarly(2,id);
            int[] phaseActors=[0,4,1];
            for(int phase=0;phase<phaseActors.Length;phase++)
            {
                if(phase==1)await RejectEarly(1,id);
                byte[] death=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(death,checked((ushort)(first+phaseActors[phase])));
                BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),id);ushort sequence=(ushort)(20+phase);
                await LocalEntryTests.Send(socket,39,death,sequence);
                var notice=await LocalEntryTests.ReadExpected(socket,0,38,sequence);
                // 真实的领主还会掉普通东西（这里用 5 金币代表）；曾因此在复验时抛错断线。
                bool boss=phaseActors[phase]==1;
                Check.Equal((ushort)(boss?1:0),BinaryPrimitives.ReadUInt16LittleEndian(notice.Body.AsSpan(2)));
                if(!boss)Check.Equal(8,notice.Body.Length);
                await LocalEntryTests.ReadExpected(socket,0,37,sequence);
                if(boss)
                {
                    var bossDrop=owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.Values.Single();Check.Equal(5U,bossDrop.Reward.Gold);
                    var bossPickup=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(bossPickup,bossDrop.ObjectKey);
                    Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)(await owner.SubmitAsync(
                        new LocalDungeonPickupCommand(bossDrop.ObjectKey,bossPickup.ToImmutableArray()))).Outcome!).Result);
                }
                Check.True(owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.IsEmpty);
            }
            var bossFacts=await Facts();byte[] replay=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(replay,(uint)(first+1));
            BinaryPrimitives.WriteUInt16LittleEndian(replay.AsSpan(4),id);await LocalEntryTests.Send(socket,39,replay,22);
            Check.Equal(8,(await LocalEntryTests.ReadExpected(socket,0,38,22)).Body.Length);Check.Equal(bossFacts,await Facts());
            byte[] terminal=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(terminal,(uint)(first+2));
            BinaryPrimitives.WriteUInt16LittleEndian(terminal.AsSpan(4),ushort.MaxValue);
            if(!gm&&difficulty==0&&exitOption==0)
            {
                void Sql(string sql)
                {
                    using var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                        {DataSource=Path.Combine(folder,"isolated.db"),Pooling=false}.ToString());db.Open();
                    using var sqlCommand=db.CreateCommand();sqlCommand.CommandText=sql;sqlCommand.ExecuteNonQuery();
                }
                Sql("CREATE TRIGGER abort_pillar BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'pillar rollback'); END");
                var beforePillar=await Facts();await LocalEntryTests.Send(socket,39,terminal,29);
                Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,1,39,29)).Body[0]);
                Check.Equal(beforePillar,await Facts());Check.True(owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.IsEmpty);
                Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
                Sql("DROP TRIGGER abort_pillar");
            }
            await LocalEntryTests.Send(socket,39,terminal,23);
            var pillarNotice=await LocalEntryTests.ReadExpected(socket,0,38,23);
            int count=difficulty==0?9:14;
            Check.Equal((ushort)count,BinaryPrimitives.ReadUInt16LittleEndian(pillarNotice.Body.AsSpan(2)));
            Check.Equal(8+127*count,pillarNotice.Body.Length);
            Check.Equal(120U,BinaryPrimitives.ReadUInt32LittleEndian(pillarNotice.Body.AsSpan(10)));
            int fragments=0,stones=0;
            for(int i=1;i<count;i++)
            {
                uint item=BinaryPrimitives.ReadUInt32LittleEndian(pillarNotice.Body.AsSpan(10+127*i));
                Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(pillarNotice.Body.AsSpan(14+127*i)));
                if(item==10313459)fragments++;else if(item==10312874)stones++;else Check.True(false,"Unexpected pillar material");
            }
            Check.Equal(difficulty==0?7:10,fragments);Check.Equal(difficulty==0?1:3,stones);
            Check.Bytes([0],(await LocalEntryTests.ReadExpected(socket,0,31,23)).Body);
            await LocalEntryTests.Send(socket,37,new byte[8],24);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,37,24)).Body);
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
            var pillarRun=owner.Snapshot.Get<LocalDungeonState>()!;
            var clearFacts=await Facts();await LocalEntryTests.Send(socket,39,terminal,30);
            Check.Equal(8,(await LocalEntryTests.ReadExpected(socket,0,38,30)).Body.Length);Check.Equal(clearFacts,await Facts());
            foreach(var ground in pillarRun.GroundDrops.Values.OrderBy(row=>row.SceneSlot))
            {
                var pickupBody=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pickupBody,ground.ObjectKey);
                var pickup=new LocalDungeonPickupCommand(ground.ObjectKey,pickupBody.ToImmutableArray());
                Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)(await owner.SubmitAsync(pickup)).Outcome!).Result);
                Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)(await owner.SubmitAsync(pickup)).Outcome!).Result);
            }
            var savedAssets=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
            var savedAccount=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            ushort pillarActor=checked((ushort)(first+2)),ordinaryActor=checked((ushort)(first+3));
            string ordinaryKey=LocalDungeonCombatRules.DeathKey(pillarRun,room,ordinaryActor);
            Check.True(LocalDungeonCombatRules.ReadCommittedDeath(savedAccount,savedAssets,pillarRun,room,pillarActor).DungeonCleared);
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(savedAccount,
                savedAssets with {Receipts=savedAssets.Receipts.Remove(ordinaryKey)},pillarRun,room,pillarActor));
            long pillarRevision=savedAssets.Receipts[LocalDungeonCombatRules.DeathKey(pillarRun,room,pillarActor)].Revision;
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(savedAccount,
                savedAssets with {Receipts=savedAssets.Receipts.SetItem(ordinaryKey,savedAssets.Receipts[ordinaryKey] with {Revision=pillarRevision})},
                pillarRun,room,pillarActor));
            Check.Equal((uint)(difficulty==0?7:10),LocalItemRules.All(savedAssets).Single(item=>item.Template.TemplateId==10313459).Count);
            Check.Equal((uint)(difficulty==0?19:21),LocalItemRules.All(savedAssets).Single(item=>item.Template.TemplateId==10312874).Count);
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.IsEmpty);
            var cleared=await Facts();
            foreach(ushort resultSequence in new ushort[]{25,27})
            {
                // Independent native minimum result body. Wisdom consumes C46
                // with no card grants; the legal C70 callback is the barrier.
                await LocalEntryTests.Send(socket,46,new byte[42],resultSequence);
                if(resultSequence==25)
                {
                    await LocalEntryTests.ReadExpected(socket,0,34,resultSequence);
                    await LocalEntryTests.ReadExpected(socket,0,37,resultSequence);
                    Check.Equal(261,(await LocalEntryTests.ReadExpected(socket,0,35,resultSequence)).Body.Length);
                    await LocalEntryTests.ReadExpected(socket,0,36,resultSequence);
                }
                await LocalEntryTests.Send(socket,70,[],(ushort)(resultSequence+1));
                Check.Equal(17,(await LocalEntryTests.ReadExpected(socket,1,70,(ushort)(resultSequence+1))).Body.Length);
                Check.Bytes([9],(await LocalEntryTests.ReadExpected(socket,0,261,(ushort)(resultSequence+1))).Body);
                Check.Equal(cleared,await Facts());
            }
            await LocalEntryTests.Send(socket,69,[],31);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,69,31)).Body);
            await LocalEntryTests.Send(socket,70,[],32);Check.Equal(17,(await LocalEntryTests.ReadExpected(socket,1,70,32)).Body.Length);
            Check.Bytes([9],(await LocalEntryTests.ReadExpected(socket,0,261,32)).Body);
            await LocalEntryTests.Send(socket,72,new byte[]{2,exitOption,1},33);
            Check.Bytes(new byte[]{1,2,exitOption},(await LocalEntryTests.ReadExpected(socket,1,72,33)).Body);
            await LocalEntryTests.Send(socket,72,new byte[]{1,exitOption,1},34);
            if(exitOption==0)await LocalEntryTests.ReadExpected(socket,0,36,34);
            Check.Bytes(new byte[]{1,1,exitOption},(await LocalEntryTests.ReadExpected(socket,1,72,34)).Body);
            if(exitOption==0)await RetryFrames(socket,34,difficulty,false);
            else{await LocalEntryTests.ReadExpected(socket,0,23,34);await LocalEntryTests.ReadExpected(socket,0,24,34);}
            Check.Equal(exitOption==0?LocalDungeonPhase.Loading:LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            async Task RejectEarly(int target,ushort source)
            {
                string State()=>JsonSerializer.Serialize(new {Account=owner.Snapshot.Get<LocalAccountSnapshot>(),
                    Assets=owner.Snapshot.Get<LocalAssetsSnapshot>(),Run=owner.Snapshot.Get<LocalDungeonState>()});
                string prior=State();var durable=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
                byte[] premature=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(premature,(uint)(first+target));
                BinaryPrimitives.WriteUInt16LittleEndian(premature.AsSpan(4),source);
                await LocalEntryTests.Send(socket,39,premature,110);
                Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,1,39,110)).Body[0]);
                Check.Equal(prior,State());Check.Equal(JsonSerializer.Serialize(durable),
                    JsonSerializer.Serialize(await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
            }
            async Task<(long Revision,ushort Fatigue,uint Stones,int Receipts)> Facts()
            {
                var saved=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
                var assets=await store.ReadAssetsAsync(saved,default);
                return(saved.Selected!.Revision,saved.Selected.Gameplay.Progression.Fatigue,
                    LocalItemRules.All(assets).Single(item=>item.Template.TemplateId==LocalWisdomRules.Ticket).Count,
                    assets.Receipts.Count(pair=>pair.Key.StartsWith("wisdom-entry:")));
            }
        }
    }
}
