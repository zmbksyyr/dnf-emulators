using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfInventoryDiscard
{
    private static readonly Regex Restriction=new(@"(?i)^(cant|can't|cannot|can not|no|not|un|impossible|disable|forbid)\b.*(delet|discard|drop)");
    // 丢弃与获得方式、绑定、期限无关；只有 PVF 明写不可删除的才拒绝。
    internal static LocalInventoryDiscardDefinition? Parse(LocalItemTemplate template,string text)
    {
        if(template.FateCollection || template.AccountCommonInventory || template.PetConsumable
            || template.Kind==LocalItemKind.Stackable && template.FirstBagSlot is not (65 or 121))return null;
        // C18 只移除自己的物品，不发生交易。绑定、封装、可交易次数及使用子类型都不是删除许可。
        if(CommerceResourceTexts.Section(text,"attach type").Trim()=="`[trade delete]`")return null;
        foreach(var row in text.AsSpan().Split('\n'))
        {
            var line=text.AsSpan(row);
            if(line.IsEmpty||line[0]!='['||line.IndexOf(']') is not (>1 and var close))continue;
            var name=line[1..close];if(name.Length>1&&name[0]=='/')name=name[1..];
            // Almost no header names a removal, so only those reach the full rule.
            if((name.Contains("delet",StringComparison.OrdinalIgnoreCase)||name.Contains("discard",StringComparison.OrdinalIgnoreCase)
                ||name.Contains("drop",StringComparison.OrdinalIgnoreCase))&&Restriction.IsMatch(name.ToString().ToLowerInvariant()))return null;
        }
        return new(template.TemplateId,template.ResourceHash);
    }
}

public sealed partial class LocalPvfItemTemplates
{
    public (LocalItemTemplate? Template,LocalInventoryDiscardDefinition? Permission) ResolveDiscard(LocalItemTemplate saved)
    {
        uint id=saved.TemplateId;
        var prepared=Get(id);
        if(prepared!=null && LocalItemRules.SameBoxSourceTemplate(saved,prepared) && GetDiscard(id) is {} known)return (prepared,known);
        // A previous session may have granted an intact consumable without its
        // parent box, or kept a separate ordinary template for this same ID.
        // Rebuild only the matching acquisition shape, never change the shop,
        // use or grant catalogs.
        bool equipment=saved.Kind!=LocalItemKind.Stackable;
        try
        {
            if(_resources.TryResolve(equipment?"equipment":"stackable",id) is not {} path)return (null,null);
            string hash=_resources.Hash(path);
            string text=_resources.Text(path);
            var current=saved.PvfGiftItem?ParseGm(id,equipment,text,hash):Parse(id,equipment,text,hash);
            if(current is null || !LocalItemRules.SameBoxSourceTemplate(saved,current))return (current,null);
            return (current,LocalPvfInventoryDiscard.Parse(current,text));
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or OverflowException)
        {return (null,null);}
    }
}
