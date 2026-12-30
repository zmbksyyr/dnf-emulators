use super::*;
use crate::tests::login;
use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
use resources::{dungeons::DungeonLoader, pvf::Archive, quests::quest_progress_id};

#[test]
#[ignore = "需要本版原始资源"]
fn mist_curtain_preflight_checks_bound_role_and_entrance_without_writes() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let entry = DungeonLoader::new(&mut archive, None, None).mist_curtain()?;
    let quest = u16::try_from(entry.channel_quest)?;
    let progress = quest_progress_id(quest);
    let fame = entry.channel_fame;
    assert!(fame < entry.expert_fame);
    let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
    app.resources.quests.history_only.insert(progress, quest);
    let other_quest: u16 = 22581;
    let other_progress = quest_progress_id(other_quest);
    app.resources
        .quests
        .history_only
        .insert(other_progress, other_quest);
    app.resources.catalog.fame = fame;
    app.resources.mist = Some(entry);

    let mut client = ClientSession::new(11, 33102);
    client.session = login(&app, 11, 1).0;
    let character = client.session.selected.unwrap();
    client.session.loc = wire::town::Location::new(185, 1, 0, 0);
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    client.session.channel = 92;
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    app.db.record_progress(character, other_progress, |p| {
        p.accepted = true;
        p.completed = 1;
        p.claimed = true;
        Ok(())
    })?;
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    app.db.record_progress(character, progress, |p| {
        p.accepted = true;
        Ok(())
    })?;
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    app.db.record_progress(character, progress, |p| {
        p.completed = 1;
        Ok(())
    })?;
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    app.db.record_progress(character, progress, |p| {
        p.claimed = true;
        Ok(())
    })?;
    app.resources.catalog.fame = fame - 1;
    client.session.epic_fame_floor = fame;
    assert!(app.town_entry(character)?.fame < fame);
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    app.resources.catalog.fame = fame;
    assert_eq!(app.town_entry(character)?.fame, fame);

    let assets = app.db.assets(character)?;
    let role = serde_json::to_value(app.db.get(character)?)?;
    let quests = app.db.quest_progress(character, app.quest_progress_ids())?;
    let (checked, writes) = store::observe_writes(|| -> Result<()> {
        assert_eq!(client.mist_curtain_preflight(&app)?, Some(Area::Recruiting));
        assert_eq!(client.mist_curtain_preflight(&app)?, Some(Area::Recruiting));
        client.session.loc = wire::town::Location::new(185, 2, 0, 0);
        assert_eq!(client.mist_curtain_preflight(&app)?, Some(Area::Waiting));
        client.session.channel = 93;
        assert_eq!(client.mist_curtain_preflight(&app)?, None);
        client.session.channel = 92;
        client.session.loc = wire::town::Location::new(186, 2, 0, 0);
        assert_eq!(client.mist_curtain_preflight(&app)?, None);
        client.session.loc = wire::town::Location::new(185, 0, 0, 0);
        assert_eq!(client.mist_curtain_preflight(&app)?, None);
        client.session.loc = wire::town::Location::new(185, 2, 0, 0);
        client.session.scene = crate::session::Scene::Selection;
        assert_eq!(client.mist_curtain_preflight(&app)?, None);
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

    let mut other = ClientSession::new(11, 33102);
    other.session = login(&app, 11, 2).0;
    other.session.channel = 92;
    other.session.loc = wire::town::Location::new(185, 2, 0, 0);
    assert_eq!(other.mist_curtain_preflight(&app)?, None);
    let selected = other.session.selected;
    other.session.selected = Some(character);
    assert_eq!(other.mist_curtain_preflight(&app)?, None);
    other.session.selected = selected;
    assert_eq!(client.mist_curtain_preflight(&app)?, Some(Area::Waiting));
    let resource = app.resources.mist.take();
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    app.resources.mist = resource;
    assert_eq!(client.mist_curtain_preflight(&app)?, Some(Area::Waiting));
    app.db.change(character, |saved| {
        saved.level = 109;
        Ok(())
    })?;
    assert_eq!(client.session.level(), Some(110));
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    let instance = other.session.instance.take();
    assert!(other.mist_curtain_preflight(&app).is_err());
    other.session.instance = instance;
    Ok(())
}
