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
    /// 从本次事务的卖方候选扣出实物。拆堆在托管时就占用新编号，不能等到领取才编号。
    pub fn escrow_stack(
        &mut self,
        catalog: &ItemCatalog,
        offer: StackOffer,
        now: u64,
    ) -> Result<Item> {
        ensure!(
            self.offer_stack(catalog, offer.slot, offer.quantity, now)? == offer,
            "拍卖报价与当前资产不符"
        );
        let index = self
            .index(Position::bag(offer.slot)?)
            .context("拍卖槽为空")?;
        let mut item = self.items[index].clone();
        if offer.quantity < offer.stack {
            item.origin_character = self.character;
            item.id = self.next_item_id;
            ensure!(
                item.id > 0
                    && !self
                        .items
                        .iter()
                        .any(|other| other.identity() == item.identity()),
                "拆分实物编号无效"
            );
            self.next_item_id = item.id.checked_add(1).context("物品编号耗尽")?;
            item.quantity = offer.quantity;
        }
        // 已经按同一时刻复核过交易保护。过期的等待标记不带入托管或剩余堆。
        item.trade_lock_until = None;
        self.items[index].trade_lock_until = None;
        self.take(index, item.quantity)?;
        Ok(item)
    }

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

    /// 在仓储的候选资产上入包。空间不足等失败须丢弃整个候选，保留原托管。
    pub fn receive_escrow(&mut self, catalog: &ItemCatalog, item: Item, now: u64) -> Result<()> {
        let definition = auction_stack(catalog, item.template, self.shared_materials)?;
        ensure!(
            item.origin_character != 0
                && item.id > 0
                && item.plain_unlocked_stack(now)
                && !self
                    .items
                    .iter()
                    .any(|other| other.identity() == item.identity()),
            "托管实物无效或已在背包中"
        );
        self.grant_with_merge(
            definition,
            item.quantity,
            Value::Null,
            Some(item),
            |other| other.plain_unlocked_stack(now),
        )?;
        self.items.sort_by_key(|item| item.position);
        Ok(())
    }
}
