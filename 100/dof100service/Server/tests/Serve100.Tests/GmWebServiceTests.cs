using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class GmWebServiceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM web equipment types use canonical frontend codes",EquipmentTypes);
        yield return("GM web quest chain closures follow prerequisites dependencies and children",QuestClosures);
        yield return("GM web package job masks keep the all-jobs sentinel and single-job bits",PackageJobs);
        yield return("GM web item job labels convert to the frontend class mask",JobMasks);
    }

    private static Task EquipmentTypes()
    {
        Check.Equal("weapon",GmWebService.EquipmentType("equipment/weapon/sword/sword.equ"));
        Check.Equal("coat",GmWebService.EquipmentType("equipment/character/common/jacket/cloth/sht_ragcloth.equ"));
        Check.Equal("pants",GmWebService.EquipmentType("equipment/character/common/pants/foo.equ"));
        Check.Equal("shoes",GmWebService.EquipmentType("equipment/character/common/shoes/foo.equ"));
        Check.Equal("shoulder",GmWebService.EquipmentType("equipment/character/common/shoulder/foo.equ"));
        Check.Equal("waist",GmWebService.EquipmentType("equipment/character/common/belt/foo.equ"));
        Check.Equal("magic stone",GmWebService.EquipmentType("equipment/character/common/magicstone/foo.equ"));
        Check.Equal("hat avatar",GmWebService.EquipmentType("equipment/character/common/avatar/cap/foo.equ"));
        Check.Equal("aurora avatar",GmWebService.EquipmentType("equipment/character/common/avatar/aura/foo.equ"));
        Check.Equal("title name",GmWebService.EquipmentType("equipment/character/common/title/foo.equ"));
        Check.Equal("creature",GmWebService.EquipmentType("equipment/creature/faras.equ"));
        return Task.CompletedTask;
    }

    private static Task QuestClosures()
    {
        var root=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc) with
            {Required=[],Children=ImmutableArray.Create<ushort>(104)};
        var child=LocalQuestCatalog.Parse(101,LocalGameplayRulesTests.MeetNpc) with {Required=[[100]]};
        var grandchild=LocalQuestCatalog.Parse(102,LocalGameplayRulesTests.MeetNpc) with {Required=[[101]]};
        var sibling=LocalQuestCatalog.Parse(103,LocalGameplayRulesTests.MeetNpc) with {Required=[[100]]};
        var parentChild=LocalQuestCatalog.Parse(104,LocalGameplayRulesTests.MeetNpc) with {Parent=100};
        var catalog=new LocalGameplayRulesTests.QuestCatalog(root,child,grandchild,sibling,parentChild);
        Check.True(GmWebService.PrerequisiteClosure(catalog,[102]).ToHashSet().SetEquals(new ushort[]{100,101,102}));
        Check.True(GmWebService.DependentClosure(catalog,[100]).ToHashSet().SetEquals(new ushort[]{100,101,102,103,104}));
        Check.True(GmWebService.PrerequisiteClosure(catalog,[104]).ToHashSet().SetEquals(new ushort[]{100,104}));
        return Task.CompletedTask;
    }

    private static Task PackageJobs()
    {
        Check.True(GmWebService.PackageJobs(ushort.MaxValue).SequenceEqual(["[all]"]));
        Check.True(GmWebService.PackageJobs(0).SequenceEqual(["[all]"]));
        Check.True(GmWebService.PackageJobs(1).SequenceEqual(["鬼剑士（男）"]));
        Check.True(GmWebService.PackageJobs(0b101).SequenceEqual(["鬼剑士（男）","神枪手（男）"]));
        return Task.CompletedTask;
    }

    private static Task JobMasks()
    {
        Check.Equal(ushort.MaxValue,GmWebService.JobMask("all"));
        Check.Equal((ushort)1,GmWebService.JobMask("swordman"));
        Check.Equal((ushort)5,GmWebService.JobMask("swordman,gunner"));
        Check.Equal((ushort)0,GmWebService.JobMask("unknown"));
        return Task.CompletedTask;
    }
}
