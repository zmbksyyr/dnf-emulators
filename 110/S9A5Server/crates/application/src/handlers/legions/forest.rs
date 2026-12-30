//! 苏醒之森当前绑定角色的入口资格读取。
use crate::{App, ClientSession};
use anyhow::Result;
use resources::dungeons::advanced::forest::Area;

impl ClientSession {
    /// 核对当前角色的已证入口条件与区域，供后续专用入口使用。
    pub fn forest_preflight(&self, app: &App) -> Result<Option<Area>> {
        let s = &self.session;
        app.check_account(s)?;
        let Some([normal, hard]) = &app.resources.forest else {
            return Ok(None);
        };
        let Some((town, area)) = s.town_region() else {
            return Ok(None);
        };
        let channel = u32::from(s.channel);
        let (entry, location) = if normal.matches_recruiting(channel, town, area) {
            (normal, Area::Recruiting)
        } else if normal.matches_waiting(channel, town, area) {
            (normal, Area::Waiting(normal.mode))
        } else if hard.matches_waiting(channel, town, area) {
            (hard, Area::Waiting(hard.mode))
        } else {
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
mod tests {
    use super::*;
    use crate::tests::login;
    use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
    use resources::{
        dungeons::{
            DungeonLoader,
            advanced::{forest::Mode, guide_entries::GuideKind},
        },
        pvf::Archive,
        quests::quest_progress_id,
    };

    fn claim(app: &App, character: u16, quest: u16) -> Result<()> {
        app.db
            .record_progress(character, quest_progress_id(quest), |p| {
                p.accepted = true;
                p.completed = 1;
                p.claimed = true;
                Ok(())
            })?;
        Ok(())
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
    fn v50_forest_preflight_checks_bound_role_entry_quest_fame_and_both_waiting_areas() -> Result<()>
    {
        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path)?;
        let mut loader = DungeonLoader::new(&mut archive, None, None);
        let entries = loader.forest_entrances()?;
        let guide = loader.guide_entry(GuideKind::ForestOfAwakening)?;
        let quest = u16::try_from(entries[0].quest)?;
        let guide_quest = u16::try_from(guide.quest)?;
        let fame = entries[0].minimum_fame;
        assert_eq!((quest, guide_quest), (22735, 21284));
        let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
        for id in [quest, guide_quest, 22763] {
            app.resources
                .quests
                .history_only
                .insert(quest_progress_id(id), id);
        }
        app.resources.forest = Some(entries);
        app.resources.catalog.fame = fame;

        let mut client = ClientSession::new(11, 33102);
        client.session = login(&app, 11, 1).0;
        let character = client.session.selected.unwrap();
        client.session.loc = wire::town::Location::new(198, 1, 568, 311);
        assert_eq!(client.forest_preflight(&app)?, None);
        client.session.channel = 96;
        assert_eq!(client.forest_preflight(&app)?, None);

        claim(&app, character, guide_quest)?;
        claim(&app, character, 22763)?;
        assert_eq!(client.forest_preflight(&app)?, None);
        app.db
            .record_progress(character, quest_progress_id(quest), |p| {
                p.accepted = true;
                p.completed = 1;
                Ok(())
            })?;
        assert_eq!(client.forest_preflight(&app)?, None);
        claim(&app, character, quest)?;

        app.resources.catalog.fame = fame - 1;
        client.session.epic_fame_floor = fame;
        assert!(app.town_entry(character)?.fame < fame);
        assert_eq!(client.forest_preflight(&app)?, None);
        app.resources.catalog.fame = fame;
        assert_eq!(app.town_entry(character)?.fame, fame);

        let assets = app.db.assets(character)?;
        let role = serde_json::to_value(app.db.get(character)?)?;
        let quests = app.db.quest_progress(character, app.quest_progress_ids())?;
        let (checked, writes) = store::observe_writes(|| -> Result<()> {
            assert_eq!(client.forest_preflight(&app)?, Some(Area::Recruiting));
            client.session.loc = wire::town::Location::new(198, 2, 644, 163);
            assert_eq!(
                client.forest_preflight(&app)?,
                Some(Area::Waiting(Mode::Normal))
            );
            client.session.loc = wire::town::Location::new(198, 3, 644, 163);
            assert_eq!(
                client.forest_preflight(&app)?,
                Some(Area::Waiting(Mode::Hard))
            );
            client.session.loc = wire::town::Location::new(178, 1, 569, 290);
            assert_eq!(client.forest_preflight(&app)?, None);
            client.session.loc = wire::town::Location::new(198, 0, 0, 0);
            assert_eq!(client.forest_preflight(&app)?, None);
            client.session.loc = wire::town::Location::new(160, 2, 644, 163);
            assert_eq!(client.forest_preflight(&app)?, None);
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
        client.session.loc = wire::town::Location::new(198, 3, 644, 163);
        app.db.change(character, |saved| {
            saved.level = 109;
            Ok(())
        })?;
        assert_eq!(client.session.level(), Some(110));
        assert_eq!(client.forest_preflight(&app)?, None);

        let mut other = ClientSession::new(11, 33102);
        other.session = login(&app, 11, 2).0;
        other.session.channel = 96;
        other.session.loc = wire::town::Location::new(198, 2, 644, 163);
        assert_eq!(other.forest_preflight(&app)?, None);
        let other_character = other.session.selected.unwrap();
        claim(&app, other_character, quest)?;
        assert!(
            !app.town_entry(other_character)?
                .quests
                .completed
                .contains(&u32::from(guide_quest))
        );
        assert_eq!(
            other.forest_preflight(&app)?,
            Some(Area::Waiting(Mode::Normal))
        );
        other.session.selected = Some(character);
        assert_eq!(other.forest_preflight(&app)?, None);
        other.session.selected = Some(other_character);
        other.session.scene = crate::session::Scene::Selection;
        assert_eq!(other.forest_preflight(&app)?, None);
        other.session.scene = crate::session::Scene::Town;
        let instance = other.session.instance.take();
        assert!(other.forest_preflight(&app).is_err());
        other.session.instance = instance;
        app.resources.forest = None;
        assert_eq!(other.forest_preflight(&app)?, None);
        Ok(())
    }
}
