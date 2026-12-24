using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class ClientEffectPotionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Client-effect potion ignores purchase metadata and keeps cooldown level and dungeon scope",Resources);
        yield return("Client-effect potion rejects fields the server has to own",Rejected);
        yield return("Client-effect potion debits once and is refused outside its dungeons",Use);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Client-effect potion matching PVF everyday items are usable",Actual);
    }
    private const string Boost="[appendage group]\n3\n[stat change]\n`%` 10 `physical attack bonus`\n[/stat change]\n[stat change duration]\n1800000 `myself`\n[effect maintenance]\n0 1 1 0\n";
    private static Task Resources()
    {
        var plain=LocalPvfPotionCatalog.ParseClientEffect(PotionTests.Template(930001),
            PotionTests.Text(Boost+"[need material]\n3033 1\n[/need material]\n[purchase limit]\n`account` `weekly` 5\n[/purchase limit]\n[expert type]\n`[alchemist]`\n"));
        Check.True(plain is {ClientEffect:true,DungeonOnly:false,Dungeons.Count:0,Hp:null,CooldownMilliseconds:10000,CooldownGroup:0});
        var scoped=LocalPvfPotionCatalog.ParseClientEffect(PotionTests.Template(930002),
            PotionTests.Text("[hp recovery]\n`%` 30 500 `myself`\n[action usable place]\n`[dungeon]`\n[/action usable place]\n[action usable dungeon]\n1 2 3\n[/action usable dungeon]\n"));
        Check.True(scoped.DungeonOnly&&scoped.Dungeons.SetEquals([1u,2u,3u]));Check.Equal(30m,scoped.Hp!.Amount);
        var catalog=new LocalPvfPotionCatalog();
        Check.True(catalog.Prepare(PotionTests.Template(930001),PotionTests.Text(Boost)));
        Check.True(catalog.Prepare(PotionTests.Template(930001),PotionTests.Text(Boost)));
        return Task.CompletedTask;
    }
    private static Task Rejected()
    {
        foreach(string extra in new[]{"[monster summons]\n1 -1 -1 30000 5\n","[limit dungeon]\n210\n[/limit dungeon]\n","[usable channel kind name]\n`[ilrustrea]`\n",
            "[consume item]\n3037 1\n","[monthly delete]\n\n","[fatiguetime monthly delete]\n\n","[action usable place]\n`[village]`\n[/action usable place]\n",
            "[action usable dungeon]\n[/action usable dungeon]\n","[item category]\n`disible limit dungeon`\n[/item category]\n",
            "[impossible contents]\n`raid dungeon`\n[/impossible contents]\n","[APID string]\n`strange vaccine`\n","[daily delete item]\n1\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.ParseClientEffect(PotionTests.Template(930003),PotionTests.Text(Boost+extra)));
        foreach(int subtype in new[]{3,5,6,10})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.ParseClientEffect(PotionTests.Template(930003),
                PotionTests.Text(Boost).Replace("`[waste]` 4","`[waste]` "+subtype,StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.ParseClientEffect(PotionTests.Template(930003),PotionTests.Text("")));
        return Task.CompletedTask;
    }
    private static async Task Use()
    {
        var f=await QuestCinematicTests.Fixture.Create("client-effect-potion");
        var template=PotionTests.Template(930001);
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[new LocalAssetGrant(template,2,new(0,0))]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==template.TemplateId);
        var request=new LocalPotionUseCommand(930,source.Slot,0,0x01020304,template.TemplateId);
        var definition=LocalPvfPotionCatalog.ParseClientEffect(template,PotionTests.Text(Boost));
        var plan=LocalPotionRules.Plan(f.Account,f.Assets,request,definition,1_000_000);
        Check.Equal(1u,LocalItemRules.All(plan.Assets).Single(i=>i.InstanceId==source.InstanceId).Count);
        Check.Equal(1_010_000L,plan.Character.Gameplay.PotionCooldowns["group:0"]);
        foreach(var scoped in new[]{definition with {DungeonOnly=true},definition with {Dungeons=[1u,2u,3u]},definition with {ClientEffect=false}})
            Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,request,scoped,1_000_000));
    }
    private static Task Actual()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var items=new LocalPvfItemTemplates(resources);
        // 力量秘药、勇士之吼、天堂HP、解毒药水、先锋补给、精灵药剂、黄酒
        foreach(uint id in new uint[]{2682774,2682773,10092376,1010,10096121,10088609,2680403})Check.True(items.GetPotion(id) is not null);
        Check.True(items.GetPotion(10092913)!.Dungeons.SetEquals([4000u]));
        // 召唤、限定副本、额外消耗仍未支持。
        foreach(uint id in new uint[]{7443,490007255,1148})Check.True(items.GetPotion(id) is null);
        return Task.CompletedTask;
    }
}
