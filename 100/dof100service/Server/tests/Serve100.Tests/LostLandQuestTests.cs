using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LostLandQuestTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Lost Land quest captive report requires native object shape",Object);
        yield return("Lost Land quest thirteen side objectives share the character and quest bag through town hand-in",Chain);
    }

    private static Task Object()
    {
        var body=new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(body,LocalLostLandQuests.Captive);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),ushort.MaxValue);
        body[37]=1;
        Check.True(LocalLostLandQuests.ObjectReport(body));
        Check.True(!LocalLostLandQuests.ObjectReport(body.AsSpan(0,69)));
        foreach(int index in new[]{0,4,6,35,37})
        {
            body[index]^=1;
            Check.True(!LocalLostLandQuests.ObjectReport(body));
            body[index]^=1;
        }
        return Task.CompletedTask;
    }

    // The native objective rows matter independently of their loot boxes.
    // Keep this fixture independent of the large commerce warm-up.
    internal static ILocalQuestCatalog Catalog()
    {
        LocalQuestDefinition Q(ushort id,ushort prior,byte level,LocalQuestKind kind,ImmutableArray<int> rows,
            ImmutableArray<LocalQuestItemRequirement> materials=default,params uint[] sources)
            =>new LocalQuestDefinition(id,kind,-1,rows,new string('B',64),level,255,-1,-1,-1,"side",0,
                prior==0?[]:[[prior]],[],[],[],[],[],materials.IsDefault?[]:materials,[],null)
            {
                DestinationDungeons=id==13601?[]:[4000],
                DropRules=sources.Select(code=>new LocalQuestDropRule(code,1,4000,-1,materials[0].Template,1,100,1)).ToImmutableArray()
            };
        return new LocalGameplayRulesTests.QuestCatalog(
            Q(13601,0,25,LocalQuestKind.MeetNpc,[146]),
            Q(13613,13601,25,LocalQuestKind.Seeking,[10092844,30],[new(10092844,30)]),
            Q(13602,13613,25,LocalQuestKind.HuntEnemy,[4000,-1,37080,3,1]),
            Q(13603,13602,25,LocalQuestKind.HuntEnemy,[4000,-1,69646,1,1]),
            Q(13604,13613,25,LocalQuestKind.Seeking,[10092741,1,10092764,1],[new(10092741,1),new(10092764,1)]),
            Q(13605,13604,25,LocalQuestKind.HuntEnemy,[4000,-1,69584,1,1,4000,-1,69591,1,1]),
            Q(13606,13613,35,LocalQuestKind.HuntEnemy,[4000,-1,69635,1,4,4000,-1,69636,1,4]),
            Q(13607,13606,35,LocalQuestKind.Seeking,[10093080,1],[new(10093080,1)],69625),
            Q(13608,13613,45,LocalQuestKind.HuntEnemy,[4000,-1,59816,1,1]),
            Q(13609,13608,45,LocalQuestKind.MeetNpc,[1052]),
            Q(13610,13613,55,LocalQuestKind.HuntEnemy,[4000,-1,59807,1,1]),
            Q(13611,13610,55,LocalQuestKind.Seeking,[10093079,1],[new(10093079,1)],69619),
            Q(13612,13613,55,LocalQuestKind.Seeking,[10093078,1],[new(10093078,1)],69667,69668,69669))
            {Award=0};
    }

    private static LocalItemTemplate Item(uint id)
    {
        ushort first=(ushort)(id==10092844?121:id is 10092741 or 10092764?65:177);
        return new(id,LocalItemKind.Stackable,first,(ushort)(first+55),ushort.MaxValue,999,0,1,1,new string('A',64));
    }

    private static LocalLostLandRun Travel(LocalAccountSnapshot account,LocalLostLandRun from,uint map)
    {
        var queue=new Queue<LocalLostLandRun>();queue.Enqueue(from);
        var seen=new HashSet<uint>{from.Room.MapId};
        while(queue.TryDequeue(out var run))
        {
            if(run.Room.MapId==map)return run;
            foreach(var next in run.Exits.Where(room=>seen.Add(room.MapId)))
            {
                var moved=run.Move(account,run.Visit,new(next.X,next.Y));
                queue.Enqueue(moved.Load(account,moved.Visit));
            }
        }
        throw new InvalidDataException($"Unreachable Lost Land objective {map}");
    }

    private static async Task Chain()
    {
        var quests=Catalog();var f=await QuestCinematicTests.Fixture.Create("land-quests",catalog:quests);
        await f.Save(f.Account.Selected! with {Level=55});
        async Task Save(LocalCharacter character,LocalAssetsSnapshot next)
        {
            using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,next,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        Task Accept(ushort id)=>f.Apply(new LocalQuestAcceptCommand(id),LocalGameplayStatus.Accepted);
        Task Complete(ushort id)=>f.Apply(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
        Task Give(uint id,uint count)=>Save(f.Account.Selected!,LocalAssetMutations.PlanGrant(f.Account,f.Assets,
            new LocalAssetGrant(Item(id),count,new(0,0))));
        uint Remaining(ushort id)=>LocalQuestsRules.Remaining(f.Account.Selected!,f.Assets,quests.Get(id)!,quests);
        LocalCharacter Talk(ushort id,LocalLostLandRun? room=null,byte increment=0)
            =>LocalLostLandQuests.Talk(f.Account,f.Assets,room,new(id,0,increment),quests);

        await f.Reject(new LocalQuestAcceptCommand(13613));
        await Accept(13601);Check.Throws<InvalidDataException>(()=>Talk(13601));
        await f.Position(40,0,845,155);
        Check.Throws<InvalidDataException>(()=>Talk(13601,increment:1));
        await f.Save(Talk(13601));await Complete(13601);
        await Accept(13613);await Give(10092844,29);await f.Reject(new LocalQuestCompleteCommand(13613));
        await Give(10092844,1);await Complete(13613);
        Check.True(!f.Assets.Items.Any(item=>item.Template.TemplateId==10092844));
        await Accept(13604);await Give(10092741,1);Check.Equal(2u,Remaining(13604));
        await Give(10092764,1);await Complete(13604);
        foreach(ushort id in new ushort[]{13602,13605,13606,13608,13610,13612})await Accept(id);
        await f.Reject(new LocalQuestAcceptCommand(13611));

        Guid runId=Guid.NewGuid();
        await Save(f.Account.Selected!,LocalLostLandAdmission.PlanEntry(f.Account,f.Assets,runId,
            new(2026,12,22,7,0,0,TimeSpan.FromHours(8)),new(LocalChannelKind.Town,true),true));
        var run=LocalLostLandAdmission.Open(f.Account,f.Assets,runId);
        run=run.Load(f.Account,run.Visit);
        async Task Defeat(uint map,uint code,uint drop=0)
        {
            run=Travel(f.Account,run,map);
            ushort actor=code==LocalLostLandQuests.Captive?LocalLostLandQuests.Captive:
                run.Living.First(pair=>pair.Value.Code==code).Key;
            var planned=LocalLostLandQuests.Kill(f.Account,f.Assets,run,actor,quests,Item);
            Check.Equal(drop,planned.Drop.Grants.SingleOrDefault()?.Template.TemplateId??0u);
            var key=LocalLostLandQuests.Key(run,actor);
            var assets=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],planned.Drop.Grants,new(),
                new(key,"{}","{}"),planned.Character);
            await Save(planned.Character,assets);
            Check.Throws<InvalidDataException>(()=>LocalLostLandQuests.Kill(f.Account,f.Assets,run,actor,quests,Item));
            run=planned.Run;
        }
        Check.Throws<InvalidDataException>(()=>LocalLostLandQuests.Kill(f.Account,f.Assets,run,37080,quests,Item));
        await Defeat(11211,37080);await Complete(13602);await Accept(13603);
        await Defeat(11219,69646);await Complete(13603);
        await Defeat(38045,69584);Check.Equal(512u,Remaining(13605));
        await Defeat(38047,69591);await Complete(13605);
        for(int i=0;i<4;i++)await Defeat(38005,69635);
        Check.Equal(2048u,Remaining(13606));
        for(int i=0;i<4;i++)await Defeat(38005,69636);
        await Complete(13606);await Accept(13607);await Defeat(38000,69625,10093080);await Complete(13607);
        await Defeat(38058,59816);await Complete(13608);await Accept(13609);
        Check.Throws<InvalidDataException>(()=>Talk(13609));Check.Throws<InvalidDataException>(()=>Talk(13609,run));
        run=Travel(f.Account,run,LocalLostLandRun.Doctor);await f.Save(Talk(13609,run));
        await Defeat(11224,59807);await Complete(13610);await Accept(13611);
        await Defeat(38062,69660);await Defeat(11232,69619,10093079);await Defeat(11232,69704);
        await Defeat(run.Tower,69667+run.Tower-11247,10093078);
        await f.Reconnect(Guid.NewGuid());
        Check.Throws<LocalEntryLeaseException>(()=>LocalLostLandQuests.Kill(f.Account,f.Assets,run,804,quests,Item));
        await Complete(13609);await Complete(13612);await Complete(13611);
        Check.True(quests.All.All(q=>f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(q.Id)));
        Check.True(!f.Assets.Items.Any(item=>item.Template.TemplateId is >=10093078 and <=10093080));
    }
}
