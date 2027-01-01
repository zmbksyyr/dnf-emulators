use crate::inventory::{Assets, Container, Item, Position, BAG_CONSUMABLE_SLOTS, BAG_EQUIPMENT_PAGE};
use anyhow::{Context, Result, ensure};
use resources::items::{BagPage, ItemCatalog, ItemDefinition};
use serde_json::Value;

pub const GOLDEN_WEAPON_QUALITY_SEED: u32 = 999_999_998;

pub(crate) fn valid_quality_seed(value: &Value) -> bool {
    value.as_u64().is_some_and(|seed| seed == 1 || seed == u64::from(GOLDEN_WEAPON_QUALITY_SEED))
}

impl Item {
    pub fn quality_seed(&self) -> u32 {
        self.metadata.get("quality_seed").filter(|value| valid_quality_seed(value))
            .and_then(Value::as_u64).map_or(1, |seed| seed as u32)
    }

    pub fn valid_quality_metadata(&self, definition: &ItemDefinition) -> bool {
        self.metadata.get("quality_seed").is_none_or(|value| {
            definition.ordinary_weapon() && valid_quality_seed(value)
        })
    }
}

impl Assets {
    pub fn adjust_golden_weapon_quality(
        &mut self,
        catalog: &ItemCatalog,
        role: &crate::Role,
        source: Position,
        target: Position,
        client_template: u32,
    ) -> Result<u32> {
        ensure!(source != target && source.container == Container::Bag
            && BAG_CONSUMABLE_SLOTS.contains(&source.slot), "黄金品级箱来源槽无效");
        let source_index = self.index(source).context("缺少黄金品级箱")?;
        let target_index = self.index(target).context("缺少品级调整目标")?;
        let material = &self.items[source_index];
        let item = &self.items[target_index];
        let definition = catalog.get(material.template)?;
        let weapon = catalog.get(item.template)?;
        ensure!(definition.golden_weapon_quality_box
            && definition.client_material == Some(material.template)
            && definition.client_equipment.is_none()
            && matches!(definition.bag_page, Some(BagPage::Consumables))
            && definition.epic_period_days.is_none()
            && !definition.consumable
            && role.level >= definition.minimum_level
            && (1..=definition.max_stack).contains(&material.quantity)
            && material.origin_character != 0 && material.id > 0
            && material.metadata.is_null() && material.durability.is_none()
            && !material.sort_locked && material.trade_lock_until.is_none(), "该材料或角色不满足黄金品级箱资格");
        let valid_target = match target.container {
            Container::Bag => target.slot < BAG_EQUIPMENT_PAGE,
            Container::Worn => target.slot == 0 && role.can_equip_in_slot(weapon, 0),
            _ => false,
        };
        ensure!(valid_target && weapon.ordinary_weapon() && item.quantity == 1
            && item.origin_character != 0 && item.id > 0
            && !item.sort_locked && item.trade_lock_until.is_none()
            && weapon.client_equipment.is_some_and(|gear| {
                gear.template == client_template && item.durability.is_none_or(|value| value <= gear.durability)
            })
            && item.plain_or_fixed_growth(weapon), "黄金品级调整目标不符或不可用");
        let remaining = material.quantity - 1;
        self.items[target_index].metadata["quality_seed"] = GOLDEN_WEAPON_QUALITY_SEED.into();
        self.take(source_index, 1)?;
        Ok(remaining)
    }
}
