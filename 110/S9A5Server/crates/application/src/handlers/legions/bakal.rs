//! 巴卡尔当前角色与区域的只读资格预检。
use crate::{App, ClientSession};
use anyhow::Result;
use resources::dungeons::advanced::bakal::Area;

impl ClientSession {
    pub fn bakal_preflight(&self, app: &App) -> Result<Option<Area>> {
        let s = &self.session;
        app.check_account(s)?;
        let Some(entry) = &app.resources.bakal else {
            return Ok(None);
        };
        let Some((town, area)) = s.town_region() else {
            return Ok(None);
        };
        let Some(location) = entry.area(u32::from(s.channel), town, area) else {
            return Ok(None);
        };
        let Some(character) = s
            .selected
            .filter(|&id| s.account.is_some() && s.role.as_ref().is_some_and(|role| role.id == id))
        else {
            return Ok(None);
        };
        if s.solo.is_some() || s.tutorial_skip.is_some() {
            return Ok(None);
        }
        let snapshot = app.town_entry(character)?;
        Ok((snapshot.role.pending_tutorial.is_none()
            && entry.meets_known_requirements(
                snapshot.role.level,
                &snapshot.quests.completed,
                snapshot.fame,
            ))
        .then_some(location))
    }
}

#[cfg(test)]
mod tests;
