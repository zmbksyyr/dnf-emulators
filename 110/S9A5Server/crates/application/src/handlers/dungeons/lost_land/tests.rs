use super::*;
use crate::{Config, SoloConfig, tests::login};
use anyhow::Context;
use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
use resources::{
    dungeons::{DungeonLoader, PvfDungeon},
    items::ItemCatalog,
    pvf::Archive,
    quests::quest_progress_id,
};

#[test]
#[ignore = "需要本版 S9A5_PVF_INPUT"]
fn lost_land_preflight_reads_native_role_and_daily_limit_without_writes() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?);
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path: path.clone() }),
        solo_dungeon: Some(SoloConfig::Pvf(PvfDungeon {
            id: 100003221,
            town: 162,
            area: 1,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        })),
        ..Config::default()
    })?;
    let entry = app
        .resources
        .lost_land
        .as_ref()
        .context("缺少遗忘之地原生入口")?;
    assert_eq!(
        (entry.region, entry.npc, entry.gate(), entry.dungeon),
        ((40, 0), 146, 101, 4000)
    );
    assert_eq!((entry.minimum_level, entry.daily_limit), (25, 1));
    assert!(app.resources.solo_dungeons.contains_key(&100003221));
    assert!(!app.resources.solo_dungeons.contains_key(&4000));
    let mut archive = Archive::open(&path)?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let ordinary = loader.configured(
        &PvfDungeon {
            id: 4000,
            town: 40,
            area: 0,
            maze: 0,
            selection: 0,
            drops: Default::default(),
            clear_experience: None,
        },
        &mut ItemCatalog::default(),
    );
    let Err(error) = ordinary else {
        anyhow::bail!("专用图混入普通装配")
    };
    assert!(error.to_string().contains("遗忘之地需要专用入口"));

    let quest = quest_progress_id(3156);
    assert!(app.quest_progress_ids().any(|id| id == quest));
    for character in &mut app.wire.characters {
        if let Some(history) = character.town.iter_mut().find(|p| p.id == 342) {
            let mut completed = wire::quests::known_completed(&history.body)?;
            completed.retain(|id| *id != 3156);
            history.body = (completed.len() as u32).to_le_bytes().to_vec();
            history
                .body
                .extend(completed.into_iter().flat_map(u32::to_le_bytes));
        }
    }
    let mut client = ClientSession::new(11, 33102);
    client.session = login(&app, 11, 1).0;
    let character = client.session.selected.unwrap();
    client.session.loc = wire::town::Location::new(40, 0, 0, 0);
    let qualified = |client: &ClientSession, app: &App| -> Result<Option<u8>> {
        Ok(client
            .lost_land_preflight(app, 146, 101, 4000, 0, 1)?
            .map(|entry| entry.daily_limit))
    };
    assert_eq!(qualified(&client, &app)?, None);
    app.db.record_progress(character, quest, |p| {
        p.accepted = true;
        p.completed = 1;
        Ok(())
    })?;
    assert_eq!(qualified(&client, &app)?, None);
    app.db.record_progress(character, quest, |p| {
        p.claimed = true;
        Ok(())
    })?;
    app.db.change(character, |role| {
        role.level = 24;
        Ok(())
    })?;
    assert_eq!(qualified(&client, &app)?, None);
    app.db.change(character, |role| {
        role.level = 25;
        Ok(())
    })?;

    let assets = app.db.assets(character)?;
    let role = serde_json::to_value(app.db.get(character)?)?;
    let quests = app.db.quest_progress(character, app.quest_progress_ids())?;
    let (checked, writes) = store::observe_writes(|| -> Result<()> {
        for _ in 0..2 {
            assert_eq!(qualified(&client, &app)?, Some(1));
        }
        for (npc, gate, dungeon, difficulty, members) in [
            (0, 101, 4000, 0, 1),
            (146, 102, 4000, 0, 1),
            (146, 101, 4001, 0, 1),
            (146, 101, 4000, 1, 1),
            (146, 101, 4000, 0, 2),
        ] {
            assert!(
                client
                    .lost_land_preflight(&app, npc, gate, dungeon, difficulty, members)?
                    .is_none()
            );
        }
        client.session.loc = wire::town::Location::new(40, 1, 0, 0);
        assert_eq!(qualified(&client, &app)?, None);
        client.session.loc = wire::town::Location::new(40, 0, 0, 0);
        client.session.scene = crate::session::Scene::Selection;
        assert_eq!(qualified(&client, &app)?, None);
        client.session.scene = crate::session::Scene::Town;
        assert_eq!(qualified(&client, &app)?, Some(1));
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
    assert!(app.db.solo_run(character, 4000)?.is_none());

    let mut other = ClientSession::new(11, 33102);
    other.session = login(&app, 11, 2).0;
    other.session.loc = wire::town::Location::new(40, 0, 0, 0);
    assert_eq!(qualified(&other, &app)?, None);
    other.session.selected = Some(character);
    assert_eq!(qualified(&other, &app)?, None);
    Ok(())
}
