using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task ClassicRaidRoutes()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalDungeonCatalog(resources,itemTemplates:new LocalPvfItemTemplates(resources));
        var guide=new LocalOzmaGuide(catalog,new([]));
        await Run(false,false,[]);
        await Run(true,true,[]);
        await Run(false,true,[5350,5351,5352,5353,5354,5358,5356]);
        await Run(false,false,[291100350,291100353,291100361,291100362,291100363,291100364,291100339]);
        await Run(true,true,[291100391,291100393,291100394,291100397]);
        await Run(true,false,[4995,4996,4997,4998,5003]);
        await Run(false,true,[5350,5351,5352,5357,5354,5355,5358,5356],1);
        await Run(true,true,[291100390,291100392,291100394,291100397],1);

        async Task Run(bool prey,bool single,uint[] route,int branch=0)
        {
            var mode=new LocalClassicRaidRun(prey,single);
            var f=await StormFixture($"classic-{prey}-{single}-{branch}-{route.Length}");
            var pool=catalog.ClassicPrize(prey,single)!;
            Check.Equal(prey?9:8,pool.Boxes.Length);
            Check.Equal(10000,pool.Boxes.Sum(b=>b.Weight));
            Check.Equal(prey?(single?10309344u:10308706u):(single?10309086u:10306753u),pool.Boxes[0].Id);
            if(route.Length!=0&&branch==0)
            {
                var now=DateTimeOffset.UtcNow;
                var recipient=f.Account.Selected!;
                var drawId=Guid.NewGuid();
                foreach(var box in pool.Boxes)
                {
                    var forced=pool with {Boxes=[box]};
                    var grants=forced.Draw(drawId,route[^1],recipient.Id,now);
                    Check.Equal(box.Groups.Length,grants.Length);
                    for(int i=0;i<grants.Length;i++)
                        Check.True(box.Groups[i].Any(c=>c.Template.TemplateId==grants[i].Template.TemplateId&&c.Count==grants[i].Count));
                    var draft=new LocalSystemMailDraft("攻坚战","通关奖励","通关奖励",0,grants);
                    var key=$"test-classic:{box.Id}";
                    var delivery=LocalMailboxRules.DeliverClassic(recipient,key,draft,now);
                    Check.True(delivery.Created);
                    var replay=LocalMailboxRules.DeliverClassic(recipient with {Gameplay=recipient.Gameplay with {Mailbox=delivery.Next}},
                        key,draft with {Attachments=forced.Draw(drawId,route[^1],recipient.Id,now)},now);
                    Check.True(!replay.Created&&replay.MailId==delivery.MailId);
                }
            }
            f.Run=LocalDungeonState.Empty;
            var kind=prey?LocalChannelKind.Prey:LocalChannelKind.Fiendwar;
            var channel=new LocalChannelState(kind,true,LocalRaid.Spawn(kind));
            var raid=LocalRaidState.Empty;
            byte ch=prey?(byte)50:(byte)45;
            var create=new LocalRaidCommand(LocalRaidAction.Create,1,ch,Options:new(prey?(byte)3:(byte)2,"攻坚",single?(byte)1:(byte)0,0,0,7),AllocateNumber:()=>8);
            var nav=new LocalDungeonExecutor(f.Store,LocalTownResourceTests.ConnectionRoutes(),catalog,new FoundationExecutor(),f.Store);
            var combat=new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),new FoundationExecutor(),true);
            var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
            var settlement=new LocalDungeonSettlementExecutor(f.Store,f.Store,revival);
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
                Check.True(result.Result==expected,$"CH{ch} {cmd} {result.Result} expected {expected} {result.Reason}");
            }
            Check.Equal("Rejected",(await Team(create)).Status);
            var actor=f.Account.Selected!;
            var qualified=actor with {Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty with
                {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(prey?(ushort)8935:(ushort)8672,1)}}};
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,qualified,f.Assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            Check.Equal("Rejected",(await Team(create)).Status);
            string path=resources.ReadCommerceIndex("stackable").Entries[mode.Ticket];
            var template=LocalPvfGiftItemTemplates.Parse(mode.Ticket,false,resources.ReadText(path,1048576),resources.Probe(path).Sha256);
            var grant=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(template,2,DateTimeOffset.UtcNow)]);
            if(branch>0)
            {
                var previous=LocalClassicRewards.Weekly(mode,DateTimeOffset.UtcNow,1);
                grant=grant with {Receipts=grant.Receipts.Add(previous,new(previous,"{}","{}"))};
            }
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grant,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var created=await Team(create);
            Check.True(created.Status=="Created",$"CH{ch} single={single} {created.Status} {created.Refusal}");
            Check.Equal(branch,raid.Classic!.Branch);
            Check.Equal(2u,(await Team(new(LocalRaidAction.Query,1,ch))).TicketCount);
            Check.Equal("Starting",(await Team(new(LocalRaidAction.Start,1,ch))).Status);
            Check.Equal("AdmissionUnavailable",(await Team(new(LocalRaidAction.Start,1,ch))).Status);
            Check.Equal(1u,LocalItemRules.All(f.Assets).Single().Count);
            if(route.Length==0)
            {
                uint key=raid.Key;
                int seconds=prey?raid.Limit:390;
                raid=raid with {Timer=new(TimeProvider.System.GetTimestamp()-seconds*TimeProvider.System.TimestampFrequency,1,0)};
                Check.Equal("Expired",(await Team(new(LocalRaidAction.Pulse,1,ch,key))).Status);
                Check.Equal("Rejected",(await Team(new(LocalRaidAction.Pulse,1,ch,key))).Status);
                var refund=(await new SqliteStateStore(f.Path).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default))
                    .Selected!.Gameplay.Mailbox.Mails.Single(m=>m.Title=="攻坚门票返还").Attachments.Single().Asset;
                Check.Equal(1u,refund.Count);
                Check.Equal(mode.Ticket,refund.Template.TemplateId);
                Check.Equal(0u,raid.Key);
                return;
            }
            await Dungeon(new LocalDungeonSelectCommand(route[0]),LocalDungeonStatus.Rejected);
            var entry=new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters(),guide:guide);
            async Task Walk(LocalTownChangeCommand change,LocalEntryStatus expected=LocalEntryStatus.RaidAreaChanged)
            {
                var before=channel;
                var moved=(LocalEntryOutcome)Apply(await entry.ExecuteAsync(change,Context(),default));
                Check.Equal(expected,moved.Status);
                if(expected==LocalEntryStatus.RaidAreaChanged)Check.Equal((ushort)change.Area,channel.Position!.Area);
                else Check.True(ReferenceEquals(before,channel));
            }
            var middle=new LocalTownChangeCommand(57,4,214,465,5,57,2);
            if(!prey&&!single)await Walk(middle,LocalEntryStatus.InvalidPhase);
            raid=raid with {Timer=new(TimeProvider.System.GetTimestamp()-16*TimeProvider.System.TimestampFrequency,0,-1)};
            Check.Equal("Opened",(await Team(new(LocalRaidAction.Pulse,1,ch,raid.Key))).Status);
            await Dungeon(new LocalDungeonSelectCommand(route[^1]),LocalDungeonStatus.Rejected);
            if(!prey&&!single)
            {
                // 实机 C36 先写目标再写来源。基地左门通往团外，拒绝后仍可走中路。
                var left=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString("39000000011505AC01053900000002000000000000"));
                Check.True(left is {Town:57,Area:1,PreviousTown:57,PreviousArea:2,X:1301,Y:428});
                await Walk(new(left.Town,left.Area,left.X,left.Y,left.Direction,left.PreviousTown,left.PreviousArea),
                    LocalEntryStatus.InvalidPhase);
                await Walk(middle);
                await Walk(new(57,7,419,601,5,57,4));
                await Dungeon(new LocalDungeonEnterCommand(291100341,true,0){ClassicArrival=channel},LocalDungeonStatus.Rejected);
                await Walk(new(57,11,40,319,5,57,7));
                await Walk(new(57,16,89,355,5,57,11));
                await Dungeon(new LocalDungeonEnterCommand(291100348,true,0){ClassicArrival=channel},LocalDungeonStatus.Rejected);
                Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
            }
            var mails=new HashSet<long>();
            foreach(uint id in route)
            {
                Check.True(raid.Available(0).Contains(id),$"CH{ch} closed {id}, open {string.Join(',',raid.Available(0))}");
                var enter=new LocalDungeonEnterCommand(id,true,0){Difficulty=0};
                if(id==291100350)enter=enter with {ClassicArrival=channel};
                else await Dungeon(new LocalDungeonSelectCommand(id),LocalDungeonStatus.SelectorOpened);
                await Dungeon(enter with {Difficulty=4},LocalDungeonStatus.Rejected);
                if(single)await Dungeon(enter with {PartySize=2},LocalDungeonStatus.Rejected);
                await Dungeon(enter,LocalDungeonStatus.EntryStarted);
                var d=f.Run.Definition!;
                Check.True(f.Run.Gate==mode.Gate&&d.Id==id);
                foreach(var room in PathToBoss(d))
                {
                    if(room!=d.Start)await Dungeon(new LocalDungeonMoveCommand(room.X,room.Y),LocalDungeonStatus.RoomStarted);
                    await Dungeon(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
                    ushort first=LocalDungeonNavigation.ActorBase(f.Run);
                    if(id is 291100364 or 291100339&&d.IsBossRoom(room))
                    {
                        uint initial=id==291100364?5u:7u;
                        Check.True(f.Run.FiendPlanet is {Hp:100} state&&state.Mode==initial);
                        async Task Report(uint operation,uint value,bool accepted)
                        {
                            var result=(LocalFiendPlanetOutcome)Apply(await combat.ExecuteAsync(
                                new LocalFiendPlanetCommand(operation,value),Context(),default));
                            Check.Equal(accepted,result.Next!=null);
                        }
                        int boss=room.Monsters.IndexOf(room.Monsters.First(m=>m is {Type:3,Dummy:false,BlocksRoom:true}));
                        var premature=Death(checked((ushort)(first+boss)),f.Account.Selected!.Id);
                        Check.True(Apply(await combat.ExecuteAsync(premature,Context(),default))
                            is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Rejected});
                        await Report(2,0,false);
                        await Report(1,initial+1,false);
                        await Report(1,initial,true);
                        await Report(1,initial,false);
                        await Report(1,initial+1,true);
                        await Report(0,0,false);
                        await Report(2,40,true);
                        Check.True(f.Run.FiendPlanet is {Hp:40} again&&again.Mode==initial);
                        Check.Equal(40u,LocalFiendPlanet.Start(id,raid.Classic).Hp);
                        Check.Equal(100u,LocalFiendPlanet.Start(id,new(false,false)).Hp);
                        await Report(1,initial,true);
                        await Report(1,initial+1,true);
                        await Report(2,0,true);
                        await Report(2,0,false);
                        Check.True(f.Run.FiendPlanet is {Defeated:true}&&!f.Run.DungeonCleared);
                    }
                    for(int i=0;i<room.Monsters.Length;i++)
                    {
                        var m=room.Monsters[i];
                        if(!m.BlocksRoom)continue;
                        var death=Death(checked((ushort)(first+i)),f.Account.Selected!.Id);
                        var kill=(LocalDungeonCombatOutcome)Apply(await combat.ExecuteAsync(death,Context(),default));
                        Check.True(kill.Result==LocalDungeonCombatStatus.Accepted,$"{id} map {room.MapId} monster {m.Code} {kill.Reason}");
                        Check.True(kill.ExperienceAward==0&&kill.Drops.IsEmpty);
                        if(kill.OzmaMailId!=0)Check.True(mails.Add(kill.OzmaMailId));
                    }
                }
                Check.True(f.Run.DungeonCleared&&raid.Classic!.Cleared.Contains(id),$"No clear for {id}");
                Check.Equal(raid.LastRun,f.Run.RunId);
                Check.True(f.Assets.Receipts.ContainsKey(LocalRaid.ClearKey(f.Run)));
                var result=(LocalDungeonSettlementOutcome)Apply(await settlement.ExecuteAsync(
                    new LocalDungeonPlayResultCommand(0,new byte[42].ToImmutableArray()),Context(),default));
                Check.True(result.Result==LocalDungeonSettlementStatus.NoResult,$"C46 {id} {result.Result} {result.Reason}");
                Check.True(Apply(await revival.ExecuteAsync(new LocalDungeonReturnCommand {OzmaRun=f.Run.RunId},Context(),default))
                    is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned});
                if(prey)Check.True(channel.Position is {Town:59} p&&(raid.Finished?p.Area==2:p is {Area:3,X:1164,Y:176}));
                Check.True(Apply(await revival.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),Context(),default))
                    is LocalTownRecoveryOutcome {Restored:true});
                await Dungeon(new LocalDungeonSelectCommand(id),LocalDungeonStatus.Rejected);
            }
            Check.True(raid.Finished&&!raid.Available(0).Any());
            var cold=new SqliteStateStore(f.Path);
            var durable=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            var bag=await cold.ReadAssetsAsync(durable,default);
            Check.Equal(1,mails.Count);
            var items=durable.Selected!.Gameplay.Mailbox.Mails.Single(m=>mails.Contains(m.MailId)).Attachments;
            var expected=pool.Draw(raid.LastRun,route[^1],durable.Selected.Id,DateTimeOffset.UtcNow);
            uint songs=prey?(single?120u:200u):(single?90u:150u);
            Check.Equal(songs,items.Single(i=>i.Asset.Template.TemplateId==LocalNormalFiend.Song).Asset.Count);
            Check.Equal(expected.Length+1,items.Length);
            for(int i=0;i<expected.Length;i++)
            {
                Check.Equal(expected[i].Template.TemplateId,items[i].Asset.Template.TemplateId);
                Check.Equal(expected[i].Count,items[i].Asset.Count);
                Check.Equal(expected[i].Attributes.QualitySeed,items[i].Asset.Attributes.QualitySeed);
            }
            Check.Equal(1u,LocalItemRules.All(bag).Single().Count);
            Check.Equal(route.Length,bag.Receipts.Keys.Count(k=>k.StartsWith("classic-raid:clear:v1:",StringComparison.Ordinal)));
            Check.True(bag.Receipts.ContainsKey(LocalClassicRewards.Weekly(mode,DateTimeOffset.UtcNow,1+branch)));
            Check.True(bag.Receipts.ContainsKey(LocalClassicRewards.Daily(mode,DateTimeOffset.UtcNow)));
            Check.Equal("Left",(await Team(new(LocalRaidAction.Leave,1,ch,f.Account.Selected!.Id))).Status);
            Check.Equal("Rejected",(await Team(create)).Status);
            Console.WriteLine($"CH{ch} single={single} branch={branch} songs={songs} cleared={string.Join(',',route)} reward={string.Join(',',expected.Select(x=>$"{x.Template.TemplateId}x{x.Count}"))}");
        }
    }
}
