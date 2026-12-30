use super::*;
use crate::tests::login;
use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
use resources::{dungeons::DungeonLoader, pvf::Archive, quests::quest_progress_id};

const LIBRARY: u32 = 100004006;
const SCRIPTORIUM: u32 = 100003899;

#[test]
#[ignore = "需要本版原始资源"]
fn library_scriptorium_preflight_bootstrap_registers_only_special_entries() -> Result<()> {
    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .expect("缺少 PVF").into(),
        }),
        solo_dungeon: Some(crate::SoloConfig::Pvf(resources::dungeons::PvfDungeon {
            id: 100003221,
            town: 162,
            area: 1,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        })),
        ..crate::Config::default()
    })?;
    let library = app.resources.library.as_ref().expect("缺少书库原生入口");
    let scriptorium = app.resources.scriptorium.as_ref().expect("缺少记录室原生入口");
    assert_eq!(library.route().id, LIBRARY);
    assert_eq!(scriptorium.dungeon, SCRIPTORIUM);
    assert!(app.quest_progress_ids().any(|id| id == quest_progress_id(22581)));
    assert!(app.resources.solo_dungeons.contains_key(&100003221));
    for id in [LIBRARY, SCRIPTORIUM] {
        assert!(!app.resources.solo_dungeons.contains_key(&id));
    }
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn library_scriptorium_preflight_reads_bound_role_and_exact_dungeon_without_writes() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let library = loader.library_entrance()?;
    let scriptorium = loader.scriptorium_entrance()?;
    assert_eq!(
        (library.route().id, library.gate(), library.quest()),
        (LIBRARY, 374, 22581)
    );
    assert_eq!(
        (scriptorium.dungeon, scriptorium.gate(), scriptorium.quest),
        (SCRIPTORIUM, 374, 22581)
    );
    let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
    let quest = 22581;
    let progress = quest_progress_id(quest);
    app.resources.quests.history_only.insert(progress, quest);
    app.resources.catalog.fame = 46203;
    app.resources.library = Some(library);
    app.resources.scriptorium = Some(scriptorium);
    let mut client = ClientSession::new(11, 33102);
    client.session = login(&app, 11, 1).0;
    let character = client.session.selected.unwrap();
    client.session.loc = wire::town::Location::new(184, 2, 0, 0);

    for dungeon in [LIBRARY, SCRIPTORIUM] {
        assert!(!client.library_or_scriptorium_preflight(&app, dungeon, 374, 0)?);
    }
    app.db.record_progress(character, progress, |p| {
        p.accepted = true;
        p.completed = 1;
        Ok(())
    })?;
    for dungeon in [LIBRARY, SCRIPTORIUM] {
        assert!(!client.library_or_scriptorium_preflight(&app, dungeon, 374, 0)?);
    }
    app.db.record_progress(character, progress, |p| {
        p.claimed = true;
        Ok(())
    })?;
    app.resources.catalog.fame = 46202;
    client.session.epic_fame_floor = 46203;
    assert_eq!(app.town_entry(character)?.fame, 46202);
    for dungeon in [LIBRARY, SCRIPTORIUM] {
        assert!(!client.library_or_scriptorium_preflight(&app, dungeon, 374, 0)?);
    }
    app.resources.catalog.fame = 46203;
    assert_eq!(app.town_entry(character)?.fame, 46203);

    let assets = app.db.assets(character)?;
    let role = serde_json::to_value(app.db.get(character)?)?;
    let quests = app.db.quest_progress(character, app.quest_progress_ids())?;
    let (checked, writes) = store::observe_writes(|| -> Result<()> {
        for dungeon in [LIBRARY, SCRIPTORIUM] {
            for selection in [0, 374] {
                assert!(client.library_or_scriptorium_preflight(&app, dungeon, selection, 0)?);
            }
            assert!(!client.library_or_scriptorium_preflight(&app, dungeon, 360, 0)?);
            for wrong in [1, 2, 3, 4, u8::MAX] {
                assert!(!client.library_or_scriptorium_preflight(&app, dungeon, 374, wrong)?);
            }
            for channel in [17, 19, 92, 93] {
                client.session.channel = channel;
                assert!(client.library_or_scriptorium_preflight(&app, dungeon, 374, 0)?);
            }
            client.session.channel = 11;
            for (town, area) in [(184, 0), (184, 1), (185, 2), (186, 2)] {
                client.session.loc = wire::town::Location::new(town, area, 0, 0);
                assert!(!client.library_or_scriptorium_preflight(&app, dungeon, 374, 0)?);
            }
            client.session.loc = wire::town::Location::new(184, 2, 0, 0);
            assert!(client.library_or_scriptorium_preflight(&app, dungeon, 374, 0)?);
            client.session.scene = crate::session::Scene::Selection;
            assert!(!client.library_or_scriptorium_preflight(&app, dungeon, 374, 0)?);
            client.session.scene = crate::session::Scene::Town;
        }
        for wrong in [100004455, 100003689, 100003657] {
            assert!(!client.library_or_scriptorium_preflight(&app, wrong, 374, 0)?);
        }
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

    let saved = app.resources.library.take();
    assert!(!client.library_or_scriptorium_preflight(&app, LIBRARY, 374, 0)?);
    assert!(client.library_or_scriptorium_preflight(&app, SCRIPTORIUM, 374, 0)?);
    app.resources.library = saved;
    let saved = app.resources.scriptorium.take();
    assert!(client.library_or_scriptorium_preflight(&app, LIBRARY, 374, 0)?);
    assert!(!client.library_or_scriptorium_preflight(&app, SCRIPTORIUM, 374, 0)?);
    app.resources.scriptorium = saved;

    let mut other = ClientSession::new(11, 33102);
    other.session = login(&app, 11, 2).0;
    other.session.loc = wire::town::Location::new(184, 2, 0, 0);
    for dungeon in [LIBRARY, SCRIPTORIUM] {
        assert!(!other.library_or_scriptorium_preflight(&app, dungeon, 374, 0)?);
    }
    let selected = other.session.selected;
    other.session.selected = Some(character);
    for dungeon in [LIBRARY, SCRIPTORIUM] {
        assert!(!other.library_or_scriptorium_preflight(&app, dungeon, 374, 0)?);
        assert!(client.library_or_scriptorium_preflight(&app, dungeon, 374, 0)?);
    }
    other.session.selected = selected;
    let instance = other.session.instance.take();
    assert!(
        other
            .library_or_scriptorium_preflight(&app, LIBRARY, 374, 0)
            .is_err()
    );
    other.session.instance = instance;
    app.db.change(character, |saved| {
        saved.level = 109;
        Ok(())
    })?;
    assert_eq!(client.session.level(), Some(110));
    for dungeon in [LIBRARY, SCRIPTORIUM] {
        assert!(!client.library_or_scriptorium_preflight(&app, dungeon, 374, 0)?);
    }
    Ok(())
}
