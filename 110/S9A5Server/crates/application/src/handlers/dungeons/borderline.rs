//! 异面边界当前绑定角色的只读入口及档位预检。
use crate::{App, ClientSession};
use anyhow::Result;
use resources::dungeons::advanced::borderline::Area;

impl ClientSession {
    pub fn borderline_preflight(&self, app: &App, difficulty: u8) -> Result<Option<Area>> {
        let s = &self.session;
        app.check_account(s)?;
        let Some(entry) = &app.resources.borderline_admission else {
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
        Ok(entry.meets_known_requirements(
            difficulty, snapshot.role.level, &snapshot.quests.completed,
            &snapshot.quests.active, snapshot.fame,
        ).then_some(location))
    }
}

#[cfg(test)]
mod tests;
