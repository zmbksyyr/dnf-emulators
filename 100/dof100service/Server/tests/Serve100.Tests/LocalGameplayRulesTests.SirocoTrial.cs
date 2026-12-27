using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private static async Task SirocoTrialMissions()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var catalog=new LocalQuestCatalog(pvf);
        catalog.Prepare([12312,8736,8737,8738,8739,8740,8741,8742,8743]);
        var parent=catalog.Get(8736)!;
        Check.True(parent is {Kind:LocalQuestKind.QuestClear,Subtype:-1,CanAbandon:false,Rewards:[{Template:490018170,Count:1}]});
        var f=await QuestCinematicTests.Fixture.Create("siroco-trials",catalog:catalog);
        var initial=f.Account.Selected!;
        await f.Save(initial with {Level=100});
        await f.Reject(new LocalQuestAcceptCommand(8736));
        await f.Save(f.Account.Selected! with {Gameplay=initial.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12312,1)}}});
        await f.Apply(new LocalQuestAcceptCommand(8736),LocalGameplayStatus.Accepted);
        var c=f.Account.Selected!;
        Check.Equal(8,c.Gameplay.Quests.Active.Count);
        Check.Equal(7u,LocalQuestsRules.Remaining(c,f.Assets,parent,catalog));
        await f.Reject(new LocalQuestAbandonCommand(8736));
        await f.Reject(new LocalQuestAbandonCommand(8742));
        await f.Reject(new LocalQuestCompleteCommand(8736));
        await f.Reject(new LocalQuestCompleteCommand(8737));
        await f.Reject(new LocalQuestTriggerCommand(8737,0,0){Sequence=7});
        var team=new LocalRaidState((68u<<16)|1,new(6,"guide",1,0,0,7))
            {Instance=Guid.NewGuid(),Timer=new(TimeProvider.System.GetTimestamp(),1,0),Siroco=new(true)};
        // 先做后面的子任务，证明此处没有套用普通主线的有序子目标。
        foreach(var (id,dungeon,map,code) in new (ushort,uint,uint,uint)[]
            {(8742,100000411,100001690,109012005),(8741,100000411,100001690,109012005),(8740,100000411,100001690,109012005),
             (8739,100000401,100001593,109012049),(8738,100000394,100001570,109012010),(8737,100000391,100001547,109012001)})
        {
            var q=catalog.Get(id)!;
            uint total=id>=8740?5u:10u;
            Check.Equal(total,c.Gameplay.Quests.Active[id].Remaining.Single());
            var room=new LocalDungeonRoom(0,0,map,[new(code,100,3)]);
            var definition=new LocalDungeonDefinition(dungeon,100,0,0,0,room);
            var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,c.Id,LocalDungeonPhase.Ready,LocalSirocoRun.Gate,[dungeon],definition)
                {Room=room,RunId=Guid.NewGuid(),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
            ImmutableHashSet<uint> cleared=id switch
            {
                >=8740=>[100000387,100000394,100000397,100000401,100000403,100000409,100000414,100000416],
                8739=>[100000387,100000394,100000397],
                _=>[100000387]
            };
            var raid=team with {Siroco=new(true){Cleared=cleared}};
            var signal=new LocalQuestTriggerCommand(id,0,0){Sequence=1};
            LocalCharacter Report(LocalQuestTriggerCommand callback,LocalDungeonState scene,LocalRaidState state)
                =>LocalSirocoTrials.Report(c,q,callback,catalog,scene,state);
            Check.Throws<InvalidDataException>(()=>Report(signal with {Increment=1},run,raid));
            Check.Throws<InvalidDataException>(()=>Report(signal with {Sequence=null},run,raid));
            Check.Throws<InvalidDataException>(()=>Report(signal,run with {DeadActors=[402]},raid));
            Check.Throws<InvalidDataException>(()=>Report(signal,run with {Room=room with {MapId=map+1}},raid));
            Check.Throws<InvalidDataException>(()=>Report(signal,run,raid with {TitleGmClear=true}));
            Check.Throws<InvalidDataException>(()=>Report(signal,run,raid with {Timer=LocalRaidTimer.Begin(TimeProvider.System)}));
            if(id==8742)
            {
                var ctx=f.Context();
                var snapshot=ctx.Snapshot with {Modules=ctx.Snapshot.Modules!.Add(typeof(LocalRaidState),raid).Add(typeof(LocalDungeonState),run)};
                async Task<LocalGameplayOutcome> Send()=>Commit(await f.Executor().ExecuteAsync(signal,ctx with {Snapshot=snapshot},default));
                var step=await Send();
                Check.Equal(LocalGameplayStatus.Progressed,step.Result);
                f.Account=step.Account;f.Assets=step.Assets!;
                await f.Reconnect(Guid.NewGuid());
                c=f.Account.Selected!;
            }
            else c=Report(signal,run,raid);
            Check.Equal(total-1,c.Gameplay.Quests.Active[id].Remaining.Single());
            Check.True(ReferenceEquals(c,Report(signal,run,raid)));
            for(ushort i=2;i<=total;i++)c=Report(signal with {Sequence=i},run,raid);
            Check.True(c.Gameplay.Quests.Cleared.ContainsKey(id)&&!c.Gameplay.Quests.Active.ContainsKey(id));
        }
        Check.Equal(1u,LocalQuestsRules.Remaining(c,f.Assets,parent,catalog));
        var end=team with {Siroco=new(true){Cleared=[100000401,100000411],LastRun=Guid.NewGuid()}};
        Check.True(ReferenceEquals(c,LocalQuestsRules.AdvanceRaid(c,end,100000401)));
        Check.True(ReferenceEquals(c,LocalQuestsRules.AdvanceRaid(c,end with {TitleGmClear=true},100000411)));
        for(int n=0;n<12;n++)
        {
            end=end with {Siroco=end.Siroco! with {LastRun=Guid.NewGuid()}};
            c=LocalQuestsRules.AdvanceRaid(c,end,100000411);
            Check.True(ReferenceEquals(c,LocalQuestsRules.AdvanceRaid(c,end,100000411)));
            if(n<11)Check.Equal((uint)(11-n),c.Gameplay.Quests.Active[8743].Remaining.Single());
        }
        Check.Equal(0u,LocalQuestsRules.Remaining(c,f.Assets,parent,catalog));
        await f.Save(c);
        uint[] rewards=[490018170,10095687,10095688,10095689,10095690,10302653,10163130,10163131,
            10163132,10163133,10163134,10163135,10302667,10099774,10099775,3262,490022958];
        var ordinary=new LocalPvfItemTemplates(pvf);
        ordinary.Prepare(rewards);
        var items=new LocalPvfItemTemplates(pvf);
        var commerce=new LocalCommerceCatalog(pvf);
        commerce.PrepareGiftBoxes(rewards,items);
        items.Prepare(rewards);
        foreach(uint id in rewards)
        {
            Check.True(ordinary.Get(id) is {} template&&template==items.Get(id)&&LocalItemRules.ValidTemplate(template),
                $"Quest item {id} needs the same intact template on startup and reload");
            Check.True(!commerce.GiftBoxUnavailableReasons.ContainsKey(id));
        }
        Check.True(items.Get(10302653) is {RelativeLifetimeSeconds:172800,StackLimit:1});
        Check.True(items.Get(10302667) is {FirstBagSlot:121});
        Check.True(items.Get(10095687) is {FirstBagSlot:65,MinimumLevel:15,StackLimit:1000});
        string remedy=pvf.ReadText(pvf.ReadCommerceIndex("stackable").Entries[10095687],1024*1024);
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(10095687,false,
            remedy.Replace("9595 9596","9595 9598",StringComparison.Ordinal),items.Get(10095687)!.ResourceHash));
        var box=commerce.FindGiftBox(490018170)!;
        var jars=new LocalPvfLotteryCatalog(pvf);
        Check.Equal(3,jars.Prepare([490018171,490018172,490018173]));
        Check.True(box is {SelectionCount:1,Categories:[{UnavailableReason:null,Rewards.Length:3}]});
        foreach(var choice in box.Categories.Single().Rewards)
        {
            Check.True(choice is {Template:not null,Count:1,UnavailableReason:null});
            Check.True(jars.FindLottery(choice.TemplateId)?.Gift.Template==choice.Template);
        }
        var blade=commerce.FindGiftBox(490022958)!;
        Check.True(blade is {SelectionCount:1,Categories.Length:3,Template.ResourceExpiration:int.MaxValue});
        var now=DateTimeOffset.UtcNow;
        var gift=LocalGiftBoxRules.Grant(blade.Template,1,now);
        var before=f.Assets with {Items=[new(Guid.NewGuid(),gift.Template,1,0,65,gift.Attributes,gift.Raw119,[])]};
        int equipment=0;
        foreach(var category in blade.Categories)
        foreach(var choice in category.Rewards)
        {
            var chosen=LocalGiftBoxRules.Plan(f.Account,before,65,[new(choice.TemplateId,0)],blade,now,category.Index,category.SubIndex);
            var child=chosen.Assets.Items.Single();
            Check.True(child.Template.TemplateId==choice.TemplateId&&child.Attributes.ExpiresAt==int.MaxValue);
            var sub=commerce.FindGiftBox(choice.TemplateId)!;
            Check.True(sub is {RandomUse:true,SetDisjointInstanceType:true,RandomPools.Length:1});
            equipment+=sub.RandomPools.Single().Entries.Length;
            var ready=before with {Items=[child with {InstanceId=Guid.NewGuid()}]};
            var opened=LocalGiftBoxRules.Plan(f.Account,ready,child.Slot,[],sub,now,random:_=>0);
            Check.True(LocalItemRules.All(opened.Assets).Single().Attributes is {DisjointRestricted:true,ExpiresAt:int.MaxValue});
        }
        Check.Equal(113,equipment);
        var executor=new LocalQuestsExecutor(f.Store,catalog,new ProgressionCatalog(),items.Get,new FoundationExecutor());
        for(int i=0;i<2;i++)
        {
            var result=Commit(await executor.ExecuteAsync(new LocalQuestCompleteCommand(8736),f.Context(),default));
            Check.True(result.Result==LocalGameplayStatus.Completed,result.Reason??"Missing Siroco trial reward");
            f.Account=result.Account;f.Assets=result.Assets!;
            Check.Equal(1u,f.Assets.Items.Single(item=>item.Template.TemplateId==490018170).Count);
        }
    }
}
