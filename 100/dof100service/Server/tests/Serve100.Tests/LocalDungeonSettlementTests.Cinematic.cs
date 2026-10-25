using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    public static IEnumerable<(string,Func<Task>)> CinematicFullCases()
    {
        yield return("Dungeon cinematic actual PVF all prepared graphs bind unique movie destroys and quest3171 real TCP reaches settlement",()=>CinematicTcp(true));
        yield return("First-awakening actual PVF movie5108 destruction rollback replay and eight actors unlock room57791",AwakeningEntryCinematic);
    }
    private static async Task AwakeningEntryCinematic()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var quest=quests.Get(3370)!;const byte grow=3;
        var character=TownRouteCatalogTests.Character(100,quest.Required.SelectMany(g=>g).ToArray()) with {Job=0};
        character=character with {Gameplay=character.Gameplay with {Initialized=true,
            Progression=character.Gameplay.Progression with {GrowType=grow},
            Quests=character.Gameplay.Quests with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(quest.Id,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        var definition=new LocalDungeonCatalog(resources,quests).GetForCharacter(7,7123,character,quest.Id,[quest.Id])
            ??throw new InvalidDataException("Berserker quest3370 maze was not selected");
        var room=definition.Rooms.Single(r=>r.MapId==57791);
        Check.Equal(8,room.Monsters.Length);Check.Equal(1,room.CinematicDestroys.Length);
        Check.True(room.CinematicDestroys.Select(r=>r.Index).SequenceEqual(new byte[]{2}));
        Check.True(room.CinematicDestroys.All(r=>r.Movie==5108&&r.TriggerIndex is null&&r.Hash.Length==64));
        var fixtureQuests=new LocalGameplayRulesTests.QuestCatalog(new[]{quest}.Concat(quest.Required.SelectMany(g=>g).Distinct().Select(id=>quests.Get(id)!)).ToArray());
        var f=await Seed("awakening-movie5108",room,quests:fixtureQuests);
        var selected=f.Account.Selected! with {Level=character.Level,Job=character.Job,
            Gameplay=f.Account.Selected!.Gameplay with {Progression=f.Account.Selected.Gameplay.Progression with {GrowType=grow},Quests=character.Gameplay.Quests}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=f.Run with {Definition=definition,Room=room,Gate=7,RewardLevel=100,
            InitializedRooms=ImmutableHashSet.Create((room.X,room.Y)),Visited=ImmutableHashSet.Create((room.X,room.Y))};
        // Reproduce the observed ordering: script removes index2, then seven deaths arrive.
        var report=CinematicReport(f,2);
        Sql(f.Path,"CREATE TRIGGER awakening_movie_fail BEFORE UPDATE ON local_entry_characters WHEN NEW.receipts_json LIKE '%TrustedLocalClientCinematicDestroy/v1%' BEGIN SELECT RAISE(ABORT,'awakening movie rollback'); END");
        CombatRejected(await Combat(f,report),"Failed cinematic write cannot remove the blocker");
        Check.True(f.Run.DeadActors.IsEmpty);
        Sql(f.Path,"DROP TRIGGER awakening_movie_fail");
        var result=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!;
        Check.True(result.Result==LocalDungeonCombatStatus.Accepted,result.Reason??result.Status);Check.Equal(0U,result.ExperienceAward);Check.True(result.Drops.IsEmpty);
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);
        CombatRejected(await Combat(f,report with {CompleteBody=report.CompleteBody.SetItem(73,1)}),"Changed cinematic replay");
        ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        foreach(int index in new[]{0,1,3,4,5,6,7})
        {
            Check.True(!f.Run.ClearedRooms.Contains((room.X,room.Y)));
            var death=index<2?Death((uint)(first+index),ushort.MaxValue):Death((uint)(first+index),f.Account.Selected!.Id);
            var committed=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,death)).Outcome!;
            Check.True(committed.Result==LocalDungeonCombatStatus.Accepted,committed.Reason??committed.Status);
        }
        Check.True(f.Run.ClearedRooms.Contains((room.X,room.Y)));Check.True(!f.Run.DungeonCleared);
        var cold=await new SqliteStateStore(f.Path).ReadAssetsAsync(f.Account,default);
        Check.Equal(8,cold.Receipts.Count);
        Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,room,(ushort)(first+2)).ScriptedRemoval);
    }
    private static LocalDungeonDeathCommand CinematicReport(Fixture f,int index)
    {
        var report=Death(checked((ushort)(LocalDungeonNavigation.ActorBase(f.Run)+index)),ushort.MaxValue);
        var body=report.CompleteBody.ToArray();body[68]=7;return report with {CompleteBody=body.ToImmutableArray()};
    }
    private static async Task<Fixture> CinematicFixture(bool actual=false,Guid? owner=null)
    {
        LocalDungeonDefinition? definition=null;ILocalQuestCatalog quests;LocalDungeonRoom room;
        if(actual)
        {
            using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
            var prepared=new LocalQuestCatalog(resources);prepared.Prepare();
            var definitions=new LocalDungeonCatalog(resources,prepared).PreparedDefinitions();Check.True(definitions.Length>900);
            foreach(var d in definitions)foreach(var r in d.Rooms)
            {
                Check.Equal(r.CinematicDestroys.Length,r.CinematicDestroys.Select(rule=>rule.Index).Distinct().Count());
                foreach(var rule in r.CinematicDestroys)
                {
                    Check.True(rule.Index<r.Monsters.Length);Check.True(r.Monsters[rule.Index].AiScriptIndex is null);
                    Check.Equal(64,rule.Hash.Length);Check.True(rule.Movie>0);
                    if(rule.TriggerIndex is {} trigger){Check.True(trigger!=rule.Index);Check.True(r.Monsters[trigger] is {Type:3,Dummy:false});}
                }
            }
            definition=definitions.Single(d=>d.Id==13&&d.MazeIndex==3);room=definition.Rooms.Single(r=>r.MapId==57926);
            Check.Equal(3,room.CinematicDestroys.Length);
            Check.True(room.CinematicDestroys.Any(r=>r.Index==0&&r.Movie==105&&r.TriggerIndex is null));
            Check.True(room.CinematicDestroys.Any(r=>r.Index==1&&r.Movie==106&&r.TriggerIndex==2));
            Check.True(room.CinematicDestroys.Any(r=>r.Index==7&&r.Movie==106&&r.TriggerIndex==2));
            quests=new LocalGameplayRulesTests.QuestCatalog(prepared.Get(3170)!,prepared.Get(3171)!);
        }
        else
        {
            var quest=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map",StringComparison.Ordinal)
                .Replace("100\n[/int data]","901\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n3 -1\n[/dungeon info]\n");
            quests=new LocalGameplayRulesTests.QuestCatalog(quest);
            room=new(0,0,901,[new(11,1,0),new(12,1,3),new(13,1,3),new(14,1,3){Dummy=true}])
                {CinematicDestroys=[new(0,105,null,new('F',64)),new(2,106,1,new('F',64)),new(3,106,1,new('F',64))]};
        }
        var f=await Seed("cinematic-"+actual,room,quests:quests,owner:owner);
        if(actual)
        {
            var character=f.Account.Selected! with {Level=22,Gameplay=f.Account.Selected!.Gameplay with {Quests=f.Account.Selected.Gameplay.Quests with
                {Active=f.Account.Selected.Gameplay.Quests.Active.Remove(3170),Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3170,1)}}};
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            f.Run=f.Run with {Definition=definition!,Gate=185,Room=room,RewardLevel=22};
        }
        else f.Run=f.Run with {Definition=f.Run.Definition! with {QuestConnections=ImmutableHashSet.Create((ushort)100)}};
        return f;
    }
    private static async Task CinematicStorage()
    {
        var f=await CinematicFixture();var untouched=f.Account;var assets=f.Assets;
        var request=CinematicReport(f,2);
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,request)).Outcome!).Result);
        Check.Equal(untouched,f.Account);Check.Equal(assets,f.Assets);Check.True(f.Run.DeadActors.IsEmpty);
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)(await Combat(f,request)).Outcome!).Result);
        var changed=request.CompleteBody.ToArray();changed[^1]=1;
        CombatRejected(await Combat(f,request with {CompleteBody=changed.ToImmutableArray()}),"Changed pending cinematic input");
        f.Apply(await Combat(f,CinematicReport(f,0)));Check.Equal(0UL,f.Account.Selected!.Gameplay.Progression.Experience);
        await Kill(f,403);var progress=f.Account.Selected!.Gameplay.Progression;
        Sql(f.Path,"CREATE TRIGGER cinematic_rollback BEFORE UPDATE ON local_entry_characters WHEN NEW.receipts_json LIKE '%TrustedLocalClientCinematicDestroy/v1%' BEGIN SELECT RAISE(ABORT,'cinematic rollback'); END");
        CombatRejected(await Combat(f,request),"Cinematic transaction must roll back");Check.True(!f.Run.DeadActors.Contains(404));
        Sql(f.Path,"DROP TRIGGER cinematic_rollback");
        f.Apply(await Combat(f,request));f.Apply(await Combat(f,CinematicReport(f,3)));
        Check.True(f.Run.DungeonCleared);Check.True(f.Run.PendingBossCleanup.IsEmpty);Check.Equal(progress,f.Account.Selected!.Gameplay.Progression);
        Check.True(f.Run.GroundDrops.IsEmpty);Check.Equal(0L,f.Assets.Gold);Check.Equal(4,f.Assets.Receipts.Count);
        Check.Equal(4U,LocalDungeonSettlementRules.RewardWeight(f.Account,f.Assets,f.Run));
        foreach(ushort actor in new ushort[]{402,404,405})
        {var result=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,actor);Check.Equal(0U,result.ExperienceAward);Check.True(result.Drops.IsEmpty);}
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)(await Combat(f,request)).Outcome!).Result);
        var cold=new SqliteStateStore(f.Path);var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalAssetsRules.SameAccountFacts(f.Account,account));Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(account,default)));
        var invalid=await CinematicFixture();var report=CinematicReport(invalid,2);var before=invalid.Context;
        var absent=invalid.Account.Selected! with {Gameplay=invalid.Account.Selected!.Gameplay with {Quests=LocalQuestState.Empty}};
        invalid.Account=invalid.Account with {Selected=absent,Characters=[absent]};CombatRejected(await Combat(invalid,report),"Accepted quest is required");
        invalid.Account=before.Snapshot.Get<LocalAccountSnapshot>()!;
        foreach(var run in new[]{invalid.Run with {Phase=LocalDungeonPhase.Loading},invalid.Run with {Epoch=invalid.Run.Epoch+1}})
        {invalid.Run=run;CombatRejected(await Combat(invalid,report),"Current loaded run is required");invalid.Run=before.Snapshot.Get<LocalDungeonState>()!;}
        var wrong=report.CompleteBody.ToArray();wrong[68]=0;CombatRejected(await Combat(invalid,report with {CompleteBody=wrong.ToImmutableArray()}),"Wrong cinematic reason cannot remove a live boss");
    }
    private static async Task CinematicTcp(bool actual)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var bootstrap=new SyntheticBootstrapExecutor();
        await using var owner=new GameSession(8,bootstrap);var f=await CinematicFixture(actual,owner.Id);
        ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        var room=f.Run.Room!;var start=room.CinematicDestroys.Single(r=>r.TriggerIndex is null);int boss=room.CinematicDestroys.First(r=>r.TriggerIndex is not null).TriggerIndex!.Value;
        foreach(var (monster,index) in room.Monsters.Select((m,i)=>(m,i)))
            if(index!=boss&&!room.CinematicDestroys.Any(r=>r.Index==index))await Kill(f,checked((ushort)(first+index)));
        f.Apply(await Combat(f,CinematicReport(f,start.Index)));
        var sink=new MemorySink();TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests)),f.Quests);
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),true)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);ushort sequence=1;
            foreach(var rule in room.CinematicDestroys.Where(r=>r.TriggerIndex is not null))await LocalEntryTests.Send(client,39,CinematicReport(f,rule.Index).CompleteBody.ToArray(),sequence++);
            ushort target=checked((ushort)(first+boss));await LocalEntryTests.Send(client,117,Confirmation(target,f.Account.Selected!.Id).CompleteBody.ToArray(),sequence);
            await LocalEntryTests.ReadExpected(client,0,115,sequence++);
            await LocalEntryTests.Send(client,120,[],sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence++)).Body);
            await LocalEntryTests.Send(client,39,Death(target,f.Account.Selected.Id).CompleteBody.ToArray(),sequence);
            int deaths=0;bool entered=false;
            for(int count=0;count<35&&!entered;count++)
            {var packet=await LocalEntryTests.Read(client);Check.Equal((byte)0,packet.Class);if(packet.Opcode==38)deaths++;if(packet.Opcode==31)entered=true;}
            Check.True(entered);Check.Equal(3,deaths);Check.True(owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.PendingBossCleanup.IsEmpty);
            await LocalEntryTests.Send(client,120,[],++sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence)).Body);
            Check.True(owner.Snapshot.Active);Check.Equal(1,server.ActiveConnections);
        }
        catch(Exception error)
        {throw new InvalidDataException(string.Join('\n',sink.Traces.Where(t=>t.Outcome.Contains("Reject",StringComparison.Ordinal)||t.Exception is not null)
            .Select(t=>$"{t.Opcode} {t.Outcome} {t.Detail} {t.Exception}")),error);}
        finally{client.Dispose();await server.DisposeAsync();}
    }
}
