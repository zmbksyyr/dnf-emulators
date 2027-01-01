use super::{Assets, BAG_CONSUMABLE_SLOTS, Container, Position, TradeLockState};
use crate::Role;
use anyhow::{Context, Result, ensure};
use resources::items::{
    BagPage, ItemCatalog,
    gift_boxes::{Catalog, Reward},
};
use serde_json::Value;

impl Assets {
    pub fn open_gift_box(
        &mut self,
        catalog: &ItemCatalog,
        gifts: &Catalog,
        role: &Role,
        source: Position,
        choice: Option<(u8, u8, u32)>,
        now: u64,
    ) -> Result<(u32, Vec<Reward>)> {
        ensure!(
            source.container == Container::Bag && BAG_CONSUMABLE_SLOTS.contains(&source.slot),
            "礼盒须在主包消耗品栏"
        );
        let index = self.index(source).context("礼盒槽为空")?;
        let item = &self.items[index];
        let definition = catalog.get(item.template)?;
        ensure!(
            definition.client_material == Some(item.template)
                && matches!(definition.bag_page, Some(BagPage::Consumables))
                && (1..=definition.max_stack).contains(&item.quantity)
                && item.metadata.is_null()
                && item.durability.is_none()
                && definition.epic_period_days.is_none()
                && item.trade_lock(now) == TradeLockState::Unlocked
                && role.level >= definition.minimum_level,
            "礼盒实例、期限或角色资格不符"
        );
        let template = item.template;
        let rewards = gifts.rewards(template, choice)?;
        let mut next = self.clone();
        next.items[index].trade_lock_until = None;
        next.take(index, 1)?;
        for reward in &rewards {
            let item = catalog.get(reward.template)?;
            ensure!(
                item.epic_period_days.is_none() && !item.has_growth_options(),
                "礼盒产物需专用期限或装备属性"
            );
            next.grant(item, reward.count, Value::Null)?;
        }
        // 首次主包通知与存档读回使用相同的格位顺序。
        next.items.sort_by_key(|item| item.position);
        *self = next;
        Ok((template, rewards))
    }
}
