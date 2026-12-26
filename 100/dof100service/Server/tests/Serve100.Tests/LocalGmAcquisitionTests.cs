using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalGmAcquisitionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM late mail prepares gift rewards and consumes lottery materials without a startup rescan",LateUses);
        yield return("GM zero durability weapons retain resource zero while other invalid equipment remains rejected",ZeroDurability);
        yield return("GM timed intact sources retain expiry on replay and pet consumables use their real container",TimedSources);
        foreach(var test in ZeroDurabilityMigrationTests.Cases())yield return test;
    }
    private static async Task LateUses()
    {
        static (string,byte[],int) Entry(string path,string body)=>(path,System.Text.Encoding.ASCII.GetBytes(body),0);
        const string common="[attach type]\n`[account]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n";
        string path=ResourceCacheTests.Write("gm-late-use",
            Entry("list/equipment.lst","501 `equipment/reward.equ`\n"),
            Entry("list/stackable.lst","601 `stackable/box.stk`\n602 `stackable/token.stk`\n603 `stackable/jar.stk`\n604 `stackable/gold.stk`\n605 `stackable/bad.stk`\n"),
            Entry("equipment/reward.equ","[equipment type]\n`[weapon]`\n[durability]\n45\n"+common),
            Entry("stackable/box.stk",common+"[stackable type]\n`[booster selection]` 0\n[booster category num]\n0\n[booster selection num]\n1\n"
                +"[booster select category]\n0 0\n[etc]\n602 2\n[/etc]\n[/booster select category]\n"),
            Entry("stackable/token.stk",common+"[stackable type]\n`[material]` 0\n"),
            Entry("stackable/jar.stk",common+"[stackable type]\n`[upgradable legacy]` 1\n[lottery use need item]\n602 2\n[int data]\n501 100 1\n[/int data]\n"),
            Entry("stackable/gold.stk",common+"[stackable type]\n`[upgradable legacy]` 0\n[int data]\n0 100 300\n[/int data]\n"),
            Entry("stackable/bad.stk",common+"[stackable type]\n`[upgradable legacy]` 1\n[int data]\n501 100 2\n[/int data]\n"));
        using var provider=new PvfResourceProvider(path);
        var lottery=new LocalPvfLotteryCatalog(provider);
        lottery.Prepare([501,602,603]);
        Check.True(!lottery.Prepared(501)&&!lottery.Prepared(602)&&lottery.Prepared(603));
        var items=new LocalPvfItemTemplates(provider);var commerce=new LocalCommerceCatalog(provider);
        commerce.PrepareGiftBoxes([],items);
        Check.True(commerce.EnsureGiftBox(602) is null&&commerce.FindLottery(602) is null);
        Check.True(items.Get(602) is null&&commerce.FindGiftBox(601) is null);
        items.PrepareGm(601);
        var box=commerce.FindGiftBox(601)!;Check.True(box is not null);
        Check.Equal(602u,box!.Categories.Single().Rewards.Single().Template!.TemplateId);
        Check.True(items.Get(602) is {FirstBagSlot:121});
        items.PrepareGm(603);items.PrepareGm(604);items.PrepareGm(605);
        Check.True(items.Get(501) is {Kind:LocalItemKind.Weapon});
        Check.True(commerce.FindGoldPot(604) is {TotalWeight:100});
        Check.True(items.GetGm(605) is not null&&commerce.FindLottery(605) is null&&commerce.LotteryUnavailable.ContainsKey(605));
        var prepared=items.PreparedTemplateIds;items.PrepareGm(603);items.PrepareGm(601);
        Check.True(ReferenceEquals(prepared,items.PreparedTemplateIds)&&ReferenceEquals(box,commerce.EnsureGiftBox(601)));
        var f=await QuestCinematicTests.Fixture.Create("gm-late-use");
        var now=DateTimeOffset.UtcNow;
        async Task Grant(LocalItemTemplate template,uint count)
        {
            var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(template,count,now)],new());
            using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        await Grant(items.GetGm(603)!,1);
        ushort slot=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==603).Slot;
        Check.Throws<InvalidDataException>(()=>LocalLotteryRules.Plan(f.Account,f.Assets,new(1,slot),commerce,now,_=>0));
        await Grant(items.Get(602)!,2);
        var result=LocalLotteryRules.Plan(f.Account,f.Assets,new(1,slot),commerce,now,_=>0);
        Check.Equal(501u,LocalItemRules.All(result.Assets).Single().Template.TemplateId);
    }
    private static Task ZeroDurability()
    {
        const string text="[equipment type]\n`[weapon]`\n[usable job]\n`[all]`\n[durability]\n0\n";
        var item=LocalPvfItemTemplates.ParseGm(33900,true,text,new string('A',64))!;
        Check.Equal((ushort)0,item.MaximumDurability);Check.True(LocalItemRules.ValidTemplate(item));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.ParseGm(33900,true,text.Replace("\n0\n","\n-1\n"),new string('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.ParseGm(33900,true,text.Replace("[weapon]","[coat]"),new string('A',64)));
        return Task.CompletedTask;
    }
    private static async Task TimedSources()
    {
        var f=await LocalGmGameTests.New("timed-acquisition");
        var now=new DateTimeOffset(2026,10,20,12,0,0,TimeSpan.FromHours(8));
        const string definition="[usable job]\n`[all]`\n[minimum level]\n60\n[attach type]\n`[account]`\n[stackable type]\n`[teleport potion]` 0\n[usable period]\n1\n";
        const string title="[equipment type]\n`[title name]`\n[title expiry date]\n";
        var timedTitle=LocalPvfItemTemplates.ParseGm(900000,true,title+"`2027-01-01 00:00:00`\n",new string('F',64))!;
        // 普通物品的 PVF 固定截止日期统一延至客户端上限，相对期限仍从发放时起算。
        Check.Equal((long)int.MaxValue,timedTitle.ResourceExpiration!.Value);
        Check.Equal(0U,timedTitle.RelativeLifetimeSeconds);
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.ParseGm(900000,true,title+"1\n",new string('F',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.ParseGm(900000,true,"[equipment type]\n`[title name]`\n[usable period after unsealing]\n7\n",new string('F',64)));
        var template=LocalPvfItemTemplates.ParseGm(490701707,false,definition,new string('D',64))!;
        Check.True(template.ResourceExpiration is null);
        Check.Equal(86400U,template.RelativeLifetimeSeconds);
        var pet=LocalPvfItemTemplates.ParseGm(10000002,false,definition.Replace("[teleport potion]","[creature expitem]"),new string('E',64))!;
        var executor=new LocalGmExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),id=>id==template.TemplateId?template:id==pet.TemplateId?pet:null,
            new LocalGmPolicy(["local"]),new FoundationExecutor(),clock:()=>now);
        async Task<LocalGmOutcome> Run(LocalGmCommand c)=>(LocalGmOutcome)f.Apply(await executor.ExecuteAsync(c,f.Context,default)).Outcome!;
        var command=new LocalGmCommand("//item 490701707 111",Guid.NewGuid().ToString("N"));
        Check.Equal(LocalGmStatus.Granted,(await Run(command)).Result);
        var row=f.Assets.Items.Single();var before=f.Assets;
        Check.Equal(111U,row.Count);Check.Equal(now.AddDays(1).ToUnixTimeSeconds(),row.Attributes.ExpiresAt!.Value);
        Check.Equal(row.Attributes.ExpiresAt.Value,(long)BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4)));
        now=now.AddDays(2);Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);await f.ColdUnchanged(before);
        var feed=new LocalGmCommand("//item 10000002 7",Guid.NewGuid().ToString("N"));
        var granted=await Run(feed);Check.Equal(LocalGmStatus.Granted,granted.Result);Check.True(!granted.RefreshSpecialAssets);
        var food=f.Assets.Items.Single(i=>i.Template.TemplateId==pet.TemplateId);
        Check.Equal((byte)7,food.Location);Check.Equal((ushort)216,food.Slot);
        Check.Equal(LocalGmStatus.Replay,(await Run(feed)).Result);
        await f.ColdUnchanged(f.Assets);
    }
}
