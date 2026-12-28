namespace Serve100.Game;

public enum LocalDrawingNotice { None,Drawing,Compound }

public sealed record LocalDrawingNoticeRule(uint Product,byte? UpgradeThreshold,bool BroadcastCompound)
{
    // 只检查已提交的配方成品。装备作材料时走合成分支，不能再叠加普通设计图的等级公告。
    public LocalDrawingNotice Select(LocalItemAsset product,bool equipmentInput)
    {
        if(product.Template.Kind==LocalItemKind.Stackable || product.Template.TemplateId!=Product)
            return LocalDrawingNotice.None;
        if(equipmentInput)return BroadcastCompound?LocalDrawingNotice.Compound:LocalDrawingNotice.None;
        return UpgradeThreshold is {} level&&product.Attributes.Reinforcement>=level
            ?LocalDrawingNotice.Drawing:LocalDrawingNotice.None;
    }
}
