using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BlackCrowEliteTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("BlackCrow elite C1810 resolves saved native identities, stats, equipment and real learned skills",Load);
        yield return("BlackCrow elite C1810 refuses wrong group, scene, missing member and changed login selection",Reject);
        yield return("Dark Trace C1810 group one requires three stable escorts and a paid revival in the same run",Trace);
        yield return("BlackCrow elite 527 squad entry, C37 deployment, C72/C16 re-entry and daily preset lock use native players",Deployment);
    }

    private sealed class Store:ILocalRaidSquadStore,ILocalAdventureStore
    {
        public Func<Task>? BeforeProfile;
        public LocalRaidSquad? Dark;
        public LocalRaidSquadMember? Member=new(307,[..Enumerable.Repeat(0,30)],false,0);
        public Task<ImmutableArray<LocalRaidSquad>> ReadRaidSquadsAsync(LocalAccountSnapshot account,CancellationToken token)
            =>Task.FromResult<ImmutableArray<LocalRaidSquad>>(Dark is {} squad?[squad]:[new(2,[null,null,Member,null])]);
        public async Task<(LocalAdventureProfile Profile,LocalAssetsSnapshot? Assets)> ReadAdventureAsync(LocalAccountSnapshot account,
            bool inventory,CancellationToken token)
        {
            if(BeforeProfile is not null)await BeforeProfile();
            return (LocalAdventureProfile.Default(account) with {Characters=ImmutableDictionary<ushort,uint>.Empty.Add(1,301).Add(2,307).Add(3,308).Add(4,309)},null);
        }
        public Task<ImmutableArray<LocalRaidSquad>?> WriteRaidSquadAsync(LocalAccountSnapshot account,LocalRaidSquad squad,int frame,CancellationToken token)
            =>throw new NotSupportedException();
        public Task<LocalAdventureProgress?> ReadAdventureProgressAsync(LocalAccountSnapshot account,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAdventureAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalAdventurePlan plan,CancellationToken token)=>throw new NotSupportedException();
    }
    private sealed class Fixture:IAsyncDisposable
    {
        public readonly Store Teams=new();
        public readonly GameSession Session=new(8,new EvildomWarTests.Seed(new FoundationExecutor()));
        public readonly List<WirePacket> Frames=[];
        public LocalCharacter Member=null!;
        public async Task Init()
        {
            var template=new EvildomWarTests.RewardCharacters().Get(0)!;
            var player=new LocalCharacter(1,0,"Owner",0,100,0,0,template.Stats,85,1,0,0,0,0,template.SourceHash){Gameplay=template.Gameplay};
            Member=player with {Id=2,StorageSlot=1,Job=1,Name="Ally",
                Weapon=new(Guid.NewGuid(),80001,31,10,20,1,ushort.MaxValue,PotionTests.Hash),
                Gameplay=template.Gameplay with {Progression=template.Gameplay.Progression with {GrowType=0x21},
                    Skills=[new(102,4,300),new(17,3,4),new(515,1,2)]}};
            await Seed(new LocalAccountSnapshot("local",Session.Id,1,LocalEntryPhase.TownReady,[player,Member],player));
            await Seed(new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=1});
        }
        public async Task Seed(IModuleState state)=>await Session.SubmitAsync(new EvildomWarTests.SeedCommand(state));
        public async Task<string> Load(ushort group=2,ushort channel=73)
        {
            Frames.Clear();
            var context=new RouteContext(Session,(raw,_)=>{
                Frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){ChannelId=channel};
            var route=LocalBlackCrowEliteModule.Routes(Teams).Single();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1810,37,new PacketWriter().U16(group).Bytes());
            return (await route.Value.HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default)).Outcome;
        }
        public ValueTask DisposeAsync()=>Session.DisposeAsync();
    }
    private static async Task Load()
    {
        await using var f=new Fixture();await f.Init();
        Check.Equal("LocalBlackCrowEliteLoaded",await f.Load());
        Check.Equal("1:1810,0:1382,0:1887",string.Join(',',f.Frames.Select(p=>$"{p.Class}:{p.Opcode}")));
        Check.True(f.Frames.All(p=>p.Sequence==37));
        Check.Bytes([1],f.Frames[0].Body);
        Check.Bytes([2,0],f.Frames[2].Body);
        var reader=new PacketReader(f.Frames[1].Body);
        Check.Bytes([1,1,0,1,1],reader.Raw(5).ToArray());
        Check.Bytes("Ally"u8.ToArray(),reader.Block(30).ToArray());
        Check.Equal((ushort)307,reader.U16());
        Check.Bytes([100,1,33],reader.Raw(3).ToArray());
        reader.Raw(7);
        Check.Bytes(LocalEntryModule.View(f.Member).Stats,reader.Block(92).ToArray());
        reader.Raw(14);
        Check.Equal(LocalEntryModule.View(f.Member).EquipmentSlotMask,reader.U8());
        Check.Equal((byte)1,reader.U8());
        Check.Bytes(LocalEquipmentPackets.NativeActorRow(new(12,80001,31,10,new byte[119])),reader.Raw(103).ToArray());
        reader.Raw(8);
        Check.Bytes([2,0,4,17,0,3,255,102,0,4],reader.Raw(10).ToArray());
        reader.Raw(41);reader.End();
    }
    private static async Task Reject()
    {
        await using var f=new Fixture();await f.Init();
        async Task Denied(ushort group=2,ushort channel=73)
        {
            Check.Equal("LocalBlackCrowEliteRejected",await f.Load(group,channel));
            Check.Bytes([0,1,0],f.Frames.Single().Body);
        }
        await Denied(1);await Denied(channel:71);
        var valid=f.Teams.Member!;
        f.Teams.Member=valid with {CharacterId=2};await Denied();
        f.Teams.Member=valid with {CharacterId=301};await Denied();
        f.Teams.Member=valid with {IsEventApc=true};await Denied();
        f.Teams.Member=null;await Denied();
        f.Teams.Member=valid;
        f.Teams.BeforeProfile=()=>f.Seed(new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=2});
        await Denied();
        await f.Seed(f.Session.Snapshot.Get<LocalAccountSnapshot>()! with {Phase=LocalEntryPhase.Selected});
        await Denied();
    }

    private static async Task Trace()
    {
        await using var f=new Fixture();await f.Init();
        var account=f.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var original=account.Selected!;
        var hero=original with {Town=79,Area=1,Gameplay=original.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12217,1)}}};
        var ally=f.Member;
        account=account with {Selected=hero,Characters=[hero,ally,ally with {Id=3,Job=2,StorageSlot=2,Name="Third"},
            ally with {Id=4,Job=3,StorageSlot=3,Name="Fourth"}]};
        await f.Seed(account);
        var member=f.Teams.Member!;
        f.Teams.Dark=new(1,[null,member,member with {CharacterId=308},member with {CharacterId=309}]);
        var ctx=new RouteContext(f.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask){ChannelId=167};
        Check.True(LocalBlackCrowEliteModule.TraceTeam(ctx)==null);
        Check.Equal("LocalBlackCrowEliteRejected",await f.Load(2,167));
        Check.Equal("LocalDarkEliteLoaded",await f.Load(1,167));
        Check.Bytes([1,0],f.Frames.Last().Body);
        var team=LocalBlackCrowEliteModule.TraceTeam(ctx)!;
        Check.Equal(3,team.Members.Length);
        var start=new LocalDungeonRoom(0,0,100,[]);
        var end=new LocalDungeonRoom(1,0,101,[new(102,100,3)]);
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,hero.Id,LocalDungeonPhase.Loading,188,[],
            new(9650,100,0,1,0,start)){RunId=Guid.NewGuid(),Room=start,RequestedDungeon=9650};
        Check.True(LocalDarkDimension.ObserveTeam(run,null)==null);
        Check.True(LocalDarkDimension.ObserveTeam(run,team with {Members=team.Members.RemoveAt(2)})==null);
        var next=run with {TraceTeam=LocalDarkDimension.ObserveTeam(run,team),Room=end,
            InitializedRooms=run.InitializedRooms.Add((start.X,start.Y))};
        var changed=team with {Members=[..team.Members.Reverse()]};
        Check.True(LocalDarkDimension.ObserveTeam(next,changed)==null);
        Check.True(LocalDarkDimension.ObserveTeam(next with {TraceTeam=null},team)==null);
        var clear=next with {TraceTeam=LocalDarkDimension.ObserveTeam(next,team),Phase=LocalDungeonPhase.Ready,
            DungeonCleared=true,LastRevived=true,DeathCycle=1};
        var rule=new LocalTitleRule(6540,1,10,26655,50,10,"custom quest",[1,0,1],false);
        using var scope=LocalTitleQuestRules.UseCatalog([rule]);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,hero.Id,0,[]);
        string fallen=$"death:{run.RunId:N}:1",paid=$"revive:{run.RunId:N}:1";
        var receipts=assets.Receipts.Add("boss",new("boss","actor","dead"))
            .Add(fallen,new(fallen,"cycle","self-forfeit-hp0")).Add(paid,new(paid,"cycle","coin:-1;hp/mp:maximum"));
        assets=assets with {Receipts=receipts};
        ushort Left(LocalDungeonState state,LocalAssetsSnapshot bag,LocalBlackCrowEliteTeam current)
            =>LocalTitleQuestRules.Remaining(LocalDarkDimension.Complete(hero,bag,state,"boss",new(1,1,100,5,0,0,0,0),
                null,DateTimeOffset.UtcNow,current).Character,rule);
        Check.Equal((ushort)50,Left(clear,assets,changed));
        Check.Equal((ushort)50,Left(clear,assets with {Receipts=receipts.Remove(fallen)},team));
        Check.Equal((ushort)50,Left(clear,assets with {Receipts=receipts.Remove(paid)},team));
        Check.Equal((ushort)50,Left(clear with {DeathCycle=2},assets,team));
        Check.Equal((ushort)50,Left(clear with {TitleGmKill=true},assets,team));
        Check.Equal((ushort)50,Left(clear with {Death=new(0,0,0,0,"new")},assets,team));
        Check.Equal((ushort)49,Left(clear,assets,team));
        await f.Seed(new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=2});
        Check.True(LocalBlackCrowEliteModule.TraceTeam(ctx)==null);
    }

    private static async Task<(SqliteStateStore Store,string Path)> NativeTeam()
    {
        var seed=await LocalGmGameTests.New("elite-owner");
        await seed.Save(seed.Account.Selected! with {Level=100},seed.Assets);
        await seed.Store.ReleaseOwnerAsync(seed.Account.OwnerGuid,default);
        LocalAccountSnapshot account;
        using(var login=await seed.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var list=await seed.Store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();account=list.Proposed;}
        var template=new EvildomWarTests.RewardCharacters().Get(1)!;
        using(var create=await seed.Store.PrepareCreateAsync(account,"EliteAlly",template,2,default))
        {create.Commit();account=create.Proposed;}
        using(var select=await seed.Store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[1]},false,default))
        {select.Commit();account=select.Proposed;}
        seed.Account=account;
        seed.Assets=await seed.Store.ReadAssetsAsync(account,default);
        var ally=account.Selected!;
        await seed.Save(ally with {Level=100,Gameplay=ally.Gameplay with
            {Progression=ally.Gameplay.Progression with {GrowType=0x21},Skills=[new(17,3,4),new(102,4,5)]}},seed.Assets);
        await seed.Store.ReleaseOwnerAsync(seed.Account.OwnerGuid,default);
        string path=Path.Combine(Program.Work,"elite-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,seed.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        return (store,path);
    }

    private static async Task Deployment()
    {
        using var resources=new Serve100.Infrastructure.Resources.PvfResourceProvider(
            Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var rules=Serve100.Infrastructure.Resources.LocalBlackCrowCatalog.Load(resources)!;
        var (store,path)=await NativeTeam();
        object? DeploymentSql(string text)
        {
            using var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                {DataSource=path,Pooling=false}.ToString());
            db.Open();using var command=db.CreateCommand();command.CommandText=text;return command.ExecuteScalar();
        }
        const string deployment=" FROM native_account_doc WHERE domain='s9a1_black_crow_elite'";
        var towns=new ExperienceItemProtocolTests.Towns();
        var dungeon=new LocalDungeonExecutor(store,towns,new RubyExtensionTests.Catalog(),
            new LocalEntryExecutor(store,new EvildomWarTests.RewardCharacters()),store,clientDelegatedCombat:true);
        var crow=new LocalBlackCrowExecutor(rules,new LocalSemiRaidLobbyExecutor(store,towns,new LocalRevivalExecutor(store,dungeon)),
            random:()=>0,store:store);
        var counts=new LocalDungeonSpecialRewardCountExecutor(store,new NoSpecial(),crow,blackCrow:rules);
        await using var session=new GameSession(8,new EvildomWarTests.Seed(counts));
        foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalSelectCommand(0),
            new LocalTownSyncCommand(),new LocalTownSyncCommand(),new EvildomWarTests.SeedCommand(new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=7})})
            await session.SubmitAsync(command);
        LocalAccountSnapshot Account()=>session.Snapshot.Get<LocalAccountSnapshot>()!;
        LocalBlackCrowState Challenge()=>session.Snapshot.Get<LocalBlackCrowState>()!;
        LocalDungeonState Run()=>session.Snapshot.Get<LocalDungeonState>()!;
        var ally=Account().Characters.Single(c=>c.Job==1);
        var profile=(await store.ReadAdventureAsync(Account(),false,default)).Profile;
        long id=profile.Characters[ally.Id];
        LocalRaidSquadMember member=new(id,[17,17,80,102,..new int[26]],false,0);
        LocalRaidSquad own=new(2,[null,null,null,member]),other=own with {Kind=1},blank=own with {Members=[null,null,null,null]};
        Check.True(await store.WriteRaidSquadAsync(Account(),own,1,default) is not null);
        Check.True(await store.WriteRaidSquadAsync(Account(),other,2,default) is null);
        using var module=new LocalEntryModule(store,[],()=>0);
        var handlers=LocalNativeGapModule.Routes(LocalBlackCrowEliteModule.Wrap(
            LocalBlackCrowModule.Routes(module.Routes().Append(new(new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,72),
                new Unexpected())),()=>rules),store),store).ToDictionary(p=>p.Key,p=>p.Value);
        var frames=new List<WirePacket>();var issues=new List<string>();
        var context=new RouteContext(session,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(result,detail)=>{if(result=="LocalBlackCrowEliteSkipped")issues.Add(detail!);return ValueTask.CompletedTask;}){ChannelId=73};
        async Task<string> Send(ushort op,byte[] body)
        {
            frames.Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,19,body);
            var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
            return (await handlers[new(TransportKind.Game,PacketDirection.ClientToServer,1,op)].HandleAsync(packet,context,default)).Outcome;
        }
        void Projected()
        {
            var ops=frames.Select(f=>f.Opcode).ToList();
            int at=ops.IndexOf(1762);
            Check.True(at>=0&&ops[at+1]==1382&&ops[at+2]==1887&&at+2<ops.IndexOf(29));
            Check.True(frames.All(f=>f.Opcode!=1810));
            var row=LocalRaidSquadPackets.Read(frames[at].Body.AsSpan(1));
            Check.True(row.Kind==2&&row.Rows[3]!.Skills.SequenceEqual(new int[]{17,0,0,102}.Concat(new int[26])));
            Check.Bytes([1,2],frames[at+1].Body[3..5]);
            Check.Bytes([2,0],frames[at+2].Body);
        }
        Check.True((await session.SubmitAsync(new LocalBlackCrowCreateCommand(5))).Outcome is LocalBlackCrowOutcome {Accepted:true});
        Check.Equal("LocalBlackCrowStarted",await Send(1851,[]));
        Projected();
        var details=frames.Single(f=>f.Opcode==1382).Body;
        Check.Equal("LocalBlackCrowEliteLoaded",await Send(1810,[2,0]));
        Check.Bytes(details,frames.Single(f=>f.Opcode==1382).Body);
        Check.Equal("LocalBlackCrowEliteRejected",await Send(1810,[1,0]));
        var initial=Challenge();var team=initial.Elites!;
        Check.Equal((ushort)id,team.Members.Single().NativeId);
        Check.Equal((byte)1,Run().PartyMemberCount);
        Check.True(!await store.RecordBlackCrowDeploymentAsync(Account(),team,Guid.NewGuid(),DateTimeOffset.UtcNow,default));
        byte[] clear=LocalRaidSquadPackets.State([(2,new LocalRaidSquadRow?[4])])[1..];
        Check.Equal("NativeSquadSaveRejected",await Send(1718,clear));
        Check.Equal((byte)0,frames.Single(f=>f.Opcode==1762).Class);
        Check.Equal(0L,(long)DeploymentSql("SELECT count(*)"+deployment)!);
        Check.Equal("LocalDungeonLoaded",await Send(37,new byte[8]));
        Check.True(issues.Count==0,string.Join(',',issues));
        Check.Equal(id,(long)DeploymentSql("SELECT json_extract(payload,'$.Members[0]')"+deployment)!);
        Check.Equal("LocalDungeonLoadReplay",await Send(37,new byte[8]));
        Check.True(frames.All(f=>f.Opcode is not (1762 or 1382 or 1887)));
        Check.Equal("LocalBlackCrowLeft",await Send(72,[1,0]));
        Check.True(Challenge().Parked is not null&&Challenge().Elites==team);
        await session.SubmitAsync(new LocalTownRecoveryConfirmedCommand());
        Check.Equal("LocalBlackCrowResumed",await Send(16,new PacketWriter().U32(100000527).Raw(new byte[17]).Bytes()));
        Projected();
        Check.True(Challenge().Challenge==initial.Challenge&&Challenge().ActiveRun!=initial.ActiveRun&&Challenge().Elites==team);
        Check.Equal("LocalDungeonLoaded",await Send(37,new byte[8]));
        Check.True(issues.Count==0,string.Join(',',issues));
        Check.Equal(1,(await store.ReadAssetsAsync(Account(),default)).Receipts.Keys.Count(k=>k.StartsWith("crow-entry:",StringComparison.Ordinal)));
        Check.True(await store.WriteRaidSquadAsync(Account(),blank,4,default) is not null);
        Check.True(await store.WriteRaidSquadAsync(Account(),other,5,default) is null);
        Check.True(await store.WriteRaidSquadAsync(Account(),own,6,default) is not null);
        Check.True(await store.WriteRaidSquadAsync(Account(),blank,7,default) is not null);
        long yesterday=LocalOculusEntryRules.Periods(DateTimeOffset.UtcNow.AddDays(-1)).Day;
        DeploymentSql($"UPDATE native_account_doc SET payload=json_set(payload,'$.Day',{yesterday}) WHERE domain='s9a1_black_crow_elite'");
        Check.True(await store.WriteRaidSquadAsync(Account(),other,8,default) is not null);
    }
    private sealed class Unexpected:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>throw new InvalidOperationException();
    }
    private sealed class NoSpecial:ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>0;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)=>null;
    }
}
