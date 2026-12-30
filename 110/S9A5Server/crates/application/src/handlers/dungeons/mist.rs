//! 雾之幕当前绑定角色的已证入口条件预检。
use crate::{App, ClientSession};
use anyhow::Result;
use resources::dungeons::advanced::mist::Area;

impl ClientSession {
    pub fn mist_curtain_preflight(&self, app: &App) -> Result<Option<Area>> {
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
        Ok(entry
            .meets_known_requirements(
                snapshot.role.level,
                &snapshot.quests.completed,
                &snapshot.quests.active,
                snapshot.fame,
            )
            .then_some(location))
    }
}

#[cfg(test)]
mod tests;
