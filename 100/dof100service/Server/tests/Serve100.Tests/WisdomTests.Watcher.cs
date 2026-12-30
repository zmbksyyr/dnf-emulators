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

    private static async Task ActualWatcher()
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
            Check.Equal(0,maze.WatcherGaugeCost);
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
        var guides=catalog.PreparedDefinitions().Where(row=>row.Id==LocalWisdomRules.EndGuide).OrderBy(row=>row.MazeIndex).ToArray();
        var drops=new LocalDungeonDropCatalog(provider,items,equipment);drops.Prepare(mazes.Concat(guides));
        Check.Equal(8,guides.Length);
        var hero=Hero(100,true);
        hero=hero with {Gameplay=hero.Gameplay with {Progression=hero.Gameplay.Progression with {WatcherGauge=100000}}};
        Check.True(catalog.AvailableForCharacter(182,hero).Contains(LocalWisdomRules.EndGuide)
            &&!catalog.AvailableForCharacter(182,Hero(99,true)).Contains(LocalWisdomRules.EndGuide)
            &&!catalog.AvailableForCharacter(182,Hero(100,false)).Contains(LocalWisdomRules.EndGuide));
        Check.True(catalog.GetForCharacter(183,LocalWisdomRules.EndGuide,hero,0,[]) is null
            &&catalog.GetForCharacter(182,LocalWisdomRules.EndGuide,hero,0,[],1) is null
            &&catalog.GetForCharacter(182,LocalWisdomRules.EndGuide,Hero(100,false),12483,[12483]) is null);
        var visited=new HashSet<byte>();
        for(uint seed=0;seed<256&&visited.Count<guides.Length;seed++)
        {
            var maze=catalog.GetForCharacter(182,LocalWisdomRules.EndGuide,hero,0,[],0,seed)!;
            if(!visited.Add(maze.MazeIndex))continue;
            Check.Equal(guides[maze.MazeIndex].ResourceHash,maze.ResourceHash);
            Check.Equal(100000,maze.WatcherGaugeCost);Check.Equal(27U,maze.EntryTicketCount);
            Check.Equal((ushort)8,maze.EntryFatigueCost);Check.Equal((ushort)0,maze.RoomFatigueCost);
            Check.True(maze.WisdomPasses.SequenceEqual(mazes[0].WisdomPasses)&&maze.WisdomStones.SequenceEqual(mazes[0].WisdomStones));
            Check.True(maze.Start.Monsters.IsEmpty&&maze.DisableClearReward&&maze.SelectableDifficulties is [0]);
            var room=maze.Rooms.Single(maze.IsBossRoom);
            Check.Equal(11,maze.Rooms.Length);
            Check.Equal(maze.MazeIndex<4?(100003454U,100003473U):(100003474U,100003503U),(maze.Start.MapId,room.MapId));
            // 终末的真领主是首行普通怪，第二行带 boss 标记的对象只负责演出。
            Check.True(room.Monsters is [{Code:109013262,BlocksRoom:true},{Code:109013275,Type:3,Dummy:true,BlocksRoom:false},..]);
            var plan=maze.WisdomReward!;
            Check.Equal(plan.EndGuideGuest is null?2:3,room.Monsters.Length);
            if(plan.EndGuideGuest is {} extra)
                Check.True(room.Monsters[2] is {EndGuideGuest:true,BlocksRoom:true,Dummy:false} visitor&&visitor.Code==extra.Code&&visitor.Level==extra.Level);
            Check.True(LocalWisdomRules.IsWatcherBoss(maze,room.Monsters[0])&&!LocalWisdomRules.IsWatcherBoss(maze,room.Monsters[1]));
            var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,182,[maze.Id],maze)
                {RunId=Guid.NewGuid(),Room=room,Seed=seed,RewardLevel=100};
            ushort actor=LocalDungeonNavigation.ActorBase(run),marker=checked((ushort)(actor+1));
            Check.True(LocalWisdomRules.IsWatcherMarker(run,room,marker)&&!LocalWisdomRules.IsWatcherMarker(run,room,actor));
            Check.True(drops.Roll(run,marker,room.Monsters[1]).IsEmpty);
            Check.True(plan is {Pool:2,Reward:{Mythology:null},PillarRewards:false});
            LocalWisdomRules.Validate(plan);
            var fallen=drops.Roll(run,actor,room.Monsters[0]);
            Check.Equal(1,fallen.Count(row=>row==plan.Reward));
            Check.Equal(3L,fallen.Where(row=>row.Template?.TemplateId==490020105).Sum(row=>(long)row.StackCount));
            LocalDungeonDropRules.Freeze(run,room,actor,1,fallen,DateTimeOffset.UtcNow);
            // 每条迷宫有两个独立的引导石掉落点，保底 7 个，另有 4 次独立抽取。
            var sources=maze.Rooms.Where(r=>r.Monsters.Any(m=>m.Code==109013274)).ToArray();
            Check.Equal(2,sources.Length);
            foreach(var source in sources)
            {
                var side=run with {Room=source};
                int at=source.Monsters.ToList().FindIndex(m=>m.Code==109013274);
                var loot=drops.Roll(side,checked((ushort)(LocalDungeonNavigation.ActorBase(side)+at)),source.Monsters[at]);
                Check.True(loot.Where(row=>row.Template?.TemplateId==10312874).Sum(row=>(long)row.StackCount) is >=7 and <=11);
            }
        }
        Check.Equal(8,visited.Count);
        // 原表先门将后洛多斯。检查每段两端和最后的空白区，不用抽样频率代替边界。
        uint[] guests=[109013266,109013265,109013267,109013268,109013269,109013271];
        uint begin=0;
        foreach(uint code in guests)
        {
            uint limit=begin+(code==109013271?5500U:10500U);
            Check.Equal(code,equipment.EndGuideGuestCode(begin));
            Check.Equal(code,equipment.EndGuideGuestCode(limit-1));
            begin=limit;
        }
        Check.Equal(0U,equipment.EndGuideGuestCode(58000));
        Check.Equal(0U,equipment.EndGuideGuestCode(999999));
        // 希洛克追击药水：每人 21000，门将仍是 5500；百分百药水占满整张票，不会落空也不会出门将。
        begin=0;
        foreach(uint code in guests)
        {
            uint limit=begin+(code==109013271?5500U:21000U);
            Check.Equal(code,equipment.EndGuideGuestCode(begin,pursuitBonus:10500));
            Check.Equal(code,equipment.EndGuideGuestCode(limit-1,pursuitBonus:10500));
            begin=limit;
        }
        Check.Equal(0U,equipment.EndGuideGuestCode(110500,pursuitBonus:10500));
        for(uint ticket=0;ticket<1000000;ticket+=199999)
            Check.True(equipment.EndGuideGuestCode(ticket,pursuitBonus:189500) is >=109013265 and <=109013269);
        Check.Equal(109013269U,equipment.EndGuideGuestCode(999999,pursuitBonus:189500));
        // 普利昂追击药水只改普利昂的出现率，结果随入场冻结。
        for(uint seed=0;seed<200;seed++)
        {
            var plain=equipment.PlanWatcher(seed,default,100,100,1);var chased=equipment.PlanWatcher(seed,default,100,100,1,150000);
            Check.Equal(equipment.WatcherBase.Epic+150000,chased.BaseRates!.Epic);Check.Equal(plain.Outcome,chased.Outcome);
            Check.Equal(plain.Pool==0&&plain.Outcome<equipment.WatcherBase.Mythic+equipment.WatcherBase.Epic+150000?(byte)2:plain.Pool,chased.Pool);
            Check.True(!LocalWisdomRules.Same(plain,chased)&&LocalWisdomRules.Same(chased,equipment.PlanWatcher(seed,default,100,100,1,150000)));
        }
        var sets=new Dictionary<uint,uint[]>
        {
            [109013265]=[100322830,100345356,100140559],
            [109013266]=[100322829,100345355,100130747],
            [109013267]=[100322828,100345354,100120733],
            [109013268]=[100322826,100345352,100100843],
            [109013269]=[100322827,100345353,100110791]
        };
        // 倍率只改乱入结果。每组各取装备和材料的实际样本，另验神话及未命中。
        var samples=new HashSet<(uint Code,bool Material)>();
        for(uint seed=0;seed<512&&samples.Count<12;seed++)
        {
            var plain=equipment.PlanEndGuide(seed,0,0);
            Check.True(plain is {Pool:2,Reward:{Mythology:null},EndGuideGuest:null});
            foreach(var plan in new[]{plain,equipment.PlanEndGuide(seed,10000,0),equipment.PlanEndGuide(seed,0,LocalPlayPolicy.GuaranteedMythic)})
            {
                var guest=plan.EndGuideGuest;
                uint code=guest?.Code??0;
                bool material=guest?.Reward.Template?.TemplateId==10316033;
                if(!samples.Add((code,material)))continue;
                Check.Equal(plain.Reward,plan.Reward);
                LocalWisdomRules.Validate(plan);
                var original=guides[seed%8];
                var dungeon=LocalWisdomRules.BindEndGuide(original,plan);
                var room=dungeon.Rooms.Single(dungeon.IsBossRoom);
                Check.True(original.MatchesPreparedVariant(dungeon)&&original.Rooms.Single(original.IsBossRoom).Monsters.Length==2);
                var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,182,[dungeon.Id],dungeon)
                    {RunId=Guid.NewGuid(),Room=room,Seed=seed,RewardLevel=100};
                ushort guardian=LocalDungeonNavigation.ActorBase(run);
                var guaranteed=drops.Roll(run,guardian,room.Monsters[0]);
                Check.Equal(1,guaranteed.Count(r=>r==plain.Reward));
                if(guest is null){Check.Equal(2,room.Monsters.Length);continue;}
                Check.True(!guaranteed.Contains(guest.Reward));
                Check.Equal(3,room.Monsters.Length);
                Check.True(room.Monsters[2] is {EndGuideGuest:true,BlocksRoom:true,Level:135}&&room.Monsters[2].Code==code);
                ushort actor=checked((ushort)(guardian+2));
                var reward=drops.Roll(run,actor,room.Monsters[2]).Single();
                Check.Equal(guest.Reward,reward);
                Check.Equal(code==109013271,reward.Mythology is not null);
                if(material)Check.True(reward is {PvfDungeonReward:true,StackCount:1,Template.Kind:LocalItemKind.Stackable});
                else if(code!=109013271)Check.True(sets[code].Contains(reward.Template!.TemplateId));
                Check.Throws<InvalidDataException>(()=>LocalWisdomRules.BindEndGuide(dungeon,plan));
                var changed=plan with {EndGuideGuest=guest with {Reward=plain.Reward!}};
                Check.True(!LocalWisdomRules.Same(plan,changed));
                var wrong=run with {Definition=dungeon with {WisdomReward=changed}};
                Check.Throws<InvalidDataException>(()=>drops.Roll(wrong,actor,room.Monsters[2]));
            }
        }
        Check.True(samples.SetEquals(sets.Keys.SelectMany(code=>new[]{(code,false),(code,true)}).Append((109013271U,false)).Append((0U,false))));
        await PlayEndGuideRoute(guides[0],equipment,drops);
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
    }

    // 用实际入场生成的随机种子和整张 PVF 地图回放。只有此测试目录指定斯宾塞，以覆盖神话落地、拾取和重读。
    private sealed class EndGuideRoute(LocalDungeonDefinition maze,LocalWisdomEquipmentCatalog equipment):ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>[maze.Id];
        public LocalDungeonDefinition Get(int gate,uint id,byte level)=>maze;
        public LocalDungeonDefinition GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,
            ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed)
            =>LocalWisdomRules.BindEndGuide(maze,equipment.PlanEndGuide(seed,0,LocalPlayPolicy.GuaranteedMythic));
    }
    private static async Task PlayEndGuideRoute(LocalDungeonDefinition maze,LocalWisdomEquipmentCatalog equipment,LocalDungeonDropCatalog drops)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var token=deadline.Token;
        var store=new SqliteStateStore(Path.Combine(Program.Work,"end-guide-route-"+Guid.NewGuid().ToString("N")+".db"));
        await store.InitializeLocalEntryAsync(token);
        await using var owner=new GameSession(8,new EntryExecutor(store,maze,false,false,new EndGuideRoute(maze,equipment),drops));
        foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"ENDROUTE"),
            new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new FundEntry(27,100000),
            new LocalDungeonSelectCommand(0),new LocalDungeonEnterCommand(maze.Id,true,0),new LocalDungeonLoadedCommand()})
            await owner.SubmitAsync(command,token);
        LocalDungeonState Run()=>owner.Snapshot.Get<LocalDungeonState>()!;
        LocalAccountSnapshot Account()=>owner.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(LocalDungeonPhase.Ready,Run().Phase);
        Check.Equal(0,Account().Selected!.Gameplay.Progression.WatcherGauge);
        var planned=Run().Definition!.WisdomReward!.EndGuideGuest!;
        Check.True(planned.Code==109013271&&planned.Reward.Mythology!=null);
        var paths=new Queue<List<LocalDungeonRoom>>();
        paths.Enqueue([maze.Start]);
        var seen=new HashSet<LocalDungeonRoom>{maze.Start};
        while(!maze.IsBossRoom(paths.Peek()[^1]))
        {
            var path=paths.Dequeue();var from=path[^1];
            foreach(var next in maze.Rooms)
            {
                var (exit,entry)=(next.X-from.X,next.Y-from.Y) switch{(1,0)=>(1,4),(-1,0)=>(4,1),(0,-1)=>(2,8),(0,1)=>(8,2),_=>(0,0)};
                if((from.Gates&exit)!=0&&(next.Gates&entry)!=0&&seen.Add(next))paths.Enqueue([..path,next]);
            }
        }
        foreach(var next in paths.Dequeue().Skip(1))
        {
            await owner.SubmitAsync(new LocalDungeonMoveCommand(next.X,next.Y),token);
            await owner.SubmitAsync(new LocalDungeonLoadedCommand(),token);
            var room=Run().Room!;
            Check.Equal(next.MapId,room.MapId);
            ushort first=LocalDungeonNavigation.ActorBase(Run());
            for(int i=0;i<room.Monsters.Length;i++)
            {
                if(!room.Monsters[i].BlocksRoom)continue;
                ushort actor=checked((ushort)(first+i));
                var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),Run().CharacterId);
                var result=(LocalDungeonCombatOutcome)(await owner.SubmitAsync(new LocalDungeonDeathCommand(actor,Run().CharacterId,body.ToImmutableArray()),token)).Outcome!;
                Check.True(result.Result==LocalDungeonCombatStatus.Accepted,result.Reason??"Unexpected death rejection");
                Check.Equal(room.Monsters[i].EndGuideGuest,result.DungeonClearCommitted);
                if(!room.Monsters[i].EndGuideGuest)continue;
                var ground=result.Drops.Single();
                Check.Equal(planned.Reward,ground.Reward);
                var pick=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pick,ground.ObjectKey);
                var response=await owner.SubmitAsync(new LocalDungeonPickupCommand(ground.ObjectKey,pick.ToImmutableArray()),token);
                Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)response.Outcome!).Result);
            }
        }
        var saved=await store.ReadAssetsAsync(Account(),token);
        Check.Equal(LocalDungeonNavigation.ActorBase(Run()),LocalWisdomRules.RequireClear(Account(),saved,Run()));
        Check.Equal(planned.Reward.Mythology,LocalItemRules.All(saved).Single(i=>i.Template.TemplateId==planned.Reward.Template!.TemplateId).Attributes.Mythology);
    }
}
