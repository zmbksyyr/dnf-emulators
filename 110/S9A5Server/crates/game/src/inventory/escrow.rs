use super::*;

impl Assets {
    /// 从本次事务的转出方候选扣出实物。拆堆在托管时就占用新编号，不能等到领取才编号。
    pub fn escrow_stack(
        &mut self,
        catalog: &ItemCatalog,
        offer: StackOffer,
        now: u64,
    ) -> Result<Item> {
        ensure!(
            self.offer_stack(catalog, offer.slot, offer.quantity, now)? == offer,
            "托管报价与当前资产不符"
        );
        let index = self
            .index(Position::bag(offer.slot)?)
            .context("托管槽为空")?;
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

    pub(super) fn escrow_definition<'a>(
        &self,
        catalog: &'a ItemCatalog,
        template: u32,
    ) -> Result<&'a ItemDefinition> {
        let definition = catalog.get(template)?;
        ensure!(
            definition.transferable_stack()
                && (!self.shared_materials || definition.shared_material_slot().is_none()),
            "当前角色不能接收该托管物品"
        );
        Ok(definition)
    }

    /// 在仓储的候选资产上入包。空间不足等失败须丢弃整个候选，保留原托管。
    pub fn receive_escrow(&mut self, catalog: &ItemCatalog, item: Item, now: u64) -> Result<()> {
        let definition = self.escrow_definition(catalog, item.template)?;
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
