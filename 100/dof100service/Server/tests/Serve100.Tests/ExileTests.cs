using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ExileTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in ExileReconnectTests.Cases())yield return test;
        foreach(var test in LocalSemiRaidRetryTests.Cases())yield return test;
        foreach(var test in ExileRuneTests.Cases())yield return test;
        yield return("Exile live deadline rejects stale timer and late clear and permits Loading return",Deadline);
        yield return("Exile full bag mails one frozen combined roll, without repeating the weekly reward",Mail);
        yield return("Exile PVF opens fifteen maps and binds optional buff roles in all modes",Maps);
        yield return("Semi raid C12 guide type and roster stay bound to the channel and dungeon",CreateModes);
        yield return("Exile guide PVF accepts direct and selected entry and seals its last two maps",GuideEntry);
        yield return("Exile C15 opens the current board once and C16 enters Night of Chaos in all three modes",ChaosEntry);
        yield return("Exile N1948 keeps state, subtype, seconds, result and five kind/role/state rows",SnapshotVector);
        yield return("Exile N1947 and C1816 keep the native fixed bodies",FixedVectors);
        yield return("Exile gate role opens kind1, kind1 opens the final, final waits for the movie",Flow);
        yield return("Exile entry rules come from the matching mode block",EntryRules);
        yield return("Exile start charges fatigue and one entry in a single commit and stops at the daily, weekly and fatigue limits",Admission);
        yield return("Exile member joins the leader's run and follows into the same map with an own run",Members);
        yield return("Exile node left without a clear is released and can be selected again",Released);
        yield return("Exile reward tables read the doubled base pool, talisman row, weekly limits and boss box",RewardTables);
        yield return("Exile final boss and cards grant twice weekly, suppress a third clear and restore on reset",RewardFlow);
        yield return("Exile ticket definitions follow the PVF action tag, not the item name",TicketTags);
        yield return("Exile tickets restore one used entry, boss drop or clear card, never exceed the limit and are kept when nothing was used",TicketRules);
        yield return("Exile tickets answer C507 with ACK, bag, N1947, N537 pair and N1734, and leave other special-count tickets to their owner",TicketRoute);
    }

    private static Task SnapshotVector()
    {
        Check.Bytes(new byte[14],LocalExilePackets.Snapshot(0,0,0,0,[]));
        var body=LocalExilePackets.Snapshot(2,0,2995,0,[new(100000377,0,1,2),new(100000490,0,0,1),new(100000379,0,2,0),new(100000380,1,0,0),new(100000381,2,0,0)]);
        Check.Equal(49,body.Length);
        Check.Bytes(Convert.FromHexString("0200B30B0000"+"00000000"+"05000000"+"79E2F505000102"+"EAE2F505000001"+"7BE2F505000200"+"7CE2F505010000"+"7DE2F505020000"),body);
        Check.Throws<ProtocolException>(()=>LocalExilePackets.Snapshot(2,0,-1,0,[]));
        return Task.CompletedTask;
    }

    private static Task FixedVectors()
    {
        Check.Bytes([0,0,0],LocalExilePackets.Counts(0,0));
        Check.Bytes([1,2,0],LocalExilePackets.Counts(1,2));
        LocalExilePackets.ReadStart([]);
        Check.Throws<ProtocolException>(()=>LocalExilePackets.ReadStart([1]));
        Check.Bytes([1],LocalExilePackets.Accepted());
        Check.Bytes([0,0,0],LocalExilePackets.Rejected());
        return Task.CompletedTask;
    }

    private sealed class Fixture
    {
        public readonly Guid Session=Guid.NewGuid();
        public DateTimeOffset Now=new(2026,12,22,12,0,0,TimeSpan.Zero);
        public ImmutableDictionary<Type,IModuleState> Modules;
        public readonly LocalExileExecutor Executor;
        public readonly LocalExileRules Rules;
        public Fixture(LocalExileRules? catalog=null)
        {
            var character=new LocalCharacter(1,0,"EXILE",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
            var account=new LocalAccountSnapshot("local",Session,1,LocalEntryPhase.TownReady,[character],character);
            Modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account)
                .Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=2});
            LocalDungeonDefinition Node(uint id)
            {
                var room=new LocalDungeonRoom(0,0,900,[new(11,100,3)]);
                return new LocalDungeonDefinition(id,100,0,0,0,room){Rooms=[room],ResourceHash=new('A',64),EntryFatigueCost=0,RoomFatigueCost=0,DedicatedDropsOnly=true};
            }
            var mode=new LocalExileMode(6,1,100,100000381,[Node(100002664),Node(100002665),Node(100002666),Node(100002667),Node(100002668)],new(3600,30,1,2));
            uint draw=0x9E3779B9;
            Rules=catalog??new(ImmutableDictionary<ushort,LocalExileMode>.Empty.Add(6,mode));
            Executor=new LocalExileExecutor(Rules,new Unused(),()=>Now,()=>draw++);
        }
        public LocalExileState State=>(LocalExileState)Modules[typeof(LocalExileState)];
        public LocalDungeonState? Run=>Modules.GetValueOrDefault(typeof(LocalDungeonState)) as LocalDungeonState;
        public async Task<LocalExileOutcome> Submit(SessionCommand command)
        {
            var effect=await Executor.ExecuteAsync(command,new(Session,new SessionSnapshot(true,0,null,Modules)),CancellationToken.None);
            var outcome=(LocalExileOutcome)effect.Outcome!;
            foreach(var change in outcome.StateChanges)Modules=Modules.SetItem(change.GetType(),change);
            return outcome;
        }
        public async Task Running()
        {
            Check.Equal("Created",(await Submit(new LocalExileCreateCommand(6,1))).Status);
            Check.Equal("Started",(await Submit(new LocalExileStartCommand())).Status);
            Now=Now.AddSeconds(LocalExileRules.CountdownSeconds+1);
            Check.Equal(LocalExilePhase.Running,(await Submit(new LocalExileTickCommand())).State!.Phase);
        }
        public async Task ClearNode(uint dungeon,bool final=false)
        {
            Check.Equal("Entered",(await Submit(new LocalExileEnterCommand(dungeon))).Status);
            Modules=Modules.SetItem(typeof(LocalDungeonState),Run! with {Phase=LocalDungeonPhase.Ready,DungeonCleared=true});
            var cleared=await Submit(new LocalExileClearedCommand());
            Check.Equal("NodeCleared",cleared.Status);Check.Equal(final,cleared.FinalCleared);
            Modules=Modules.SetItem(typeof(LocalDungeonState),LocalDungeonState.Empty);
        }
    }
    private const string Cos="[movie time] 67\n[dungeon table]\n\t[dungeon]\n\t\t[type] 0\n\t\t[play time] 1800\n\t\t[need fatigue] 20\n"
        +"\t\t[limit daily enter count] 3\n\t\t[limit weekly enter count] 4\n\t[/dungeon]\n\t[dungeon]\n\t\t[type] 6\t\n\t\t[play time] 3600\t\n"
        +"\t\t[need fatigue] 30\n\t\t[limit daily enter count] 1\n\t\t[limit weekly enter count] 2\n\t[/dungeon]\n[/dungeon table]\n";
    private static Task EntryRules()
    {
        Check.Equal(new LocalExileEntryRule(1800,20,3,4),Serve100.Infrastructure.Resources.LocalExileCatalog.ParseEntry(Cos,0));
        Check.Equal(new LocalExileEntryRule(3600,30,1,2),Serve100.Infrastructure.Resources.LocalExileCatalog.ParseEntry(Cos,6));
        Check.Throws<InvalidDataException>(()=>Serve100.Infrastructure.Resources.LocalExileCatalog.ParseEntry(Cos,2));
        return Task.CompletedTask;
    }

    private static Task CreateModes()
    {
        // Preset title, generic type, capacity 4, mode 2.
        var request=LocalPartyCreatePackets.Read(Convert.FromHexString("000104000000000500000000020000"));
        foreach(var (channel,id,type) in new (int,uint,byte)[]{(71,100000382,7),(62,5440,5),(73,100000526,8)})
        {
            foreach(byte raw in new byte[]{0,type})
            {
                var normalized=LocalSemiRaidParty.NormalizeCreate(channel,request with {Dungeon=id,SemiRaidType=raw});
                Check.Equal(type,normalized.SemiRaidType);Check.Equal((byte)1,normalized.Capacity);
                Check.Equal((ushort)2,normalized.SemiRaidMode);
            }
            Check.Equal(type,LocalSemiRaidParty.NormalizeCreate(channel,request).SemiRaidType);
            var other=request with {Dungeon=id,SemiRaidMode=6};
            Check.Equal(other,LocalSemiRaidParty.NormalizeCreate(channel,other));
            Check.Equal((byte)0,LocalSemiRaidParty.NormalizeCreate(19,request with {Dungeon=id}).SemiRaidType);
        }
        Check.Equal((byte)8,LocalSemiRaidParty.NormalizeCreate(73,request with {SemiRaidType=11}).SemiRaidType);
        Check.Equal((byte)0,LocalSemiRaidParty.NormalizeCreate(73,request with {Dungeon=100000522}).SemiRaidType);
        Check.Equal((byte)0,LocalSemiRaidParty.NormalizeCreate(71,request with {Dungeon=5440}).SemiRaidType);
        Check.Equal((byte)0,LocalSemiRaidParty.NormalizeCreate(62,request with {Capacity=5}).SemiRaidType);
        Check.Equal((byte)0,LocalSemiRaidParty.NormalizeCreate(71,request with {SemiRaidMode=0}).SemiRaidType);
        return Task.CompletedTask;
    }

    private static async Task GuideEntry()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        using var resources=new Serve100.Infrastructure.Resources.PvfResourceProvider(
            Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var rules=Serve100.Infrastructure.Resources.LocalExileCatalog.Load(resources)!;
        foreach(bool selected in new[]{false,true})
        {
            var f=new Fixture(rules);
            Check.Equal("Created",(await f.Submit(new LocalExileCreateCommand(2,1))).Status);
            Check.Equal("Started",(await f.Submit(new LocalExileStartCommand())).Status);
            f.Now=f.Now.AddSeconds(LocalExileRules.CountdownSeconds+1);
            await f.Submit(new LocalExileTickCommand());
            var board=LocalExileModule.Snapshot(f.State,f.Now);
            Check.Bytes([0,0,0,1,1],Enumerable.Range(0,5).Select(i=>board[20+7*i]).ToArray());
            foreach(uint blocked in new uint[]{100000377,100000385,100000386,100002664})
                Check.Equal("Rejected",(await f.Submit(new LocalExileEnterCommand(blocked))).Status);
            if(selected)Check.Equal("Selected",(await f.Submit(new LocalExileSelectCommand(100000382))).Status);
            var result=await f.Submit(new LocalExileEnterCommand(100000382));
            Check.Equal("Entered",result.Status);Check.Equal(!selected,result.Entry!.PrepareSelector);
            Check.True(f.Run is {Gate:192,Phase:LocalDungeonPhase.Loading,Definition:{Id:100000382,Difficulty:4},Room.MapId:100001847});
            Check.Equal(0U,f.State.SelectedDungeon);
        }
    }

    private static async Task ChaosEntry()
    {
        using var resources=new Serve100.Infrastructure.Resources.PvfResourceProvider(
            Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var rules=Serve100.Infrastructure.Resources.LocalExileCatalog.Load(resources)!;
        foreach(var mode in rules.Modes.Values)
        {
            var f=new Fixture(rules);
            await using var session=new GameSession(8,new EvildomWarTests.Seed(f.Executor));
            var account=(LocalAccountSnapshot)f.Modules[typeof(LocalAccountSnapshot)];
            var hero=account.Selected! with {Town=93,Area=2,Stats=new ReadyCharacters().Get(0)!.Stats};
            await session.SubmitAsync(new EvildomWarTests.SeedCommand(account with {OwnerGuid=session.Id,Selected=hero,Characters=[hero]}));
            await session.SubmitAsync(new EvildomWarTests.SeedCommand(f.Modules[typeof(LocalChannelState)]));
            await session.SubmitAsync(new LocalExileCreateCommand(mode.Mode,mode.Capacity));
            await session.SubmitAsync(new LocalExileStartCommand());
            f.Now=f.Now.AddSeconds(LocalExileRules.CountdownSeconds+1);
            var inner=new Recorder();
            var routes=LocalExileModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,15),inner),
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,16),inner)]).ToDictionary(k=>k.Key.Opcode,v=>v.Value);
            var frames=new List<WirePacket>();
            var ctx=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
                (_,_)=>ValueTask.CompletedTask){ChannelId=LocalExileModule.ChannelId,NativePartyNotices=true};
            async Task<string> Send(ushort op,uint target)
            {
                frames.Clear();
                var body=new byte[op==15?6:21];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,target);
                var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,9,body),TransportKind.Game,PacketDirection.ClientToServer);
                return (await routes[op].HandleAsync(packet,ctx,default)).Outcome;
            }
            var chaos=mode.Nodes[2];
            Check.Equal("LocalExileSelected",await Send(15,0));
            Check.Equal("15 36 5 27",string.Join(' ',frames.Select(w=>w.Opcode)));
            Check.Equal("LocalExileEnterRejected",await Send(16,mode.Nodes[4].Id));
            if(mode.Mode!=6)
            {
                Check.Equal("LocalExileSelectionAcknowledged",await Send(15,chaos.Id));
                Check.True(frames is [{Opcode:15}]);
            }
            Check.Equal("LocalExileEntered",await Send(16,chaos.Id));
            Check.True(frames.Any(w=>w.Opcode==29)&&frames.All(w=>w.Opcode!=27));
            Check.Equal(chaos.Start.MapId,session.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            Check.Equal(0,inner.Calls);
        }
    }

    private static Task Maps()
    {
        using var resources=new Serve100.Infrastructure.Resources.PvfResourceProvider(
            Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var rules=Serve100.Infrastructure.Resources.LocalExileCatalog.Load(resources)!;
        Check.Equal("0,2,6",string.Join(',',rules.Modes.Keys.Order()));
        Check.Equal(15,rules.Modes.Values.SelectMany(m=>m.Nodes).Select(n=>n.Id).Distinct().Count());
        foreach(var mode in rules.Modes.Values)
        {
            Check.Equal("5,4,5,4,2",string.Join(',',mode.Nodes.Select(n=>n.Rooms.Length)));
            Check.Equal(new LocalExileBuffRule(25,35,2,60000),mode.Entry.Buff);
            Check.True(mode.Rewards is {CardLimit:2,BossLimit:2}&&mode.Nodes.All(n=>n.EntryFatigueCost==0&&n.RoomFatigueCost==0));
        }
        return Task.CompletedTask;
    }

    private static async Task Deadline()
    {
        var f=new Fixture();await f.Running();
        await f.Submit(new LocalExileEnterCommand(f.State.Nodes[0].Dungeon));
        var run=f.Run!;
        var account=(LocalAccountSnapshot)f.Modules[typeof(LocalAccountSnapshot)];
        var snapshot=new SessionSnapshot(true,0,null,f.Modules);
        f.Now=DateTimeOffset.FromUnixTimeMilliseconds(f.State.StartedAtUnixMilliseconds).AddSeconds(f.State.Rule.LimitSeconds+3);
        Check.True(!LocalSemiRaidDeadline.Expired(snapshot,account,run,f.Now.AddMilliseconds(-1)));
        Check.True(LocalSemiRaidDeadline.Expired(snapshot,account,run,f.Now));
        Check.True(!LocalSemiRaidDeadline.Expired(snapshot,account,run with {RunId=Guid.NewGuid()},f.Now));
        Check.Equal("StaleChallenge",(await f.Submit(new LocalExileTickCommand{Challenge=Guid.NewGuid()})).Reason);
        Check.Equal(LocalExilePhase.Running,f.State.Phase);
        await f.Submit(new LocalExileTickCommand{Challenge=f.State.Challenge});
        Check.Equal(LocalExilePhase.Failed,f.State.Phase);Check.Equal(run.RunId,f.State.ActiveRun);
        f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),run with {Phase=LocalDungeonPhase.Ready,DungeonCleared=true});
        Check.Equal("Rejected",(await f.Submit(new LocalExileClearedCommand())).Status);
        var db=await QuestCinematicTests.Fixture.Create("exile-timeout");
        var me=db.Account;
        var reuse=run with {Owner=me.OwnerGuid,Epoch=me.Epoch,CharacterId=me.Selected!.Id};
        var failed=f.State with {Owner=me.OwnerGuid,Epoch=me.Epoch,CharacterId=me.Selected.Id,Generation=0};
        var ctx=db.Context();
        var modules=ctx.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),reuse).SetItem(typeof(LocalExileState),failed);
        var revival=new LocalRevivalExecutor(db.Store,new Unused());
        async Task<LocalRevivalOutcome> Exit()
        {
            var result=await revival.ExecuteAsync(new LocalDungeonReturnCommand(),new(ctx.SessionId,new(true,0,null,modules)),default);
            using var write=result.Prepared;
            return (LocalRevivalOutcome)(write?.Commit()??write?.Success??result).Outcome!;
        }
        Check.Equal(LocalDungeonPhase.Loading,reuse.Phase);
        modules=modules.SetItem(typeof(LocalExileState),failed with {ActiveRun=Guid.NewGuid()});
        Check.Equal(LocalRevivalStatus.Rejected,(await Exit()).Result);
        modules=modules.SetItem(typeof(LocalExileState),failed);
        Check.Equal(LocalRevivalStatus.Returned,(await Exit()).Result);
    }

    private static async Task Mail()
    {
        var f=await QuestCinematicTests.Fixture.Create("exile-mail");
        var now=new DateTimeOffset(2026,12,25,12,0,0,TimeSpan.FromHours(8));
        var rules=new Fixture().Rules;
        rules=rules with {Modes=rules.Modes.SetItem(6,rules.Modes[6] with {Rewards=Table()})};
        var template=new RewardTemplates();
        var slots=LocalItemQuickSlots.AcquisitionSlots(template.Get(9000)!,f.Assets)
            .Count(slot=>!f.Assets.Items.Any(i=>i.Location==0&&i.Slot==slot));
        var filled=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            Enumerable.Range(0,slots).Select(i=>LocalGiftBoxRules.Grant(template.Get((uint)(9000+i))!,1,now)).ToImmutableArray(),new(),null);
        using(var seed=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,filled,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        var challenge=Guid.NewGuid();
        var state=new LocalExileState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,0,6,LocalExilePhase.MovieClosed,
            rules.Modes[6].Nodes.Select((n,i)=>new LocalExileNode(n.Id,LocalExileRules.Kinds[i],0,true)).ToImmutableArray())
            {Rule=rules.Modes[6].Entry,Challenge=challenge};
        var ctx=f.Context();
        var executor=new LocalExileExecutor(rules,new Unused(),()=>now,()=>7000,f.Store,template);
        var result=await executor.ExecuteAsync(new LocalExileRewardCommand(),new(ctx.SessionId,new(true,0,null,
            ctx.Snapshot.Modules!.SetItem(typeof(LocalExileState),state))),default);
        using var write=result.Prepared??throw new InvalidOperationException(((LocalExileOutcome)result.Outcome!).Reason);
        var outcome=(LocalExileOutcome)(write.Commit()??write.Success).Outcome!;
        Check.True(outcome.MailId>0);f.Account=outcome.Account;f.Assets=outcome.Assets!;
        await f.Reconnect(Guid.NewGuid());
        var mail=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==outcome.MailId);
        Check.Equal(5,mail.Attachments.Length);
        Check.Equal((byte)1,LocalExileRewardRules.CardUsed(f.Assets,now));
        Check.Equal((byte)1,LocalExileRewardRules.BossUsed(f.Assets,now));
        Check.True(LocalExileRewardRules.PlanClear(Table(),f.Account,f.Assets,challenge,template,()=>7000,now.AddDays(7)) is null);
    }

    private static async Task Admission()
    {
        var store=new Serve100.Infrastructure.Storage.SqliteStateStore(Path.Combine(Program.Work,"exile-"+Guid.NewGuid().ToString("N")+".sqlite"));
        await store.InitializeLocalEntryAsync(default);
        // 2026-12-24 是周四（新一周第一天）：连用两天后再跨到下周四。
        var now=new DateTimeOffset(2026,12,24,12,0,0,TimeSpan.FromHours(8));
        var rules=new Fixture().Rules;
        await using var session=new GameSession(8,new EvildomWarTests.Seed(new LocalExileExecutor(rules,
            new LocalEntryExecutor(store,new ReadyCharacters()),()=>now,()=>0x9E3779B9,store)));
        await session.SubmitAsync(new LocalLoginCommand());await session.SubmitAsync(new LocalListCommand());
        await session.SubmitAsync(new LocalCreateCommand(0,"流放验收"));
        foreach(SessionCommand command in new SessionCommand[]{new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()})await session.SubmitAsync(command);
        LocalAccountSnapshot Account()=>session.Snapshot.Get<LocalAccountSnapshot>()!;
        ushort Fatigue()=>Account().Selected!.Gameplay.Progression.Fatigue;
        async Task<LocalExileOutcome> Start(ushort fatigue)
        {
            var before=Account();
            await session.SubmitAsync(new EvildomWarTests.SeedCommand(new LocalExileState(before.OwnerGuid,before.Epoch,before.Selected!.Id,
                session.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0,6,LocalExilePhase.Recruiting,
                rules.Modes[6].Nodes.Select((n,i)=>new LocalExileNode(n.Id,LocalExileRules.Kinds[i],0)).ToImmutableArray())
                {Rule=new(3600,fatigue,1,2)}));
            return (LocalExileOutcome)(await session.SubmitAsync(new LocalExileStartCommand())).Outcome!;
        }
        ushort full=Fatigue();
        // 疲劳不够：不开始、不扣疲劳、不记次数。
        var poor=await Start((ushort)(full+1));
        Check.Equal("Rejected/Fatigue",poor.Status+"/"+poor.Reason);Check.Equal(full,Fatigue());
        var first=await Start(30);
        Check.Equal("Started",first.Status);Check.Equal((ushort)(full-30),Fatigue());
        Check.Equal(new LocalExileCounts(1,1),first.State!.Counts);
        Check.Equal(3600,(first.State with {Phase=LocalExilePhase.Running}).RemainingSeconds(now.AddSeconds(LocalExileRules.CountdownSeconds)));
        // 已在倒计时里重复开始不再扣。
        Check.Equal("StartReplay",((LocalExileOutcome)(await session.SubmitAsync(new LocalExileStartCommand())).Outcome!).Status);
        Check.Equal((ushort)(full-30),Fatigue());
        var again=await Start(30);
        Check.Equal("Rejected/DailyLimit",again.Status+"/"+again.Reason);Check.Equal((ushort)(full-30),Fatigue());
        // 次数写进了存档，不是会话内计数。
        Check.Equal(new LocalExileCounts(1,1),LocalExileCounts.Read(await store.ReadAssetsAsync(Account(),default),now));
        now=now.AddDays(1);
        Check.Equal(new LocalExileCounts(1,2),(await Start(30)).State!.Counts);
        now=now.AddDays(1);
        Check.Equal("WeeklyLimit",(await Start(30)).Reason);
        now=now.AddDays(5);
        Check.Equal(new LocalExileCounts(1,1),(await Start(30)).State!.Counts);
    }

    private const string Special="[dungeon special reward add]\n[dungeon]\n100002668 0 1 1\n101 0 4 700 0 1\n102 0 4 300 0 1\n109 1 4 10000 0 1 1\n108 4 4 10000 0 1\n"
        +"10317434 5 4 8000 0 6\n10317434 5 4 2000 0 8\n[/dungeon]\n[/dungeon special reward add]\n[double reward dungeon list]\n100000007 100002668\n[/double reward dungeon list]\n";
    private static string Box(uint id)
    {
        string Etc(string row)=>$"[etc]\n{row}\n[/etc]\n";
        return "[booster info]\n"+id switch
        {
            101=>Etc("1 201 1000 17")+Etc("1 202 500 1 203 500 1"),
            102=>Etc("1 201 1000 17"),
            _=>throw new KeyNotFoundException()
        }+"[/booster info]\n";
    }
    private static string Text(IEnumerable<LocalExileGrant> items)=>string.Join(' ',items.Select(i=>$"{i.Item}x{i.Count}"));
    private static LocalExileRewards Table(string special=Special)=>Serve100.Infrastructure.Resources.LocalExileCatalog.ParseRewards(special,100002668,1,Box);
    private static Task RewardTables()
    {
        var table=Table();
        Check.Equal(((byte)2,(byte)1,(byte)1,64),(table.Rounds,table.CardLimit,table.BossLimit,table.Hash.Length));
        // 网吧牌（1）和活动牌（4）不进基础牌；会过期的 10318061 换成永久版。
        Check.Equal("201,202,203,10317422,10317433,10317434",string.Join(',',table.Items.Order()));
        Queue<uint> draws=new([0,0,999,700,0,8000]);
        Check.Equal("201x17 203x1 201x17 10317434x8",Text(table.RollCards(draws.Dequeue)));Check.Equal(0,draws.Count);
        Check.Equal("10317433x9",Text(table.RollBoss(()=>0)));
        Check.Equal("10317433x10",Text(table.RollBoss(()=>4999)));
        Check.Equal("10317433x9 10317422x5",Text(table.RollBoss(()=>5000)));
        Check.Equal("10317433x10 10317422x5",Text(table.RollBoss(()=>9999)));
        LocalExileRewards For(uint id)=>Serve100.Infrastructure.Resources.LocalExileCatalog.ParseRewards(
            Special.Replace("100002668",id.ToString()),id,1,Box);
        Check.Equal("10317433x16",Text(For(100000381).RollBoss(()=>4999)));
        Check.Equal("10317433x16 10317422x5",Text(For(100000381).RollBoss(()=>5000)));
        Check.Equal("10317433x10 10317422x5",Text(For(100000386).RollBoss(()=>9999)));
        Check.Equal((byte)1,Table(Special.Replace("100000007 100002668","100000007")).Rounds);
        // 周期不再是每周、或礼盒格式变了：整张表不用。
        Check.Throws<InvalidDataException>(()=>Table(Special.Replace("100002668 0 1 1","100002668 0 1 0")));
        Check.Throws<KeyNotFoundException>(()=>Table(Special.Replace("102 0 4","103 0 4")));
        return Task.CompletedTask;
    }

    private sealed class RewardTemplates:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)=>new(template,LocalItemKind.Stackable,65,120,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('B',64));
    }
    // 和真实目录一样：节点不在普通掉落目录里，一旦去抽就抛错，击杀会被退回、尸体留在场上。
    private sealed class UnpreparedDrops:ILocalDungeonDropCatalog,ILocalAwakeningMaterialDropCatalog
    {
        public string Hash=>new('D',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>throw new InvalidDataException("Dungeon drop source is not a prepared run definition");
    }
    private sealed class NoExperience:ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('C',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;
    }
    private static async Task RewardFlow()
    {
        var store=new Serve100.Infrastructure.Storage.SqliteStateStore(Path.Combine(Program.Work,"exile-"+Guid.NewGuid().ToString("N")+".sqlite"));
        await store.InitializeLocalEntryAsync(default);
        var clock=new Clock{Now=new(2026,12,24,12,0,0,TimeSpan.FromHours(8))};
        var fixture=new Fixture().Rules;
        var twice=Table() with {CardLimit=LocalExileRewardRules.WeeklyRewards,BossLimit=LocalExileRewardRules.WeeklyRewards};
        var rules=new LocalExileRules(fixture.Modes.SetItem(6,fixture.Modes[6] with {Rewards=twice}));
        var templates=new RewardTemplates();
        var quests=new LocalGameplayRulesTests.QuestCatalog([]);
        await using var session=new GameSession(8,new EvildomWarTests.Seed(new LocalDungeonPickupExecutor(store,new LocalDungeonCombatExecutor(store,quests,
            new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),new LocalExileExecutor(rules,new LocalDungeonSpecialRewardCountExecutor(store,
                new NoSpecial(),new LocalEntryExecutor(store,new ReadyCharacters()),clock,exile:rules),()=>clock.Now,()=>7000,store,templates),
            true,drops:new UnpreparedDrops(),materialDrops:new UnpreparedDrops(),questItems:templates.Get,timeProvider:clock,exile:rules,exileRandom:()=>7000),clock)));
        await session.SubmitAsync(new LocalLoginCommand());await session.SubmitAsync(new LocalListCommand());
        await session.SubmitAsync(new LocalCreateCommand(0,"流放奖励"));
        foreach(SessionCommand command in new SessionCommand[]{new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()})await session.SubmitAsync(command);
        LocalAccountSnapshot Account()=>session.Snapshot.Get<LocalAccountSnapshot>()!;
        LocalDungeonState Run()=>session.Snapshot.Get<LocalDungeonState>()!;
        async Task<T> Send<T>(SessionCommand command) where T:class=>(await session.SubmitAsync(command)).Outcome as T??throw new InvalidOperationException(command.ToString());
        async Task<uint> Bag(uint item)=>(uint)LocalItemRules.All(await store.ReadAssetsAsync(Account(),default)).Where(i=>i.Template.TemplateId==item).Sum(i=>(long)i.Count);
        async Task Final()
        {
            var a=Account();
            await session.SubmitAsync(new EvildomWarTests.SeedCommand(LocalDungeonState.Empty));
            await session.SubmitAsync(new EvildomWarTests.SeedCommand(new LocalExileState(a.OwnerGuid,a.Epoch,a.Selected!.Id,
                session.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0,6,LocalExilePhase.Running,
                rules.Modes[6].Nodes.Select((n,i)=>new LocalExileNode(n.Id,LocalExileRules.Kinds[i],0,i<4)).ToImmutableArray())
                {Rule=new(3600,30,1,2),Challenge=Guid.NewGuid(),StartedAtUnixMilliseconds=clock.Now.ToUnixTimeMilliseconds()-10000}));
            Check.Equal("Entered",(await Send<LocalExileOutcome>(new LocalExileEnterCommand(100002668))).Status);
            await session.SubmitAsync(new EvildomWarTests.SeedCommand(Run() with {Phase=LocalDungeonPhase.Ready,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))}));
        }
        async Task<LocalDungeonCombatOutcome> Kill()
        {
            var body=new byte[88];ushort actor=Run().ActorFirst,owner=Account().Selected!.Id;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);body[30]=1;body[^1]=0xA5;
            return await Send<LocalDungeonCombatOutcome>(new LocalDungeonDeathCommand(actor,owner,body.ToImmutableArray()));
        }
        async Task<LocalExileOutcome> Reward()
        {
            Check.Equal("NodeCleared",(await Send<LocalExileOutcome>(new LocalExileClearedCommand())).Status);
            Check.Equal("Rejected",(await Send<LocalExileOutcome>(new LocalExileRewardCommand())).Status);
            Check.Equal("MovieClosed",(await Send<LocalExileOutcome>(new LocalExileMovieClosedCommand())).Status);
            return await Send<LocalExileOutcome>(new LocalExileRewardCommand());
        }
        async Task<string> Remaining()=>string.Join(' ',(await Send<LocalDungeonSpecialRewardCountOutcome>(new LocalDungeonSpecialRewardCountCommand())).ExileRows
            .Select(r=>$"{r.Dungeon}:{r.Remaining}"));

        Check.Equal("100002668:2",await Remaining());
        await Final();
        var kill=await Kill();
        Check.Equal(LocalDungeonCombatStatus.Accepted,kill.Result);
        // 地面最多 16 个，留 3 个给材料：每堆 2 个。
        Check.Equal("2,2,2,2,1 2,2,1",string.Join(' ',kill.Drops.GroupBy(d=>d.Reward.Template!.TemplateId).OrderByDescending(g=>g.Key).Select(g=>string.Join(',',g.Select(d=>d.Reward.ItemCount)))));
        Check.Equal(64,kill.DropRuleHash.Length);
        // 掉落收据能按原样读回，拾取入包；重复上报不重抽。
        LocalDungeonCombatRules.ReadCommittedDeath(Account(),session.Snapshot.Get<LocalAssetsSnapshot>()!,Run(),Run().Room!,Run().ActorFirst);
        Check.Equal(LocalDungeonCombatStatus.Replay,(await Kill()).Result);
        var body=new byte[20];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,kill.Drops[0].ObjectKey);
        Check.Equal(LocalDungeonPickupStatus.Accepted,(await Send<LocalDungeonPickupOutcome>(new LocalDungeonPickupCommand(kill.Drops[0].ObjectKey,body.ToImmutableArray()))).Result);
        Check.Equal(2U,await Bag(10317433));
        var first=await Reward();
        // 随机源固定 7000：两轮都落在第一种牌，护石落在 6 个。
        Check.Equal("Rewarded",first.Status);Check.Equal("201x17 202x1 201x17 202x1 10317434x6",Text(first.State!.Rewards));Check.True(first.Reason is null);
        Check.Equal((34U,2U,6U,2U),(await Bag(201),await Bag(202),await Bag(10317434),await Bag(10317433)));
        Check.Equal("RewardReplay",(await Send<LocalExileOutcome>(new LocalExileRewardCommand())).Status);Check.Equal(34U,await Bag(201));
        Check.Equal("100002668:1",await Remaining());
        var counts=LocalExileCounts.Read(await store.ReadAssetsAsync(Account(),default),clock.Now);Check.Equal((byte)1,counts.BossUsed);

        // 同周第二天仍发两种奖励，额外场次不再发放。
        clock.Now=clock.Now.AddDays(1);await Final();
        Check.True(!(await Kill()).Drops.IsEmpty);
        var second=await Reward();
        Check.Equal("Rewarded",second.Status);Check.Equal(Text(first.State.Rewards),Text(second.State!.Rewards));
        Check.Equal(68U,await Bag(201));Check.Equal("100002668:0",await Remaining());
        Check.Equal((byte)2,LocalExileCounts.Read(await store.ReadAssetsAsync(Account(),default),clock.Now).BossUsed);
        await Final();Check.True((await Kill()).Drops.IsEmpty);
        var third=await Reward();
        Check.Equal("Rewarded",third.Status);Check.True(third.State!.Rewards.IsEmpty);Check.Equal(68U,await Bag(201));

        // 下周：Boss 由客户端过场移除、没有掉落时，和翻牌一起进背包。
        clock.Now=clock.Now.AddDays(6);await Final();
        await session.SubmitAsync(new EvildomWarTests.SeedCommand(Run() with {DungeonCleared=true}));
        var missed=await Reward();
        Check.Equal("201x17 202x1 201x17 202x1 10317434x6 10317433x9 10317422x5",Text(missed.State!.Rewards));
        Check.Equal((11U,5U,102U),(await Bag(10317433),await Bag(10317422),await Bag(201)));
        Check.Equal("100002668:1",await Remaining());
        Check.Bytes(Convert.FromHexString("03"+"7DE2F50500"+"82E2F50501"+"6CEBF50500"),
            LocalDungeonSpecialRewardPackets.Remaining([(100000381,0),(100000386,1),(100002668,0)]));
    }
    private static Task TicketTags()
    {
        static LocalExileTicketKind? Kind(string action)=>Serve100.Infrastructure.Resources.LocalExileCatalog.ParseTicket(
            "[name]\n`流放者山脉追加入场券`\n[action type]\n"+action+"\n[/action type]\n[stack limit]\n1\n");
        Check.Equal<LocalExileTicketKind?>(LocalExileTicketKind.Entry,Kind("`[mt range of exile retry]` 0"));
        Check.Equal<LocalExileTicketKind?>(LocalExileTicketKind.Boss,Kind("`[mt range of exile drop count]` 0"));
        Check.Equal<LocalExileTicketKind?>(LocalExileTicketKind.Card,Kind("`[add dungeon special reward count]` 100000381 1"));
        Check.True(Kind("`[add dungeon special reward count]` 100000521 1") is null);
        Check.True(Kind("`[add dungeon special reward count]` 100000381 2") is null);
        Check.True(Kind("`[oculus retry]` 0") is null);
        return Task.CompletedTask;
    }

    private sealed record StockCommand(uint Item,LocalRewardReceipt? Receipt) : SessionCommand;
    // 测试用：往背包放一张券，或写一条次数收据。
    private sealed class Stock(ILocalAssetsStore store,ICommandExecutor inner):ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not StockCommand stock)return await inner.ExecuteAsync(command,context,token);
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var assets=await store.ReadAssetsAsync(account,token);
            var next=account.Selected! with {Revision=account.Selected!.Revision+1};
            var planned=LocalAssetMutations.PlanChange(account,assets,[],stock.Item==0?[]:[LocalGiftBoxRules.Grant(new RewardTemplates().Get(stock.Item)!,1,DateTimeOffset.UtcNow)],new(),stock.Receipt);
            var write=await store.PrepareGameplayChangeAsync(account,assets,next,planned,token);
            var done=new CommandEffect("Stock",new LocalExileTicketOutcome(write.ProposedAccount,"Used"){Assets=write.ProposedAssets});
            return new("Stock",Prepared:new LocalDungeonPreparedEffect(write,done,done));
        }
    }
    private static async Task<(GameSession Session,Serve100.Infrastructure.Storage.SqliteStateStore Store)> TicketSession(Clock clock)
    {
        var store=new Serve100.Infrastructure.Storage.SqliteStateStore(Path.Combine(Program.Work,"exile-"+Guid.NewGuid().ToString("N")+".sqlite"));
        await store.InitializeLocalEntryAsync(default);
        var fixture=new Fixture().Rules;
        var rules=new LocalExileRules(fixture.Modes.SetItem(6,fixture.Modes[6] with {Rewards=Table()}))
        {
            Tickets=ImmutableDictionary<uint,LocalExileTicketKind>.Empty.Add(10318001,LocalExileTicketKind.Entry)
                .Add(10318002,LocalExileTicketKind.Boss).Add(10318003,LocalExileTicketKind.Card)
        };
        var session=new GameSession(8,new EvildomWarTests.Seed(new Stock(store,new LocalExileTicketExecutor(rules,store,
            new LocalDungeonSpecialRewardCountExecutor(store,new NoSpecial(),new LocalEntryExecutor(store,new ReadyCharacters()),clock,exile:rules),()=>clock.Now))));
        await session.SubmitAsync(new LocalLoginCommand());await session.SubmitAsync(new LocalListCommand());
        await session.SubmitAsync(new LocalCreateCommand(0,"流放用券"));
        foreach(SessionCommand command in new SessionCommand[]{new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()})await session.SubmitAsync(command);
        return (session,store);
    }
    private static LocalRewardReceipt Claimed(string prefix,DateTimeOffset now)
        =>new($"{prefix}{LocalOculusEntryRules.Periods(now).Week}:{Guid.NewGuid():N}","test","test");
    private static LocalRewardReceipt Entered(DateTimeOffset now)=>new(LocalExileCounts.Key(Guid.NewGuid(),now),"mode=6","admitted");

    private static async Task TicketRules()
    {
        // 2026-12-24 是周四，新一周第一天。
        var clock=new Clock{Now=new(2026,12,24,12,0,0,TimeSpan.FromHours(8))};
        var (session,store)=await TicketSession(clock);await using var owned=session;
        async Task<LocalAssetsSnapshot> Assets()=>await store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
        async Task<LocalItemAsset?> Held(uint item)=>LocalItemRules.All(await Assets()).SingleOrDefault(i=>i.Template.TemplateId==item);
        async Task Put(uint item,LocalRewardReceipt? receipt=null)=>Check.True((await session.SubmitAsync(new StockCommand(item,receipt))).Outcome is LocalExileTicketOutcome);
        async Task<string> Use(uint item,uint action)
        {
            var o=(LocalExileTicketOutcome)(await session.SubmitAsync(new LocalExileTicketCommand((await Held(item))!.Slot,0,action))).Outcome!;
            return o.Reason is null?o.Status:o.Status+"/"+o.Reason;
        }
        async Task<(byte Day,byte Week,byte Boss,byte Card)> Used()
        {var a=await Assets();var c=LocalExileCounts.Read(a,clock.Now);return (c.DailyUsed,c.WeeklyUsed,c.BossUsed,LocalExileRewardRules.CardUsed(a,clock.Now));}

        foreach(uint item in new uint[]{10318001,10318002,10318003,555})await Put(item);
        // 什么都没消耗：三种都拒绝，券留着。
        Check.Equal("Rejected/Unused",await Use(10318001,263));Check.Equal("Rejected/Unused",await Use(10318002,264));Check.Equal("Rejected/Unused",await Use(10318003,198));
        Check.True(await Held(10318001) is not null&&await Held(10318002) is not null&&await Held(10318003) is not null);
        // 不是流放的券交给别的处理器；动作号和物品对不上也不扣。
        Check.Equal("Other",await Use(555,198));Check.Equal("Rejected/Action",await Use(10318001,264));

        await Put(0,Entered(clock.Now));await Put(0,Claimed("exile-boss:",clock.Now));await Put(0,Claimed("exile-card:",clock.Now));
        Check.Equal(((byte)1,(byte)1,(byte)1,(byte)1),await Used());
        // 在副本里不能用。
        await session.SubmitAsync(new EvildomWarTests.SeedCommand(LocalDungeonState.Empty with {Phase=LocalDungeonPhase.Ready}));
        Check.Equal("Rejected/Scene",await Use(10318002,264));
        await session.SubmitAsync(new EvildomWarTests.SeedCommand(LocalDungeonState.Empty));
        // 每张券只影响自己那一项。
        Check.Equal("Used",await Use(10318002,264));Check.Equal(((byte)1,(byte)1,(byte)0,(byte)1),await Used());Check.True(await Held(10318002) is null);
        Check.Equal("Used",await Use(10318003,198));Check.Equal(((byte)1,(byte)1,(byte)0,(byte)0),await Used());Check.True(await Held(10318003) is null);
        Check.Equal("Used",await Use(10318001,263));Check.Equal(((byte)0,(byte)0,(byte)0,(byte)0),await Used());Check.True(await Held(10318001) is null);
        // 恢复后再进一次照样计数；已恢复的不会重复恢复。
        await Put(0,Entered(clock.Now));Check.Equal(((byte)1,(byte)1,(byte)0,(byte)0),await Used());
        await Put(10318003);Check.Equal("Rejected/Unused",await Use(10318003,198));

        // 第二天没进过就用券：只退周次数，今天仍然只能进一次。
        clock.Now=clock.Now.AddDays(1);await Put(10318001);
        Check.Equal("Used",await Use(10318001,263));Check.Equal(((byte)0,(byte)0,(byte)0,(byte)0),await Used());
        await Put(0,Entered(clock.Now));Check.Equal(((byte)1,(byte)1,(byte)0,(byte)0),await Used());
        // 跨周后旧收据不影响新一周。
        clock.Now=clock.Now.AddDays(6);Check.Equal(((byte)0,(byte)0,(byte)0,(byte)0),await Used());
        await Put(0,Entered(clock.Now));Check.Equal(((byte)1,(byte)1,(byte)0,(byte)0),await Used());
    }

    private sealed class Recorder:IFrameHandler
    {
        public int Calls;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token){Calls++;return ValueTask.FromResult(new RouteResult("Inner"));}
    }
    private static async Task TicketRoute()
    {
        var clock=new Clock{Now=DateTimeOffset.UtcNow};
        var (session,store)=await TicketSession(clock);await using var owned=session;
        var inner=new Recorder();
        var handler=LocalExileModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),inner)]).Single(r=>r.Key.Opcode==507).Value;
        var frames=new List<WirePacket>();
        // 在普通城镇频道使用，不要求身处流放频道。
        var context=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask);
        async Task<string> Send(uint item,uint action)
        {
            frames.Clear();
            ushort slot=LocalItemRules.All(await store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default)).Single(i=>i.Template.TemplateId==item).Slot;
            var body=new byte[19];System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body,slot);System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7),action);
            return (await handler.HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,9,body),TransportKind.Game,PacketDirection.ClientToServer),context,default)).Outcome;
        }
        string Order()=>string.Join(' ',frames.Select(f=>$"{f.Class}/{f.Opcode}"));
        foreach(uint item in new uint[]{10318001,555})await session.SubmitAsync(new StockCommand(item,null));
        Check.Equal("LocalExileTicketRejected",await Send(10318001,263));
        Check.Equal((byte)0,frames[0].Body[0]);Check.Equal("1/507 0/"+LocalServerNoticePackets.Opcode,Order());
        await session.SubmitAsync(new StockCommand(0,Entered(clock.Now)));
        Check.Equal("LocalExileTicketUsed",await Send(10318001,263));
        Check.Equal("1/507 0/13 0/1947 0/537 0/537 0/1734",Order());
        Check.Equal((byte)1,frames[0].Body[0]);Check.Equal(263U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(frames[0].Body.AsSpan(4)));
        Check.Bytes([0,0,0],frames[2].Body.AsSpan(0,3).ToArray());
        Check.Equal(0,inner.Calls);
        // 其他副本的“增加特殊奖励次数”券、其他动作都交给原处理器。
        Check.Equal("Inner",await Send(555,198));Check.Equal("Inner",await Send(555,58));Check.Equal(2,inner.Calls);
    }

    private sealed class Clock:TimeProvider
    {public DateTimeOffset Now;public override DateTimeOffset GetUtcNow()=>Now;}
    private sealed class NoSpecial:ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>0;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)=>null;
    }

    private sealed class ReadyCharacters:ILocalCharacterTemplates
    {
        private readonly EvildomWarTests.RewardCharacters _inner=new();
        public LocalCharacterTemplate? Get(byte job)=>_inner.Get(job)! with {Gameplay=LocalGameplayProfile.Empty with
            {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
    }

    private sealed class Unused:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>throw new InvalidOperationException("Exile tests must not reach the inner executor");
    }

    private static async Task Flow()
    {
        var f=new Fixture();
        Check.Equal("Rejected",(await f.Submit(new LocalExileCreateCommand(0,4))).Status);
        Check.Equal("Rejected",(await f.Submit(new LocalExileCreateCommand(6,4))).Status);
        Check.Equal("Created",(await f.Submit(new LocalExileCreateCommand(6,1))).Status);
        Check.Equal(14,LocalExileModule.Snapshot(f.State,f.Now).Length);
        Check.Equal("Started",(await f.Submit(new LocalExileStartCommand())).Status);
        Check.Equal("0,0,0,1,2",string.Join(',',f.State.Nodes.Select(n=>n.Kind)));
        Check.Equal("0,1,2",string.Join(',',f.State.Nodes.Take(3).Select(n=>n.Role).Order()));
        var countdown=LocalExileModule.Snapshot(f.State,f.Now);
        Check.Equal(49,countdown.Length);Check.Equal((byte)1,countdown[0]);Check.Equal((byte)3,countdown[2]);
        Check.Equal("Rejected",(await f.Submit(new LocalExileSelectCommand(f.State.Nodes[0].Dungeon))).Status);
        f.Now=f.Now.AddSeconds(4);
        Check.Equal(LocalExilePhase.Running,(await f.Submit(new LocalExileTickCommand())).State!.Phase);
        var gate=f.State.Nodes.Single(n=>n.Kind==0&&n.Role==0);
        var second=f.State.Nodes.Single(n=>n.Kind==1);var final=f.State.Nodes.Single(n=>n.Kind==2);
        // 先打增益图不开放类别1。
        Check.True(!f.State.ActiveUnlocked&&!f.State.PassiveUnlocked);
        foreach(var buff in f.State.Nodes.Where(n=>n.Kind==0&&n.Role!=0).ToArray())
        {
            await f.ClearNode(buff.Dungeon);
            Check.True(buff.Role==1?f.State.PassiveUnlocked:f.State.ActiveUnlocked);
            var board=LocalExileModule.Snapshot(f.State,f.Now);
            int row=14+7*f.State.Nodes.IndexOf(buff with {Cleared=true});
            Check.Equal((buff.Role,(byte)2),(board[row+5],board[row+6]));
        }
        Check.True(!f.State.Selectable(second.Dungeon));
        Check.Equal("Rejected",(await f.Submit(new LocalExileEnterCommand(second.Dungeon))).Status);
        await f.ClearNode(gate.Dungeon);
        Check.True(f.State.Selectable(second.Dungeon));Check.True(!f.State.Selectable(final.Dungeon));
        await f.ClearNode(second.Dungeon);
        Check.Equal("Selected",(await f.Submit(new LocalExileSelectCommand(final.Dungeon))).Status);
        await f.ClearNode(final.Dungeon,final:true);
        Check.Equal(LocalExilePhase.FinalCleared,f.State.Phase);
        var done=LocalExileModule.Snapshot(f.State,f.Now);
        Check.Equal((byte)3,done[0]);Check.Equal((byte)1,done[1]);
        for(int i=0;i<5;i++)Check.Equal((byte)2,done[14+7*i+6]);
        Check.Equal("Rejected",(await f.Submit(new LocalExileCreateCommand(6,1))).Status);
        Check.Equal("MovieClosed",(await f.Submit(new LocalExileMovieClosedCommand())).Status);
        Check.Equal("MovieReplay",(await f.Submit(new LocalExileMovieClosedCommand())).Status);
        Check.Equal("Closed",(await f.Submit(new LocalExileCloseCommand())).Status);
        Check.Equal(LocalExilePhase.Recruiting,f.State.Phase);Check.True(f.State.Nodes.All(n=>!n.Cleared&&n.Role==0));
        Check.Equal("NoParty",(await f.Submit(new LocalExileStartCommand())).Reason);
    }

    private static async Task Members()
    {
        var leader=new Fixture();var member=new Fixture();await leader.Running();
        // 预检不改队员状态；还没加入时不能跟随。
        Check.Equal("Ready",(await member.Submit(new LocalExileJoinCommand(leader.State with {Phase=LocalExilePhase.Recruiting},false))).Status);
        member.Modules=member.Modules.Remove(typeof(LocalExileState));
        var node=leader.State.Nodes[0].Dungeon;
        Check.Equal("Entered",(await leader.Submit(new LocalExileEnterCommand(node))).Status);
        var party=new LocalPartyEntry(leader.Run!,2,[1,2]);
        Check.Equal("Rejected",(await member.Submit(new LocalExileFollowCommand(leader.State,party))).Status);
        Check.Equal("Started",(await member.Submit(new LocalExileJoinCommand(leader.State,true))).Status);
        Check.Equal(leader.State.Challenge,member.State.Challenge);Check.Equal(Guid.Empty,member.State.ActiveRun);
        Check.Equal("StartReplay",(await member.Submit(new LocalExileJoinCommand(leader.State,true))).Status);
        Check.Equal("Entered",(await member.Submit(new LocalExileFollowCommand(leader.State,party))).Status);
        Check.Equal((node,leader.Run!.Seed,(byte)2),(member.Run!.Definition!.Id,member.Run.Seed,member.Run.PartyMemberCount));
        Check.Equal(member.Session,member.Run.Owner);Check.Equal(member.Run.RunId,member.State.ActiveRun);
        // 各自结算，再打下一张时以队长进度为准。
        foreach(var f in new[]{leader,member})
        {
            f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),f.Run! with {Phase=LocalDungeonPhase.Ready,DungeonCleared=true});
            Check.Equal("NodeCleared",(await f.Submit(new LocalExileClearedCommand())).Status);
            f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),LocalDungeonState.Empty);
        }
        Check.True(member.State.Nodes.SequenceEqual(leader.State.Nodes));
    }

    private static async Task Released()
    {
        var f=new Fixture();await f.Running();
        var node=f.State.Nodes[0];
        Check.Equal("Entered",(await f.Submit(new LocalExileEnterCommand(node.Dungeon))).Status);
        Check.Equal(node.Dungeon,f.State.ActiveDungeon);
        Check.Equal((byte)1,LocalExileModule.Snapshot(f.State,f.Now)[14+6]);
        // 撤退回等候区：副本状态清空但没有清除。
        f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),LocalDungeonState.Empty);
        Check.Equal("Rejected",(await f.Submit(new LocalExileClearedCommand())).Status);
        Check.Equal("Selected",(await f.Submit(new LocalExileSelectCommand(node.Dungeon))).Status);
        Check.Equal(0U,f.State.ActiveDungeon);Check.True(!f.State.Nodes[0].Cleared);
        // 超时：没有进行中的节点时判失败，失败后可关闭重新招募。
        f.Now=f.Now.AddSeconds(3600+1);
        Check.Equal(LocalExilePhase.Failed,(await f.Submit(new LocalExileTickCommand())).State!.Phase);
        Check.Equal((byte)5,LocalExileModule.Snapshot(f.State,f.Now)[0]);
        Check.Equal("Rejected",(await f.Submit(new LocalExileEnterCommand(node.Dungeon))).Status);
        Check.Equal("Closed",(await f.Submit(new LocalExileCloseCommand())).Status);
    }
}
