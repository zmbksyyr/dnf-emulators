use crate::Role;
use anyhow::{Context, Result};
use resources::{Catalog, TownSpawn, shops};

impl Role {
    pub fn town_spawn(
        &self,
        catalog: &Catalog,
        towns: &shops::Catalog,
        completed: &[u32],
        active: &[u32],
    ) -> Result<Option<TownSpawn>> {
        let Some(spawn) = self.last_town.or(catalog.starting_town) else {
            return Ok(None);
        };
        let allowed = |point: &TownSpawn| {
            towns.allows_region((point.town, point.area), self.level, completed, active)
        };
        // 精简目录可能没有该区域的布局，只有已知关闭的区域才改用其他落点。
        if !towns.has_region((spawn.town, spawn.area)) || allowed(&spawn) {
            return Ok(Some(spawn));
        }
        let fallback = [catalog.starting_town, towns.seria_outdoor]
            .into_iter()
            .flatten()
            .find(allowed)
            .context("原城镇区域已关闭，缺少可用的入城落点")?;
        Ok(Some(fallback))
    }

    pub fn remember_town(&mut self, position: TownSpawn) {
        self.last_town = Some(position);
    }
}
