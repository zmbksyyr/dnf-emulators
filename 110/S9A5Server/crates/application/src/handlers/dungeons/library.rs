//! 书库和记录室当前绑定角色的静态入口条件预检。
use crate::{App, ClientSession};
use anyhow::Result;

impl ClientSession {
    /// 核对已证角色条件、独立图与难度；完整疲劳和材料资格由专用入场另行确认。
    pub fn library_or_scriptorium_preflight(
        &self,
        app: &App,
        dungeon: u32,
        selection: u32,
        difficulty: u8,
    ) -> Result<bool> {
        let s = &self.session;
        app.check_account(s)?;
        if difficulty != 0 {
            return Ok(false);
        }
        let Some((town, area)) = s.town_region() else {
            return Ok(false);
        };
        let library = app.resources.library.as_ref().filter(|entry| {
            let route = entry.route();
            route.id == dungeon
                && (route.town, route.area) == (town, area)
                && route.matches_selection(selection)
        });
        let scriptorium = app.resources.scriptorium.as_ref().filter(|entry| {
            entry.dungeon == dungeon
                && (entry.town, entry.area) == (town, area)
                && (selection == 0 || selection == entry.gate())
        });
        if library.is_none() && scriptorium.is_none() {
            return Ok(false);
        }
        let Some(snapshot) = app.entrance_snapshot(s)? else {
            return Ok(false);
        };
        let completed = &snapshot.quests.completed;
        let active = &snapshot.quests.active;
        Ok(library.is_some_and(|entry| {
            completed.contains(&entry.quest())
                && entry.route().allows_entry_with_fame(
                    snapshot.role.level,
                    completed,
                    active,
                    snapshot.fame,
                )
        }) || scriptorium.is_some_and(|entry| {
            entry.allows(
                town,
                area,
                selection,
                snapshot.role.level,
                snapshot.fame,
                completed,
                active,
            )
        }))
    }
}

#[cfg(test)]
mod tests;
