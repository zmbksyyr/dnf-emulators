use super::Role;
use crate::equipment::EquippedEnhancement;
use resources::Catalog;

impl Role {
    pub fn fame(
        &self,
        catalog: &Catalog,
        items: &resources::items::ItemCatalog,
        equipment: impl IntoIterator<Item = EquippedEnhancement>,
    ) -> u32 {
        let equipment_fame = equipment
            .into_iter()
            .filter_map(|gear| items.get(gear.template).ok().map(|item| (item, gear)))
            // 穿戴快照也包含快捷栏，配方消耗品和升级券不提供装备名望。
            .filter(|(item, _)| item.use_recipe.is_none() && item.level_up_ticket_maximum.is_none())
            .map(|(item, gear)| {
                let emblem_fame = gear
                    .emblems
                    .into_iter()
                    .zip(&item.socket_colors)
                    .filter(|(id, _)| {
                        *id != 0 && (!item.avatar_drill_required || gear.avatar_drilled)
                    })
                    .filter_map(|(id, color)| {
                        // 镶嵌记录保存客户端编号，内部同号的物品可能另有映射。
                        let emblem = items
                            .get(id)
                            .ok()
                            .filter(|entry| entry.client_material == Some(id))
                            .or_else(|| {
                                items
                                    .definitions()
                                    .find(|entry| entry.client_material == Some(id))
                            })?;
                        (emblem.socket_material.as_ref()?.mask & color != 0).then_some(emblem.fame)
                    })
                    .fold(0u32, u32::saturating_add);
                item.fame
                    .saturating_add(self.enhancement_fame(catalog, item, gear))
                    .saturating_add(items.enchantment_fame(gear.card))
                    .saturating_add(emblem_fame)
                    .saturating_add(items.option_growth_fame(item, gear.growth_exp))
                    .saturating_add(items.fusion_fame(gear.fusion_template))
            })
            .fold(0u32, u32::saturating_add);
        equipment_fame.max(self.fame_floor(catalog))
    }

    fn enhancement_fame(
        &self,
        catalog: &Catalog,
        definition: &resources::items::ItemDefinition,
        gear: EquippedEnhancement,
    ) -> u32 {
        let Some(rarity) = definition.enhancement_fame_rarity else {
            return 0;
        };
        let weapon = definition.equipment_slot == Some(0);
        let weights = [0.5f32, 0.55, 0.6, 0.65, 1.0, 0.65, 0.72, 1.25];
        let Some(&weight) = weights.get(usize::from(rarity)) else {
            return 0;
        };
        let level_band = i32::from(definition.minimum_level) / 5 + 1;
        let base = ((0.65f32.powi(21 - level_band) * 464.0).ceil() * weight).ceil();
        let slot_factor = if weapon { 1.06 } else { 0.34 };
        let value = |rank, amplify| {
            let tier = match rank {
                1..=7 => 0.2,
                8..=9 => 0.3,
                10 => 0.38,
                11 => 0.68,
                _ => 1.0,
            };
            let mode_factor = if amplify { 1.0 } else { 0.9 };
            (base * f32::from(rank) * tier * (1.0 / 12.0) * mode_factor * slot_factor).ceil() as u32
        };
        let has_skill = |id| self.skills.iter().any(|row| row.id == id && row.level > 0);
        let profile = match (self.job, self.grow) {
            (1, 3) | (7, 3) => 2,
            (2, 4) | (4, 3) => 1,
            (3, 3) if has_skill(301) => 2,
            (3, 3) => 1,
            (4, 1) | (5, 4) | (16, 1) => 4,
            (9, _) => 6,
            (job, grow) => catalog
                .jobs
                .get(&job)
                .and_then(|career| career.fame_profiles.get(&grow))
                .copied()
                .unwrap_or_default(),
        };
        let support = matches!((self.job, self.grow), (3, 5) | (14 | 16, 1))
            || ((self.job, self.grow) == (4, 1) && !has_skill(258));
        let matches_attribute = match profile {
            1 | 3 => (1..=3).contains(&gear.dimensional),
            2 | 4 => matches!(gear.dimensional, 1 | 2 | 4),
            6 => (1..=4).contains(&gear.dimensional),
            7 => matches!(gear.dimensional, 1 | 2),
            _ => false,
        };
        let mode = if gear.dimensional == 0 {
            (!weapon || profile == 0 || !support && !matches!(profile, 3 | 4)).then_some(false)
        } else if profile == 0 || self.job == 17 {
            Some(true)
        } else if weapon {
            if support || matches!(profile, 3 | 4) {
                matches_attribute.then_some(true)
            } else {
                Some(matches_attribute || !matches!(profile, 1 | 2 | 6))
            }
        } else if definition.equipment_slot == Some(13) {
            if support {
                matches_attribute.then_some(true)
            } else {
                Some(matches_attribute || !matches!(profile, 1..=4 | 6))
            }
        } else {
            Some(matches_attribute)
        };
        let upgrade = mode.map_or(0, |amplify| value(gear.rank, amplify));
        let forge = if weapon && (support || !matches!(profile, 1 | 2 | 6)) {
            value(
                catalog
                    .forging_fame_ranks
                    .get(&gear.forge)
                    .copied()
                    .unwrap_or_default(),
                false,
            )
        } else {
            0
        };
        upgrade.max(forge)
    }

    pub fn fame_floor(&self, catalog: &Catalog) -> u32 {
        if self.level >= 110 && !self.created {
            catalog.fame
        } else {
            0
        }
    }
}
