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

    private static async Task NormalOzmaAdmission(PvfResourceProvider resources,LocalDungeonCatalog catalog)
    {
        var f=await QuestCinematicTests.Fixture.Create("normal-ozma");
        await f.Save(f.Account.Selected! with {Level=100});
        var channel=new LocalChannelState(LocalChannelKind.Ozma,true,LocalRaid.Spawn(LocalChannelKind.Ozma));
        var raid=LocalRaidState.Empty;
        var guide=new LocalOzmaGuide(catalog,new([]));
        var create=new LocalRaidCommand(LocalRaidAction.Create,0,76,Options:new(7,"Test",0,0,0,7),AllocateNumber:()=>9);
        CommandContext Context(LocalDungeonState? run=null)
        {
            var ctx=f.Context();
            return ctx with {Snapshot=ctx.Snapshot with {Modules=ctx.Snapshot.Modules!.SetItem(typeof(LocalChannelState),channel)
                .SetItem(typeof(LocalRaidState),raid).SetItem(typeof(LocalDungeonState),run??LocalDungeonState.Empty)}};
        }
        async Task<LocalRaidOutcome> Command(LocalRaidCommand cmd)
        {
            var effect=await LocalRaid.ExecuteAsync(f.Store,cmd,Context(),default,guide);
            using var prepared=effect.Prepared;
            var result=(LocalRaidOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            if(result.Next is not null){raid=result.Next;channel=result.Channel!;}
            if(result.Assets is not null){f.Assets=result.Assets;f.Account=result.Account!;}
            return result;
        }
        Check.Equal("Rejected",(await Command(create)).Status);
        string path=resources.ReadCommerceIndex("stackable").Entries[LocalOzmaGuide.Ticket];
        var ticket=LocalPvfGiftItemTemplates.Parse(LocalOzmaGuide.Ticket,false,resources.ReadText(path,1024*1024),resources.Probe(path).Sha256);
        var funded=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(ticket,2,DateTimeOffset.UtcNow)]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,funded,default))
        {write.Commit();f.Assets=write.ProposedAssets;f.Account=write.ProposedAccount;}
        Check.Equal("Created",(await Command(create)).Status);
        Check.Equal(2u,(await Command(new(LocalRaidAction.Query,0,76))).TicketCount);
        Check.Equal("Starting",(await Command(new(LocalRaidAction.Start,0,76))).Status);
        Check.Equal("AdmissionUnavailable",(await Command(new(LocalRaidAction.Start,0,76))).Status);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single().Count);
        long now=TimeProvider.System.GetTimestamp();
        raid=raid with {Timer=new(now,1,0),Guide=raid.Guide with {Cleared=[100000594,100000596,100000604,100000603,100000599,100000601]}};
        var throne=catalog.OzmaNormalDungeon(100000610)!;
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,
            LocalOzmaGuide.Gate,[throne.Id],throne){RunId=Guid.NewGuid(),Room=throne.Start};
        var revive=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
        var death=await revive.ExecuteAsync(new LocalPlayerDeathCommand(1,1,0),Context(run),default);
        using(var prepared=death.Prepared!)
        {
            Check.True(prepared.Commit() is null);
            var dead=(LocalRevivalOutcome)prepared.Success.Outcome!;
            f.Account=dead.Account;f.Assets=dead.Assets!;run=dead.Run;
        }
        var nav=new LocalDungeonExecutor(f.Store,LocalTownResourceTests.ConnectionRoutes(),catalog,new FoundationExecutor(),f.Store);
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
        (LocalRaidState Raid,long Mail) Stage(LocalRaidState team,uint id)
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
            return (result.Raid,result.Mail);
        }
        Check.True(Stage(firstPhase,100000601).Mail>0);
        var retry=Stage(firstPhase,100000601);
        Check.True(retry is {Mail:0,Raid.Guide.Phase:1});
        Check.True(Stage(retry.Raid,100000610).Mail>0);
        Check.True(Stage(firstPhase,100000601).Mail>0);
        var saturday=new DateTimeOffset(2026,12,19,6,0,0,TimeSpan.FromHours(8));
        Check.True(LocalOzmaRun.WeeklyKey(saturday.AddSeconds(-1),1)!=LocalOzmaRun.WeeklyKey(saturday,1));
        Check.Equal(LocalOzmaRun.WeeklyKey(saturday,1),LocalOzmaRun.WeeklyKey(saturday.AddDays(6),1));
    }
}
