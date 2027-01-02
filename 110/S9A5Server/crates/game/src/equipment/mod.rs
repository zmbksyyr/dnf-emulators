mod dimensional;
mod durability;
mod enchant;
pub(crate) mod fusion;
mod gear_growth;
mod gear_upgrade;
mod inheritance;
pub(crate) mod jades;
pub(crate) mod medals;
pub(crate) mod quality;
mod reinforcement;
mod runes;
pub(crate) mod sockets;

use crate::inventory::{Assets, BAG_MATERIAL_SLOTS, Container, Item};
use anyhow::{Context, Result, ensure};
use serde_json::Value;

pub use dimensional::{DimensionalInvest, DimensionalMode};
pub use fusion::Fusion;
pub use inheritance::Inheritance;
pub use quality::GOLDEN_WEAPON_QUALITY_SEED;
pub use reinforcement::EnhancementResult;
pub use sockets::Emblem;

impl crate::Role {
    pub(crate) fn can_equip_in_slot(
        &self,
        item: &resources::items::ItemDefinition,
        slot: u8,
    ) -> bool {
        item.can_wear_in_slot(slot, self.level, self.job, self.grow, |skill| {
            self.skills
                .iter()
                .any(|row| row.id == skill && row.level > 0)
        })
    }
}

impl Assets {
    fn can_spend_gear_material(&self, item: &Item) -> bool {
        item.trade_lock_until.is_none()
            && item.metadata.is_null()
            && match item.position.container {
                Container::Bag => BAG_MATERIAL_SLOTS.contains(&item.position.slot),
                Container::SharedMaterial => self.shared_materials,
                _ => false,
            }
    }

    fn pay_gear_cost(&mut self, cost: &[(u32, u32)]) -> Result<()> {
        let mut remaining = std::collections::BTreeMap::<u32, u32>::new();
        for &(template, count) in cost {
            let due = remaining.entry(template).or_default();
            *due = due.checked_add(count).context("装备操作材料数量溢出")?;
        }
        let gold = i64::from(remaining.remove(&0).unwrap_or_default());
        ensure!(self.gold >= gold, "装备操作金币不足");

        let mut debits = Vec::new();
        for (index, item) in self.items.iter().enumerate() {
            if !self.can_spend_gear_material(item) {
                continue;
            }
            if let Some(count) = remaining
                .get_mut(&item.template)
                .filter(|count| **count > 0)
            {
                let spent = item.quantity.min(*count);
                if spent > 0 {
                    debits.push((index, spent));
                    *count -= spent;
                }
            }
        }
        ensure!(
            remaining.values().all(|&count| count == 0),
            "装备操作材料不足"
        );
        for (index, spent) in debits.into_iter().rev() {
            self.take(index, spent)?;
        }
        self.gold -= gold;
        Ok(())
    }

    pub fn fame_equipment(&self) -> impl Iterator<Item = EquippedEnhancement> + '_ {
        self.items
            .iter()
            .filter(|item| {
                matches!(
                    item.position.container,
                    Container::Worn | Container::Shortcut
                )
            })
            .map(|item| EquippedEnhancement::from_metadata(item.template, &item.metadata))
    }
}

#[derive(Clone, Copy, Default)]
pub struct EquippedEnhancement {
    pub template: u32,
    pub rank: u8,
    pub forge: u8,
    pub dimensional: u8,
    pub card: u32,
    pub growth_exp: u64,
    pub fusion_template: u32,
    pub emblems: [u32; 5],
    pub avatar_drilled: bool,
}

impl EquippedEnhancement {
    pub fn from_metadata(template: u32, metadata: &Value) -> Self {
        let rank = enhancement_value(metadata, "reinforcement", 31) as u8;
        let forge = enhancement_value(metadata, "forging", 8) as u8;
        let dimensional = enhancement_value(metadata, "dimensional", 4) as u8;
        let card = enhancement_value(metadata, "enchant_card", u32::MAX);
        let (emblems, avatar_drilled) = sockets::fame_sockets(metadata);
        let growth_exp = metadata
            .get("growth_exp")
            .and_then(Value::as_u64)
            .unwrap_or_default();
        let fusion_template = metadata
            .get("fusion")
            .and_then(fusion::saved_fusion)
            .map_or(0, |item| item.template);
        Self {
            template,
            rank,
            forge,
            dimensional,
            card,
            growth_exp,
            fusion_template,
            emblems,
            avatar_drilled,
        }
    }
}

fn enhancement_value(metadata: &Value, key: &str, maximum: u32) -> u32 {
    metadata
        .get(key)
        .and_then(Value::as_u64)
        .filter(|&value| value <= u64::from(maximum))
        .unwrap_or_default() as u32
}

#[test]
fn gear_cost_keeps_hidden_shared_stacks_and_spends_only_eligible_materials() -> Result<()> {
    use crate::inventory::Position;
    use resources::items::ItemCatalog;

    let catalog = ItemCatalog::parse(
        br#"[{"template":3037,"name":"Crystal","client_material":3037,"max_stack":10,"bag_page":"materials"}]"#,
    )?;
    let crystal = catalog.get(3037)?;
    let mut assets = Assets {
        revision: 0,
        gold: 100,
        revival_coins: 0,
        warehouse_capacity: 8,
        account_warehouse: Default::default(),
        items: Vec::new(),
        cooldowns: Default::default(),
        vendor_purchases: Default::default(),
        character_purchase_counts: Default::default(),
        account_purchase_counts: Default::default(),
        shared_materials: true,
        character: 1,
        next_item_id: 1,
    };
    assets.grant(crystal, 9, Value::Null)?;
    let shared = Position::shared_material(367)?;
    assert_eq!(assets.items[0].position, shared);

    // 关闭共享后，另一角色仍读到原账号堆，普通栏只有 3 个可用。
    assets.character = 2;
    assets.next_item_id = 1;
    assets.shared_materials = false;
    assets.grant(crystal, 13, Value::Null)?;
    assets.items[1].trade_lock_until = Some(0);
    let private = assets.items[2].position;
    assets.grant(crystal, 1, serde_json::json!({"reserved": true}))?;
    assets.items.sort_by_key(|item| item.position);

    let cost = [(0, 30), (3037, 2), (3037, 2)];
    let before = assets.clone();
    assert!(assets.pay_gear_cost(&cost).is_err());
    assert_eq!(assets, before);

    let mut expected = assets.clone();
    expected.gold -= 30;
    expected.items.retain(|item| item.position != private);
    assets.pay_gear_cost(&[(0, 30), (3037, 3)])?;
    assert_eq!(assets, expected);

    let mut enabled = before;
    enabled.shared_materials = true;
    enabled.pay_gear_cost(&cost)?;
    expected.shared_materials = true;
    let index = expected.index(shared).unwrap();
    expected.items[index].quantity -= 1;
    assert_eq!(enabled, expected);
    Ok(())
}
