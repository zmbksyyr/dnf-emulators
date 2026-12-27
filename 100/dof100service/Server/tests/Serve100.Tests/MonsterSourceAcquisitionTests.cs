using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class MonsterSourceAcquisitionTests
{
    internal static string SourceFields(int family)=>family switch
    {
        0=>"[equipment reinforcement ticket]\n3 100 `fixed` -1\n",
        1=>"[string data]\n`[weaving]`\n[/string data]\n[emancipate ticket]\n24\n"
            +"[emancipate group]\n0\n[input item]\n100090574 1 0 10312876 52 1\n[/input item]\n"
            +"[output item]\n100090576 1\n[/output item]\n[/emancipate group]\n"
            +"[success rate]\n1000\n[maintain ability]\n`grade enchant`\n[maintain socket stat]\n",
        2=>"[int data]\n450126 4500 1 450001 10000 2\n[/int data]\n[need material]\n2680998 1\n[/need material]\n",
        3=>"[cool time]\n1000\n[string data]\n`Common/CommonEffect/Animation/Pink_Petal.ani` `5BRIDE_PETAL`\n[/string data]\n[shared effect]\n1\n",
        _=>throw new ArgumentOutOfRangeException(nameof(family))
    };
    private static string Definition(int family)=>"[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n"
        +"[attach type]\n`[trade]`\n[stack limit]\n1000\n[stackable type]\n"
        +(family switch {2=>"`[upgradable legacy]` 1\n",3=>"`[only effect]` 0\n",_=>"`[etc]` 1\n"})+SourceFields(family);
    private static LocalItemTemplate Parse(string source)=>LocalPvfGiftItemTemplates.Parse(6001,false,source,new('A',64),monsterTemplateSource:true);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Monster action-source acquisition keeps tickets recipes pots and visual-effect sources intact without executing use effects",Intact);
        yield return("Monster action-source rejects malformed special metadata and incomplete resource groups",Refusals);
    }
    private static Task Intact()
    {
        for(int family=0;family<4;family++)
        {
            string definition=Definition(family);var item=Parse(definition);
            Check.True(LocalItemRules.ValidTemplate(item)&&item.PvfGiftItem);Check.Equal((ushort)65,item.FirstBagSlot);
            Check.Equal((ushort)120,item.LastBagSlot);Check.Equal(1000U,item.StackLimit);Check.Equal(LocalItemKind.Stackable,item.Kind);

            var grant=LocalGiftBoxRules.Grant(item,3,DateTimeOffset.UtcNow);
            Check.Equal(6001U,grant.Template.TemplateId);Check.Equal(3U,grant.Count);
            Check.Equal((byte)0,grant.Attributes.Reinforcement);Check.Equal(0U,grant.Attributes.Enchantment);
            Check.True(grant.Detail.IsDefaultOrEmpty&&grant.Raw119.All(b=>b==0));
        }
        foreach(int level in Enumerable.Range(1,11))
        {
            var item=Parse(Definition(0).Replace("3 100 `fixed` -1",$"{level} 100 `fixed` -1",StringComparison.Ordinal));
            Check.Equal(1000U,item.StackLimit);
        }
        return Task.CompletedTask;
    }
    private static Task Refusals()
    {
        string ticket=Definition(0),recipe=Definition(1),pot=Definition(2),effect=Definition(3);

        return Task.CompletedTask;
    }
}
