mod dimensional;
mod durability;
mod enchant;
pub(crate) mod fusion;
mod gear_growth;
mod gear_upgrade;
mod inheritance;
pub(crate) mod jades;
pub(crate) mod medals;
mod reinforcement;
mod runes;
pub(crate) mod sockets;

use crate::inventory::{Assets, BAG_MATERIAL_SLOTS, Container};
use anyhow::{Context, Result, ensure};
use serde_json::Value;

pub use dimensional::DimensionalInvest;
pub use fusion::Fusion;
pub use inheritance::Inheritance;
pub use reinforcement::EnhancementResult;
pub use sockets::Emblem;

impl Assets {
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
            let material = item.position.container == Container::SharedMaterial
                || (item.position.container == Container::Bag
                    && BAG_MATERIAL_SLOTS.contains(&item.position.slot));
            if !material || item.trade_lock_until.is_some() || !item.metadata.is_null() {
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
