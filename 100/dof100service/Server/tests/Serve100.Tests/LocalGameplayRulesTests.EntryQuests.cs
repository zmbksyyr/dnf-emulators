using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private static Task DungeonEntryQuests()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare();
        var now=DateTimeOffset.Parse("2026-12-26T04:00:00Z");
        LocalCharacter Actor(byte level,params ushort[] cleared)
        {
            var c=TownRouteCatalogTests.Character(level,cleared);
            return c with {Gameplay=c.Gameplay with {Initialized=true}};
        }
        LocalCharacter Enter(LocalCharacter c,uint dungeon,uint seed=0)=>LocalDungeonEntryQuests.Apply(c,catalog,dungeon,0,seed,now);
        var progression=new LocalProgressionCatalog(resources);progression.Prepare([]);
        var auto=catalog.All.Where(q=>q.Grade=="automission").ToArray();
        Check.Equal(151,auto.Length);
        foreach(var q in auto)
        {
            var c=Actor(q.MinimumLevel);
            Check.True(LocalQuestsRules.AcceptanceIssue(c,q,catalog) is not null);
            var next=Enter(c,(uint)q.Data[0]);
            Check.True(next.Gameplay.Quests.Active.TryGetValue(q.Id,out var active)&&active.Remaining is [1],$"auto {q.Id}");
            var level=next.Level;
            var required=progression.ThresholdForNext(level)-progression.ThresholdForNext((byte)(level-1));
            Check.Equal((uint)(required*q.LevelExperiencePercent/100),catalog.ExperienceReward(q,level));
            Check.True(ReferenceEquals(next,Enter(next,(uint)q.Data[0])));
            Check.True(!Enter(Actor(100),(uint)q.Data[0]).Gameplay.Quests.Active.ContainsKey(q.Id));
        }
        Check.Equal(12,catalog.All.Count(q=>q.Grade=="auto daily mission"));
        var snow=Enter(Actor(40),40);
        Check.True(snow.Gameplay.Quests.Active[13031].Remaining is [100,3]);
        Check.True(!Enter(Actor(48),40).Gameplay.Quests.Active.ContainsKey(13031));
        Check.True(Enter(Actor(48,3280),40).Gameplay.Quests.Active.ContainsKey(13031));
        Check.True(!Enter(Actor(48,3280,3332),40).Gameplay.Quests.Active.ContainsKey(13031));
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,snow.Id,snow.Revision,[]);
        LocalCharacter Kill(LocalCharacter c,string key,int dungeon,bool boss)=>LocalQuestsRules.AdvanceDungeon(c,assets,
            new(key,dungeon,LocalQuestDungeonEventKind.MonsterKilled,123){Boss=boss},catalog);
        snow=Kill(snow,"foreign",61,true);
        snow=Kill(snow,"normal",40,false);
        snow=Kill(snow,"boss",41,true);
        snow=Kill(snow,"boss",41,true);
        Check.True(snow.Gameplay.Quests.Active[13031].Remaining is [98,2]);
        var done=LocalQuestsRules.MarkCompleted(snow,catalog.Get(13031)!);
        Check.True(!Enter(done,40).Gameplay.Quests.Active.ContainsKey(13031));
        now=now.AddDays(1);
        Check.True(Enter(done,40).Gameplay.Quests.Active[13031].Remaining is [100,3]);
        Check.Equal(10,catalog.EntryOffers(7322)!.Draw.Length);
        var draw=Enter(Actor(93,6050),7322);
        var one=draw.Gameplay.Quests.Active.Keys.Single(id=>id is >=6051 and <=6060);
        Check.Equal(one,Enter(draw,7322,6).Gameplay.Quests.Active.Keys.Single(id=>id is >=6051 and <=6060));
        Check.True(!Enter(Actor(93),7322).Gameplay.Quests.Active.Keys.Any(id=>id is >=6051 and <=6060));
        Check.True(LocalQuestsRules.AcceptanceIssue(Actor(89,3944),catalog.Get(6250)!,catalog) is null);
        Check.True(LocalQuestsRules.AcceptanceIssue(Actor(89,3944,3989),catalog.Get(6250)!,catalog) is not null);
        var selection=catalog.Get(6392)!;
        Check.Equal(3,selection.SelectionRewardRows.Length);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Rewards(snow,selection));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Rewards(snow,selection,3));
        Check.Equal(10160468U,LocalQuestsRules.Rewards(snow,selection,1).Single().Template);
        Check.Equal(LocalQuestKind.MeetNpc,catalog.Get(8660)!.Kind);
        var descent=catalog.Get(8775)!;
        Check.True(descent.TownCinematicTarget is {Movie:400000067,Town:47,Area:1},descent.UnsupportedReason??"Missing Aeterna cinematic");
        var viewer=LocalQuestsRules.Accept(Actor(100,8751,8774) with {Town=47,Area=7},assets,descent,catalog);
        Check.Equal(1U,LocalQuestsRules.Remaining(viewer,assets,descent,catalog));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(viewer with {Town=6},assets,descent,0,0,catalog));
        var seen=LocalQuestsRules.Trigger(viewer,assets,descent,0,0,catalog);
        Check.Equal(0U,LocalQuestsRules.Remaining(seen,assets,descent,catalog));
        return Task.CompletedTask;
    }
}
