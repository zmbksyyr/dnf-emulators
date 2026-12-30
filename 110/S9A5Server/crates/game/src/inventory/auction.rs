use super::*;

impl Assets {
    /// 成交只扣随身金币。此时没有向背包塞入物品，不要求买方预留空槽。
    pub fn pay_auction(
        &mut self,
        catalog: &ItemCatalog,
        offer: StackOffer,
        total: u32,
    ) -> Result<()> {
        ensure!(offer.character != self.character, "不能购买自己的拍卖物品");
        transferable_stack(catalog, offer.template, self.shared_materials)?;
        ensure!(
            total > 0 && self.gold >= i64::from(total),
            "成交金额无效或随身金币不足"
        );
        self.gold -= i64::from(total);
        Ok(())
    }
}
