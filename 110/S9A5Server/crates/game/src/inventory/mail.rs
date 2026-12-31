use super::*;

impl Item {
    /// 邮件只接纳已经获得资源许可的原件。当前阶段仅允许无特殊属性的普通装备。
    pub fn validate_mail_equipment(&self, definition: &ItemDefinition, now: u64) -> Result<()> {
        let (container, slots) = storage(definition);
        ensure!(
            definition.template == self.template
                && definition.mailable_equipment()
                && container == Container::Bag
                && slots == (0..BAG_EQUIPMENT_PAGE)
                && self.position.container == container
                && slots.contains(&self.position.slot),
            "该装备或背包位置不允许寄件"
        );
        ensure!(
            self.origin_character != 0
                && self.id > 0
                && self.quantity == 1
                && self.metadata.is_null()
                && !self.sort_locked
                && self.trade_lock(now) == TradeLockState::Unlocked
                && definition.client_equipment.is_some_and(|gear| {
                    self.durability.is_none_or(|durability| durability <= gear.durability)
                }),
            "寄件装备实例无效、属性不受支持或受交易保护"
        );
        Ok(())
    }
}

impl Assets {
    /// 无属性堆叠附件单次入包的理论上限，沿用实际发放所用的容器及共享槽。
    pub fn system_mail_stack_capacity(definition: &ItemDefinition, shared_materials: bool) -> u64 {
        let (_, slots) = storage(definition);
        let shared_slot = shared_materials && definition.shared_material_slot().is_some();
        (u64::from(slots.end - slots.start) + u64::from(shared_slot))
            * u64::from(definition.max_stack)
    }

    pub fn offer_mail(
        &self,
        catalog: &ItemCatalog,
        slot: u16,
        quantity: u32,
        now: u64,
    ) -> Result<StackOffer> {
        let index = self.index(Position::bag(slot)?).context("寄件槽为空")?;
        let item = &self.items[index];
        let definition = catalog.get(item.template)?;
        if definition.client_equipment.is_none() {
            return self.offer_stack(catalog, slot, quantity, now);
        }
        item.validate_mail_equipment(definition, now)?;
        ensure!(self.character != 0 && quantity == 1, "寄件角色或装备数量无效");
        Ok(StackOffer {
            character: self.character,
            revision: self.revision,
            slot,
            origin_character: item.origin_character,
            id: item.id,
            template: item.template,
            stack: item.quantity,
            quantity,
        })
    }

    pub fn escrow_mail(
        &mut self,
        catalog: &ItemCatalog,
        offer: StackOffer,
        now: u64,
    ) -> Result<Item> {
        if catalog.get(offer.template)?.client_equipment.is_none() {
            return self.escrow_stack(catalog, offer, now);
        }
        ensure!(
            self.offer_mail(catalog, offer.slot, offer.quantity, now)? == offer,
            "托管装备报价与当前资产不符"
        );
        let index = self.index(Position::bag(offer.slot)?).context("寄件槽为空")?;
        let mut item = self.items.remove(index);
        // 已复核等待期，过期的保护标记不带入托管。
        item.trade_lock_until = None;
        Ok(item)
    }

    pub fn receive_mail(&mut self, catalog: &ItemCatalog, mut item: Item, now: u64) -> Result<()> {
        let definition = catalog.get(item.template)?;
        if definition.client_equipment.is_none() {
            return self.receive_escrow(catalog, item, now);
        }
        item.validate_mail_equipment(definition, now)?;
        ensure!(
            self.character != 0
                && !self.items.iter().any(|other| other.identity() == item.identity()),
            "托管装备无效或已在背包中"
        );
        // 整件装备使用真实空槽，保留来源编号、耐久的缺省状态及实物数据。
        let slot = (0..BAG_EQUIPMENT_PAGE)
            .find(|&slot| self.index(Position {
                container: Container::Bag,
                slot,
            }).is_none())
            .ok_or(BagFull)?;
        item.position = Position::bag(slot)?;
        item.trade_lock_until = None;
        self.items.push(item);
        self.items.sort_by_key(|item| item.position);
        Ok(())
    }
}

#[cfg(test)]
mod tests;
