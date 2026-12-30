use super::*;
use crate::{session::Scene, tests::login};
use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
use resources::{dungeons::DungeonLoader, pvf::Archive, quests::quest_progress_id};

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
fn bakal_preflight_checks_current_role_guide_quest_channel_and_regions_without_writes() -> Result<()>
{
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let entry = DungeonLoader::new(&mut archive, None, None).bakal_entrance()?;
    let quest = u16::try_from(entry.guide.quest)?;
    let progress = quest_progress_id(quest);
    let fame = entry.channel_fame;
    let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
    app.resources.quests.history_only.insert(progress, quest);
    app.resources.bakal = Some(entry);
    app.resources.catalog.fame = fame;

    let mut client = ClientSession::new(11, 33102);
    assert_eq!(client.bakal_preflight(&app)?, None);
    client.session = login(&app, 11, 1).0;
    let character = client.session.selected.unwrap();
    client.session.loc = wire::town::Location::new(152, 0, 562, 234);
    assert_eq!(client.bakal_preflight(&app)?, None);
    client.session.channel = 82;
    assert_eq!(client.bakal_preflight(&app)?, None);
    app.db.record_progress(character, progress, |p| {
        p.accepted = true;
        p.completed = 1;
        Ok(())
    })?;
    assert_eq!(client.bakal_preflight(&app)?, None);
    app.db.record_progress(character, progress, |p| {
        p.claimed = true;
        Ok(())
    })?;
    app.resources.catalog.fame = fame - 1;
    client.session.epic_fame_floor = fame;
    assert!(app.town_entry(character)?.fame < fame);
    assert_eq!(client.bakal_preflight(&app)?, None);
    app.resources.catalog.fame = fame;
    assert_eq!(app.town_entry(character)?.fame, fame);
    let assets = app.db.assets(character)?;
    let role = serde_json::to_value(app.db.get(character)?)?;
    let quests = app.db.quest_progress(character, app.quest_progress_ids())?;
    let (result, writes) = store::observe_writes(|| -> Result<()> {
        for (region, identity) in [
            (0, Area::Arrival),
            (1, Area::Waiting),
            (2, Area::Portal(198)),
            (3, Area::Portal(118)),
            (4, Area::Portal(119)),
        ] {
            client.session.loc = wire::town::Location::new(152, region, 0, 0);
            assert_eq!(client.bakal_preflight(&app)?, Some(identity));
            assert_eq!(client.bakal_preflight(&app)?, Some(identity));
        }
        client.session.channel = 83;
        assert_eq!(client.bakal_preflight(&app)?, None);
        client.session.channel = 82;
        client.session.loc = wire::town::Location::new(161, 1, 0, 0);
        assert_eq!(client.bakal_preflight(&app)?, None);
        client.session.loc = wire::town::Location::new(152, 5, 0, 0);
        assert_eq!(client.bakal_preflight(&app)?, None);
        client.session.loc = wire::town::Location::new(152, 1, 0, 0);
        client.session.scene = Scene::Selection;
        assert_eq!(client.bakal_preflight(&app)?, None);
        client.session.scene = Scene::Town;
        Ok(())
    });
    result?;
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
    assert_eq!(client.bakal_preflight(&app)?, None);
    let mut other = ClientSession::new(11, 33102);
    other.session = login(&app, 11, 2).0;
    other.session.channel = 82;
    other.session.loc = wire::town::Location::new(152, 0, 562, 234);
    assert_eq!(other.bakal_preflight(&app)?, None);
    Ok(())
}
