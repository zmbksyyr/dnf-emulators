using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>转职书。只读取动作和可用等级。</summary>
public static class LocalClassTicketResources
{
    public static LocalClassTicketDefinition Parse(LocalItemTemplate template,string text)
    {
        var script=new GiftResourceScript(text);
        if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65
            ||!script.Tags("action type").Contains("class change"))throw new InvalidDataException("Class ticket has no class-change action");
        return new(template,(byte)Math.Max(template.MinimumLevel,script.Scalar("maximum level",LocalProgressionRules.MaximumLevel,LocalProgressionRules.MaximumLevel)));
    }
}
