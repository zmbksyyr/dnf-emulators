using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Fixture=Serve100.Tests.QuestCinematicTests.Fixture;

namespace Serve100.Tests;

internal static partial class TitleQuestTests
{
    private static PvfResourceProvider TitleResources()
    {
        string root=Program.ExternalFixtures.Length>0?Program.ExternalFixtures:Path.Combine(Program.Root,"Data","Pvf");
        return new(Path.Combine(root,"Script.pvf"),Path.Combine(root,"Client100Profile.json"));
    }

    private static async Task FiendCounter()
    {
        using var pvf=TitleResources();
        var rules=LocalTitleBookCatalog.Load(pvf);
        var rule=rules.Single(r=>r.Quest==7006);
        Check.True(rule.CounterBosses.Order().SequenceEqual(new uint[]{107013148,107013178}));
        var ordinary=rules.Single(r=>r.Quest==8909);
        Check.True(ordinary.CounterBosses.Order().SequenceEqual(new uint[]{110709,110978}));
        Check.True(ordinary is {Goal:100,SubType:25,DungeonLimits:[4953,4978]});
        var executor=new Executor();await using var session=new GameSession(8,executor);
        var f=await Fixture.Create("title-counter",session.Id);
        executor.Inner=new LocalTitleQuestExecutor(f.Store,new FoundationExecutor(),()=>rules);
        var map=new LocalDungeonCatalog(pvf,itemTemplates:new LocalPvfItemTemplates(pvf)).ClassicRaidDungeon(291100361,0)!;
        var room=map.Rooms.Single(map.IsBossRoom);
        var field=new LocalClassicRaidRun(false,false);
        var team=new LocalRaidState(0x012D0001,new(2,"normal",0,0,0,7))
            {Classic=field,PaidEntry=field.Ticket,Instance=Guid.NewGuid(),Timer=new(0,0,10)};
        var run=Battle(f.Account) with {Definition=map,Room=room,Gate=team.Gate,
            InitializedRooms=ImmutableHashSet.Create((room.X,room.Y))};
        using var scope=LocalTitleQuestRules.UseCatalog(rules);
        await f.Save(LocalTitleDungeon.EnterRaid(f.Account.Selected! with {Level=100},team,run));
        var titles=new LocalTitleQuestModule(()=>rules);
        var route=titles.Observe([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,33),new EntryReply())]).Single().Value;
        async Task Send(ushort seq,LocalRaidState? raid,LocalDungeonState scene,byte extra,ushort? left,ushort quest=7006)
        {
            await session.SubmitAsync(new SetScene(f.Account,f.Assets,scene){Raid=raid});
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(bytes,_)=>{
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            var body=new PacketWriter().U16(33).U16(quest).U8(extra).U8(0).Bytes();
            var packet=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,33,seq,body);
            await route.HandleAsync(PacketCodec.Decode(packet,TransportKind.Game,PacketDirection.ClientToServer),context,default);
            Check.Bytes(left.HasValue?LocalQuestsPackets.Triggered(quest,left.Value):LocalQuestsPackets.Rejected(),frames.First().Body);
            f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            f.Assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        }
        await Send(10,team,run,1,null);
        await Send(10,team with {PaidEntry=0},run,0,null);
        await Send(10,team,run with {RunId=Guid.NewGuid()},0,null);
        await Send(10,team,run with {DeadActors=ImmutableHashSet.Create(LocalDungeonNavigation.ActorBase(run))},0,null);
        var denied=await session.SubmitAsync(new LocalTitleQuestCommand(rule,1,10));
        Check.True(denied.Outcome is LocalTitleQuestOutcome {Result:LocalGameplayStatus.Rejected});
        await Send(10,team,run,0,99);
        string first=f.Facts();
        await Send(10,team,run,0,99);
        Check.Equal(first,f.Facts());
        await Send(11,team,run,0,98);
        await Send(12,team,run,0,null,8909);
        const int budget=1048576;
        var dungeons=pvf.ReadIndex("dungeon",budget).Entries;
        var maps=pvf.ReadIndex("map",budget).Entries;
        var mobs=pvf.ReadIndex("monster",budget).Entries;
        var aics=pvf.ReadIndex("aicharacter",budget).Entries;
        var normal=LocalDungeonCatalog.ParseDiscovered(LocalNormalFiend.Dungeon,
            pvf.ReadText(dungeons[LocalNormalFiend.Dungeon],budget),id=>pvf.ReadDungeonMapText(maps[id],budget),
            id=>mobs.ContainsKey(id),id=>aics.ContainsKey(id));
        var fight=normal.Rooms.Single(r=>r.Monsters.Any(m=>ordinary.CounterBosses.Contains(m.Code)));
        var scene=Battle(f.Account) with {Definition=normal,Gate=201,Room=fight,
            InitializedRooms=ImmutableHashSet.Create((fight.X,fight.Y))};
        await Send(13,null,scene,0,null);
        await Send(13,null,scene with {InitializedRooms=[]},0,null,8909);
        await Send(13,null,scene with {TitleGmKill=true},0,null,8909);
        await Send(13,null,scene with {DeadActors=ImmutableHashSet.Create(LocalDungeonNavigation.ActorBase(scene))},0,null,8909);
        await Send(13,null,scene with {Room=normal.Start,InitializedRooms=ImmutableHashSet.Create((normal.Start.X,normal.Start.Y))},0,null,8909);
        await Send(13,null,scene,0,99,8909);
        string hit=f.Facts();
        await Send(13,null,scene,0,99,8909);
        Check.Equal(hit,f.Facts());
        var selfReport=await session.SubmitAsync(new LocalTitleQuestCommand(ordinary,1,14));
        Check.True(selfReport.Outcome is LocalTitleQuestOutcome {Result:LocalGameplayStatus.Rejected});
        await Send(14,null,scene,0,98,8909);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal((ushort)98,f.Account.Selected!.Gameplay.TitleQuestRemaining![rule.Quest]);
        Check.Equal((ushort)98,f.Account.Selected!.Gameplay.TitleQuestRemaining![ordinary.Quest]);
    }

    private static async Task PostalSections()
    {
        using var pvf=TitleResources();
        var rules=LocalTitleBookCatalog.Load(pvf);
        using var scope=LocalTitleQuestRules.UseCatalog(rules);
        var pages=rules.Where(r=>r.SectionMail!=null).GroupBy(r=>r.SectionMail!).ToArray();
        Check.Equal(6,pages.Length);
        Check.True(pages.Select(g=>g.Key.Item.TemplateId).Order().SequenceEqual(
            new uint[]{100331574,100331746,100331804,100331921,100332210,400330128}));
        var executor=new Executor();await using var session=new GameSession(8,executor);
        var f=await Fixture.Create("title-postal",session.Id);
        executor.Inner=new LocalTitleQuestExecutor(f.Store,new FoundationExecutor(),()=>rules);
        var original=f.Account.Selected! with {Level=100};
        Check.Equal(original,LocalTitleSection.Deliver(original,DateTimeOffset.UtcNow));
        foreach(var group in pages)
        {
            var page=group.Key;
            Check.Equal(6,group.Count());
            var partial=original;
            foreach(var rule in group.Take(5))partial=LocalTitleQuestRules.Credit(partial,rule,rule.Goal);
            Check.True(partial.Gameplay.PendingTitleSections==null);
            var old=partial with {Gameplay=partial.Gameplay with
                {Quests=partial.Gameplay.Quests with {Cleared=partial.Gameplay.Quests.Cleared.Add(page.Legacy,1)}}};
            var last=group.Last();
            Check.True(LocalTitleQuestRules.Credit(old,last,last.Goal).Gameplay.PendingTitleSections==null);
            var queued=LocalTitleQuestRules.Credit(partial,last,last.Goal);
            Check.True(queued.Gameplay.PendingTitleSections!.SetEquals([page.Legacy]));
            var historical=queued with {Gameplay=queued.Gameplay with {PendingTitleSections=null}};
            Check.Equal(historical,LocalTitleSection.Deliver(historical,DateTimeOffset.UtcNow));
            var delivered=LocalTitleSection.Deliver(queued,DateTimeOffset.UtcNow);
            var mail=delivered.Gameplay.Mailbox.Mails.Single();
            Check.Equal(page.Item.TemplateId,mail.Attachments.Single().Asset.Template.TemplateId);
            Check.True(delivered.Gameplay.PendingTitleSections==null);
            var replay=delivered with {Gameplay=delivered.Gameplay with {PendingTitleSections=queued.Gameplay.PendingTitleSections}};
            Check.Equal(delivered,LocalTitleSection.Deliver(replay,DateTimeOffset.UtcNow));
            var full=queued with {Gameplay=queued.Gameplay with {Mailbox=LocalMailboxState.Empty with
                {Mails=[..Enumerable.Repeat(mail,100)]}}};
            Check.Equal(full,LocalTitleSection.Deliver(full,DateTimeOffset.UtcNow));
        }
        var hero=original;
        foreach(var rule in pages.Single(p=>p.Key.Legacy==8727))hero=LocalTitleQuestRules.Credit(hero,rule,rule.Goal);
        await f.Save(hero);
        await session.SubmitAsync(new SetScene(f.Account,f.Assets,LocalDungeonState.Empty));
        var saved=f.Account.Selected!;
        var result=await session.SubmitAsync(new LocalTitleReviewCommand(saved.Id,saved.Revision,false,false));
        Check.True(result.Outcome is LocalTitleQuestOutcome {Result:LocalGameplayStatus.Completed});
        await f.Reconnect(Guid.NewGuid());
        var profile=f.Account.Selected!.Gameplay;
        Check.True(profile.PendingTitleSections==null);
        var attachment=profile.Mailbox.Mails.Single().Attachments.Single().Asset;
        Check.True(attachment.InstanceId!=Guid.Empty&&attachment.Template.TemplateId==100331921);
    }
}
