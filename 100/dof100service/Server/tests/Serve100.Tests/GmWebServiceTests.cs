using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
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
        yield return("GM web CERA increment requires one bounded amount and replays unchanged across balance changes",CeraIncrement);
        yield return("GM web wallet and level results require confirmed readback and report online constraints",AdjustmentResults);
        yield return("GM web readiness follows the local operator policy",WebReadiness);
    }

    private static async Task CeraIncrement()
    {
        var requestId=Guid.NewGuid();
        static LocalGmWalletGrantCommand? Parse(object body)=>GmWebService.CeraIncrement(JsonSerializer.SerializeToElement(body),"local",1);
        foreach(var invalid in new object[]
        {
            new {amount=1},new {amount=1,requestId=Guid.Empty},new {amount=1,requestId="invalid"},
            new {amount=1,value=0,requestId},new {amount=0,requestId},new {amount=-1,requestId},
            new {amount=0.5,requestId},new {amount="1",requestId},new {amount=2147483648L,requestId}
        })Check.True(Parse(invalid) is null);
        var fixture=await LocalGmGameTests.New("web-cera");
        var executor=fixture.Executor();
        async Task<LocalGmStatus> Run(object body)
            =>((LocalGmOutcome)fixture.Apply(await executor.ExecuteAsync(Parse(body)!,fixture.Context,default)).Outcome!).Result;

        var increment=new {amount=50,requestId};
        var before=fixture.Assets;
        Check.Equal(LocalGmStatus.Granted,await Run(increment));
        Check.Equal(LocalGmStatus.Granted,await Run(new {amount=20,requestId=Guid.NewGuid()}));
        var committed=fixture.Assets;
        Check.Equal(before.Cera+70,committed.Cera);
        Check.Equal(before.Gold,committed.Gold);
        Check.Equal(before.Receipts.Count+2,committed.Receipts.Count);
        Check.Equal(LocalGmStatus.Replay,await Run(increment));
        Check.Equal(LocalGmStatus.Rejected,await Run(new {amount=51,requestId}));
        Check.Equal(LocalGmStatus.Rejected,await Run(new {amount=int.MaxValue,requestId=Guid.NewGuid()}));
        await fixture.ColdUnchanged(committed);
    }

    private static JsonElement Response(IResult result,int expected)
    {
        Check.Equal<int?>(expected,((IStatusCodeHttpResult)result).StatusCode);
        return JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
    }

    private static Task AdjustmentResults()
    {
        var id=Guid.NewGuid();
        foreach(string status in new[]{"Granted","Replay"})
        {
            Response(GmWebService.WalletResult("cera",new(status,id)),503).GetProperty("error");
            Response(GmWebService.LevelResult(new(status,id)),503).GetProperty("error");
            Response(GmWebService.WalletResult("cera",new(status,id,CurrentCera:200,ReadBack:true)),200).GetProperty("message");
            Response(GmWebService.LevelResult(new(status,id,Level:50,ReadBack:true)),200).GetProperty("message");
        }
        Response(GmWebService.LevelResult(new("Unchanged",id,Level:50)),200);
        Response(GmWebService.LevelResult(new("Forbidden",id)),403);
        var offline=GmWebService.WalletResult("cera",new("Rejected",id,"Exactly one selected online owner is required for the target"));
        Check.True(Response(offline,409).GetProperty("error").GetString()!.Contains("选中目标角色"));
        var loading=GmWebService.LevelResult(new("Rejected",id,"GM progression changes require a ready town owner"));
        Check.True(Response(loading,409).GetProperty("error").GetString()!.Contains("城镇"));
        return Task.CompletedTask;
    }

    private static Task WebReadiness()
    {
        foreach(bool authorized in new[]{false,true})
        {
            using var service=new LocalGmOperatorService(Program.Work,new LocalGmPolicy(authorized?["local"]:[]),
                NullLogger<LocalGmOperatorService>.Instance);
            var status=Response(GmWebService.WebStatus(true,service.LocalGmEnabled),200);
            Check.Equal(authorized,status.GetProperty("onlineAdminReady").GetBoolean());
            Check.Equal(authorized,status.GetProperty("onlineMailReady").GetBoolean());
            Check.Equal(authorized,string.IsNullOrEmpty(status.GetProperty("message").GetString()));
        }
        return Task.CompletedTask;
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
