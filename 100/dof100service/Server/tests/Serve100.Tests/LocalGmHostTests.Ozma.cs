using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task ActualOzmaGuide()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var templates=new LocalPvfItemTemplates(resources);
        var catalog=new LocalDungeonCatalog(resources,itemTemplates:templates);
        var dungeon=catalog.OzmaGuideEntrance??throw new InvalidDataException("Missing Ozma guide entrance");
        Check.True(dungeon is {Id:400001551,MinimumLevel:100,Difficulty:0,BossX:4,BossY:0,
            EntryFatigueCost:0,RoomFatigueCost:0,DisableExperience:true,ExperienceMultiplier:0,
            DisableDrops:true,DisableClearReward:true,UsesOrdinaryRewards:false});
        var quests=LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(12422,1)};
        var character=new LocalCharacter(735,0,"GUIDE",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=quests}};
        var account=new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount,Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var channel=new LocalChannelState(LocalChannelKind.Ozma,true,new(98,2,500,250,5));
        var options=new LocalRaidOptions(7,"GUIDE",1,0,0,7);
        var raid=new LocalRaidState((78u<<16)|3,options);
        var guide=new LocalOzmaGuide(catalog,new([account.Account]));
        Check.True(guide.Ready(account,channel,raid));
        Check.True(!catalog.AvailableForCharacter(196,character).Contains(dungeon.Id));
        Check.True(catalog.GetForCharacter(196,dungeon.Id,character,0,[]) is null);
        Check.True(!new LocalOzmaGuide(catalog,new([])).Ready(account,channel,raid));
        Check.True(!new LocalOzmaGuide(catalog,new(["*"])).Ready(account with {Account="other"},channel,raid));
        Check.True(!guide.Ready(account with {Phase=LocalEntryPhase.TownLoading},channel,raid));
        Check.True(!guide.Ready(account with {Selected=character with {Level=99}},channel,raid));
        Check.True(guide.Ready(account with {Selected=character with {Gameplay=character.Gameplay with {Quests=LocalQuestState.Empty}}},channel,raid));
        Check.True(!guide.Ready(account with {Selected=character with {Gameplay=character.Gameplay with {Initialized=false}}},channel,raid));
        Check.True(!guide.Ready(account,channel with {Kind=LocalChannelKind.Siroco},raid));
        Check.True(!guide.Ready(account,channel with {Position=new(98,1,500,250,5)},raid));
        Check.True(!guide.Ready(account,channel with {Ready=false},raid));
        Check.True(!guide.Ready(account,channel,LocalRaidState.Empty));
        foreach(uint key in new uint[]{(76u<<16)|3,78u<<16,(78u<<16)|65535})
            Check.True(!guide.Ready(account,channel,raid with {Key=key}));
        foreach(var bad in new[]{options with {Raid=6},options with {Option0=0},options with {Option1=1},
            options with {Option2=1},options with {Filter=0}})
            Check.True(!guide.Ready(account,channel,raid with {Options=bad}));

        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            OzmaGuideMaps(resources,catalog,templates,character);
            Room(dungeon.Start,0,400004342,[]);
            Room(dungeon.Rooms.Single(r=>r.X==1&&r.Y==0),1,400004343,
                [109013005,109013005,107002248,109013005,109013005,107002248]);
        }
        finally{NativeGameCodec.Enabled=previous;}
        await NormalOzmaAdmission(resources,catalog);
        await LocalEntryTests.RunOzmaGuideTcp(catalog,true);

        void Room(LocalDungeonRoom room,byte x,uint map,uint[] ids)
        {
            Check.Equal(x,room.X);Check.Equal((byte)0,room.Y);Check.Equal(map,room.MapId);
            Check.True(room.Companions.IsEmpty&&room.Monsters.Select(m=>m.Code).SequenceEqual(ids));
            Check.True(room.Monsters.All(m=>m is {Level:135,Type:0,HellPhase:0,AiScriptIndex:null,NativeSpawnIndex:null}));
            const uint seed=0x12345678;
            var run=new LocalDungeonWireRun(dungeon.Id,dungeon.MazeIndex,dungeon.BossX,dungeon.BossY,x,0,room.MapId,seed,
                room.Monsters.Select(m=>new LocalDungeonWireMonster(m.Code,m.Level,m.Type)).ToArray());
            // Native N29 uses a 19-byte header, 22 bytes per ordinary monster and a four-byte trailer.
            var packet=LocalDungeonPackets.Start(run);
            Check.Equal(23+22*ids.Length,packet.Length);
            var reader=new PacketReader(packet);
            Check.Equal(x,reader.U8());Check.Equal((ushort)0,reader.U16());Check.Equal(seed,reader.U32());
            Check.Equal((ushort)2,reader.U16());Check.Equal(1u,reader.U32());Check.Equal((byte)1,reader.U8());
            Check.Equal(map,reader.U32());Check.Equal((byte)ids.Length,reader.U8());
            for(int i=0;i<ids.Length;i++)
            {
                Check.Equal((ushort)0,reader.U16());Check.Equal((uint)i,reader.U32());Check.Equal((ushort)(402+i),reader.U16());
                Check.Equal(ids[i],reader.U32());Check.Equal(135u,reader.U32());Check.Equal((byte)255,reader.U8());
                Check.Equal(100u,reader.U32());Check.Equal((byte)0,reader.U8());
            }
            Check.Equal(0xFF000000u,reader.U32());reader.End();
        }
    }

    private sealed class OzmaCountdownClock:TimeProvider
    {
        private readonly DateTimeOffset origin=DateTimeOffset.UtcNow;
        public long Seconds;
        public override long TimestampFrequency=>1;
        public override long GetTimestamp()=>Seconds;
        public override DateTimeOffset GetUtcNow()=>origin.AddSeconds(Seconds);
    }

    private static async Task NormalOzmaAdmission(PvfResourceProvider resources,LocalDungeonCatalog catalog)
    {
        var f=await QuestCinematicTests.Fixture.Create("normal-ozma");
        await f.Save(f.Account.Selected! with {Level=100});
        var channel=new LocalChannelState(LocalChannelKind.Ozma,true,LocalRaid.Spawn(LocalChannelKind.Ozma));
        var raid=LocalRaidState.Empty;
        var guide=new LocalOzmaGuide(catalog,new([]));
        var clock=new OzmaCountdownClock();
        var solo=new LocalOzmaGuide(catalog,new([]),clock);
        var create=new LocalRaidCommand(LocalRaidAction.Create,0,76,Options:new(7,"Test",0,0,0,7),AllocateNumber:()=>9);
        CommandContext Context(LocalDungeonState? run=null)
        {
            var ctx=f.Context();
            return ctx with {Snapshot=ctx.Snapshot with {Modules=ctx.Snapshot.Modules!.SetItem(typeof(LocalChannelState),channel)
                .SetItem(typeof(LocalRaidState),raid).SetItem(typeof(LocalDungeonState),run??LocalDungeonState.Empty)}};
        }
        async Task<LocalRaidOutcome> Command(LocalRaidCommand cmd)
        {
            var effect=await LocalRaid.ExecuteAsync(f.Store,cmd,Context(),default,cmd.Channel==78?solo:guide);
            using var prepared=effect.Prepared;
            var result=(LocalRaidOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            if(result.Next is not null){raid=result.Next;channel=result.Channel!;}
            if(result.Assets is not null){f.Assets=result.Assets;f.Account=result.Account!;}
            return result;
        }
        Check.Equal("Rejected",(await Command(create)).Status);
        Check.Equal("没有门票，需要「黑色大地指向仪」1个，请放在背包里再试。",(await Command(create)).Refusal);
        string path=resources.ReadCommerceIndex("stackable").Entries[LocalOzmaGuide.Ticket];
        var ticket=LocalPvfGiftItemTemplates.Parse(LocalOzmaGuide.Ticket,false,resources.ReadText(path,1024*1024),resources.Probe(path).Sha256);
        var funded=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(ticket,2,DateTimeOffset.UtcNow)]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,funded,default))
        {write.Commit();f.Assets=write.ProposedAssets;f.Account=write.ProposedAccount;}
        // CH78: the normal pass cannot start a guide run. The room stays available
        // while the leader obtains the correct item. Replaying C658 never charges again.
        var guideRoom=new LocalRaidCommand(LocalRaidAction.Create,0,78,Options:new(7,"solo01o",1,0,0,7),AllocateNumber:()=>6);
        Check.Equal("Created",(await Command(guideRoom)).Status);
        Check.Equal(0u,(await Command(new(LocalRaidAction.Query,0,78))).TicketCount);
        Check.Equal("AdmissionUnavailable",(await Command(new(LocalRaidAction.Start,0,78))).Status);
        Check.True((await Command(new(LocalRaidAction.Start,0,78))).Refusal!.Contains("破碎的黑色大地指向仪"));
        Check.True(raid.Timer is null);
        string singlePath=resources.ReadCommerceIndex("stackable").Entries[LocalOzmaGuide.GuideTicket];
        var single=LocalPvfGiftItemTemplates.Parse(LocalOzmaGuide.GuideTicket,false,resources.ReadText(singlePath,1024*1024),resources.Probe(singlePath).Sha256);
        var added=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(single,2,clock.GetUtcNow())]);
        var engraved=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {OzmaPatterns=new(Ruin:1)}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,engraved,added,default))
        {write.Commit();f.Assets=write.ProposedAssets;f.Account=write.ProposedAccount;}
        async Task<long> SingleTickets()=>LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default))
            .Where(item=>item.Template.TemplateId==LocalOzmaGuide.GuideTicket).Sum(item=>(long)item.Count);
        Check.Equal(2u,(await Command(new(LocalRaidAction.Query,0,78,1))).TicketCount);
        long beforeStart=f.Assets.Revision;
        Check.Equal("Starting",(await Command(new(LocalRaidAction.Start,0,78))).Status);
        Check.Equal("AdmissionUnavailable",(await Command(new(LocalRaidAction.Start,0,78))).Status);
        Check.True(raid.Timer is {Running:false});
        Check.Equal(beforeStart,f.Assets.Revision);Check.Equal(2L,await SingleTickets());
        var pulse=new LocalRaidCommand(LocalRaidAction.Pulse,0,78,raid.Key);
        clock.Seconds=2;
        Check.Equal("Rejected",(await Command(pulse)).Status);Check.Equal(2L,await SingleTickets());
        clock.Seconds=3;
        var opened=await Command(pulse);
        Check.True(opened is {Status:"Opened",Next:{Timer.Running:true,Sanity:130,SanityLimit:130},Assets:not null});
        Check.Equal(beforeStart+1,f.Assets.Revision);Check.Equal(1L,await SingleTickets());
        Check.Equal("Rejected",(await Command(pulse)).Status);
        raid=raid with {Sanity=77};
        clock.Seconds=8;
        Check.Equal("Pulse",(await Command(pulse)).Status);
        Check.Equal(87u,raid.Sanity);
        clock.Seconds=18;
        Check.Equal("Pulse",(await Command(pulse)).Status);
        Check.Equal(107u,raid.Sanity);
        clock.Seconds=48;
        Check.Equal("Pulse",(await Command(pulse)).Status);
        Check.Equal(130u,raid.Sanity);
        Check.Equal(beforeStart+1,f.Assets.Revision);Check.Equal(1L,await SingleTickets());
        var guideNav=new LocalDungeonExecutor(f.Store,LocalTownResourceTests.ConnectionRoutes(),catalog,new FoundationExecutor(),f.Store);
        var alternate=catalog.OzmaGuideDungeon(LocalOzmaRun.AlternateFork)!;
        var chariot=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,
            LocalOzmaGuide.Gate,[alternate.Id],alternate){RunId=Guid.NewGuid(),Room=alternate.Rooms.Single(r=>r.MapId==400004362),
            InitializedRooms=[(4,0)],Death=new(0,0,0,1,"chariot")};
        foreach(byte x in new byte[]{1,5})
        {
            var transfer=await guideNav.ExecuteAsync(new LocalDungeonMoveCommand(x,0),Context(chariot),default);
            Check.True(transfer.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.RoomStarted} started
                &&started.Run.Room?.X==x&&started.Run.Death==chariot.Death&&started.Run.DeadActors.IsEmpty&&!started.Run.DungeonCleared);
        }
        Check.True((await guideNav.ExecuteAsync(new LocalDungeonMoveCommand(3,0),Context(chariot),default))
            .Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected});
        var paidPass=raid.PaidGuideTicket!;
        clock.Seconds=3602;
        Check.Equal("Pulse",(await Command(pulse)).Status);
        Check.True(!raid.GuideFailed);
        int priorMail=f.Account.Selected!.Gameplay.Mailbox.Mails.Length;
        clock.Seconds=3603;
        Check.Equal("GuideFailed",(await Command(pulse)).Status);
        Check.True(raid.GuideFailed&&!raid.Finished);
        Check.Equal(1L,await SingleTickets());
        var saved=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var box=saved.Selected!.Gameplay.Mailbox;
        Check.Equal(priorMail+1,box.Mails.Length);
        var refund=box.Mails.Single(m=>m.DeliveryKey==$"ozma-guide:refund:v1:{raid.Instance:N}");
        var attachment=refund.Attachments.Single();
        Check.True(!attachment.Claimed&&attachment.Asset.InstanceId!=Guid.Empty);
        Check.Equal(LocalOzmaGuide.GuideTicket,attachment.Asset.Template.TemplateId);
        Check.Equal(1u,attachment.Asset.Count);
        Check.True(attachment.Asset.Attributes.ExpiresAt==paidPass.Attributes.ExpiresAt);
        Check.True(!f.Assets.Receipts.ContainsKey(LocalOzmaRun.DailyKey(clock.GetUtcNow())));
        Check.Equal("Rejected",(await Command(pulse)).Status);
        Check.Equal(priorMail+1,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.Equal("Left",(await Command(new(LocalRaidAction.Leave,0,78,f.Account.Selected!.Id))).Status);

        // The guide pass can disappear between C658 and the opening transaction.
        Check.Equal("Created",(await Command(guideRoom)).Status);
        Check.Equal("Starting",(await Command(new(LocalRaidAction.Start,0,78))).Status);
        var last=LocalRaid.Tickets(raid,f.Assets,clock.GetUtcNow()).Single();
        var spent=LocalAssetsRules.Consume(f.Account,f.Assets,[new(last.InstanceId,1,last)]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,spent,default))
        {write.Commit();f.Assets=write.ProposedAssets;f.Account=write.ProposedAccount;}
        clock.Seconds+=3;
        Check.Equal("Expired",(await Command(new(LocalRaidAction.Pulse,0,78,raid.Key))).Status);
        Check.Equal(priorMail+1,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.True(raid==LocalRaidState.Empty&&channel.Position==LocalRaid.Spawn(LocalChannelKind.Ozma));
        var remaining=LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default)).Single();
        Check.Equal(LocalOzmaGuide.Ticket,remaining.Template.TemplateId);
        Check.Equal(2u,remaining.Count);
        Check.Equal("Created",(await Command(create)).Status);
        Check.Equal(2u,(await Command(new(LocalRaidAction.Query,0,76))).TicketCount);
        Check.Equal("Starting",(await Command(new(LocalRaidAction.Start,0,76))).Status);
        Check.Equal("AdmissionUnavailable",(await Command(new(LocalRaidAction.Start,0,76))).Status);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single().Count);
        long now=TimeProvider.System.GetTimestamp();
        raid=raid with {Timer=new(now,1,0)};
        var nav=new LocalDungeonExecutor(f.Store,LocalTownResourceTests.ConnectionRoutes(),catalog,new FoundationExecutor(),f.Store);
        var crossroads=catalog.OzmaNormalDungeon(100000602)!;
        foreach(var (exit,target) in new (uint,uint)[]{(100002250,100000604),(100002237,100000606)})
        foreach(bool direct in new[]{true,false})
        foreach(byte difficulty in new byte[]{1,2,3})
        {
            var room=crossroads.Rooms.Single(r=>r.MapId==exit);
            var atDoor=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,
                LocalOzmaGuide.Gate,[crossroads.Id],crossroads){RunId=Guid.NewGuid(),Room=room,
                InitializedRooms=[(room.X,room.Y)],ClearedRooms=[(room.X,room.Y)]};
            if(!direct)
            {
                var select=await nav.ExecuteAsync(new LocalDungeonSelectCommand(target),Context(atDoor),default);
                Check.True(select.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorOpened});
                atDoor=((LocalDungeonOutcome)select.Outcome!).Run;
            }
            var move=await nav.ExecuteAsync(new LocalDungeonEnterCommand(target,true,0){Difficulty=difficulty},Context(atDoor),default);
            LocalDungeonOutcome accepted;
            using(var admission=move.Prepared)
            {
                Check.True(admission is not null,(move.Outcome as LocalDungeonOutcome)?.Reason??"Missing Ozma portal admission");
                accepted=(LocalDungeonOutcome)admission!.Success.Outcome!;
            }
            Check.Equal(direct,accepted.PrepareSelector);
            Check.Equal(target,accepted.Run.Definition!.Id);
            Check.Equal((byte)4,accepted.Run.Definition.Difficulty);
            var repeated=await nav.ExecuteAsync(new LocalDungeonEnterCommand(target,true,0){Difficulty=difficulty},Context(accepted.Run),default);
            Check.True(repeated.Prepared is null&&repeated.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryReplay} replay
                &&replay.Run.RunId==accepted.Run.RunId);
        }
        raid=raid with {Timer=new(now,1,0),Guide=raid.Guide with {Cleared=[100000594,100000596,100000604,100000603,100000599,100000601]}};
        raid=raid with {Guide=raid.Guide.AdvanceThrone(0,1,1,true)};
        var throne=catalog.OzmaNormalDungeon(100000610)!;
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,
            LocalOzmaGuide.Gate,[throne.Id],throne){RunId=Guid.NewGuid(),Room=throne.Start};
        var loaded=run with {InitializedRooms=[(throne.Start.X,throne.Start.Y)]};
        var sanity=new LocalRaidCommand(LocalRaidAction.Sanity,0,76,33);
        var report=await LocalRaid.ExecuteAsync(f.Store,sanity,Context(loaded),default,guide);
        Check.True(report.Outcome is LocalRaidOutcome {Status:"Sanity",Next.Sanity:33});
        Check.True((await LocalRaid.ExecuteAsync(f.Store,sanity,Context(run),default,guide)).Outcome is LocalRaidOutcome {Status:"Rejected"});
        var revive=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
        var death=await revive.ExecuteAsync(new LocalPlayerDeathCommand(1,1,0),Context(run),default);
        using(var prepared=death.Prepared!)
        {
            Check.True(prepared.Commit() is null);
            var dead=(LocalRevivalOutcome)prepared.Success.Outcome!;
            f.Account=dead.Account;f.Assets=dead.Assets!;run=dead.Run;
        }
        var active=await nav.ExecuteAsync(new LocalDungeonSelectCommand(100000609),Context(run),default);
        Check.True(active.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorOpened,Run.Death:not null});
        var enter=await nav.ExecuteAsync(new LocalDungeonEnterCommand(100000609,true,0),Context(((LocalDungeonOutcome)active.Outcome!).Run),default);
        using(var prepared=enter.Prepared!)
        {
            Check.True(prepared is not null,(enter.Outcome as LocalDungeonOutcome)?.Reason??"Normal Ozma transition failed");
            Check.True(prepared!.Commit() is null);
            var side=(LocalDungeonOutcome)prepared.Success.Outcome!;
            Check.True(side is {RaidDeathRecovered:true,Run.Death:null,Run.Definition.Id:100000609,Account.Selected.Gameplay.Progression.Hp:>0});
            f.Account=side.Account;f.Assets=side.Assets!;
        }
        raid=raid with {Timer=new(now-1201*TimeProvider.System.TimestampFrequency,1,1195)};
        Check.Equal("Expired",(await Command(new(LocalRaidAction.Pulse,0,76,raid.Key))).Status);
        Check.Equal("Created",(await Command(create)).Status);
        Check.Equal(1u,(await Command(new(LocalRaidAction.Query,0,76))).TicketCount);

        // A fresh team can repeat phase one, but the next eligible weekly
        // reward slot must retain its earlier mail receipt until the final kill.
        var firstPhase=raid with {Timer=new(TimeProvider.System.GetTimestamp(),1,0),
            Guide=raid.Guide with {Cleared=[100000594,100000596,100000604,100000603,100000599]}};
        var hero=f.Account.Selected!;
        var bag=f.Assets;
        (LocalRaidState Raid,long Mail,LocalDungeonState Run) Stage(LocalRaidState team,uint id)
        {
            var map=catalog.OzmaNormalDungeon(id)!;
            var boss=map.Rooms.Single(r=>r.X==map.BossX&&r.Y==map.BossY);
            var won=run with {RunId=Guid.NewGuid(),Definition=map,Room=boss,Death=null,DungeonCleared=true,
                InitializedRooms=[(boss.X,boss.Y)]};
            ushort first=LocalDungeonNavigation.ActorBase(won);
            won=won with {DeadActors=boss.Monsters.Select((_,i)=>checked((ushort)(first+i))).ToImmutableHashSet()};
            string proof="death:"+won.RunId.ToString("N");
            bag=bag with {Receipts=bag.Receipts.Add(proof,new(proof,"{}","{}"))};
            var result=LocalOzmaRun.Complete(team,won,hero,bag,proof,TimeProvider.System);
            hero=result.Character;bag=result.Assets;
            return (result.Raid,result.Mail,won);
        }
        // 别队随后通关会更新 LastRun，本队回营仍以自己的通关回执为准。
        var cleared=Stage(firstPhase with {Guide=firstPhase.Guide with {Cleared=[100000594]}},100000596);
        raid=Stage(cleared.Raid,100000604).Raid;
        Check.True(raid.LastRun!=cleared.Run.RunId);
        var returnToCamp=new LocalDungeonReturnCommand {OzmaRun=cleared.Run.RunId};
        Check.True((await revive.ExecuteAsync(returnToCamp,Context(cleared.Run),default)).Outcome
            is LocalRevivalOutcome {Result:LocalRevivalStatus.Ignored});
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,bag,default))
        {write.Commit();f.Assets=write.ProposedAssets;f.Account=write.ProposedAccount;}
        var returned=await revive.ExecuteAsync(returnToCamp,Context(cleared.Run),default);
        using(var back=returned.Prepared)
            Check.True(back?.Success.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned});
        hero=f.Account.Selected!;bag=f.Assets;
        Check.True(Stage(firstPhase,100000601).Mail>0);
        Check.True(!bag.Receipts.ContainsKey(LocalOzmaRun.DailyKey(DateTimeOffset.UtcNow)));
        var retry=Stage(firstPhase,100000601);
        Check.True(retry is {Mail:0,Raid.Guide.Phase:1});
        Check.True(Stage(retry.Raid,100000610).Mail>0);
        Check.True(bag.Receipts.ContainsKey(LocalOzmaRun.DailyKey(DateTimeOffset.UtcNow)));
        Check.Throws<InvalidDataException>(()=>Stage(firstPhase,100000601));
        var saturday=new DateTimeOffset(2026,12,19,6,0,0,TimeSpan.FromHours(8));
        Check.True(LocalOzmaRun.WeeklyKey(saturday.AddSeconds(-1),1)!=LocalOzmaRun.WeeklyKey(saturday,1));
        Check.Equal(LocalOzmaRun.WeeklyKey(saturday,1),LocalOzmaRun.WeeklyKey(saturday.AddDays(6),1));
    }
}
