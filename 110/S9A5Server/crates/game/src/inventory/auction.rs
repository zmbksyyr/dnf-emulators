use super::*;

/// 拍卖展示、收藏和收货统一按当前材料库配置校验模板。
pub fn auction_stack(
    catalog: &ItemCatalog,
    template: u32,
    shared_materials: bool,
) -> Result<&ItemDefinition> {
    let definition = catalog.get(template)?;
    ensure!(
        definition.transferable_stack()
            && (!shared_materials || definition.shared_material_slot().is_none()),
        "当前角色不能接收该拍卖物品"
    );
    Ok(definition)
}

impl Assets {
    /// 成交只扣随身金币。此时没有向背包塞入物品，不要求买方预留空槽。
    pub fn pay_auction(
        &mut self,
        catalog: &ItemCatalog,
        offer: StackOffer,
        total: u32,
    ) -> Result<()> {
        ensure!(offer.character != self.character, "不能购买自己的拍卖物品");
        auction_stack(catalog, offer.template, self.shared_materials)?;
        ensure!(
            total > 0 && self.gold >= i64::from(total),
            "成交金额无效或随身金币不足"
        );
        self.gold -= i64::from(total);
        Ok(())
    }
}
