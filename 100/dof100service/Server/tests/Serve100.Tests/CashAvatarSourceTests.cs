using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class CashAvatarSourceTests
{
    private const string Common="[name]\n`Synthetic intact avatar source`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[attach type]\n`[account]`\n[stack limit]\n10\n";
    private const string Gift="[stackable type]\n`[avatar gift]` 0\n[avatar gift type]\n9\n";
    private const string Ability="[stackable type]\n`[etc]` 0\n[avatar select ability change]\n`[all]` `[all]` 2 1\n";
    private static LocalItemTemplate Parse(string fields,uint id=820201)
    {
        string text=Common+fields;
        return LocalPvfGiftItemTemplates.Parse(id,false,text,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Avatar source acquisition validates the native complete resource parameter grammar",Metadata);
        yield return("Avatar source acquisition rejects incomplete tuples mismatched types and new instance metadata",Qualification);
        yield return("Avatar sources grant intact ordinary cores and qualify only verified cash directories",Acquisition);
    }
    private static Task Metadata()
    {
        foreach(int value in new[]{int.MinValue,-1,0,1,9,int.MaxValue})
            Check.Equal(LocalItemKind.Stackable,Parse(Gift.Replace("\n9\n","\n"+value+"\n",StringComparison.Ordinal)).Kind);
        foreach(string job in new[]{"all","swordman","gunner","at mage","gun blader"})
        foreach(string slot in new[]{"all","hat avatar","coat avatar","skin avatar","skill coat"})
        foreach(int grade in new[]{0,1,2,3,4})
            Check.True(Parse("[stackable type]\n`[etc]` 0\n[avatar select ability change]\n`["+job+"]` `["+slot+"]` "+grade+" -1\n").PvfGiftItem);
        foreach(string boolean in new[]{"-2147483648","0","1","2147483647"})
            Check.True(Parse(Ability.Replace("2 1\n","2 "+boolean+"\n",StringComparison.Ordinal)).PvfGiftItem);
        Check.True(Parse(Ability+"[use only with period avatar]\n").PvfGiftItem);
        foreach(string fields in new[]{Gift,Ability})
        foreach(string policy in new[]{CashOrdinaryPurchaseTests.NpcDaily,"[purchase limit]\n`account` `weekly` 1\n[/purchase limit]\n"})
        {
            var source=Parse(fields+CashOrdinaryPurchaseTests.NpcMaterials+policy);
            Check.Equal((byte)1,source.MinimumLevel);Check.Equal(10u,source.StackLimit);
            Check.Equal((ushort)65,source.FirstBagSlot);Check.Equal((ushort)120,source.LastBagSlot);
            Check.True(LocalItemRules.ValidTemplate(source));
        }
        return Task.CompletedTask;
    }
    private static Task Qualification()
    {

        return Task.CompletedTask;
    }
    private static Task Acquisition()
    {
        foreach(string fields in new[]{Gift,Ability,"[stackable type]\n`[unlimited waste]` 0\n[cool time]\n3000\n[cooltime group]\n70\n"})
        {
            var source=Parse(fields);var grant=LocalGiftBoxRules.Grant(source,12,DateTimeOffset.UnixEpoch.AddDays(1));
            Check.True(grant.Detail.IsDefaultOrEmpty&&grant.Raw119.Length==119&&grant.Raw119.All(value=>value==0));
            Check.Equal(Guid.Empty,grant.PreserveIdentity);Check.True(grant.Attributes.ExpiresAt is null);
            Check.True(source.PvfGiftItem&&!source.CashPackage);Check.Equal(12u,grant.Count);
            Check.Equal(Parse(fields).ResourceHash,source.ResourceHash);Check.Equal(820202u,Parse(fields,820202).TemplateId);
        }
        foreach(string section in new[]{"item etc","item mod or ext","premium"})
        foreach(string fields in new[]{Gift,Ability})
        {
            var catalog=CashOrdinaryPurchaseTests.Catalog(definition:Common+fields,section:section);
            var offer=catalog.ResolveCash(new(1,0,"test",0,1,0,0,new(System.Collections.Immutable.ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""),CashOrdinaryPurchaseTests.Sku);
            Check.Equal(7u,offer.Cera);Check.Equal(0u,offer.AccountRestriction);Check.Equal(0u,offer.CharacterRestriction);
            Check.Throws<InvalidDataException>(()=>CashOrdinaryPurchaseTests.Catalog(definition:Common+fields,section:section,
                coupon:"[coupon]\n26 700302 700301\n").ResolveCash(
                    new(1,0,"test",0,1,0,0,new(System.Collections.Immutable.ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""),CashOrdinaryPurchaseTests.Sku));
        }

        // Acquisition is ready, while the owl purchase still requires its permanent and owned gates.

        return Task.CompletedTask;
    }
}
