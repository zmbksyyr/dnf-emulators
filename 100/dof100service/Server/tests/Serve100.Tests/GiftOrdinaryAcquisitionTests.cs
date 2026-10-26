using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class GiftOrdinaryAcquisitionTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly DateTimeOffset Now=DateTimeOffset.Parse("2026-10-26T23:00:00+08:00");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("Gift intact ordinary families preserve containers expiry and shared-material rejection",Rules);}
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual gift intact disguise quality cube and material rewards retain complete acquisition",Actual);}
    private static string Definition(string type)=>"[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stackable type]\n"+type+"\n[stack limit]\n1000\n[trade limit]\n1 `[account]`\n[usable period]\n30\n";
    private static Task Rules()
    {
        foreach(string type in new[]{"`[disguise]` 0","`[gold kaleido]` 0","`[upgrade limit cube]` 0","`[material]` 4"})
        {
            string text=Definition(type);var template=LocalPvfGiftItemTemplates.Parse(900101,false,text,Hash);
            Check.Equal(type=="`[material]` 4"?(ushort)121:(ushort)65,template.FirstBagSlot);
            Check.True(template.AccountAfterFirstTrade);Check.Equal(1000u,template.StackLimit);
            var grant=LocalGiftBoxRules.Grant(template,7,Now);Check.Equal(7u,grant.Count);
            Check.Equal(Now.AddDays(30).ToUnixTimeSeconds(),grant.Attributes.ExpiresAt!.Value);
            var item=new LocalItemAsset(Guid.NewGuid(),template,7,0,template.FirstBagSlot,grant.Attributes,grant.Raw119,[]);
            Check.True(LocalItemRules.OrdinaryNew(item));
            foreach(string altered in new[]{text.Replace("[minimum level]\n1","[minimum level]\n2"),text.Replace("`[all]`","`[swordman]`"),
                text+"[stack in account common item inventory]\n",text+"[packagable]\n1\n",text+"[create date]\n1\n",text+"[avatar type select]\n1\n",text+"[weekly delete item]\n9\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(900101,false,altered,Hash));
        }
        foreach(string type in new[]{"`[compass]` 0","`[random disguise]` 0","`[disguise]` 1","`[material]` 8"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(900101,false,Definition(type),Hash));
        foreach(uint id in new uint[]{3033,3034,3035,3036})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,Definition("`[material]` 4"),Hash));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        uint[] ids=[7494,7495,2683895,2683898,10012062,10013071,201,2681762,2681917,10007893];
        var catalog=new LocalPvfGiftBoxCatalog(resources);catalog.Prepare(ids);
        foreach(uint id in ids)
        {
            Check.True(catalog.Templates.TryGetValue(id,out var template),$"Intact source {id}: {catalog.UnavailableReasons.GetValueOrDefault(id)}");
            Check.Equal(id is 201 or 2681762 or 2681917?(ushort)121:(ushort)65,template!.FirstBagSlot);
            if(template.ResourceExpiration is {} expiry&&expiry<=Now.ToUnixTimeSeconds())
                Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Grant(template,1,Now));
            else {
                var grant=LocalGiftBoxRules.Grant(template,1,Now);
                Check.True(LocalItemRules.OrdinaryNew(new(Guid.NewGuid(),template,1,0,template.FirstBagSlot,grant.Attributes,grant.Raw119,[])));
            }
        }
        return Task.CompletedTask;
    }
}
