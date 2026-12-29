using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
    private static async Task WatcherAdmission()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));var token=deadline.Token;
        var store=new SqliteStateStore(Path.Combine(Program.Work,"watcher-admission-"+Guid.NewGuid().ToString("N")+".db"));
        await store.InitializeLocalEntryAsync(token);
        var room=new LocalDungeonRoom(0,0,100,[new(109013264,5,0)]);
        const uint pass=490023038,unlimited=490023670;
        var definition=new LocalDungeonDefinition(LocalWisdomRules.Watcher,100,0,0,0,room)
            {Rooms=[room],SelectableDifficulties=[0],EntryTicketCount=27,EntryFatigueCost=8,RoomFatigueCost=0,ResourceHash=new('A',64),
                DisableClearReward=true,WisdomPasses=[new(unlimited,0),new(pass,1)],WisdomReward=new(LocalWisdomRules.Policy,new('D',64),999999,0,null)};
        await using var owner=new GameSession(8,new EntryExecutor(store,definition,false,false));
        foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"WATCHENTRY"),
            new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new FundEntry(26)})await owner.SubmitAsync(command,token);
        using var entry=new LocalEntryModule(store,[1],()=>0);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(entry.Routes(),false),
            new MemorySink(),NullLogger.Instance,()=>owner,nativePartyNotices:true);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=token.Register(socket.Dispose);
        await server.StartAsync(token);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,token);
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var message=System.Text.Encoding.GetEncoding(936).GetBytes("时间引导石不足，进入裂缝注视者需要27个，请补足材料或使用有效通行证。");
        var expected=new byte[5+message.Length];expected[0]=2;BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(1),(uint)message.Length);message.CopyTo(expected,5);
        await LocalEntryTests.Send(socket,15,Convert.FromHexString("CFEAF505"),10);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,10)).Body);
        foreach(ushort op in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(socket,0,op,10);
        Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,488,10)).Body);
        var enter=Convert.FromHexString("CFEAF5050000000100FFFF00000000000000000000");
        await LocalEntryTests.Send(socket,16,enter,11);
        Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,11)).Body);
        Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,488,11)).Body);
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;var assets=await store.ReadAssetsAsync(account,token);
        Check.Equal(26L,LocalItemRules.All(assets).Sum(item=>(long)item.Count));
        // 通行证先于引导石；无限通行证持有即可，不扣任何东西。
        var stone=LocalItemRules.All(assets).Single();
        LocalAssetsSnapshot With(params uint[] ids)=>LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Concat(ids.Select((id,i)=>
            stone with {InstanceId=Guid.NewGuid(),Slot=checked((ushort)(130+i)),Count=1,Template=stone.Template with {TemplateId=id}})));
        Check.True(LocalWisdomRules.TryEntryDebits(With(pass),definition,out var paid));
        Check.Equal((pass,1U),(paid.Single().Expected!.Template.TemplateId,paid.Single().Count));
        Check.True(LocalWisdomRules.TryEntryDebits(With(pass,unlimited),definition,out var free)&&free.IsEmpty);
        await owner.SubmitAsync(new FundEntry(1),token);
        await LocalEntryTests.Send(socket,16,enter,12);
        Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,1,16,12)).Body[0]);
        foreach(ushort op in new ushort[]{13,5,2,2,28,29})
        {
            var packet=await LocalEntryTests.ReadExpected(socket,0,op,12);
            if(op==28)Check.Bytes(Convert.FromHexString("CFEAF505"),packet.Body.AsSpan(0,4).ToArray());
        }
        Check.Equal(0L,LocalItemRules.All(await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,token)).Sum(item=>(long)item.Count));
    }

    private static void WatcherRates(LocalWisdomEquipmentCatalog equipment)
    {
        static LocalWisdomBaseRates Parse(string rows)=>LocalWisdomEquipmentCatalog.ParseWatcherRates(
            $"[break in monster prob basic dungeon]\n{rows}\n[/break in monster prob basic dungeon]\n"+
            "[break in monster prob reward dungeon]\n109013266 10500 109013271 9999\n[/break in monster prob reward dungeon]");
        var reversed=Parse("109013271 8123\n109013261 123456");
        Check.Equal((123456U,8123U,0U),(reversed.Epic,reversed.Mythic,reversed.Product));
        Check.Throws<InvalidDataException>(()=>LocalWisdomEquipmentCatalog.ParseWatcherRates(""));
        foreach(var bad in new[]{"109013261 100","109013271 200","109013261 100 109013261 200 109013271 300",
            "109013261 100 109013271 200 109013271 300","109013261 -1 109013271 10","109013261 100 109013271 1000001",
            "109013261 999999 109013271 2"})
            Check.Throws<InvalidDataException>(()=>Parse(bad));

        var watcher=equipment.WatcherBase;var wisdom=equipment.WisdomBase;
        Check.Equal((150000U,5500U,0U),(watcher.Epic,watcher.Mythic,watcher.Product));
        Check.Equal("pvf",watcher.Source);
        Check.True(watcher!=wisdom);
        foreach(var rates in new[]{watcher,wisdom})
        {
            // 每个区间都检查首尾，分别放大神话、史诗，再叠加角色史诗倍率和探索神话增益。
            void Boundaries(int epic,int mythic,uint mythicEnd,uint epicWidth,int buffs=0,double multiplier=1)
            {
                byte Pool(uint draw)=>LocalWisdomRules.Pool(draw,epicPercent:epic,mythicPercent:mythic,
                    mythicBuffs:buffs,epicMultiplier:multiplier,baseRates:rates);
                uint epicEnd=mythicEnd+epicWidth;
                Check.Equal((byte)3,Pool(mythicEnd-1));
                Check.Equal((byte)2,Pool(mythicEnd));
                Check.Equal((byte)2,Pool(epicEnd-1));
                if(rates.Product!=0)Check.Equal((byte)1,Pool(epicEnd));
                Check.Equal((byte)0,Pool(epicEnd+rates.Product));
            }
            Boundaries(100,100,rates.Mythic,rates.Epic);
            Boundaries(100,200,2*rates.Mythic,rates.Epic);
            Boundaries(200,100,rates.Mythic,2*rates.Epic);
            Boundaries(200,200,2*rates.Mythic*106/100,3*rates.Epic,3,1.5);
            Check.Equal((byte)3,LocalWisdomRules.Pool(999999,mythicPercent:LocalPlayPolicy.GuaranteedMythic,baseRates:rates));
        }
        var buff=new LocalWisdomBuff(LocalWisdomBuff.Mythic,3);
        void Frozen(LocalWisdomReward plan,LocalWisdomBaseRates expected,LocalWisdomBaseRates other)
        {
            var restored=JsonSerializer.Deserialize<LocalWisdomReward>(JsonSerializer.Serialize(plan))!;
            Check.Equal(expected,restored.BaseRates);
            Check.True(restored is {EpicPercent:200,MythicPercent:200,EpicRateMultiplier:1.5}&&restored.Buff==buff);
            LocalWisdomRules.Validate(restored);
            Check.True(!LocalWisdomRules.Same(plan,plan with {BaseRates=other}));
        }
        Frozen(equipment.PlanWatcher(5,buff,200,200,1.5),watcher,wisdom);
        Frozen(equipment.Plan(5,false,buff,200,200,1.5),wisdom,watcher);
    }

    private static Task ActualWatcher()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(provider);var equipment=new LocalWisdomEquipmentCatalog(provider,items,new LocalOculusBossEquipmentCatalog(provider,items));
        equipment.Prepare();
        WatcherRates(equipment);
        var catalog=new LocalDungeonCatalog(provider,wisdomEquipment:equipment);
        var mazes=catalog.PreparedDefinitions().Where(row=>row.Id==LocalWisdomRules.Watcher).OrderBy(row=>row.MazeIndex).ToArray();
        Check.Equal(4,mazes.Length);
        foreach(var maze in mazes)
        {
            Check.Equal(27U,maze.EntryTicketCount);Check.Equal((ushort)8,maze.EntryFatigueCost);Check.Equal((ushort)0,maze.RoomFatigueCost);
            Check.Equal(300000,maze.WatcherCap);Check.Equal(1800,maze.WatcherPoints[109013264]);
            Check.Equal(8,maze.WatcherPoints.Count);Check.True(!maze.WatcherPoints.ContainsKey(LocalWisdomRules.WatcherMarker));
            Check.True(maze.DisableClearReward&&maze.SelectableDifficulties is [0]&&maze.WisdomStones.Contains(490022159U));
            Check.Equal(13,maze.WisdomPasses.Length);Check.Equal(new LocalWisdomPass(490023670,0),maze.WisdomPasses[0]);
            Check.True(maze.WisdomPasses.Contains(new(490023038,1))&&maze.Start.Monsters.IsEmpty);
            var boss=maze.Rooms.Single(maze.IsBossRoom);
            Check.True(boss.Monsters.All(m=>m.Level==135)&&boss.Monsters.Count(m=>m is {Type:3,BlocksRoom:false,Code:LocalWisdomRules.WatcherMarker})==1);
        }
        // 波次按原始行号触发，发送顺序必须和地图一致。
        var first=mazes[0].Rooms.Single(mazes[0].IsBossRoom);
        Check.Equal((100003443U,19,109013270U,LocalWisdomRules.WatcherMarker,109013264U),
            (first.MapId,first.Monsters.Length,first.Monsters[0].Code,first.Monsters[1].Code,first.Monsters[18].Code));
        Check.True(mazes[3].Rooms.OrderBy(r=>r.Y).Select(r=>r.MapId).SequenceEqual(new uint[]{100003449,100003450,100003451,100003452}));
        LocalCharacter Hero(byte level,bool cleared)=>TownRouteCatalogTests.Character(level,12196) with {Gameplay=LocalGameplayProfile.Empty with
            {Initialized=true,Quests=LocalQuestState.Empty with {Cleared=cleared?ImmutableDictionary<ushort,byte>.Empty.Add(12483,1):ImmutableDictionary<ushort,byte>.Empty}}};
        Check.True(!catalog.AvailableForCharacter(182,Hero(99,true)).Contains(LocalWisdomRules.Watcher)
            &&!catalog.AvailableForCharacter(182,Hero(100,false)).Contains(LocalWisdomRules.Watcher)
            &&catalog.AvailableForCharacter(182,Hero(100,true)).Contains(LocalWisdomRules.Watcher));
        var seen=new int[4];
        for(uint seed=0;seed<4000;seed++)seen[catalog.GetForCharacter(182,LocalWisdomRules.Watcher,Hero(100,true),0,[],0,seed)!.MazeIndex]++;
        Check.True(seen.Take(3).All(n=>n is >1100 and <1330)&&seen[3] is >280 and <430,string.Join(',',seen));
        var materials=new LocalAwakeningMaterialDropCatalog(provider,items);materials.Prepare(mazes);
        var drops=new LocalDungeonDropCatalog(provider,items,equipment);drops.Prepare(mazes);
        var pools=new HashSet<byte>();
        for(uint seed=0;seed<5000&&pools.Count<3;seed++)
        {
            var plan=equipment.PlanWatcher(seed,default,100,100,1);
            Check.Equal(equipment.WatcherBase,plan.BaseRates);
            Check.True(plan.Pool is 0 or 2 or 3);
            if(!pools.Add(plan.Pool))continue;
            foreach(var maze in mazes)
            {
                var room=maze.Rooms.Single(maze.IsBossRoom);int at=room.Monsters.ToList().FindIndex(m=>LocalWisdomRules.IsWatcherBoss(maze,m));
                var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,182,[maze.Id],maze with {WisdomReward=plan})
                    {RunId=Guid.NewGuid(),Room=room,Seed=seed,RewardLevel=100};
                ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+at));
                var fallen=drops.Roll(run,actor,room.Monsters[at]);
                long Count(uint id)=>fallen.Where(row=>row.Template?.TemplateId==id).Sum(row=>(long)row.StackCount);
                Check.Equal(3L,Count(490020105));Check.Equal(10L,Count(10313459));Check.True(Count(10312874) is 2 or 3);
                Check.Equal(plan.Pool!=0,plan.Reward is {} gear&&fallen.Contains(gear));
                Check.True(fallen.Length<=LocalDungeonDropRules.MaximumDropsPerDeath);
                LocalDungeonDropRules.Freeze(run,room,actor,1,fallen,DateTimeOffset.UtcNow);
                _=materials.Roll(run,actor,room.Monsters[at]);
                Check.True(drops.Roll(run,checked((ushort)(actor-at+room.Monsters.ToList().FindIndex(m=>m.Dummy))),room.Monsters.Single(m=>m.Dummy)).IsEmpty);
            }
        }
        Check.True(pools.SetEquals([0,2,3]));
        // GM 倍率在入场时冻结，领主掉落按同一倍率复验。
        var boosted=equipment.PlanWatcher(5,new(LocalWisdomBuff.Mythic,3),200,200,1.5);var held=mazes[3] with {WisdomReward=boosted};
        var end=held.Rooms.Single(held.IsBossRoom);
        var again=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,182,[held.Id],held){RunId=Guid.NewGuid(),Room=end,Seed=5,RewardLevel=100};
        _=drops.Roll(again,checked((ushort)(LocalDungeonNavigation.ActorBase(again)+1)),end.Monsters[1]);
        return Task.CompletedTask;
    }
}
