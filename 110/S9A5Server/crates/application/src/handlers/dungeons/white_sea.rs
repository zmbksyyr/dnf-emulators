//! 白云溪谷及索利达里斯当前绑定角色的已证入口条件预检。
use crate::{App, ClientSession};
use anyhow::Result;

impl ClientSession {
    /// 核对已有场景、真实角色与逐档原生资格，尚不判定合法建队或正式入口模式。
    pub fn white_sea_preflight(
        &self,
        app: &App,
        dungeon: u32,
        selection: u32,
        difficulty: u8,
    ) -> Result<bool> {
        let s = &self.session;
        app.check_account(s)?;
        let Some((town, area)) = s.town_region() else {
            return Ok(false);
        };
        let Some(entry) = [&app.resources.white_cloud, &app.resources.solidaris]
            .into_iter()
            .flatten()
            .filter_map(|tiers| tiers.get(usize::from(difficulty)))
            .find(|entry| {
                entry.difficulty == difficulty
                    && entry.matches_selection(town, area, selection, dungeon)
            })
        else {
            return Ok(false);
        };
        let Some(snapshot) = app.entrance_snapshot(s)? else {
            return Ok(false);
        };
        Ok(entry.allows(
            snapshot.role.level,
            &snapshot.quests.completed,
            &snapshot.quests.active,
            snapshot.fame,
        ))
    }
}

#[cfg(test)]
mod tests;
