//! 机械崛起·开战当前绑定角色的已证入口条件预检。
use crate::{App, ClientSession};
use anyhow::Result;
use resources::dungeons::advanced::warpath::Area;

impl ClientSession {
    pub fn warpath_preflight(&self, app: &App) -> Result<Option<Area>> {
        let s = &self.session;
        app.check_account(s)?;
        let Some(entry) = &app.resources.warpath else {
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
    fn warpath_preflight_checks_bound_role_and_entrance_without_writes() -> Result<()> {
        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path)?;
        let entry = DungeonLoader::new(&mut archive, None, None).warpath_entrance()?;
        let quest = u16::try_from(entry.quest)?;
        let progress = quest_progress_id(quest);
        let fame = entry.channel_fame.max(entry.dungeon_fame);
        let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
        app.resources.quests.history_only.insert(progress, quest);
        app.resources.catalog.fame = fame;
        app.resources.warpath = Some(entry);
        let mut client = ClientSession::new(11, 33102);
        client.session = login(&app, 11, 1).0;
        let character = client.session.selected.unwrap();
        client.session.loc = wire::town::Location::new(161, 1, 0, 0);
        assert_eq!(client.warpath_preflight(&app)?, None);
        client.session.channel = 83;
        assert_eq!(client.warpath_preflight(&app)?, None);
        app.db.record_progress(character, progress, |p| {
            p.accepted = true;
            Ok(())
        })?;
        assert_eq!(client.warpath_preflight(&app)?, None);
        app.db.record_progress(character, progress, |p| {
            p.completed = 1;
            p.claimed = true;
            Ok(())
        })?;
        app.resources.catalog.fame = fame - 1;
        client.session.epic_fame_floor = fame;
        assert!(app.town_entry(character)?.fame < fame);
        assert_eq!(client.warpath_preflight(&app)?, None);
        app.resources.catalog.fame = fame;
        assert_eq!(app.town_entry(character)?.fame, fame);

        let assets = app.db.assets(character)?;
        let role = serde_json::to_value(app.db.get(character)?)?;
        let quests = app.db.quest_progress(character, app.quest_progress_ids())?;
        let (checked, writes) = store::observe_writes(|| -> Result<()> {
            assert_eq!(client.warpath_preflight(&app)?, Some(Area::Recruiting));
            client.session.loc = wire::town::Location::new(161, 2, 0, 0);
            assert_eq!(client.warpath_preflight(&app)?, Some(Area::Waiting));
            client.session.channel = 82;
            assert_eq!(client.warpath_preflight(&app)?, None);
            client.session.channel = 83;
            client.session.loc = wire::town::Location::new(152, 1, 0, 0);
            assert_eq!(client.warpath_preflight(&app)?, None);
            client.session.loc = wire::town::Location::new(161, 0, 0, 0);
            assert_eq!(client.warpath_preflight(&app)?, None);
            client.session.loc = wire::town::Location::new(161, 2, 0, 0);
            client.session.scene = crate::session::Scene::Selection;
            assert_eq!(client.warpath_preflight(&app)?, None);
            client.session.scene = crate::session::Scene::Town;
            Ok(())
        });
        checked?;
        assert_eq!(
            (writes.commits, writes.rollbacks, writes.failures),
            (0, 0, 0)
        );
        assert_eq!(app.db.assets(character)?, assets);
        assert_eq!(serde_json::to_value(app.db.get(character)?)?, role);
        assert_eq!(
            app.db.quest_progress(character, app.quest_progress_ids())?,
            quests
        );
        app.db.change(character, |saved| {
            saved.level = 109;
            Ok(())
        })?;
        assert_eq!(client.session.level(), Some(110));
        assert_eq!(client.warpath_preflight(&app)?, None);

        let mut other = ClientSession::new(11, 33102);
        other.session = login(&app, 11, 2).0;
        other.session.channel = 83;
        other.session.loc = wire::town::Location::new(161, 2, 0, 0);
        assert_eq!(other.warpath_preflight(&app)?, None);
        let selected = other.session.selected;
        other.session.selected = Some(character);
        assert_eq!(other.warpath_preflight(&app)?, None);
        other.session.selected = selected;
        let instance = other.session.instance.take();
        assert!(other.warpath_preflight(&app).is_err());
        other.session.instance = instance;
        app.resources.warpath = None;
        assert_eq!(other.warpath_preflight(&app)?, None);
        Ok(())
    }
}
