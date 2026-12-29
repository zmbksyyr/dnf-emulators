use super::*;

/// 由服务端按当前角色主背包生成。slot 是服务端槽，stack 是报价时整堆的数量。
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct StackOffer {
    pub character: u16,
    pub revision: i64,
    pub slot: u16,
    pub origin_character: u16,
    pub id: i64,
    pub template: u32,
    pub stack: u32,
    pub quantity: u32,
}

/// 当面换物、寄件和拍卖统一按当前材料库配置校验模板。
pub fn transferable_stack(
    catalog: &ItemCatalog,
    template: u32,
    shared_materials: bool,
) -> Result<&ItemDefinition> {
    let definition = catalog.get(template)?;
    ensure!(
        definition.transferable_stack()
            && (!shared_materials || definition.shared_material_slot().is_none()),
        "当前角色不能转移该物品"
    );
    Ok(definition)
}

impl Item {
    pub(super) fn plain_unlocked_stack(&self, now: u64) -> bool {
        self.metadata.is_null()
            && self.durability.is_none()
            && !self.sort_locked
            && self.trade_lock(now) == TradeLockState::Unlocked
    }
}

impl Assets {
    pub fn offer_stack(
        &self,
        catalog: &ItemCatalog,
        slot: u16,
        quantity: u32,
        now: u64,
    ) -> Result<StackOffer> {
        let index = self.index(Position::bag(slot)?).context("报价槽为空")?;
        let item = &self.items[index];
        let definition = transferable_stack(catalog, item.template, self.shared_materials)?;
        let (container, slots) = storage(definition);
        ensure!(
            container == Container::Bag && slots.contains(&slot),
            "物品不能从该槽自由转移"
        );
        ensure!(
            self.character != 0 && item.origin_character != 0 && item.id > 0
                && item.plain_unlocked_stack(now),
            "报价实物无效或已锁定"
        );
        ensure!(
            (1..=item.quantity).contains(&quantity) && item.quantity <= definition.max_stack,
            "报价数量无效"
        );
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
}

/// 只生成双方候选。账号绑定、双方确认和两份资产的原子保存由调用方负责。
pub fn exchange_stacks(
    catalog: &ItemCatalog,
    sources: [&Assets; 2],
    offers: [StackOffer; 2],
    now: u64,
) -> Result<[Assets; 2]> {
    ensure!(sources[0].character != sources[1].character, "双方角色相同");
    for (i, offer) in offers.iter().enumerate() {
        let other = sources[1 - i];
        ensure!(
            sources[i].offer_stack(catalog, offer.slot, offer.quantity, now)? == *offer,
            "报价与当前资产不符"
        );
        ensure!(
            !other.items.iter().any(|item| item.identity() == (offer.origin_character, offer.id)),
            "双方实物编号重复"
        );
        transferable_stack(catalog, offer.template, other.shared_materials)?;
    }
    // 双方都先扣出，满页才能互相腾位。整堆换手保留来源，仅拆分产生新编号。
    let mut next = sources.map(Clone::clone);
    let mut whole = [None, None];
    for (i, (assets, offer)) in next.iter_mut().zip(offers).enumerate() {
        let index = assets.index(Position::bag(offer.slot)?).context("报价槽为空")?;
        assets.items[index].trade_lock_until = None; // 已复核未锁定或等待期已满。
        if offer.quantity == offer.stack {
            whole[1 - i] = Some(assets.items.remove(index));
        } else {
            assets.take(index, offer.quantity)?;
        }
    }
    for ((assets, incoming), moved) in next.iter_mut().zip(offers.into_iter().rev()).zip(whole) {
        let definition = catalog.get(incoming.template)?;
        assets.grant_with_merge(definition, incoming.quantity, Value::Null, moved, |item| {
            item.plain_unlocked_stack(now)
        })?;
        // 与仓储读回顺序相同，空出的较早槽位不能排在已有堆叠之后。
        assets.items.sort_by_key(|item| item.position);
    }
    for offer in offers {
        let total = |sides: [&Assets; 2]| {
            sides.into_iter().flat_map(|side| &side.items)
                .filter(|item| item.template == offer.template)
                .map(|item| u64::from(item.quantity))
                .sum::<u64>()
        };
        ensure!(total(sources) == total(next.each_ref()), "交换前后物品总数不符");
    }
    Ok(next)
}

#[cfg(test)]
mod tests;
