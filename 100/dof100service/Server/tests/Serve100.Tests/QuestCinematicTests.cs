using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Synthetic quest resources, isolated SQLite and TCP. Movie playback is not simulated.
internal static class QuestCinematicTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Quest cinematic3158 exact objective and independent native six-byte callback boundaries",ResourcesAndWire);
        yield return("Quest cinematic3158 saves one callback fact with rollback reconnect and one claim unlocking3159",Transaction);
        yield return("Real TCP cinematic3158 native31 six-byte33 and34 preserve projection order and reject client increments",TcpFlow);
    }

    private const string CinematicText="""
        [grade]
        `[epic]`
        [difficulty]
        `G`
        [npc index]
        2
        [complete npc index]
        -1
        [job]
        `[all]`
        [grow type]
        -1
        [level]
        17 10000
        [imagine level]
        17
        [go area guide]
        39 0 2000 240 `[bottom]`
        [type]
        `[look cinematic]`
        [sub type]
        -1
        [int data]
        121
        [/int data]
        [reward type]
        `[item]`
        [reward int data]
        0 0
        [/reward int data]
        [pre required quest]
        3156
        [/pre required quest]
        [auto accept]
        `enter town` 39
        """;
    private static LocalQuestDefinition Cinematic=>LocalQuestCatalog.Parse(3158,CinematicText);
    private static LocalQuestDefinition Prerequisite=>LocalQuestCatalog.Parse(3156,LocalGameplayRulesTests.MeetNpc);
    private static LocalQuestDefinition Next=>LocalQuestCatalog.Parse(3159,LocalGameplayRulesTests.MeetNpc+
        "[pre required quest]\n3158\n[/pre required quest]\n");
    private static ILocalQuestCatalog Catalog=>new LocalGameplayRulesTests.QuestCatalog(Prerequisite,Cinematic,Next);
    private static LocalQuestTriggerCommand Finished()=>new(3158,0,0);

    private static Task ResourcesAndWire()
    {
        var q=Cinematic;Check.Equal(LocalQuestKind.Cinematic,q.Kind);Check.Equal(-1,q.Subtype);
        Check.True(q.Data.SequenceEqual(new[]{121}));Check.Equal((byte)17,q.MinimumLevel);Check.Equal((byte)255,q.MaximumLevel);
        Check.True(q.Required.Single().SequenceEqual(new ushort[]{3156}));Check.True(q.Rewards.IsEmpty);
        foreach(var invalid in new (ushort Id,string Text)[]{(3158,CinematicText.Replace("121","0",StringComparison.Ordinal)),
            (3158,CinematicText.Replace("39 0 2000 240","39 -1 2000 240",StringComparison.Ordinal)),
            (3158,CinematicText.Replace("121","121 122",StringComparison.Ordinal)),
            (3158,System.Text.RegularExpressions.Regex.Replace(CinematicText,@"(\[sub type\]\s*)-1","${1}0"))})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(invalid.Id,invalid.Text));

        // Native look-cinematic callback from the matching client: opcode, ID,
        // increment, zero tail. Six bytes never contain an explicit trigger.
        var native=LocalQuestsPackets.ReadTrigger(Convert.FromHexString("2100560C0000"));
        Check.Equal((ushort)3158,native.Id);Check.Equal((byte)0,native.Trigger);Check.Equal((byte)0,native.Increment);
        Check.True(!native.HasExplicitTrigger);
        foreach(byte increment in new byte[]{1,0x10,0x20,255})
        {
            var dto=LocalQuestsPackets.ReadTrigger([0x21,0,0x56,0x0C,increment,0]);
            Check.Equal((byte)0,dto.Trigger);Check.Equal(increment,dto.Increment);Check.True(!dto.HasExplicitTrigger);
        }
        var explicitZero=LocalQuestsPackets.ReadTrigger(Convert.FromHexString("2100560C000000"));
        Check.True(explicitZero.HasExplicitTrigger);Check.Equal((byte)0,explicitZero.Trigger);Check.Equal((byte)0,explicitZero.Increment);
        var explicitNpc=LocalQuestsPackets.ReadTrigger(Convert.FromHexString("2100560C200300"));
        Check.True(explicitNpc.HasExplicitTrigger);Check.Equal((byte)0x20,explicitNpc.Trigger);Check.Equal((byte)3,explicitNpc.Increment);
        // Native 8-byte padding: a six-byte callback followed by two zero
        // bytes is accepted, while nonzero padding remains rejected.
        var padded=LocalQuestsPackets.ReadTrigger(Convert.FromHexString("2100560C00000000"));
        Check.Equal((ushort)3158,padded.Id);Check.Equal((byte)0,padded.Trigger);Check.Equal((byte)0,padded.Increment);
        Check.True(!padded.HasExplicitTrigger);
        foreach(string invalid in new[]{"2100560C00","2100560C0001","2100560C000001","2200560C0000","2100560C00000100"})
            Check.Throws<ProtocolException>(()=>LocalQuestsPackets.ReadTrigger(Convert.FromHexString(invalid)));
        return Task.CompletedTask;
    }

    private static async Task Transaction()
    {
        var f=await Fixture.Create("transaction");var q=Cinematic;var character=f.Account.Selected!;
        Check.True(LocalQuestsRules.AcceptanceIssue(character,q,f.Catalog) is null);
        Check.True(LocalQuestsRules.AcceptanceIssue(character with {Level=16},q,f.Catalog) is not null);
        var noPrerequisite=character with {Gameplay=character.Gameplay with {Quests=LocalQuestState.Empty}};
        Check.True(LocalQuestsRules.AcceptanceIssue(noPrerequisite,q,f.Catalog) is not null);
        Check.True(LocalQuestsRules.AcceptanceIssue(character,Next,f.Catalog) is not null);

        await f.Apply(new LocalQuestAcceptCommand(3158),LocalGameplayStatus.Accepted);
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[3158].Remaining.Single());
        Check.True(f.Account.Selected.Gameplay.Quests.Active[3158].Receipts.IsEmpty);
        Check.Equal(0U,f.Account.Selected.Gameplay.Progression.Experience);Check.True(f.Assets.Receipts.IsEmpty);
        await f.Reject(new LocalQuestCompleteCommand(3158));await f.Reject(new LocalQuestAcceptCommand(3159));
        await f.Reject(new LocalQuestTriggerCommand(3158,0,0){HasExplicitTrigger=true});
        await f.Reject(new LocalQuestTriggerCommand(3158,1,0));
        foreach(byte increment in new byte[]{1,0x10,0x20})await f.Reject(new LocalQuestTriggerCommand(3158,0,increment));
        foreach(var point in new (ushort Town,ushort Area)[]{(38,0),(39,1)})
        {
            await f.Position(point.Town,point.Area,2000,240);await f.Reject(Finished());
        }
        await f.Position(39,0,467,332);
        await f.Reject(Finished(),account:f.Account with {Phase=LocalEntryPhase.TownLoading});
        var changedCatalog=new LocalGameplayRulesTests.QuestCatalog(Prerequisite,q with {Hash=new string('F',64)},Next);
        await f.Reject(Finished(),catalog:changedCatalog);

        string pending=f.Facts();var replay=f.Replay;
        var discarded=await f.Executor().ExecuteAsync(Finished(),f.Context(),default);
        Check.True(discarded.Prepared is not null);
        using(discarded.Prepared!)Check.Equal(0U,((LocalGameplayOutcome)discarded.Prepared!.Success.Outcome!).Remaining);
        Check.Equal(pending,f.Facts());Check.True(ReferenceEquals(replay,f.Replay));
        f.Sql("CREATE TRIGGER cinematic_progress_failure BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'cinematic progress failure'); END");
        try{await f.Reject(Finished(),LocalGameplayStatus.PersistenceFailure);}
        finally{f.Sql("DROP TRIGGER cinematic_progress_failure");}
        Check.Equal(pending,f.Facts());

        long revision=f.Account.Selected!.Revision;
        var progressed=await f.Apply(Finished(),LocalGameplayStatus.Progressed);
        Check.Equal(LocalQuestReply.FullProjection,progressed.QuestReply);Check.Equal(revision+1,f.Account.Selected!.Revision);
        var completeFact=f.Account.Selected.Gameplay.Quests.Active[3158];
        Check.Equal(0U,completeFact.Remaining.Single());Check.True(completeFact.Receipts.SetEquals(new[]{"cinematic:121"}));
        Check.True(!completeFact.NpcMet);Check.True(f.Assets.Receipts.IsEmpty);Check.Equal(0U,f.Account.Selected.Gameplay.Progression.Experience);
        string finished=f.Facts();Check.Equal(LocalQuestReply.Suppressed,(await f.Apply(Finished(),LocalGameplayStatus.Progressed)).QuestReply);
        Check.Equal(finished,f.Facts());await f.Reject(new LocalQuestTriggerCommand(3158,0,0){HasExplicitTrigger=true});
        await f.Reject(Finished(),catalog:changedCatalog);

        // A zero counter alone is not the accepted movie-completion fact.
        await f.Save(WithActive(f.Account.Selected!,completeFact with {Receipts=ImmutableHashSet<string>.Empty}));
        await f.Reject(new LocalQuestCompleteCommand(3158));
        await f.Save(WithActive(f.Account.Selected!,completeFact with {ObjectiveHash=new string('E',64)}));
        await f.Reject(Finished());await f.Reject(new LocalQuestCompleteCommand(3158));
        await f.Save(WithActive(f.Account.Selected!,completeFact));

        var oldAccount=f.Account;var oldAssets=f.Assets;var oldReplay=f.Replay;
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[3158].Remaining.Single());
        Check.True(f.Account.Selected.Gameplay.Quests.Active[3158].Receipts.Contains("cinematic:121"));
        var stale=await f.Executor().ExecuteAsync(Finished(),Context(oldAccount,oldAssets,oldReplay),default);
        Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)stale.Outcome!).Result);Check.True(stale.Prepared is null);
        string restored=f.Facts();Check.Equal(LocalQuestReply.AckOnly,(await f.Apply(Finished(),LocalGameplayStatus.Progressed)).QuestReply);
        Check.Equal(restored,f.Facts());
        f.Sql("CREATE TRIGGER cinematic_claim_failure BEFORE INSERT ON local_receipt_entries BEGIN SELECT RAISE(ABORT,'cinematic claim failure'); END");
        try{await f.Reject(new LocalQuestCompleteCommand(3158),LocalGameplayStatus.PersistenceFailure);}
        finally{f.Sql("DROP TRIGGER cinematic_claim_failure");}
        var claimed=await f.Apply(new LocalQuestCompleteCommand(3158),LocalGameplayStatus.Completed);
        Check.Equal(250U,claimed.ExperienceAward);Check.Equal(250U,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[3158]);Check.True(!f.Account.Selected.Gameplay.Quests.Active.ContainsKey(3158));
        Check.True(!f.Replay.ConfirmedTriggers.ContainsKey(3158));Check.Equal(1,f.Assets.Receipts.Count);
        Check.True(f.Assets.Receipts["quest:3158"].Grants.IsEmpty);Check.True(LocalItemRules.All(f.Assets).IsEmpty);
        string paid=f.Facts();await f.Apply(new LocalQuestCompleteCommand(3158),LocalGameplayStatus.Completed);Check.Equal(paid,f.Facts());
        await f.Reconnect(Guid.NewGuid());paid=f.Facts();await f.Apply(new LocalQuestCompleteCommand(3158),LocalGameplayStatus.Completed);
        Check.Equal(paid,f.Facts());Check.Equal(250U,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(1,f.Assets.Receipts.Count);
        Check.True(LocalQuestsRules.AcceptanceIssue(f.Account.Selected,Next,f.Catalog) is null);
        await f.Apply(new LocalQuestAcceptCommand(3159),LocalGameplayStatus.Accepted);
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[3159].Remaining.Single());Check.Equal(250U,f.Account.Selected.Gameplay.Progression.Experience);
    }

    private static async Task TcpFlow()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(8,bootstrap);
        var f=await Fixture.Create("tcp",owner.Id);bootstrap.Fixture=f;
        uint initialCoins=checked((uint)f.Assets.Coin);
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticCinematicBootstrap"));
        using var entry=new LocalEntryModule(f.Store,[],()=>0);var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(new LocalQuestsModule(f.Catalog,LocalAssetsModule.ProjectGameplayAsync).Routes(entry.Routes())),sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,31,Convert.FromHexString("1F00560C"),10);
        Check.Bytes(Convert.FromHexString("01560C0100000000"),(await LocalEntryTests.ReadExpected(socket,1,31,10)).Body);
        await Projection(socket,10,true,1,false);f.Sync(owner);
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[3158].Remaining.Single());
        await Reject(34,Convert.FromHexString("2200560CFFFF0100FFFF"),11);
        // Body[4] is increment in the native six-byte shape, including values
        // which were previously misread as an explicit passive/NPC trigger.
        foreach(var pair in new (byte Increment,ushort Sequence)[]{(1,12),(0x10,13),(0x20,14)})
            await Reject(33,[0x21,0,0x56,0x0C,pair.Increment,0],pair.Sequence);
        await Reject(33,Convert.FromHexString("2100560C000000"),15);
        await LocalEntryTests.Send(socket,33,Convert.FromHexString("2100560C0000"),16);
        Check.Bytes(Convert.FromHexString("01560C00000000"),(await LocalEntryTests.ReadExpected(socket,1,33,16)).Body);
        await Projection(socket,16,true,0,false);f.Sync(owner);
        Check.True(f.Account.Selected!.Gameplay.Quests.Active[3158].Receipts.Contains("cinematic:121"));
        string progressed=f.Facts();
        for(ushort seq=17;seq<=19;seq++)await LocalEntryTests.Send(socket,33,Convert.FromHexString("2100560C0000"),seq);
        // The ordered rejection consumes the next frame, proving duplicate33
        // emitted neither extra ACK nor a task projection.
        await Reject(33,Convert.FromHexString("2100560C0100"),20);Check.Equal(progressed,f.Facts());
        await Claim(21);string claimed=f.Facts();await Claim(22);Check.Equal(claimed,f.Facts());
        Check.Equal(250U,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(1,f.Assets.Receipts.Count);
        await LocalEntryTests.Send(socket,31,Convert.FromHexString("1F00570C"),23);
        Check.Bytes(Convert.FromHexString("01570C0100000000"),(await LocalEntryTests.ReadExpected(socket,1,31,23)).Body);
        Check.Bytes(Convert.FromHexString("01000000570C01000000"),(await LocalEntryTests.ReadExpected(socket,0,561,23)).Body);
        Check.True(Available((await LocalEntryTests.ReadExpected(socket,0,21,23)).Body).SetEquals(new uint[]{3159}));
        await Cleared(socket,true);f.Sync(owner);Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(3159));
        await Reject(33,Convert.FromHexString("2100560C0000"),24);
        await Check.Eventually(()=>sink.Count("LocalQuestsTriggerReplaySuppressed")==3);
        Check.Equal(1,sink.Traces.Count(t=>t.Outcome=="Sent"&&t.Class==1&&t.Opcode==33&&BinaryPrimitives.ReadUInt16LittleEndian(t.Raw.AsSpan(11))==16));
        Check.Equal(0,sink.Traces.Count(t=>t.Outcome=="Sent"&&BinaryPrimitives.ReadUInt16LittleEndian(t.Raw.AsSpan(11)) is >=17 and <=19));
        await server.StopAsync();

        async Task Reject(ushort opcode,byte[] body,ushort sequence)
        {
            string before=f.Facts();await LocalEntryTests.Send(socket,opcode,body,sequence);
            Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,opcode,sequence)).Body);
            Check.Equal(before,f.Facts());f.Sync(owner);
        }
        async Task Claim(ushort sequence)
        {
            await LocalEntryTests.Send(socket,34,Convert.FromHexString("2200560CFFFF0100FFFF"),sequence);
            Check.Bytes(Convert.FromHexString("01560C00FA000000000000"),(await LocalEntryTests.ReadExpected(socket,1,34,sequence)).Body);
            await Projection(socket,sequence,false,0,true);
            await LocalEntryTests.ReadExpected(socket,0,19,sequence);
            var actor=LocalEntryTests.WalkActor((await LocalEntryTests.ReadExpected(socket,0,2,sequence)).Body,0);
            Check.Equal((byte)22,actor.Level);
            var bag=(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body;
            Check.Equal((byte)0,bag[0]);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
            // Completing this EXP-only quest preserves the character's
            // existing revival coins, including the native initial allowance.
            Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(11)));
            Check.Equal(initialCoins,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(130)));
            foreach(ushort opcode in new ushort[]{14,53,13})await LocalEntryTests.ReadExpected(socket,0,opcode,sequence);
            f.Sync(owner);
        }
    }

    private static async Task Projection(Socket socket,ushort sequence,bool active,uint remaining,bool claimed)
    {
        var body=(await LocalEntryTests.ReadExpected(socket,0,561,sequence)).Body;
        var expected=active?new byte[10]:new byte[4];
        if(active){BinaryPrimitives.WriteUInt32LittleEndian(expected,1);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(4),3158);BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6),remaining);}
        Check.Bytes(expected,body);
        Check.True(Available((await LocalEntryTests.ReadExpected(socket,0,21,sequence)).Body).SetEquals(new uint[]{claimed?3159U:3158U}));
        await Cleared(socket,claimed);
    }
    private static async Task Cleared(Socket socket,bool claimed)
    {
        var packet=await LocalEntryTests.ReadExpected(socket,0,356,0);Check.True(packet.Compressed);
        var expected=new byte[30004];BinaryPrimitives.WriteUInt32LittleEndian(expected,30000);expected[4+3156]=1;if(claimed)expected[4+3158]=1;
        Check.Bytes(expected,Compression.Expand(packet.Body));
    }
    private static HashSet<uint> Available(byte[] body)
    {
        Check.Equal((uint)(body.Length-4),BinaryPrimitives.ReadUInt32LittleEndian(body));int at=4;var ids=new HashSet<uint>();
        uint Var(){uint value=0;int shift=0;while(at<body.Length&&shift<=28){byte b=body[at++];value|=(uint)(b&127)<<shift;if(b<128)return value;shift+=7;}throw new InvalidDataException("Truncated quest manual");}
        while(at<body.Length){uint field=Var();Check.Equal(0U,field&7);uint value=Var();if(field>>3==4)ids.Add(value);}return ids;
    }
    private static LocalCharacter WithActive(LocalCharacter character,LocalActiveQuest active)=>character with
        {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with {Active=character.Gameplay.Quests.Active.SetItem(3158,active)}}};
    private static CommandContext Context(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalQuestAcceptReplay replay)
        =>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalQuestAcceptReplay),replay)));

    internal sealed class Fixture
    {
        public required SqliteStateStore Store {get;init;}
        public required string File {get;init;}
        public ILocalQuestCatalog Catalog {get;init;}=QuestCinematicTests.Catalog;
        public required LocalAccountSnapshot Account {get;set;}
        public required LocalAssetsSnapshot Assets {get;set;}
        public LocalQuestAcceptReplay Replay {get;set;}=LocalQuestAcceptReplay.Empty;
        public ILocalTownRoutes? Towns {get;set;}
        public LocalQuestsExecutor Executor(ILocalQuestCatalog? catalog=null)=>new(Store,catalog??Catalog,
            new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor(),Towns);
        public CommandContext Context(LocalAccountSnapshot? account=null)=>QuestCinematicTests.Context(account??Account,Assets,Replay);
        public async Task<LocalGameplayOutcome> Apply(SessionCommand command,LocalGameplayStatus expected)
        {
            var effect=await Executor().ExecuteAsync(command,Context(),default);using var prepared=effect.Prepared;
            var publication=prepared?.Success??effect;Check.True(prepared?.Commit() is null);var outcome=(LocalGameplayOutcome)publication.Outcome!;
            Check.Equal(expected,outcome.Result);if(outcome.Apply){Account=outcome.Account;Assets=outcome.Assets!;Replay=outcome.QuestReplay??Replay;}return outcome;
        }
        public async Task Reject(SessionCommand command,LocalGameplayStatus expected=LocalGameplayStatus.Rejected,
            ILocalQuestCatalog? catalog=null,LocalAccountSnapshot? account=null)
        {
            string before=Facts();var effect=await Executor(catalog).ExecuteAsync(command,Context(account),default);using var prepared=effect.Prepared;
            Check.True(prepared is null);var outcome=(LocalGameplayOutcome)effect.Outcome!;Check.Equal(expected,outcome.Result);
            Check.True(outcome.StateChanges.IsEmpty);Check.True(outcome.QuestReplay is null);Check.Equal(before,Facts());
        }
        public async Task Save(LocalCharacter character)
        {
            using var write=await Store.PrepareGameplayChangeAsync(Account,Assets,character,Assets,default);
            write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;
        }
        public async Task Position(ushort town,ushort area,ushort x,ushort y)
        {
            var character=Account.Selected! with {Town=town,Area=area,X=x,Y=y,Revision=checked(Account.Selected!.Revision+1)};
            using var write=await Store.PrepareSaveAsync(Account,Account with {Selected=character,Characters=[character]},false,default);
            write.Commit();Account=write.Proposed;Assets=await Store.ReadAssetsAsync(Account,default);
        }
        public async Task Reconnect(Guid owner)
        {
            await Store.ReleaseOwnerAsync(Account.OwnerGuid,default);
            using(var login=await Store.PrepareLoginAsync(owner,default)){login.Commit();Account=login.Proposed;}
            using(var select=await Store.PrepareSaveAsync(Account,Account with {Phase=LocalEntryPhase.TownReady,Selected=Account.Characters.Single()},false,default))
            {select.Commit();Account=select.Proposed;}
            Assets=await Store.ReadAssetsAsync(Account,default);
        }
        public void Sync(GameSession owner)
        {Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Replay=owner.Snapshot.Get<LocalQuestAcceptReplay>()!;}
        public void Sql(string text)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=File,Pooling=false}.ToString());db.Open();
            using var sql=db.CreateCommand();sql.CommandText=text;sql.ExecuteNonQuery();
        }
        public string Facts()=>ReadFacts(File,false);
        internal static string ReadFacts(string path,bool legacyReceipts)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,Mode=SqliteOpenMode.ReadOnly}.ToString());db.Open();
            using var sql=db.CreateCommand();sql.CommandText="SELECT revision,level,stats_json,gameplay_json,gold,coin,"+(legacyReceipts?"receipts_json":"(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id)")+" FROM local_entry_characters";
            using var rows=sql.ExecuteReader();Check.True(rows.Read());var facts=new object[rows.FieldCount];rows.GetValues(facts);return JsonSerializer.Serialize(facts);
        }
        public static async Task<Fixture> Create(string name,Guid? owner=null,ILocalQuestCatalog? catalog=null)
        {
            string file=Path.Combine(Program.Work,"quest-cinematic-"+name+"-"+Guid.NewGuid().ToString("N")+".db");
            var store=new SqliteStateStore(file);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(owner??Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
            using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
                {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3156,1)},true)};
            using(var create=await store.PrepareCreateAsync(account,"Cinema",template,1,default)){create.Commit();account=create.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
            {select.Commit();account=select.Proposed;}
            var fixture=new Fixture{Store=store,File=file,Account=account,Assets=await store.ReadAssetsAsync(account,default),Catalog=catalog??QuestCinematicTests.Catalog};
            await fixture.Save(account.Selected! with {Level=22});await fixture.Position(39,0,2000,240);return fixture;
        }
    }
    private sealed record BootstrapOutcome(Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticOnly";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Replay];}
    private sealed class Bootstrap : ICommandExecutor
    {
        public Fixture Fixture {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SyntheticCinematicBootstrap"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticCinematicBootstrap",new BootstrapOutcome(Fixture)))
                :Fixture.Executor().ExecuteAsync(command,context,token);
    }
}
