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
    private sealed record FundEntry : SessionCommand;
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
    private sealed class EntryExecutor(SqliteStateStore store,LocalDungeonDefinition definition,bool gm,bool unavailable) : ICommandExecutor
    {
        private readonly ICommandExecutor inner=new LocalGmExecutor(store,new LocalGameplayRulesTests.QuestCatalog([]),_=>null,new LocalGmPolicy(["local"]),new LocalDungeonSettlementExecutor(store,store,new LocalDungeonCombatExecutor(store,new LocalGameplayRulesTests.QuestCatalog([]),
            new LocalGameplayRulesTests.ProgressionCatalog(),new WisdomExperience(),new LocalRevivalExecutor(store,new LocalDungeonExecutor(store,new WisdomTowns(),unavailable?new UnavailableWisdomDungeon():new WisdomDungeon(definition),
            new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new EntryTemplates(),new WisdomTowns())),store,clientDelegatedCombat:true)),true,new EntryPillarDrops())));
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            // Independent authorized-GM fixture: production authorization remains
            // in its existing GM owner; the native C39 bytes are not a GM grant.
            if(gm&&command is LocalDungeonDeathCommand report&&context.Snapshot.Get<LocalDungeonState>() is {Room:{} room} run
                &&!run.DeadActors.Contains(checked((ushort)report.ActorKey))
                &&room.Monsters.Select((m,i)=>(m,i)).Any(row=>row.m.HellPhase==3&&report.ActorKey==checked((uint)(LocalDungeonNavigation.ActorBase(run)+row.i))))
                command=new LocalGmKillActorCommand(run.RunId,checked((ushort)report.ActorKey));
            if(command is LocalDungeonPickupCommand)return await new LocalDungeonPickupExecutor(store,inner).ExecuteAsync(command,context,token);
            if(command is not FundEntry)return await inner.ExecuteAsync(command,context,token);
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var assets=await store.ReadAssetsAsync(account,token);
            var stone=new LocalItemTemplate(LocalWisdomRules.Ticket,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('C',64));
            var plan=LocalAssetMutations.PlanChange(account,assets,[],[new(stone,36,new(0,0))],new());
            return new("Fixture",Prepared:new EntryFunding(await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,plan,token)));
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
            =>monster.HellPhase==0?[new(1)]:LocalWisdomRules.PhaseRewards(run.Definition!.WisdomReward!,run.Definition.Difficulty,monster.HellPhase);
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
            foreach(ushort op in new ushort[]{9,36,5,27})await LocalEntryTests.ReadExpected(socket,0,op,10);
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
            await LocalEntryTests.ReadExpected(socket,0,9,12);
            Check.Bytes([1,3,(byte)id,(byte)(id>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,12)).Body);
            foreach(ushort op in new ushort[]{13,5,2,2,28,1774,29,36,2,9,120})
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
                Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(notice.Body.AsSpan(2)));
                Check.Equal(8,notice.Body.Length);Check.True(owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.IsEmpty);
                await LocalEntryTests.ReadExpected(socket,0,37,sequence);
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
                Check.Equal(cleared,await Facts());
            }
            await LocalEntryTests.Send(socket,69,[],31);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,69,31)).Body);
            await LocalEntryTests.Send(socket,70,[],32);Check.Equal(17,(await LocalEntryTests.ReadExpected(socket,1,70,32)).Body.Length);
            await LocalEntryTests.Send(socket,72,new byte[]{2,exitOption,1},33);
            Check.Bytes(new byte[]{1,2,exitOption},(await LocalEntryTests.ReadExpected(socket,1,72,33)).Body);
            await LocalEntryTests.Send(socket,72,new byte[]{1,exitOption,1},34);
            if(exitOption==0)await LocalEntryTests.ReadExpected(socket,0,36,34);
            Check.Bytes(new byte[]{1,1,exitOption},(await LocalEntryTests.ReadExpected(socket,1,72,34)).Body);
            await LocalEntryTests.ReadExpected(socket,0,23,34);await LocalEntryTests.ReadExpected(socket,0,24,34);
            Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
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
