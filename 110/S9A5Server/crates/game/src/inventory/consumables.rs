use super::{Assets, BAG_CONSUMABLE_SLOTS, Container, Position};
use crate::Role;
use anyhow::{Context, Result, ensure};
use resources::items::{ItemCatalog, UseScene};
use serde_json::Value;

impl Assets {
    pub fn use_item(
        &mut self,
        catalog: &ItemCatalog,
        role: &mut Role,
        source: Position,
        expected_template: u32,
        in_combat: bool,
        now: u64,
    ) -> Result<()> {
        self.consume(catalog, role, source, expected_template, in_combat, now, false)
    }

    /// Caller must authorize and persist the matching active guide in the same transaction.
    pub fn use_guided_item(
        &mut self,
        catalog: &ItemCatalog,
        role: &mut Role,
        source: Position,
        expected_template: u32,
        in_combat: bool,
        now: u64,
    ) -> Result<()> {
        self.consume(catalog, role, source, expected_template, in_combat, now, true)
    }

    fn consume(
        &mut self,
        catalog: &ItemCatalog,
        role: &mut Role,
        source: Position,
        expected_template: u32,
        in_combat: bool,
        now: u64,
        guided: bool,
    ) -> Result<()> {
        ensure!(
            source.container == Container::Shortcut
                || (source.container == Container::Bag
                    && BAG_CONSUMABLE_SLOTS.contains(&source.slot)),
            "道具使用需要消耗品栏或快捷栏"
        );
        let index = self.index(source).context("消耗品槽为空")?;
        let item = &self.items[index];
        let definition = catalog.get(item.template)?;
        let recipe = definition.use_recipe.as_ref().context("道具没有使用配方")?;
        ensure!(recipe.scene.guided() == guided, "引导道具必须由对应任务处理");
        if guided {
            ensure!(item.template == expected_template && item.durability.is_none()
                && matches!(definition.bag_page, Some(resources::items::BagPage::Consumables))
                && (1..=definition.max_stack).contains(&item.quantity)
                && definition.epic_period_days.is_none() && recipe.reward.is_none() && recipe.clear_boost.is_none(),
                "引导道具的实例或资源不符");
        }
        ensure!(
            definition.client_material == Some(expected_template)
                && item.metadata.is_null()
                && recipe.maximum_level.is_none_or(|max| role.level <= max)
                && definition.can_wear(role.level, role.job, role.grow, |skill| {
                    role.skills
                        .iter()
                        .any(|row| row.id == skill && row.level > 0)
                }),
            "道具实例或角色资格不符"
        );
        ensure!(
            matches!(
                (recipe.scene, in_combat),
                (UseScene::Either, _) | (UseScene::Town, false) | (UseScene::Combat, true)
                    | (UseScene::Guided, _) | (UseScene::GuidedCombat, true)
            ),
            "当前场景无法使用该道具"
        );
        ensure!(
            self.cooldowns
                .get(&recipe.cooldown_group)
                .is_none_or(|&until| until <= now),
            "道具仍在冷却"
        );
        let until = now
            .checked_add(u64::from(recipe.cooldown_seconds))
            .context("道具冷却超出范围")?;
        let mut candidate = self.clone();
        candidate.take(index, 1)?;
        if let Some(reward) = &recipe.reward {
            candidate.grant(catalog.get(reward.template)?, reward.quantity, Value::Null)?;
        }
        if let Some(boost) = recipe.clear_boost {
            ensure!(
                role.clear_potion.is_none_or(|p| p.expires_at <= now),
                "已有生效的通关经验药剂"
            );
            role.clear_potion = Some(crate::dungeons::experience::ClearPotion {
                basis_points: boost.basis_points,
                expires_at: now
                    .checked_add(u64::from(boost.seconds))
                    .context("经验药剂到期时间超出范围")?,
            });
        }
        candidate.cooldowns.retain(|_, deadline| *deadline > now);
        candidate.cooldowns.insert(recipe.cooldown_group, until);
        *self = candidate;
        Ok(())
    }
}
