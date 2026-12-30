//! 雾之幕当前绑定角色的已证入口条件预检。
use crate::{App, ClientSession};
use anyhow::Result;
use resources::dungeons::advanced::mist::{Area, Difficulty, RoleQualification};

impl ClientSession {
    pub fn mist_curtain_preflight(&self, app: &App) -> Result<Option<Area>> {
        Ok(self.mist_curtain_role_qualification(app)?.map(|entry| entry.area))
    }

    /// 供招募和候战入口读取当前角色与原生各难度名望条件。
    pub fn mist_curtain_role_qualification(&self, app: &App) -> Result<Option<RoleQualification>> {
        let s = &self.session;
        app.check_account(s)?;
        let Some(entry) = &app.resources.mist else {
            return Ok(None);
        };
        let Some((town, area)) = s.town_region() else {
            return Ok(None);
        };
        let Some(location) = entry.area(u32::from(s.channel), town, area) else {
            return Ok(None);
        };
        let Some(snapshot) = app.entrance_snapshot(s)? else {
            return Ok(None);
        };
        Ok(entry.role_qualification(
            location,
            snapshot.role.level,
            &snapshot.quests.completed,
            &snapshot.quests.active,
            snapshot.fame,
        ))
    }

    /// 核对候战区的指定图、门和命名难度。仅返回当前角色的已证条件。
    pub fn mist_curtain_selection_preflight(
        &self, app: &App, selection: u32, dungeon: u32, difficulty: Difficulty,
    ) -> Result<bool> {
        let Some(qualification) = self.mist_curtain_role_qualification(app)? else {
            return Ok(false);
        };
        let s = &self.session;
        Ok(qualification.meets_difficulty(difficulty)
            && app.resources.mist.as_ref().is_some_and(|entry| {
                entry.matches_selection(u32::from(s.channel), s.loc.town, s.loc.area, selection, dungeon)
            }))
    }
}

#[cfg(test)]
mod tests;
