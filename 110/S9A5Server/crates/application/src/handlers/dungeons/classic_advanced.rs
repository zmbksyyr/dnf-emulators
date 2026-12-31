//! 三座高级副本及贵族机要普通本的当前角色入口条件查询。
use crate::{App, ClientSession, session::{Scene, Session}};
use anyhow::Result;
use resources::dungeons::advanced::noblesse::Area;

fn entrance_region(s: &Session) -> Option<(u32, u32)> {
    matches!(s.scene, Scene::Town | Scene::SoloSelection).then_some((s.loc.town, s.loc.area))
}

impl ClientSession {
    /// 核对指定首入图、原生门、档位及实际角色条件。查询不涉及队伍和消耗。
    pub fn classic_advanced_preflight(
        &self,
        app: &App,
        dungeon: u32,
        selection: u32,
        difficulty: u8,
    ) -> Result<bool> {
        let s = &self.session;
        app.check_account(s)?;
        let Some((town, area)) = entrance_region(s) else {
            return Ok(false);
        };
        let Some(entry) = app.resources.classic_advanced.get(&dungeon)
            .and_then(|entries| entries.get(usize::from(difficulty))) else {
            return Ok(false);
        };
        if entry.difficulty != difficulty || !entry.matches_selection(town, area, selection, dungeon) {
            return Ok(false);
        }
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

    /// 当前角色在原生招募或候战区的已证条件。名望不作为个人招募门槛。
    pub fn noblesse_preflight(&self, app: &App, difficulty: u8) -> Result<Option<Area>> {
        let s = &self.session;
        app.check_account(s)?;
        let Some((town, area)) = entrance_region(s) else {
            return Ok(None);
        };
        let Some(entry) = app.resources.noblesse.as_ref()
            .and_then(|entries| entries.get(usize::from(difficulty))) else {
            return Ok(None);
        };
        let Some(location) = entry.area(u32::from(s.channel), town, area) else {
            return Ok(None);
        };
        let Some(snapshot) = app.entrance_snapshot(s)? else {
            return Ok(None);
        };
        Ok((entry.difficulty == difficulty
            && entry.allows(snapshot.role.level, &snapshot.quests.completed)).then_some(location))
    }
}

#[cfg(test)]
mod tests;
