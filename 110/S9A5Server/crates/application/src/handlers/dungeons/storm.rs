//! 风暴根图及实际档位的当前角色只读入口条件。
use crate::{App, ClientSession, session::Scene};
use anyhow::Result;
use resources::dungeons::storm::Qualification;

impl ClientSession {
    /// 仅核原生门区、图和档位及当前角色条件。动态档返回待核名望，不授予入场。
    pub fn storm_preflight(
        &self,
        app: &App,
        requested: u32,
        selection: u32,
        difficulty: u8,
    ) -> Result<Option<Qualification>> {
        let s = &self.session;
        app.check_account(s)?;
        if !matches!(s.scene, Scene::Town | Scene::SoloSelection) {
            return Ok(None);
        }
        let Some(entry) = app.resources.storm_entrances.iter().find(|entry| {
            entry.matches_selection(s.loc.town, s.loc.area, selection, requested, difficulty)
        }) else {
            return Ok(None);
        };
        let Some(snapshot) = app.entrance_snapshot(s)? else {
            return Ok(None);
        };
        Ok(entry.qualification(
            snapshot.role.level,
            &snapshot.quests.completed,
            &snapshot.quests.active,
            snapshot.fame,
        ))
    }
}

#[cfg(test)]
mod tests;
