using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using static Serve100.Game.LocalRoad;

namespace Serve100.Tests;

internal static class LocalRoadTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Road EV2613 six dungeons, 78 combat maps, weekly reset and match draft",()=>Enabled(Tables));
        yield return("Road EV2613 two event NPC meetings, prerequisite, locations and claim",()=>Enabled(Conversations));
        yield return("Road EV2613 nine real targets, scene exit denied, weekly mailbox and replay",()=>Enabled(Run));
    }
    private static async Task Enabled(Func<Task> test)
    {
        LocalFestivalCalendar.Load("""{"ActivityOverrides":[{"EventId":2613,"Mode":"on"}]}""");
        try{await test();}
        finally{LocalFestivalCalendar.Load(null);}
    }
    private static Task Tables()
    {
        var now=new DateTimeOffset(2026,12,24,5,59,59,TimeSpan.FromHours(8));
        int week=Week(now);
        Check.Equal(week+1,Week(now.AddSeconds(1)));
        var maps=new HashSet<uint>();
        foreach(uint id in new[]{Easy,Hard,Hero,Solo,Match,Duel})
        {
            int[] choices=[];
            if(Race(id))
            {
                var draft=LocalRoadDraft.New(id,now);
                maps.UnionWith(draft.Maps);
                for(int i=0;i<4;i++)
                {
                    uint map=draft.Maps.First(m=>Enumerable.Range(0,8).All(n=>draft.Map(n)!=m));
                    int position=Array.IndexOf(draft.Slots,-1)+1;
                    draft=draft.Pick(map,position,now);
                    Check.Throws<InvalidDataException>(()=>draft.Pick(map,position,now));
                    Check.Equal(204,LocalRoadModule.Board(draft).Length);
                }
                Check.Equal(8,draft.Turn);Check.Equal(8,draft.Slots.Distinct().Count());
                choices=draft.Slots;
            }
            for(int i=0;i<5;i++)
            {
                var maze=Maze(id,week+i,choices);
                Check.Equal(Start,maze.Start.MapId);
                Check.True(maze.DisableDrops&&maze.DisableClearReward&&maze.DisableExperience);
                Check.Equal(10,maze.Rooms.Length);
                Check.Equal(407004245u,maze.Rooms[^1].Monsters[0].Code);
                Check.True(maze.Rooms[^1].Monsters.Skip(1).All(m=>m.Dummy&&!m.BlocksRoom));
                maps.UnionWith(maze.Rooms.Skip(1).Select(r=>r.MapId));
            }
        }
        Check.Equal(78,maps.Count);
        var scores=new LocalRoadBook(week).Finish(Hero,Guid.NewGuid(),12000,0).Finish(Solo,Guid.NewGuid(),10000,0)
            .Finish(Match,Guid.NewGuid(),12000,11000).Finish(Duel,Guid.NewGuid(),12000,13000);
        Check.Equal(13,scores.Available());
        Check.Equal(1,scores.Duels);
        Check.Equal(0,scores.Current(week+1).Available());
        Check.Equal(1,scores.Current(week+1).Duels);
        Check.Equal(96,LocalRoadModule.Weekly(scores).Length);
        Check.Equal(368,LocalRoadModule.Lifetime(scores,1).Length);
        Check.Equal((byte)55,LocalEntryPackets.Login(10074,55,roadChannel:true)[3]);
        Check.Equal((byte)77,LocalEntryPackets.Login(10077,77,roadChannel:true)[3]);
        return Task.CompletedTask;
    }
    private static async Task Conversations()
    {
        // rod_s4_01 / 02: equivalent scripts without localized UI labels.
        static string Script(int npc,string prior="")=>
            "[grade]\n`[special]`\n[difficulty]\n`M`\n[npc index]\n400001348\n[complete npc index]\n"+npc+
            "\n[event]\n1\n[synchronization account quest]\n1\n[imagine level]\n100\n"+prior+
            "[job]\n`[all]`\n[grow type]\n-1\n[sub type]\n-1\n[level]\n100 10000\n[type]\n`[meet npc]`\n[int data]\n"+
            npc+"\n[/int data]\n[reward type]\n`[item]`\n[reward int data]\n0 100\n[/reward int data]\n[attribute]\n`not give exp quest`\n[/attribute]\n";
        var a=LocalQuestCatalog.Parse(Introduction,Script(400001348));
        var b=LocalQuestCatalog.Parse(Invitation,Script(400001349,"[pre required quest]\n8887\n[/pre required quest]\n"));
        Check.Equal(100u,a.GoldAward);
        Check.Equal(400001349,b.RoadMeeting);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(Invitation,Script(400001349)));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(Introduction,Script(400001350)));
        var catalog=new LocalGameplayRulesTests.QuestCatalog(a,b){Award=0};
        await using var f=await ActivityFixture.New("road-quest",(s,inner,clock)=>
            new LocalQuestsExecutor(s,catalog,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,inner));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Level=100},f.Assets,default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        async Task Quest(SessionCommand command,LocalGameplayStatus expected)
        {
            var result=(LocalGameplayOutcome)(await f.Session.SubmitAsync(command)).Outcome!;
            Check.True(result.Result==expected,result.Status+" "+result.Reason+" on "+command);
        }
        async Task Town(ushort town)
        {
            var old=f.Account.Selected!;
            var next=old with {Town=town,Area=1,Revision=old.Revision+1};
            using var save=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=next,Characters=[next]},false,default);
            save.Commit();await f.Reseed(save.Proposed);
        }
        if(f.Account.Selected is not {Town:38,Area:1})await Town(38);
        await Quest(new LocalQuestAcceptCommand(Invitation),LocalGameplayStatus.Rejected);
        await Quest(new LocalQuestAcceptCommand(Introduction),LocalGameplayStatus.Accepted);
        await Quest(new LocalQuestCompleteCommand(Introduction),LocalGameplayStatus.Rejected);
        await Quest(new LocalQuestTriggerCommand(Introduction,0,0),LocalGameplayStatus.Progressed);
        await Quest(new LocalQuestCompleteCommand(Introduction),LocalGameplayStatus.Completed);
        await Quest(new LocalQuestAcceptCommand(Invitation),LocalGameplayStatus.Accepted);
        await Quest(new LocalQuestTriggerCommand(Invitation,0,0),LocalGameplayStatus.Rejected);
        await Town(65);
        await Quest(new LocalQuestTriggerCommand(Invitation,0,0),LocalGameplayStatus.Progressed);
        await Quest(new LocalQuestCompleteCommand(Invitation),LocalGameplayStatus.Completed);
        Check.Equal(200L,(long)f.Assets.Gold);
    }
    private sealed class Talismans:ILocalTalismanCatalog
    {
        public LocalTalismanRules Rules {get;}=new([],[],[],[]);
        public LocalRuneBox? Box(uint template)=>null;
        public int EquipmentRarity(uint template)=>0;
    }
    private static async Task Run()
    {
        var items=new ActivityFixture.Templates(_=>false);
        await using var f=await ActivityFixture.New("road",(s,inner,clock)=>new LocalRoadExecutor(s,items,new Talismans(),new LocalRevivalExecutor(s,inner),clock));
        async Task<LocalRoadOutcome> Send(LocalRoadCommand command,string expected)
        {
            var result=(LocalRoadOutcome)(await f.Session.SubmitAsync(command)).Outcome!;
            Check.True(result.Status==expected,result.Status+" "+result.Reason+" on C"+command.Op);
            return result;
        }
        await Send(new(16,NormalChannel,Easy),"Rejected");
        var actor=f.Account.Selected!;
        actor=actor with {Level=100,Stats=new(actor.Stats.Values.SetItem("fame",8000)),
            Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=actor.Gameplay.Quests.Cleared.SetItem(8887,1).SetItem(8888,1)}}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,actor,f.Assets,default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        var old=f.Account.Selected!;
        var arrived=old with {Town=65,Area=1,Revision=old.Revision+1};
        using(var save=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=arrived,Characters=[arrived]},false,default))
        {save.Commit();await f.Reseed(save.Proposed);}
        await Send(new(16,TrialChannel,Easy),"Rejected");
        await Send(new(16,NormalChannel,Match),"Rejected");
        await Send(new(15,NormalChannel,Easy),"Selected");
        await Send(new(16,NormalChannel,Easy),"Entered");
        await Send(new(37,NormalChannel,Sequence:1),"Loaded");
        await Send(new(45,NormalChannel,Position:1),"Rejected");
        f.Time.Now=f.Time.Now.AddSeconds(8);
        await Send(new(45,NormalChannel,Position:1),"Moved");
        LocalRoadCommand Kill(ushort victim,byte reason=0)
        {
            var body=new byte[74];
            BitConverter.TryWriteBytes(body,(uint)victim);BitConverter.TryWriteBytes(body.AsSpan(4),actor.Id);
            body[68]=reason;
            return new(39,NormalChannel,Kill:new(victim,actor.Id,[..body]));
        }
        for(byte room=1;room<=9;room++)
        {
            ushort target=FirstActor(room);
            await Send(Kill(target),"Rejected");
            await Send(new(37,NormalChannel,Sequence:(ushort)(room+1)),"Loaded");
            await Send(Kill(target,7),"Rejected");
            await Send(Kill(FirstActor((byte)(room-1))),"Rejected");
            if(room==9)await Send(Kill((ushort)(target+1)),"Support");
            f.Time.Now=f.Time.Now.AddSeconds(2);
            await Send(Kill(target),room==9?"Cleared":"Advanced");
        }
        await Send(Kill(FirstActor(9)),"Rejected");
        await Send(new(46,NormalChannel),"Result");
        await Send(new(46,NormalChannel),"Rejected");
        Check.True(f.Document("dpl-road")!=null);
        var returned=await f.Session.SubmitAsync(new LocalDungeonReturnCommand());
        Check.True(returned.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned});
        await Send(new(1946,NormalChannel,Payload:[1,2]),"Rejected");
        await Send(new(1946,NormalChannel,Payload:[1,0]),"Claimed");
        await Send(new(1946,NormalChannel,Payload:[1,0]),"Rejected");
        Check.Equal(1,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
    }
}
