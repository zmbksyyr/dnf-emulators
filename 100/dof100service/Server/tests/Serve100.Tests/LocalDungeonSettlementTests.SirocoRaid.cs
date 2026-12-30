using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    public static IEnumerable<(string,Func<Task>)> SirocoRaidCases()
    {
        yield return ("Classic raids waves, recovery and Prey flight allocation",ClassicRaidFieldTests.Run);
        yield return ("Classic raid both modes complete routes and commit one reward per run",ClassicRaidRoutes);
        yield return ("prey-intercept-pvf",()=>ClassicRaidRoutes(true));
        yield return ("Siroco hard raid follows its own floors, ticket, weekly limit, rewards and auction pool",()=>SirocoRaid(true));
        yield return ("Siroco raid PVF ordinary and guide two phases, tickets, controller ordering and SQLite reward receipts",()=>SirocoRaid(false));
    }

    private static async Task SirocoRaid(bool hardOnly)
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalDungeonCatalog(resources,itemTemplates:new LocalPvfItemTemplates(resources));
        var guide=new LocalOzmaGuide(catalog,new([]));
        int count=0;
        for(uint id=100000231;id<=100000416;id++)
        {
            if(!LocalSirocoRun.IsMap(id)||LocalSirocoRun.IsHard(id)!=hardOnly)continue;
            count++;
            var d=catalog.SirocoDungeon(id)??throw new InvalidDataException($"Missing Siroco {id}");
            Check.True(d is {Difficulty:2,PartyLimit:1,EntryFatigueCost:0,RoomFatigueCost:0,DisableExperience:true,
                DisableDrops:true,DisableClearReward:true,UsesOrdinaryRewards:false});
            Check.Equal(LocalSirocoRun.RewardMap(id),d.SirocoRewards?.Dungeon==id);
            Check.True(catalog.OzmaGuideDungeon(id)==null&&catalog.OzmaNormalDungeon(id)==null);
            Check.Equal(LocalSirocoDamage.Symbol(id)!=0,d.Rooms.Single(r=>r.X==d.BossX&&r.Y==d.BossY).Monsters.Any(m=>LocalSirocoDamage.Controller(id,m)));
            int variants=id switch {100000236 or 100000348 or 100000392=>16,100000272 or 100000370 or 100000414=>7,
                >=100000261 and <=100000264 or >=100000359 and <=100000362 or >=100000403 and <=100000406=>6,_=>1};
            for(uint seed=0;seed<variants;seed++)
            {
                var map=catalog.SirocoDungeon(id,seed)!;
                var path=PathToBoss(map);
                Check.True(path.Count>1&&path[^1].Monsters.Any(m=>m is {Type:3,Dummy:false,BlocksRoom:true}));
                if(variants>1)Check.Equal(1,path[^1].Monsters.Count(m=>m.NativeSpawnIndex==10000));
            }
        }
        Check.Equal(hardOnly?31:60,count);
        var reset=new DateTimeOffset(2026,12,19,6,0,0,TimeSpan.FromHours(8));
        Check.True(LocalSirocoRun.WeeklyKey(reset,1)!=LocalSirocoRun.WeeklyKey(reset.AddSeconds(-1),1));
        if(hardOnly)
        {
            Check.True(catalog.SirocoDungeon(100000549)==null);
            var low=catalog.DrawSirocoAuction(_=>0);
            var high=catalog.DrawSirocoAuction(total=>total-1);
            Check.True(low.Length==1&&low[0].Template.TemplateId==490023443&&low[0].Opening>=100);
            Check.True(high.Length==2&&high.All(lot=>lot.Template.TemplateId==490023032));
            var trophy=catalog.Trophies.Pools[LocalSirocoRun.HardTicket];
            Check.Equal(10001,trophy.Choices.Sum(c=>c.Weight));
            Check.True(trophy.Choices.Where(c=>c.Sku>0).All(c=>catalog.Trophies.Offers.ContainsKey((uint)c.Sku)));
            await Run(false,[100000343,100000346,100000345,100000344,100000350,100000354,100000353,100000357,100000358,100000374,
                100000359,100000362,100000361,100000360,100000365,100000366,100000370,100000372,100000367],true);
            return;
        }
        await Run(false,[100000234,100000233,100000231,100000232,100000238,100000239,100000240,100000246,100000245,
            100000261,100000262,100000264,100000263,100000267,100000268,100000272,100000274,100000269]);
        await Run(true,[100000387,100000394,100000397,100000401,100000403,100000409,100000414,100000416,100000411]);

        async Task Run(bool single,uint[] route,bool hard=false)
        {
            var f=await StormFixture("raid"+single+hard);
            f.Run=LocalDungeonState.Empty;
            var channel=new LocalChannelState(LocalChannelKind.Siroco,true,LocalRaid.Spawn(LocalChannelKind.Siroco));
            var raid=LocalRaidState.Empty;
            byte ch=single?(byte)68:(byte)67;
            uint ticket=new LocalSirocoRun(single,hard).Ticket;
            var create=new LocalRaidCommand(LocalRaidAction.Create,0,ch,Options:new(6,"Solo",single?(byte)1:(byte)0,hard?(byte)1:(byte)0,0,7),AllocateNumber:()=>8);
            var nav=new LocalDungeonExecutor(f.Store,LocalTownResourceTests.ConnectionRoutes(),catalog,new FoundationExecutor(),f.Store);
            var combat=new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),new FoundationExecutor(),true);
            var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
            CommandContext Context()
            {
                var ctx=f.Context;
                return ctx with {Snapshot=ctx.Snapshot with {Modules=ctx.Snapshot.Modules!.SetItem(typeof(LocalChannelState),channel)
                    .SetItem(typeof(LocalRaidState),raid)}};
            }
            IModuleOutcome Apply(CommandEffect effect)
            {
                var outcome=f.Apply(effect).Outcome!;
                foreach(var change in outcome.StateChanges)
                    if(change is LocalRaidState team)raid=team;
                    else if(change is LocalChannelState lobby)channel=lobby;
                return outcome;
            }
            async Task<LocalRaidOutcome> Team(LocalRaidCommand cmd)=>
                (LocalRaidOutcome)Apply(await LocalRaid.ExecuteAsync(f.Store,cmd,Context(),default,guide));
            async Task Dungeon(SessionCommand cmd,LocalDungeonStatus expected)
            {
                var result=(LocalDungeonOutcome)Apply(await nav.ExecuteAsync(cmd,Context(),default));
                Check.True(result.Result==expected,$"{cmd} {result.Result} expected {expected} {result.Reason}");
            }
            async Task<IModuleOutcome> Fight(SessionCommand cmd)=>Apply(await combat.ExecuteAsync(cmd,Context(),default));
            Check.Equal("Rejected",(await Team(create)).Status);
            string path=resources.ReadCommerceIndex("stackable").Entries[ticket];
            var template=LocalPvfGiftItemTemplates.Parse(ticket,false,resources.ReadText(path,1048576),resources.Probe(path).Sha256);
            var grant=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(template,2,DateTimeOffset.UtcNow)]);
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grant,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            Check.Equal("Created",(await Team(create)).Status);
            Check.Equal(2u,(await Team(new(LocalRaidAction.Query,0,ch))).TicketCount);
            Check.Equal("Starting",(await Team(new(LocalRaidAction.Start,0,ch))).Status);
            Check.Equal(single,raid.Siroco!.SoloGateRanks.IsEmpty);
            Check.Equal("AdmissionUnavailable",(await Team(new(LocalRaidAction.Start,0,ch))).Status);
            Check.Equal(1u,LocalItemRules.All(f.Assets).Single().Count);
            await Dungeon(new LocalDungeonSelectCommand(route[0]),LocalDungeonStatus.Rejected);
            raid=raid with {Timer=new(TimeProvider.System.GetTimestamp()-4*TimeProvider.System.TimestampFrequency,0,-1)};
            Check.Equal("Opened",(await Team(new(LocalRaidAction.Pulse,0,ch,raid.Key))).Status);
            await Dungeon(new LocalDungeonSelectCommand(single?100000231u:100000387u),LocalDungeonStatus.Rejected);
            await Dungeon(new LocalDungeonSelectCommand(route[^1]),LocalDungeonStatus.Rejected);
            var mails=new HashSet<long>();
            var progress=new HashSet<uint>();
            foreach(uint id in route)
            {
                Check.True(raid.Available(0).Contains(id),$"Closed {id}");
                await Dungeon(new LocalDungeonSelectCommand(id),LocalDungeonStatus.SelectorOpened);
                var enter=new LocalDungeonEnterCommand(id,true,0){Difficulty=2};
                await Dungeon(enter with {Difficulty=4},LocalDungeonStatus.Rejected);
                await Dungeon(enter with {PartySize=2},LocalDungeonStatus.Rejected);
                await Dungeon(enter,LocalDungeonStatus.EntryStarted);
                var d=f.Run.Definition!;
                Check.True(f.Run.Gate==190&&d.Id==id);
                Check.True(await Fight(new LocalSirocoDamageCommand(227,10000)) is LocalSirocoDamageOutcome {Next:null});
                foreach(var room in PathToBoss(d))
                {
                    if(room!=d.Start)await Dungeon(new LocalDungeonMoveCommand(room.X,room.Y),LocalDungeonStatus.RoomStarted);
                    await Dungeon(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
                    if(id is >=100000231 and <=100000234 or 100000387)
                    {
                        uint symbol=single?203u:203u+(id-100000231);
                        var report=new LocalSirocoDamageCommand(symbol,1);
                        Check.True(await Fight(report with {Symbol=symbol==203?204u:203u}) is LocalSirocoDamageOutcome {Status:"Rejected"});
                        bool boss=room.X==d.BossX&&room.Y==d.BossY;
                        if(boss&&!single)
                        {
                            int index=Array.FindIndex(room.Monsters.ToArray(),m=>m is {Type:3,Dummy:false,BlocksRoom:true});
                            var premature=Death(checked((ushort)(LocalDungeonNavigation.ActorBase(f.Run)+index)),f.Account.Selected!.Id);
                            Check.True(await Fight(premature) is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Rejected});
                            var visit=f.Run;
                            f.Run=visit with {SirocoGuardianRun=Guid.NewGuid()};
                            Check.True(await Fight(premature) is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Rejected});
                            f.Run=visit with {SirocoGuardianRun=visit.RunId,StartedAtTimestamp=TimeProvider.System.GetTimestamp()-300*TimeProvider.System.TimestampFrequency};
                            Check.True(await Fight(report) is LocalSirocoDamageOutcome {Status:"Rejected"});
                            Check.True(await Fight(premature) is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Rejected});
                            var live=raid;
                            raid=raid with {Timer=raid.Timer! with {Origin=f.Run.StartedAtTimestamp}};
                            Check.Equal("ReturnExpired",(await Team(new(LocalRaidAction.Pulse,0,ch,raid.Key))).Status);
                            raid=live;
                            f.Run=visit;
                        }
                        Check.Equal(boss?"Guardian":"Rejected",((LocalSirocoDamageOutcome)await Fight(report)).Status);
                        if(boss)Check.True(await Fight(report) is LocalSirocoDamageOutcome {Status:"Guardian"});
                        if(boss)Check.Equal(!single,f.Run.SirocoGuardianRun==f.Run.RunId);
                        Check.True(!f.Run.DungeonCleared&&!raid.Siroco!.Cleared.Contains(id));
                    }
                    ushort first=LocalDungeonNavigation.ActorBase(f.Run);
                    for(int i=0;i<room.Monsters.Length;i++)
                    {
                        var m=room.Monsters[i];
                        if(!m.BlocksRoom)continue;
                        ushort actor=checked((ushort)(first+i));
                        SessionCommand death=Death(actor,f.Account.Selected!.Id);
                        if(LocalSirocoDamage.Controller(id,m))
                        {
                            death=Death(actor,single?ushort.MaxValue:actor);
                            if(single)Check.True(await Fight(death) is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Deferred});
                            Check.True(await Fight(new LocalSirocoDamageCommand(229,10000)) is LocalSirocoDamageOutcome {Next:null});
                            Check.True(await Fight(new LocalSirocoDamageCommand(227,9000)) is LocalSirocoDamageOutcome {Next:not null});
                            Check.True(await Fight(new LocalSirocoDamageCommand(227,8999)) is LocalSirocoDamageOutcome {Next.SirocoDamage:9000});
                            Check.True(await Fight(new LocalSirocoDamageCommand(227,10000)) is LocalSirocoDamageOutcome {Next:not null});
                            Check.True(!f.Run.DungeonCleared);
                            if(single)death=new LocalSirocoDrainCommand(f.Run.RunId);
                        }
                        if(id==route[^1]&&m.Type==3)
                        {
                            Sql(f.Path,"CREATE TRIGGER rollback_raid BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'rollback'); END");
                            Check.True(await Fight(death) is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Rejected});
                            Check.True(!raid.Finished&&!f.Run.DungeonCleared&&!f.Assets.Receipts.ContainsKey(LocalSirocoRun.Key(f.Run.RunId)));
                            Sql(f.Path,"DROP TRIGGER rollback_raid");
                        }
                        var kill=(LocalDungeonCombatOutcome)await Fight(death);
                        Check.True(kill.Result==LocalDungeonCombatStatus.Accepted,$"{id} map {room.MapId} actor {actor} {kill.Reason}");
                        Check.True(kill.ExperienceAward==0&&kill.Drops.IsEmpty);
                        if(kill.OzmaMailId!=0)Check.True(mails.Add(kill.OzmaMailId));
                        if(kill.DungeonClearCommitted)
                            Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,actor).DungeonCleared);
                    }
                }
                Check.True(progress.Add(id)&&f.Run.DungeonCleared&&raid.Siroco!.Cleared.SetEquals(progress),$"No clear for {id}");
                if(id is >=100000231 and <=100000234)
                {
                    Check.Equal(progress.Count,raid.Siroco!.SoloGateRanks[(int)(id-100000231)]);
                    Check.True(await Fight(new LocalSirocoDamageCommand(203u+(id-100000231),1)) is LocalSirocoDamageOutcome {Status:"Rejected"});
                }
                Check.Equal(raid.LastRun,f.Run.RunId);
                Check.True(f.Assets.Receipts.ContainsKey(LocalSirocoRun.Key(f.Run.RunId)));
                Check.Equal(raid.Finished,f.Assets.Receipts.ContainsKey(LocalSirocoRun.DailyKey(DateTimeOffset.UtcNow)));
                Check.Equal(raid.Finished?2:(int)raid.Siroco!.Phase,mails.Count);
                Check.Equal((ushort)156,f.Account.Selected!.Gameplay.Progression.Fatigue);
                var back=new LocalDungeonReturnCommand {OzmaRun=f.Run.RunId};
                Check.True(Apply(await revival.ExecuteAsync(back,Context(),default)) is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned});
                Check.True(Apply(await revival.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),Context(),default)) is LocalTownRecoveryOutcome {Restored:true});
                await Dungeon(new LocalDungeonSelectCommand(id),LocalDungeonStatus.Rejected);
            }
            Check.True(raid.Finished&&raid.Available(0).Count()==0);
            var cold=new SqliteStateStore(f.Path);
            var durable=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            var bag=await cold.ReadAssetsAsync(durable,default);
            Check.Equal(2,mails.Count);
            Check.Equal(route.Length,bag.Receipts.Keys.Count(k=>k.StartsWith("siroco:clear:v1:",StringComparison.Ordinal)));
            Check.True(bag.Receipts.ContainsKey(LocalSirocoRun.WeeklyKey(DateTimeOffset.UtcNow,1)));
            Check.True(bag.Receipts.ContainsKey(LocalSirocoRun.DailyKey(DateTimeOffset.UtcNow)));
            Check.Equal("Left",(await Team(new(LocalRaidAction.Leave,0,ch,f.Account.Selected!.Id))).Status);
            Check.Equal("Rejected",(await Team(create)).Status);
            Check.Equal(hard,bag.Receipts.ContainsKey(LocalSirocoRun.HardWeeklyKey(DateTimeOffset.UtcNow)));
            if(hard)
            {
                // 次日困难仍不能进，普通还剩一次。
                var tomorrow=DateTimeOffset.UtcNow;
                var next=bag with {Receipts=bag.Receipts.Remove(LocalSirocoRun.DailyKey(tomorrow))};
                Check.True(!new LocalSirocoRun(false,true).CanClear(next,tomorrow)&&new LocalSirocoRun(false).CanClear(next,tomorrow));
            }
        }

    }

    private static List<LocalDungeonRoom> PathToBoss(LocalDungeonDefinition d)
    {
        var queue=new Queue<List<LocalDungeonRoom>>();
        var seen=new HashSet<(byte,byte)>{(d.Start.X,d.Start.Y)};
        queue.Enqueue([d.Start]);
        while(queue.TryDequeue(out var path))
        {
            var room=path[^1];
            if(room.X==d.BossX&&room.Y==d.BossY)return path;
            foreach(var r in d.Rooms)
            {
                var (exit,entry)=(r.X-room.X,r.Y-room.Y) switch{(1,0)=>(1,4),(-1,0)=>(4,1),(0,-1)=>(2,8),(0,1)=>(8,2),_=>(0,0)};
                if((room.Gates&exit)!=0&&(r.Gates&entry)!=0&&seen.Add((r.X,r.Y)))queue.Enqueue([..path,r]);
            }
        }
        throw new InvalidDataException($"No path to boss {d.Id}");
    }
}
