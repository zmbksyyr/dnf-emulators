using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private static Task SideNpcConversations()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        ushort[] ids=[6880,4391,4539,2002,2900,6080,5783,10104,10106,10108,10110,6081,10112,2888,6050,6924];
        var catalog=new LocalQuestCatalog(pvf);
        catalog.Prepare(ids.Concat(new ushort[]{5782,10103,10105,10107,10109,6045,3604}));
        foreach(ushort id in ids)
        {
            var q=catalog.Get(id)!;
            Check.True(q.UnsupportedReason is null&&LocalQuestsRules.IsSideConversation(q),$"{id} {q.UnsupportedReason}");
            Check.True(q.Rewards.IsEmpty&&q.RewardRows.IsEmpty&&q.SelectionRewardRows.IsEmpty);
            _=catalog.ExperienceReward(q,q.MinimumLevel);
            var hero=TownRouteCatalogTests.Character(q.MinimumLevel,q.Required.SelectMany(group=>group).ToArray());
            hero=hero with {Gameplay=hero.Gameplay with {Initialized=true},Job=(byte)(id==6924?15:0)};
            if(id==6924)Check.True(LocalQuestsRules.AcceptanceIssue(hero with {Job=0},q,catalog) is not null);
            var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,hero.Id,hero.Revision,[]);
            var active=LocalQuestsRules.Accept(hero,assets,q,catalog);
            var wrong=LocalQuestsRules.Trigger(active,assets,q,0,0,catalog);
            Check.Equal(1u,LocalQuestsRules.Remaining(wrong,assets,q,catalog));
            (int town,int area)=id switch {2888=>(31,1),6050 or 6081=>(54,1),6924=>(6,0),10112=>(35,0),_=>(89,0)};
            active=active with {Town=(ushort)town,Area=(ushort)area};
            foreach(byte trigger in new byte[]{0,0x10,0x20})
            {
                var met=LocalQuestsRules.Trigger(active,assets,q,trigger,0,catalog,hasExplicitTrigger:trigger!=0);
                Check.True(met.Gameplay.Quests.Active[id].NpcMet);
                Check.Equal(0u,LocalQuestsRules.Remaining(met,assets,q,catalog));
                Check.True(ReferenceEquals(met,LocalQuestsRules.Trigger(met,assets,q,0,0,catalog)));
            }
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(active,assets,q,0,1,catalog));
        }
        return Task.CompletedTask;
    }
}
