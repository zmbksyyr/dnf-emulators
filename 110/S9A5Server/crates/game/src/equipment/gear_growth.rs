use crate::inventory::{Assets, BAG_EQUIPMENT_PAGE, Container, Position};
use anyhow::{Context, Result, ensure};
use resources::{
    equipment::gear_growth::{GrowthBonus, Rules},
    items::ItemCatalog,
};

impl Assets {
    pub fn grow_equipment(
        &mut self,
        items: &ItemCatalog,
        rules: &Rules,
        position: Position,
        template: u32,
        stones: [u32; 4],
        draw: impl FnMut(u32) -> Result<u32>,
    ) -> Result<GrowthBonus> {
        let index = self.index(position).context("缺少成长目标")?;
        let target = &self.items[index];
        let definition = items.get(target.template)?;
        let gear = definition.client_equipment.context("成长目标不是装备")?;
        ensure!(
            ((position.container == Container::Bag && position.slot < BAG_EQUIPMENT_PAGE)
                || (position.container == Container::Worn
                    && definition.fits_worn_slot(position.slot.try_into()?)))
                && gear.template == template
                && target.quantity == 1
                && target.trade_lock_until.is_none()
                && target.plain_or_fixed_growth(definition),
            "成长目标已变化或不可用"
        );
        let saved_options = target.fixed_growth();
        let options = saved_options
            .or(gear.fixed_growth)
            .filter(|&options| definition.allows_growth_options(options))
            .context("成长装备没有有效词条")?;
        // 零经验可以省略存储，仅未保存词条的旧装备沿用模板初值。
        let previous = saved_options.map_or(gear.initial_growth_exp, |_| target.growth_exp());
        let limit = rules.limit(definition)?;
        ensure!(previous < limit, "装备词条已经达到成长上限");
        let (experience, cost) = rules.quote(stones)?;
        let bonus = rules.critical_bonus(stones, draw)?;
        let experience = previous
            .saturating_add(experience)
            .saturating_add(bonus.experience)
            .min(limit);

        self.pay_gear_cost(&cost)?;
        let target = self.index(position).context("成长目标已变化")?;
        self.items[target].metadata["fixed_growth"] = serde_json::json!(options);
        self.items[target].metadata["growth_exp"] = experience.into();
        Ok(bonus)
    }
}
