using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;
using System.Buffers.Binary;

namespace Serve100.Tests;

internal static class MiningTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mining EV4170 persists factory and robot upgrades and grants task coins only once",Flow);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Mining EV4170 uses PVF event actions and quantities for every carbon stack",MiningCarbonTests.Actual);
    }

    private const uint CoinId=490023733;
    private sealed class Templates:ILocalItemTemplates
    {
        public bool Furnace {get;set;}
        private static readonly LocalItemTemplate Coin=new(CoinId,LocalItemKind.Stackable,121,176,ushort.MaxValue,
            10000,0,1,ushort.MaxValue,new string('B',64)){PvfGiftItem=true,ResourceExpiration=int.MaxValue};
        public LocalItemTemplate? Get(uint template)=>template switch
        {
            CoinId=>Coin,
            490023731=>Coin with {TemplateId=template},
            >=490023719 and <=490023729 when Furnace=>Coin with {TemplateId=template},
            _=>null
        };
    }

    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand,IModuleOutcome
    {
        public string Status=>"Seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class Bootstrap(ICommandExecutor executor):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",seed)):executor.ExecuteAsync(command,context,token);
    }
    private sealed class EntryReply:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult(packet.Opcode==4?"LocalEntrySelected":"LocalEntryTownReady"));
    }

    private static async Task Flow()
    {
        MiningAreasTests.Verify();
        var source=await LocalGmGameTests.New("mining");
        string path=Path.Combine(Program.Work,"mining-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        // The native town bootstrap reads today's saved daily claim as well.
        var now=DateTimeOffset.UtcNow;
        var templates=new Templates();
        var executor=new LocalMiningExecutor(store,store,templates,new FoundationExecutor(),()=>now);
        await using var session=new GameSession(4,new Bootstrap(executor));
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        await session.SubmitAsync(new Seed(account,before));
        async Task<LocalMiningOutcome> Run(uint kind)
        {
            var result=await session.SubmitAsync(new LocalMiningCommand(kind,0,0));
            return (LocalMiningOutcome)result.Outcome!;
        }
        static long Coins(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets)
            .Where(row=>row.Template.TemplateId==CoinId).Sum(row=>(long)row.Count);
        Check.Equal(0L,Coins(before));
        var start=await Run(1);
        Check.True(start.Accepted);Check.Equal(2000,start.State.TotalOre);
        int firstFactory=start.State.FactoryLevels[0],firstUnit=start.State.UnitLevels[0][0];
        var factory=await Run(3);
        Check.True(factory.Accepted);Check.Equal(1500,factory.State.TotalOre);
        Check.Equal(firstFactory+1,factory.State.FactoryLevels[0]);
        var robot=await Run(4);
        Check.True(robot.Accepted);Check.Equal(1400,robot.State.TotalOre);
        Check.Equal(firstUnit+1,(int)robot.State.UnitLevels[0][0]);
        bool native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var route=LocalFateModule.Routes([],null!,mining:true).Single(r=>r.Key.Opcode==681).Value;
            var sent=new List<WirePacket>();
            var context=new RouteContext(session,(bytes,_)=>{sent.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            var claim=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,681,41,false,
                new PacketWriter().U32(4170).U32(7).U32(123).U32(0).Bytes(),[]);
            Check.True(BodyProbes.For(681)!.Accepts(claim));
            Check.Equal("LocalMiningUpdated",(await route.HandleAsync(claim,context,default)).Outcome);
            Check.Equal((byte)1,sent.Single(p=>p.Opcode==1983).Body[10]);
            Check.True(sent.Any(p=>p.Opcode==13)&&sent.Single(p=>p.Opcode==681).Body[0]==1);
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1983,13,681}));
            var claimed=session.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(10L,Coins(claimed));
            Check.True(claimed.Items.Single(row=>row.Template.TemplateId==CoinId) is {Location:0,Slot:>=121 and <=176});
            sent.Clear();
            Check.Equal("LocalMiningRejected",(await route.HandleAsync(claim,context,default)).Outcome);
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{681,1983}));
            Check.Equal((byte)1,sent.Last().Body[10]);
            // Re-entry trace: C4, C120 to TownReady, no C143. The start page
            // then repeats C681 action 0 (12-byte operands, optionally padded).
            var currentOwner=session.Snapshot.Get<LocalAccountSnapshot>()!;
            int version=(await store.ReadMiningAsync(currentOwner,default)).Version;
            var entry=new EntryReply();
            var handlers=NativeFinishedModule.Routes([
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,4),entry),
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),entry)],mining:store)
                .ToDictionary(row=>row.Key.Opcode,row=>row.Value);
            async Task Enter(ushort op)
            {
                sent.Clear();
                await handlers[op].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,op,44,false,[],[]),context,default);
            }
            void VerifyMine(WirePacket push)
            {
                Check.Equal((ushort)1981,push.Opcode);
                Check.Equal(952,push.Body.Length);
                Check.Equal(1400,BinaryPrimitives.ReadInt32LittleEndian(push.Body.AsSpan(8)));
                Check.Equal((byte)1,push.Body[18]);
                Check.Equal((byte)1,push.Body[29]);
                Check.Equal((byte)1,push.Body[738]);
            }
            await Enter(4);await Enter(120);Check.Equal(0,sent.Count);
            await Enter(4);await Enter(120);VerifyMine(sent.Single());
            await Enter(120);Check.Equal(0,sent.Count);
            foreach(int width in new[]{12,16})
            {
                var open=claim with {Body=Convert.FromHexString("4A10000000000000788E276B00000000")[..width]};
                sent.Clear();
                Check.Equal("LocalEvent4170MiningStarted",(await route.HandleAsync(open,context,default)).Outcome);
                Check.True(sent.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,681),(0,1981)}));
                Check.Bytes(LocalFatePackets.Event4170Success(0),sent[0].Body);
                VerifyMine(sent[1]);
                foreach(var channel in new[]{LocalChannelCatalog.FreeDuelId,LocalChannelCatalog.RankedDuelId})
                {
                    sent.Clear();
                    var result=await route.HandleAsync(open,context with {ChannelId=channel},default);
                    Check.Equal("LocalEvent4170Acknowledged",result.Outcome);
                    Check.Bytes(LocalFatePackets.Event4170Success(0),sent.Single().Body);
                }
            }
            var today=await store.ReadMiningAsync(currentOwner,default);
            Check.Equal(version,today.Version);
            Check.True(today.Claimed[0]);
            var full=(byte[])NativeFinishedTemplates.AfterBootstrap.First(p=>p.Opcode==1981).Body.Clone();
            LocalFateModule.ProjectMining(robot.State,full);
            Check.Equal(1400,BinaryPrimitives.ReadInt32LittleEndian(full.AsSpan(8)));
            Check.Equal((byte)1,full[18]);Check.Equal((byte)1,full[29]);
            sent.Clear();
            // Start a fresh mining day at 06:00 UTC+8 so advancing simulated
            // production by 54 minutes cannot cross the daily reset.
            now=new DateTimeOffset(now.UtcDateTime.Date.AddDays(1).AddHours(22),TimeSpan.Zero);
            var buff=claim with {Sequence=42,Body=Convert.FromHexString("4A10000006000000BB91276B0000000001000000")};
            Check.Equal("LocalMiningUpdated",(await route.HandleAsync(buff,context,default)).Outcome);
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1982,1985,1983,681}));
            Check.Equal(1,BinaryPrimitives.ReadInt32LittleEndian(sent[0].Body.AsSpan(56)));
            Check.Equal(1375,BinaryPrimitives.ReadInt32LittleEndian(sent[1].Body.AsSpan(8)));
            Check.Equal(1,BinaryPrimitives.ReadInt32LittleEndian(sent[2].Body.AsSpan(18)));
            sent.Clear();
            Check.Equal("LocalMiningRejected",(await route.HandleAsync(buff,context,default)).Outcome);
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{681,1985}));
            Check.Equal(1375,BinaryPrimitives.ReadInt32LittleEndian(sent.Last().Body.AsSpan(8)));
            // No furnace templates are loaded in this fixture. The rejected
            // draw must report the saved balance, not the proposed debit.
            var furnace=claim with {Body=Convert.FromHexString("4A1000000B00000090C1276B00000000")};
            sent.Clear();
            Check.Equal("LocalMiningRejected",(await route.HandleAsync(furnace,context,default)).Outcome);
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{681,1985}));
            Check.Equal(1375,BinaryPrimitives.ReadInt32LittleEndian(sent.Last().Body.AsSpan(8)));
            Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(sent.Last().Body.AsSpan(12)));
            sent.Clear();
            now=now.AddSeconds(1081);
            var timer=claim with {Sequence=43,Body=new PacketWriter().U32(4170).U32(8).U32(0).Bytes()};
            await route.HandleAsync(timer,context,default);
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1984,681}));
            Check.Equal((byte)1,sent[0].Body[9]);
            Check.True(sent[0].Body.AsSpan(14).IndexOfAnyExcept((byte)0)<0);

            // Actual C681 clicks from the daily and limited mission tabs.
            var special=claim with {Sequence=44,Body=Convert.FromHexString("4A100000070000007BBE276B03000000")};
            var upgrade=claim with {Sequence=45,Body=Convert.FromHexString("4A10000007000000EEBD276B13000000")};
            Check.True(BodyProbes.For(681)!.Accepts(special));
            sent.Clear();
            Check.Equal("LocalMiningRejected",(await route.HandleAsync(special,context,default)).Outcome);
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{681,1983}));
            Check.Equal((byte)0,sent[1].Body[10+3*7]);
            Check.Equal(10L,Coins(session.Snapshot.Get<LocalAssetsSnapshot>()!));
            now=now.AddSeconds(2160);
            var collect=claim with {Body=Convert.FromHexString("4A1000000900000069BE276B00000000")};
            for(int i=1;i<=3;i++)
            {
                sent.Clear();
                Check.Equal("LocalMiningUpdated",(await route.HandleAsync(collect,context,default)).Outcome);
                Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1982,1984,1983,13,681}));
                Check.Equal((byte)i,sent[1].Body[8]);
                Check.Equal(i,BinaryPrimitives.ReadInt32LittleEndian(sent[2].Body.AsSpan(11+3*7)));
            }
            sent.Clear();
            Check.Equal("LocalMiningRejected",(await route.HandleAsync(collect,context,default)).Outcome);
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{681,1984}));
            Check.Equal((byte)3,sent[1].Body[8]);
            Check.Equal((byte)0,sent[1].Body[9]);
            foreach(var (packet,index,total) in new[]{(special,3,30L),(upgrade,19,80L)})
            {
                sent.Clear();
                Check.Equal("LocalMiningUpdated",(await route.HandleAsync(packet,context,default)).Outcome);
                Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1983,13,681}));
                Check.Equal(7u,BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body));
                Check.Equal((byte)1,sent[0].Body[10+index*7]);
                Check.Bytes(LocalFatePackets.Event4170Success(7),sent[2].Body);
                Check.Equal(total,Coins(session.Snapshot.Get<LocalAssetsSnapshot>()!));
                foreach(uint action in new uint[]{7})
                {
                    sent.Clear();
                    var retry=packet with {Body=new PacketWriter().U32(4170).U32(action).U32(124).U32((uint)index).Bytes()};
                    Check.Equal("LocalMiningRejected",(await route.HandleAsync(retry,context,default)).Outcome);
                    Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{681,1983}));
                    Check.Equal(action,BinaryPrimitives.ReadUInt32LittleEndian(sent[1].Body));
                    Check.Equal((byte)1,sent[1].Body[10+index*7]);
                    Check.Equal(total,Coins(session.Snapshot.Get<LocalAssetsSnapshot>()!));
                }
            }
        }
        finally{NativeGameCodec.Enabled=native;}
        var query=await Run(0);
        Check.True(query.Accepted&&!query.State.Claimed[0]&&query.State.Claimed[3]);
        var current=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var reopened=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await reopened.InitializeLocalEntryAsync(default);
        var saved=await reopened.ReadMiningAsync(current,default);
        Check.Equal(1375,saved.TotalOre);Check.True(!saved.Claimed[0]);Check.Equal(1,saved.Progress[1]);
        Check.Equal(firstFactory+1,saved.FactoryLevels[0]);
        Check.Equal(firstUnit+1,(int)saved.UnitLevels[0][0]);
        Check.True(saved.Claimed[3]&&saved.Claimed[19]);
        Check.Equal(80L,Coins(await reopened.ReadAssetsAsync(current,default)));
        await MiningCarbonTests.Verify(session,store);

        // 成品服 20261222-012611：动作 11 合成扣 1000，应答带物品和数量；动作 10 一键收取全部晶炭与特产。
        await using var smelter=new GameSession(4,new Bootstrap(executor));
        using(var login=await store.PrepareLoginAsync(smelter.Id,default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default)){select.Commit();account=select.Proposed;}
        await smelter.SubmitAsync(new Seed(account,await store.ReadAssetsAsync(account,default)));
        async Task<LocalMiningState> Mine()=>((LocalMiningOutcome)(await smelter.SubmitAsync(new LocalMiningCommand(0))).Outcome!).State;
        NativeGameCodec.Enabled=true;
        try
        {
            templates.Furnace=true;
            var route=LocalFateModule.Routes([],null!,mining:true).Single(r=>r.Key.Opcode==681).Value;
            var sent=new List<WirePacket>();
            var context=new RouteContext(smelter,(bytes,_)=>{sent.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            WirePacket Click(string hex)=>new(TransportKind.Game,PacketDirection.ClientToServer,1,681,50,false,Convert.FromHexString(hex),[]);
            int U32(byte[] body,int at)=>BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at));
            int ore=(await Mine()).TotalOre;
            var made=await route.HandleAsync(Click("4A1000000B0000008061296B00000000"),context,default);
            Check.True(made.Outcome=="LocalMiningUpdated",made.Detail??"");
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1981,1985,13,681}));
            Check.Equal((11,ore-1000,1),(U32(sent[0].Body,0),U32(sent[0].Body,8),U32(sent[0].Body,12)));
            Check.Bytes(Convert.FromHexString("014A1000000B000000"),sent[3].Body[..9]);
            Check.True(LocalMiningFurnace.RewardIds.Contains((uint)U32(sent[3].Body,9)));Check.Equal(1,U32(sent[3].Body,13));

            sent.Clear();now=now.AddHours(1);
            int pending=(int)(await Mine()).Stored;
            Check.Equal("LocalMiningUpdated",(await route.HandleAsync(Click("4A1000000A0000008461296B00000000"),context,default)).Outcome);
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1985,1981,13,681}));
            Check.Equal(ore-1000+pending,U32(sent[0].Body,8));
            var after=(await Mine());
            Check.True(pending>0&&after.Stored<1&&after.SpecialReady[0]==0);
            sent.Clear();
            Check.Equal("LocalMiningRejected",(await route.HandleAsync(Click("4A1000000A0000008461296B00000000"),context,default)).Outcome);
        }
        finally{NativeGameCodec.Enabled=false;}
    }
}
