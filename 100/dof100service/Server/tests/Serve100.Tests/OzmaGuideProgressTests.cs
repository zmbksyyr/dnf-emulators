using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class OzmaGuideProgressTests
{
    private sealed class GuideExperience:ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('E',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)
            =>throw new InvalidOperationException("Ozma guide attempted to grant ordinary monster experience");
    }

    internal static ICommandExecutor WithCombat(ILocalAssetsStore store,ICommandExecutor inner)
    {
        var quests=new LocalGameplayRulesTests.QuestCatalog();
        var combat=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),
            new GuideExperience(),inner,enabled:true);
        return new LocalGmExecutor(store,quests,_=>null,new(["local"]),combat,delegatedCombat:true);
    }

    internal static async Task ActualRoute()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        await LocalEntryTests.RunOzmaGuideTcp(new LocalDungeonCatalog(resources),completed:true,finishGuide:true);
    }

    // Keep the real loopback owner. GM uses the same serial death executor as //kill.
    // Only the client movement confirmation after each town return needs a wire exchange here.
    internal static async Task Finish(GameSession owner,Socket client,string path)
    {
        LocalAccountSnapshot Account()=>owner.Snapshot.Get<LocalAccountSnapshot>()!;
        LocalRaidState Raid()=>owner.Snapshot.Get<LocalRaidState>()!;
        LocalDungeonState Run()=>owner.Snapshot.Get<LocalDungeonState>()!;
        var original=Account().Selected!;
        var raidKey=Raid().Key;
        var cleared=new HashSet<uint>();
        var receipts=new HashSet<string>();
        var mailIds=new HashSet<long>();
        Guid previous=Guid.Empty;
        ushort sequence=100;
        await Navigate(new LocalDungeonSelectCommand(400001555),LocalDungeonStatus.Rejected);
        uint entrance=Raid().Guide.Entrance;
        await Navigate(new LocalDungeonSelectCommand(entrance==400001553?400001551u:400001553u),LocalDungeonStatus.Rejected);
        if(entrance==400001553)
            await Clear(entrance,[(0,0),(1,0),(1,1),(2,1),(2,0),(3,0),(4,0),(5,0)]);
        else await Clear(entrance,[(0,0),(1,0),(1,1),(2,1),(2,0),(3,0),(4,0)]);
        await Navigate(new LocalDungeonSelectCommand(entrance),LocalDungeonStatus.Rejected);
        await Navigate(new LocalDungeonSelectCommand(400001555),LocalDungeonStatus.Rejected);
        await Clear(400001552,[(3,0),(3,1),(2,1),(1,1),(0,1)]);
        await Navigate(new LocalDungeonSelectCommand(400001552),LocalDungeonStatus.Rejected);
        await Clear(400001555,[(0,0),(1,0),(2,0),(3,0),(4,0)]);
        await Navigate(new LocalDungeonSelectCommand(400001555),LocalDungeonStatus.Rejected);
        Check.Equal(3,receipts.Count);Check.Equal(2,mailIds.Count);

        async Task Navigate(SessionCommand command,LocalDungeonStatus expected)
        {
            var result=await owner.SubmitAsync(command);
            var nav=result.Outcome as LocalDungeonOutcome;
            Check.True(nav?.Result==expected,$"{command} expected {expected}, got {result.Status} {nav?.Reason}");
        }

        async Task Clear(uint dungeon,(byte X,byte Y)[] route)
        {
            await Navigate(new LocalDungeonSelectCommand(dungeon),LocalDungeonStatus.SelectorOpened);
            await Navigate(new LocalDungeonEnterCommand(dungeon,true,0),LocalDungeonStatus.EntryStarted);
            var definition=Run().Definition!;
            Check.Equal(dungeon,definition.Id);
            var runId=Run().RunId;
            var key=LocalOzmaRun.Key(runId);
            Check.True(runId!=Guid.Empty&&receipts.Add(key));
            LocalDungeonCombatOutcome? terminal=null;
            for(int i=0;i<route.Length;i++)
            {
                var (x,y)=route[i];
                if(i!=0)await Navigate(new LocalDungeonMoveCommand(x,y),LocalDungeonStatus.RoomStarted);
                await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
                var room=Run().Room!;
                Check.Equal((x,y),(room.X,room.Y));
                var plan=(LocalGmOutcome)(await owner.SubmitAsync(new LocalGmKillPlanCommand())).Outcome!;
                Check.True(plan.Result==LocalGmStatus.KillPlanned&&plan.KillRunId==runId,plan.Reason??plan.Status);
                foreach(ushort actor in plan.KillActors)
                {
                    var result=await owner.SubmitAsync(new LocalGmKillActorCommand(runId,actor));
                    if(result.Outcome is not LocalDungeonCombatOutcome kill)
                        throw new InvalidOperationException($"GM kill {dungeon}/{room.MapId}/{actor} returned {result.Status}");
                    Check.True(kill.Result==LocalDungeonCombatStatus.Accepted,$"GM kill {dungeon}/{room.MapId}/{actor} {kill.Reason}");
                    Check.True(kill.Drops.IsEmpty&&kill.ExperienceAward==0);
                    if(kill.DungeonClearCommitted)
                    {
                        Check.True(terminal is null&&i==route.Length-1);
                        terminal=kill;
                    }
                    else Check.Equal(0L,kill.OzmaMailId);
                }
                if(i<route.Length-1)
                {
                    // The map at 2/0 has the throne boss code on a dummy.
                    Check.True(!Run().DungeonCleared&&!Raid().Guide.Cleared.Contains(dungeon));
                    Check.True(!owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.ContainsKey(key));
                }
            }
            if(terminal is null||!Run().DungeonCleared)throw new InvalidOperationException($"Missing clear for {dungeon}");
            Check.True(cleared.Add(dungeon)&&Raid().Guide.Cleared.SetEquals(cleared));
            Check.Equal(dungeon==400001555,Raid().Guide.Finished);
            Check.Equal(dungeon==entrance?(byte)0:(byte)1,Raid().Guide.Phase);
            Check.Equal(runId,Raid().Guide.LastRun);
            long mailId=terminal.OzmaMailId;
            if(dungeon==entrance)Check.Equal(0L,mailId);
            else Check.True(mailId>0&&mailIds.Add(mailId));
            var replay=await owner.SubmitAsync(new LocalGmKillActorCommand(runId,terminal.Actor));
            Check.True(replay.Outcome is LocalGmOutcome {Result:LocalGmStatus.Rejected});

            var returned=await owner.SubmitAsync(new LocalDungeonReturnCommand());
            Check.True(returned.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned});
            Check.True(Run().Phase==LocalDungeonPhase.Idle&&owner.Snapshot.Get<LocalTownRecovery>()?.Current(Account())==true);
            await LocalEntryTests.Send(client,35,LocalEntryTests.Position(557,376),++sequence);
            for(int count=0;;count++)
            {
                Check.True(count<150,"Missing C35 town restoration");
                var packet=await LocalEntryTests.Read(client);
                if(packet.Opcode==120&&packet.Sequence==sequence)break;
            }
            Check.True(owner.Snapshot.Get<LocalTownRecovery>()?.Current(Account())!=true);
            Check.True(owner.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.Ozma,Position:{Town:98,Area:2}});
            Check.Equal(raidKey,Raid().Key);
            Check.True(Raid().Guide.Cleared.SetEquals(cleared));

            var store=new SqliteStateStore(path);
            var durable=await store.ReadLocalEntryAsync(owner.Id,Account().Epoch,default);
            var assets=await store.ReadAssetsAsync(durable,default);
            var character=durable.Selected!;
            Check.Equal(LocalTownRules.Point(original),LocalTownRules.Point(character));
            Check.Equal(original.Gameplay.Progression.Fatigue,character.Gameplay.Progression.Fatigue);
            Check.Equal(original.Gameplay.Progression.Experience,character.Gameplay.Progression.Experience);
            Check.True(receipts.All(assets.Receipts.ContainsKey));
            using var input=JsonDocument.Parse(assets.Receipts[key].Input);
            using var resultDoc=JsonDocument.Parse(assets.Receipts[key].Result);
            Check.Equal(dungeon,input.RootElement.GetProperty("Dungeon").GetUInt32());
            Check.Equal(previous,input.RootElement.GetProperty("Previous").GetGuid());
            Check.Equal(mailId,resultDoc.RootElement.GetProperty("MailId").GetInt64());
            Check.Equal(dungeon==400001555,resultDoc.RootElement.GetProperty("Finished").GetBoolean());
            previous=runId;
            var mailbox=character.Gameplay.Mailbox;
            Check.Equal(original.Gameplay.Mailbox.Mails.Length+mailIds.Count,mailbox.Mails.Length);
            if(mailId==0)return;
            var mail=mailbox.Mails.Single(m=>m.MailId==mailId);
            Check.Equal(key,mail.DeliveryKey);
            Check.Equal(mailId,mailbox.DeliveryReceipts[key].MailId);
            var planned=definition.OzmaRewards!.Plan(runId);
            Check.Equal(planned.Title,mail.Title);
            Check.True(mail.Attachments.Length>0&&mail.Attachments.All(a=>!a.Claimed&&a.Asset.InstanceId!=Guid.Empty));
            Check.True(mail.Attachments.Select(a=>(a.Asset.Template.TemplateId,a.Asset.Count))
                .SequenceEqual(planned.Attachments.Select(a=>(a.Template.TemplateId,a.Count))));
        }
    }
}
