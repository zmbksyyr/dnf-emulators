use crate::inventory::{
    Assets, BAG_CONSUMABLE_SLOTS, BAG_EQUIPMENT_PAGE, Container, Item, Position,
};
use anyhow::{Context, Result, ensure};
use resources::items::ItemCatalog;

impl Item {
    pub fn dimensional_attribute(&self) -> u8 {
        super::enhancement_value(&self.metadata, "dimensional", 4) as u8
    }
}

pub struct DimensionalInvest {
    pub source: Position,
    pub source_template: u32,
    pub target: Position,
    pub target_template: u32,
    pub attribute: u8,
    pub change: bool,
}

impl Assets {
    pub fn invest_dimension(
        &mut self,
        items: &ItemCatalog,
        role: &crate::Role,
        request: &DimensionalInvest,
        now: u64,
    ) -> Result<(u8, u32)> {
        ensure!(
            request.source.container == Container::Bag
                && BAG_CONSUMABLE_SLOTS.contains(&request.source.slot)
                && request.target.container == Container::Bag
                && request.target.slot < BAG_EQUIPMENT_PAGE,
            "纯净书需要背包内的书和普通装备"
        );
        let source_index = self.index(request.source).context("缺少异次元属性书")?;
        let target_index = self.index(request.target).context("缺少待打造装备")?;
        let source = &self.items[source_index];
        let target = &self.items[target_index];
        let source_definition = items.get(source.template)?;
        let gear = items.get(target.template)?;
        let book = source_definition
            .dimensional_book
            .as_ref()
            .context("道具不能修改异次元属性")?;
        ensure!(
            source_definition.client_material == Some(request.source_template)
                && source.quantity >= book.count
                && source.trade_lock_until.is_none()
                && book.maximum_rank.is_some() == request.change
                && source.metadata.is_null(),
            "异次元属性书已变化或不可用"
        );
        let previous = target.dimensional_attribute();
        ensure!(
            target.quantity == 1
                && target.trade_lock_until.is_none()
                && match book.maximum_rank {
                    None => previous == 0,
                    Some(maximum) => previous != 0 && target.reinforcement() <= maximum,
                }
                && gear
                    .client_equipment
                    .is_some_and(|item| item.template == request.target_template)
                && gear
                    .equipment_slot
                    .is_some_and(|slot| matches!(slot, 0 | 2..=11 | 13))
                && !gear.dimensional_blocked
                && target.plain_or_fixed_growth(gear),
            "目标装备不能使用该异次元属性书"
        );
        ensure!(
            role.level >= source_definition.minimum_level
                && book.role_maximum.is_none_or(|max| role.level <= max)
                && (book.jobs.is_empty() || book.jobs.contains(&role.job))
                && book
                    .equipment_levels
                    .is_none_or(|[min, max]| (min..=max).contains(&gear.minimum_level))
                && gear
                    .dimensional_role_levels
                    .is_none_or(|[min, max]| (min..=max).contains(&role.level)),
            "角色或装备不满足异次元属性书条件"
        );
        let attribute = match (book.fixed_attribute, request.attribute) {
            (0, selected @ 1..=4) => selected,
            (fixed @ 1..=4, 0) => fixed,
            _ => anyhow::bail!("异次元属性选择无效"),
        };
        if attribute == previous {
            return Ok((attribute, source.quantity));
        }
        let cooldown = source.template;
        if book.cooldown_seconds != 0 {
            ensure!(
                self.cooldowns
                    .get(&cooldown)
                    .is_none_or(|&deadline| deadline <= now),
                "异次元属性书仍在冷却"
            );
        }
        let remaining = source.quantity - book.count;
        self.items[target_index].metadata["dimensional"] = attribute.into();
        self.take(source_index, book.count)?;
        if book.cooldown_seconds != 0 {
            self.cooldowns.retain(|_, deadline| *deadline > now);
            self.cooldowns.insert(
                cooldown,
                now.saturating_add(u64::from(book.cooldown_seconds)),
            );
        }
        Ok((attribute, remaining))
    }
}
