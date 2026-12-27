using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>恢复疲劳值的道具。只读取恢复量、等级、冷却、使用场所和每日次数。</summary>
public sealed class LocalFatigueItemResources : ILocalFatigueItemCatalog
{
    private ImmutableDictionary<uint,LocalFatigueItemDefinition> _definitions=ImmutableDictionary<uint,LocalFatigueItemDefinition>.Empty;
    public LocalFatigueItemDefinition? GetFatigueItem(uint template)=>_definitions.GetValueOrDefault(template);
    public bool Prepare(LocalItemTemplate template,string text)
    {
        if(!text.Contains("[add fatigue]",StringComparison.Ordinal))return false;
        LocalFatigueItemDefinition parsed;
        try{parsed=Parse(template,text);}catch(InvalidDataException){return false;}
        _definitions=_definitions.SetItem(template.TemplateId,parsed);return true;
    }
    public static LocalFatigueItemDefinition Parse(LocalItemTemplate template,string text)
    {
        var script=new GiftResourceScript(text);
        if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65
            ||script.Tags("action type") is not ["add fatigue"]
            ||GiftResourceScript.Numbers(script.Section("action type")) is not [>0 and var amount,..])
            throw new InvalidDataException("Fatigue item has no recovery amount");
        return new(template,(ushort)Math.Min(amount,LocalFatigueItemRules.NativeMaximum),
            (byte)Math.Max(template.MinimumLevel,script.Scalar("maximum level",LocalProgressionRules.MaximumLevel,LocalProgressionRules.MaximumLevel)),
            script.Scalar("cool time",0,int.MaxValue),script.Has("cooltime group")?script.Scalar("cooltime group",0):null,script.Places())
            {DailyLimit=(byte)script.Scalar("total usable count",0,byte.MaxValue)};
    }
}
