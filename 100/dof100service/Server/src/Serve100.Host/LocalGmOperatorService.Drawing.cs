using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    // ACK25 消耗列表的首项是图纸，后续各项是实际扣除的原料。成品取提交后的新实例。
    internal byte[]? DrawingNotice(ushort actor,LocalAssetsSnapshot before,ushort[] spent,LocalItemAsset product)
    {
        uint source=before.Items.Single(i=>i.Location==0&&i.Slot==spent[0]).Template.TemplateId;
        if(items?.DrawingNotice(source) is not {} rule)return null;
        bool equipmentInput=LocalItemRules.All(before).Any(i=>i.Location==0&&i.Template.Kind!=LocalItemKind.Stackable
            &&spent.AsSpan(1).Contains(i.Slot));
        byte level=product.Attributes.Reinforcement;
        return rule.Select(product,equipmentInput) switch
        {
            LocalDrawingNotice.Drawing=>LocalEquipmentNoticePackets.Drawing(actor,rule.Product,level),
            LocalDrawingNotice.Compound=>LocalEquipmentNoticePackets.Compound(actor,rule.Product,level),
            _=>null
        };
    }
}
