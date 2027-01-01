use crate::inventory::{Assets, BAG_EQUIPMENT_PAGE, Container, Position};
use anyhow::{Context, Result, ensure};
use resources::{
    equipment::gear_upgrade::Rules,
    items::{ItemCatalog, ItemDefinition},
};

impl Assets {
    pub fn upgrade_gear(
        &mut self,
        items: &ItemCatalog,
        rules: &Rules,
        role: &crate::Role,
        position: Position,
    ) -> Result<u32> {
        let index = self.index(position).context("神装备升级目标槽为空")?;
        let item = &self.items[index];
        let source = items.get(item.template)?;
        let old_gear = source
            .client_equipment
            .context("神装备升级目标缺少装备资源")?;
        let target_id = rules
            .target(old_gear.template)
            .context("该装备没有神装备升级映射")?;
        let target = items.get(target_id)?;
        let new_gear = target
            .client_equipment
            .context("神装备升级结果缺少装备资源")?;
        let correct_slot = match position.container {
            Container::Bag => position.slot < BAG_EQUIPMENT_PAGE,
            Container::Worn => u8::try_from(position.slot).is_ok_and(|slot| {
                source.fits_worn_slot(slot) && role.can_equip_in_slot(target, slot)
            }),
            _ => false,
        };
        ensure!(
            correct_slot
                && item.quantity == 1
                && item.trade_lock_until.is_none()
                && source.minimum_level == 105
                && target.minimum_level == 110
                && source.same_inheritance_category(target)
                && item.valid_quality_metadata(source) && item.valid_quality_metadata(target)
                && new_gear.template == target_id,
            "神装备升级目标已变化或不可用"
        );
        let options = item.fixed_growth().context("神装备升级目标缺少合法词条")?;
        let allows = |definition: &ItemDefinition| {
            if definition.custom_options.is_some() {
                definition.allows_growth_options(options)
            } else {
                definition
                    .client_equipment
                    .and_then(|gear| gear.fixed_growth)
                    == Some(options)
            }
        };
        ensure!(allows(source) && allows(target), "神装备升级的词条不相容");
        ensure!(
            item.growth_exp() >= rules.required_exp(),
            "神装备升级的词条经验不足"
        );
        ensure!(
            item.sockets().is_empty() || source.socket_colors == target.socket_colors,
            "神装备升级的徽章孔不相容"
        );
        let durability = item.durability.unwrap_or(old_gear.durability);
        ensure!(
            durability <= new_gear.durability,
            "当前耐久超出神装备资源上限"
        );
        let durability = item
            .durability
            .or((durability != new_gear.durability).then_some(durability));

        self.pay_gear_cost(rules.costs())?;
        let index = self.index(position).context("神装备升级目标已变化")?;
        self.items[index].template = target.template;
        self.items[index].durability = durability;
        Ok(new_gear.template)
    }
}
