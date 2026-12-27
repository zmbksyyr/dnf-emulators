use crate::inventory::{
    Assets, BAG_CONSUMABLE_SLOTS, BAG_EQUIPMENT_PAGE, Container, Item, Position,
};
use anyhow::{Context, Result, ensure};
use resources::items::ItemCatalog;

impl Item {
    pub fn enchant_card(&self) -> u32 {
        super::enhancement_value(&self.metadata, "enchant_card", u32::MAX)
    }
}

impl Assets {
    pub fn apply_bead(
        &mut self,
        items: &ItemCatalog,
        role: &crate::Role,
        source: Position,
        target: Position,
        now: u64,
    ) -> Result<()> {
        ensure!(
            source.container == Container::Bag
                && BAG_CONSUMABLE_SLOTS.contains(&source.slot)
                && (target.container == Container::Worn
                    || target.container == Container::Bag && target.slot < BAG_EQUIPMENT_PAGE),
            "宝珠或附魔装备位置无效"
        );
        let source_index = self.index(source).context("缺少宝珠实例")?;
        let target_index = self.index(target).context("缺少附魔装备")?;
        let material = &self.items[source_index];
        let item = &self.items[target_index];
        let definition = items.get(material.template)?;
        let equipment = items.get(item.template)?;
        let worn = (target.container == Container::Worn)
            .then(|| u8::try_from(target.slot))
            .transpose()?;
        let bead = definition
            .enchant_bead
            .as_ref()
            .context("物品不支持普通宝珠附魔")?;
        ensure!(
            material.trade_lock_until.is_none()
                && material.metadata.is_null()
                && (definition.minimum_level..=bead.maximum).contains(&role.level)
                && (bead.jobs.is_empty() || bead.jobs.contains(&role.job)),
            "角色或宝珠不满足使用条件"
        );
        ensure!(
            item.quantity == 1
                && item.trade_lock_until.is_none()
                && !equipment.enchant_blocked
                && item.enchant_card() != bead.card
                && bead.allows_slot(equipment, worn, |slot| {
                    role.can_equip_in_slot(equipment, slot)
                })
                && item.plain_or_fixed_growth(equipment)
                && bead
                    .equipment_levels
                    .is_none_or(|[min, max]| (min..=max).contains(&equipment.minimum_level))
                && equipment.client_equipment.is_some_and(|gear| {
                    // 客户端编号与其他内部模板重号时，保留内部模板的原有指向。
                    bead.targets.is_empty()
                        || bead.targets.contains(&item.template)
                        || (bead.targets.contains(&gear.template)
                            && items.get(gear.template).map_or(true, |owner| {
                                owner
                                    .client_equipment
                                    .is_some_and(|mapped| mapped.template == gear.template)
                            }))
                }),
            "目标不满足普通宝珠附魔条件"
        );
        let cooldown = bead
            .cooldown_group
            .map_or(material.template, |group| u32::from(group));
        if bead.cooldown_seconds != 0 {
            ensure!(
                self.cooldowns
                    .get(&cooldown)
                    .is_none_or(|&deadline| deadline <= now),
                "宝珠仍在冷却"
            );
        }
        self.items[target_index].metadata["enchant_card"] = bead.card.into();
        self.take(source_index, 1)?;
        if bead.cooldown_seconds != 0 {
            self.cooldowns.retain(|_, deadline| *deadline > now);
            self.cooldowns.insert(
                cooldown,
                now.saturating_add(u64::from(bead.cooldown_seconds)),
            );
        }
        Ok(())
    }
}
