//! 伊斯大陆当前绑定角色的只读入口资格。
use crate::{App, ClientSession};
use anyhow::Result;
use resources::dungeons::advanced::ispins::Area;

impl ClientSession {
    pub fn ispins_preflight(&self, app: &App) -> Result<Option<Area>> {
        let s = &self.session;
        app.check_account(s)?;
        let Some(entry) = &app.resources.ispins else {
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
    fn v50_ispins_preflight_checks_current_role_quest_level_fame_and_area_without_writes()
    -> Result<()> {
        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path)?;
        let entry = DungeonLoader::new(&mut archive, None, None)
            .ispins_entrance()?
            .unwrap();
        let quest = u16::try_from(entry.guide.quest)?;
        let fame = entry.minimum_fame;
        let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
        app.resources
            .quests
            .history_only
            .insert(quest_progress_id(quest), quest);
        app.resources
            .quests
            .history_only
            .insert(quest_progress_id(13714), 13714);
        app.resources.catalog.fame = fame;
        app.resources.ispins = Some(entry);
        let mut client = ClientSession::new(11, 33102);
        client.session = login(&app, 11, 1).0;
        let character = client.session.selected.unwrap();
        client.session.loc = wire::town::Location::new(146, 1, 815, 328);
        assert_eq!(client.ispins_preflight(&app)?, None);
        client.session.channel = 81;
        assert_eq!(client.ispins_preflight(&app)?, None);
        app.db
            .record_progress(character, quest_progress_id(quest), |p| {
                p.accepted = true;
                p.completed = 1;
                p.claimed = true;
                Ok(())
            })?;
        app.resources.catalog.fame = fame - 1;
        client.session.epic_fame_floor = fame;
        assert_eq!(client.ispins_preflight(&app)?, None);
        app.resources.catalog.fame = fame;
        let assets = app.db.assets(character)?;
        let role = serde_json::to_value(app.db.get(character)?)?;
        let (recruit, writes) = store::observe_writes(|| client.ispins_preflight(&app));
        assert_eq!(recruit?, Some(Area::Recruiting));
        assert_eq!(writes.commits, 0);
        assert_eq!(client.ispins_preflight(&app)?, Some(Area::Recruiting));
        client.session.loc = wire::town::Location::new(146, 2, 587, 369);
        assert_eq!(client.ispins_preflight(&app)?, Some(Area::Waiting));
        client.session.loc = wire::town::Location::new(146, 0, 0, 0);
        assert_eq!(client.ispins_preflight(&app)?, None);
        client.session.loc = wire::town::Location::new(160, 2, 0, 0);
        assert_eq!(client.ispins_preflight(&app)?, None);
        assert_eq!(app.db.assets(character)?, assets);
        assert_eq!(serde_json::to_value(app.db.get(character)?)?, role);

        client.session.loc = wire::town::Location::new(146, 2, 587, 369);
        app.db.change(character, |saved| {
            saved.level = 109;
            Ok(())
        })?;
        assert_eq!(client.ispins_preflight(&app)?, None);
        let mut other = ClientSession::new(11, 33102);
        other.session = login(&app, 11, 2).0;
        other.session.channel = 81;
        other.session.loc = wire::town::Location::new(146, 2, 587, 369);
        app.db.record_progress(
            other.session.selected.unwrap(),
            quest_progress_id(13714),
            |p| {
                p.accepted = true;
                p.completed = 1;
                p.claimed = true;
                Ok(())
            },
        )?;
        assert_eq!(other.ispins_preflight(&app)?, None);
        Ok(())
    }
}
