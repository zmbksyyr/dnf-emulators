use crate::inventory::{Assets, Container, Position};
use anyhow::{Context, Result, ensure};
use resources::items::ItemCatalog;

impl Assets {
    pub fn wear_equipment(&mut self, catalog: &ItemCatalog, slot: u8) -> Result<Option<Position>> {
        let position = match slot {
            12 | 14..=18 => Position::worn(u16::from(slot) - 12)?,
            31 => {
                let charm = self
                    .items
                    .iter()
                    .filter(|item| {
                        item.position.container == Container::Shortcut
                            && catalog
                                .get(item.template)
                                .is_ok_and(|definition| definition.charm)
                    })
                    .min_by_key(|item| item.position.slot);
                let Some(charm) = charm else { return Ok(None) };
                charm.position
            }
            _ => anyhow::bail!("该穿戴槽不消耗耐久"),
        };
        let index = self.index(position).context("耐久装备槽为空")?;
        let item = &mut self.items[index];
        let definition = catalog.get(item.template)?;
        let equipment = definition.client_equipment.context("缺少装备资源")?;
        ensure!(
            item.quantity == 1
                && item.plain_or_fixed_growth(definition)
                && equipment.durability > 0
                && (if slot == 31 {
                    definition.charm
                } else {
                    definition.equipment_slot.map(u16::from) == Some(position.slot)
                        && !definition.is_avatar()
                        && !definition.is_creature()
                }),
            "装备不支持耐久扣减"
        );
        let current = item.durability.unwrap_or(equipment.durability);
        ensure!(current <= equipment.durability, "当前耐久超出资源上限");
        if current == 0 {
            return Ok(None);
        }
        item.durability = Some(current - 1);
        Ok(Some(position))
    }

    pub fn repair_equipment(
        &mut self,
        catalog: &ItemCatalog,
        target: Option<Position>,
    ) -> Result<Vec<Position>> {
        let mut repairs = Vec::new();
        let mut cost = 0i64;
        if let Some(position) = target {
            let index = self.index(position).context("修理槽为空")?;
            ensure!(
                catalog
                    .get(self.items[index].template)?
                    .client_equipment
                    .is_some_and(|equipment| equipment.durability > 0),
                "该装备没有可修理的耐久"
            );
        }
        for (index, item) in self.items.iter().enumerate() {
            let position = item.position;
            if !target.map_or(
                matches!(position.container, Container::Worn | Container::Shortcut),
                |target| target == position,
            ) {
                continue;
            }
            let Some(current) = item.durability else {
                continue;
            };
            let definition = catalog.get(item.template)?;
            let maximum = definition
                .client_equipment
                .map_or(0, |gear| gear.durability);
            ensure!(current <= maximum, "当前耐久超出资源上限");
            if current == maximum {
                continue;
            }
            ensure!(
                item.quantity == 1 && item.plain_or_fixed_growth(definition),
                "不支持此耐久实例"
            );
            let price = definition.repair.context("缺少该装备的普通修理价格")?;
            let base = i64::from(price.price) * (i64::from(price.grade) + 5) / 10;
            let amount = (base as f32 * price.rate / f32::from(maximum)
                * f32::from(maximum - current)
                + 0.5)
                .trunc();
            ensure!(
                amount.is_finite() && (0.0..i32::MAX as f32).contains(&amount),
                "修理价格超出范围"
            );
            cost = cost
                .checked_add(amount as i64)
                .context("修理总价超出范围")?;
            repairs.push(index);
        }
        ensure!(self.gold >= cost, "修理金币不足");
        self.gold -= cost;
        Ok(repairs
            .into_iter()
            .map(|index| {
                let item = &mut self.items[index];
                item.durability = None;
                item.position
            })
            .collect())
    }
}
