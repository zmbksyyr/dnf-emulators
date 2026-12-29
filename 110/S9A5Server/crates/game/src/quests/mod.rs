use crate::inventory::{Assets, BAG_QUEST_SLOTS, Container};
use anyhow::{Result, ensure};
use resources::{
    items::{BagPage, ItemCatalog, ItemDefinition},
    quests::milestones::{Milestone, RewardItem},
};
use serde::{Deserialize, Serialize};
use std::collections::BTreeSet;

fn collection_stacks(assets: &Assets, item: &ItemDefinition) -> impl Iterator<Item = (usize, u32)> {
    assets
        .items
        .iter()
        .enumerate()
        .filter_map(move |(index, stack)| {
            (stack.template == item.template
                && stack.position.container == Container::Bag
                && BAG_QUEST_SLOTS.contains(&stack.position.slot)
                && stack.metadata.is_null()
                && (1..=item.max_stack).contains(&stack.quantity))
            .then_some((index, stack.quantity))
        })
}

/// 掉落上限按实物计算，交易保护不增加可掉落数量。
pub fn collection_held(assets: &Assets, item: &ItemDefinition) -> u32 {
    collection_stacks(assets, item)
        .map(|(_, quantity)| quantity)
        .fold(0, u32::saturating_add)
}

fn usable_stacks<'a>(
    assets: &'a Assets,
    item: &'a ItemDefinition,
) -> impl Iterator<Item = (usize, u32)> {
    collection_stacks(assets, item)
        .filter(|&(index, _)| assets.items[index].trade_lock_until.is_none())
}

pub fn collection_available(assets: &Assets, item: &ItemDefinition) -> u32 {
    usable_stacks(assets, item)
        .map(|(_, quantity)| quantity)
        .fold(0, u32::saturating_add)
}

fn collection_items<'a>(
    items: &'a ItemCatalog,
    required: &'a [RewardItem],
) -> impl Iterator<Item = Result<(&'a ItemDefinition, u32)>> {
    let mut seen = BTreeSet::new();
    required.iter().map(move |requirement| {
        let item = items.get(requirement.template)?;
        ensure!(
            matches!(item.bag_page, Some(BagPage::Quest)),
            "任务道具背包定义不符"
        );
        ensure!(
            requirement.quantity > 0 && seen.insert(item.template),
            "任务道具目标数量无效或重复"
        );
        Ok((item, requirement.quantity))
    })
}

pub fn collection_remaining(
    assets: &Assets,
    items: &ItemCatalog,
    required: &[RewardItem],
) -> Result<u32> {
    ensure!(
        (1..=32).contains(&required.len()),
        "任务道具目标数量超出范围"
    );
    let mut remaining = 0;
    for (index, target) in collection_items(items, required).enumerate() {
        let (item, quantity) = target?;
        if collection_available(assets, item) < quantity {
            remaining |= 1u32 << index;
        }
    }
    Ok(remaining)
}

pub fn consume_collection(
    assets: &mut Assets,
    items: &ItemCatalog,
    required: &[RewardItem],
) -> Result<Vec<(u16, u32)>> {
    ensure!(
        (1..=32).contains(&required.len()),
        "任务道具目标数量超出范围"
    );
    let mut plan = Vec::new();
    for target in collection_items(items, required) {
        let (item, mut left) = target?;
        for (index, available) in usable_stacks(assets, item) {
            let take = left.min(available);
            if take == 0 {
                break;
            }
            plan.push((index, take));
            left -= take;
        }
        ensure!(left == 0, "任务道具数量不足");
    }
    plan.sort_unstable_by_key(|&(index, _)| index);
    let mut consumed = Vec::with_capacity(plan.len());
    for (index, quantity) in plan.into_iter().rev() {
        consumed.push((assets.items[index].position.slot, quantity));
        assets.take(index, quantity)?;
    }
    consumed.sort_unstable();
    Ok(consumed)
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize)]
pub struct Progress {
    pub completed: u32,
    pub claimed: bool,
    #[serde(skip_serializing_if = "std::ops::Not::not")]
    pub accepted: bool,
}

#[derive(Deserialize)]
#[serde(tag = "action", rename_all = "snake_case", deny_unknown_fields)]
pub enum ProgressAction {
    Record { completed: u32 },
    Claim { revision: i64 },
}

impl Progress {
    pub fn accept(&mut self, prerequisite_met: bool) -> Result<()> {
        ensure!(!self.claimed && prerequisite_met, "任务当前不可接取");
        self.accepted = true;
        Ok(())
    }

    pub fn abandon(&mut self) -> Result<()> {
        ensure!(!self.claimed, "已交付的任务不可放弃");
        if self.accepted {
            *self = Self::default();
        }
        Ok(())
    }

    pub fn advance(&mut self, target: u32) {
        if !self.claimed && self.completed < target {
            self.completed += 1;
        }
    }

    pub fn record(&mut self, definition: &Milestone, completed: u32) -> Result<()> {
        ensure!(completed <= definition.target, "进度超过目标");
        self.completed = completed.max(self.completed);
        Ok(())
    }

    pub fn claim(
        &mut self,
        definition: &Milestone,
        items: &ItemCatalog,
        assets: &mut Assets,
    ) -> Result<()> {
        self.claim_with_gold(definition, items, assets, definition.gold)
    }

    pub fn claim_with_gold(
        &mut self,
        definition: &Milestone,
        items: &ItemCatalog,
        assets: &mut Assets,
        gold: i64,
    ) -> Result<()> {
        if self.claimed {
            return Ok(());
        }
        ensure!(self.completed >= definition.target, "尚未达到领取条件");
        for item in &definition.items {
            assets.grant(
                items.get(item.template)?,
                item.quantity,
                serde_json::Value::Null,
            )?;
        }
        if gold > 0 {
            assets.credit(gold)?;
        }
        self.claimed = true;
        Ok(())
    }
}

pub trait ProgressRepository {
    fn progress(&self, character: u16, id: u32) -> Result<Progress>;
    fn record_progress(
        &self,
        character: u16,
        id: u32,
        edit: impl FnOnce(&mut Progress) -> Result<()>,
    ) -> Result<Progress>;
}

#[cfg(test)]
mod tests;
