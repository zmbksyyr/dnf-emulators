//! 仅核对受信当前角色的次元回廊入口资格，无建队或战局写入。
use crate::{App, ClientSession};
use anyhow::Result;
use resources::dungeons::advanced::cloister::Area;

impl ClientSession {
    pub fn cloister_preflight(&self, app: &App) -> Result<Option<Area>> {
        let s = &self.session;
        app.check_account(s)?;
        let Some(entry) = &app.resources.cloister else {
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
            && entry.meets_requirements(
                snapshot.role.level,
                &snapshot.quests.completed,
                &snapshot.quests.active,
                snapshot.fame,
            ))
        .then_some(location))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::tests::login;
    use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
    use resources::{dungeons::DungeonLoader, pvf::Archive, quests::quest_progress_id};

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
    fn v50_cloister_preflight_uses_current_role_quest_fame_and_region_without_writes() -> Result<()>
    {
        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path)?;
        let entry = DungeonLoader::new(&mut archive, None, None)
            .cloister_entrance()?
            .unwrap();
        let quest = entry.guide.quest as u16;
        let progress = quest_progress_id(quest);
        let channel_fame = entry.channel_fame;
        let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
        app.resources.quests.history_only.insert(progress, quest);
        app.resources.catalog.fame = channel_fame;
        app.resources.cloister = Some(entry);

        let mut client = ClientSession::new(11, 33102);
        client.session = login(&app, 11, 1).0;
        let character = client.session.selected.unwrap();
        client.session.loc = wire::town::Location::new(160, 1, 568, 311);
        assert_eq!(client.cloister_preflight(&app)?, None);
        client.session.channel = 84;
        assert_eq!(client.cloister_preflight(&app)?, None);
        app.db.record_progress(character, progress, |p| {
            p.accepted = true;
            p.completed = 1;
            p.claimed = true;
            Ok(())
        })?;
        app.resources.catalog.fame = channel_fame - 1;
        client.session.epic_fame_floor = channel_fame;
        assert_eq!(client.cloister_preflight(&app)?, None);
        app.resources.catalog.fame = channel_fame;
        let before = app.db.assets(character)?;
        let role = serde_json::to_value(app.db.get(character)?)?;
        let (recruiting, writes) = store::observe_writes(|| client.cloister_preflight(&app));
        assert_eq!(recruiting?, Some(Area::Recruiting));
        assert_eq!(writes.commits, 0);
        client.session.loc = wire::town::Location::new(160, 2, 644, 163);
        assert_eq!(client.cloister_preflight(&app)?, Some(Area::Waiting));
        client.session.loc = wire::town::Location::new(160, 0, 0, 0);
        assert_eq!(client.cloister_preflight(&app)?, None);
        client.session.loc = wire::town::Location::new(198, 2, 0, 0);
        assert_eq!(client.cloister_preflight(&app)?, None);
        assert_eq!(app.db.assets(character)?, before);
        assert_eq!(serde_json::to_value(app.db.get(character)?)?, role);
        client.session.loc = wire::town::Location::new(160, 2, 644, 163);
        app.db.change(character, |saved| {
            saved.level = 109;
            Ok(())
        })?;
        assert_eq!(client.cloister_preflight(&app)?, None);
        let mut other = ClientSession::new(11, 33102);
        other.session = login(&app, 11, 2).0;
        other.session.channel = 84;
        other.session.loc = wire::town::Location::new(160, 2, 644, 163);
        assert_eq!(other.cloister_preflight(&app)?, None);
        Ok(())
    }
}
