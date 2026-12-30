use super::*;
use crate::tests::login;
use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
use resources::{dungeons::PvfDungeon, quests::quest_progress_id};

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始资源"]
fn storm_preflight_checks_native_regions_and_bound_role_without_writes() -> Result<()> {
    let mut app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").expect("缺少 PVF").into(),
        }),
        solo_dungeon: Some(crate::SoloConfig::Pvf(PvfDungeon {
            id: 100003221, town: 162, area: 1, selection: 0, maze: 0,
            drops: Default::default(), clear_experience: None,
        })),
        ..crate::Config::default()
    })?;
    assert_eq!(app.resources.storm_entrances.len(), 24);
    let ordinary = app.resources.solo_dungeons.get(&100003221).expect("缺少原有收集任务路线");
    assert!(ordinary.iter().all(|route| route.storm().is_none()));
    for id in [100003294, 100003295, 100003296, 100003297, 400002192, 400002193] {
        assert!(!app.resources.solo_dungeons.contains_key(&id));
    }
    for quest in [12122, 13488, 21115] {
        assert!(app.quest_progress_ids().any(|id| id == quest_progress_id(quest)));
    }
    for template in &mut app.wire.characters {
        if let Some(history) = template.town.iter_mut().find(|p| p.id == 342) {
            let mut completed = wire::quests::known_completed(&history.body)?;
            completed.retain(|id| !matches!(*id, 12122 | 13488 | 21115));
            history.body = (completed.len() as u32).to_le_bytes().to_vec();
            history.body.extend(completed.into_iter().flat_map(u32::to_le_bytes));
        }
    }
    app.resources.catalog.fame = 42821;
    let mut client = ClientSession::new(11, 33102);
    client.session = login(&app, 11, 1).0;
    let character = client.session.selected.unwrap();
    for (town, area, gate, quest) in [(162, 1, 340, 13488), (174, 1, 350, 21115), (78, 0, 350, 12122)] {
        client.session.loc = wire::town::Location::new(town, area, 0, 0);
        assert_eq!(client.storm_preflight(&app, 100003221, gate, 0)?, None);
        app.db.record_progress(character, quest_progress_id(quest), |p| {
            p.accepted = true;
            Ok(())
        })?;
        assert_eq!(client.storm_preflight(&app, 100003221, gate, 0)?, None);
        app.db.record_progress(character, quest_progress_id(quest), |p| {
            p.claimed = true;
            Ok(())
        })?;
        assert_eq!(client.storm_preflight(&app, 100003221, gate, 0)?, Some(Qualification::RoleRequirementsMet));
    }
    let cases = [
        (100003221, 0, 100003221, Some(11914)),
        (100003221, 1, 100003220, Some(25407)),
        (100003221, 2, 100003294, Some(30998)),
        (100003295, 0, 100003295, Some(0)),
        (100003295, 1, 100003296, Some(25407)),
        (100003295, 2, 100003297, Some(30998)),
        (400002192, 0, 400002192, Some(42821)),
        (400002192, 1, 400002193, None),
    ];
    let assets = app.db.assets(character)?;
    let role = serde_json::to_value(app.db.get(character)?)?;
    let quests = app.db.quest_progress(character, app.quest_progress_ids())?;
    let (checked, writes) = store::observe_writes(|| -> Result<()> {
        for (town, area, gate) in [(162, 1, 340), (174, 1, 350), (78, 0, 350)] {
            client.session.loc = wire::town::Location::new(town, area, 0, 0);
            for (root, difficulty, id, fame) in cases {
                let expected = if let Some(minimum) = fame {
                    if minimum > 0 {
                        app.resources.catalog.fame = minimum - 1;
                        client.session.epic_fame_floor = minimum;
                        assert_eq!(app.town_entry(character)?.fame, minimum - 1);
                        assert_eq!(client.storm_preflight(&app, root, gate, difficulty)?, None);
                    }
                    app.resources.catalog.fame = minimum;
                    Qualification::RoleRequirementsMet
                } else {
                    app.resources.catalog.fame = 1_000_000;
                    Qualification::CurrentFameRequired
                };
                for channel in [11, 17, 19] {
                    client.session.channel = channel;
                    assert_eq!(client.storm_preflight(&app, root, gate, difficulty)?, Some(expected));
                    assert_eq!(client.storm_preflight(&app, id, 0, difficulty)?, Some(expected));
                }
                client.session.scene = Scene::SoloSelection;
                assert_eq!(client.storm_preflight(&app, id, gate, difficulty)?, Some(expected));
                client.session.scene = Scene::Selection;
                assert_eq!(client.storm_preflight(&app, id, gate, difficulty)?, None);
                client.session.scene = Scene::Town;
                assert_eq!(client.storm_preflight(&app, id, gate, difficulty)?, Some(expected));
                assert_eq!(client.storm_preflight(&app, id, gate + 1, difficulty)?, None);
                assert_eq!(client.storm_preflight(&app, id, gate, u8::MAX)?, None);
            }
            for (wrong, difficulty) in [(100003220, 0), (100003294, 1), (100003296, 0), (400002193, 0)] {
                assert_eq!(client.storm_preflight(&app, wrong, gate, difficulty)?, None);
            }
            client.session.loc = wire::town::Location::new(town, area + 1, 0, 0);
            assert_eq!(client.storm_preflight(&app, 100003221, gate, 0)?, None);
        }
        Ok(())
    });
    checked?;
    assert_eq!((writes.commits, writes.rollbacks, writes.failures), (0, 0, 0));
    assert_eq!(app.db.assets(character)?, assets);
    assert_eq!(serde_json::to_value(app.db.get(character)?)?, role);
    assert_eq!(app.db.quest_progress(character, app.quest_progress_ids())?, quests);
    let mut other = ClientSession::new(11, 33102);
    other.session = login(&app, 11, 2).0;
    other.session.loc = wire::town::Location::new(174, 1, 0, 0);
    assert_eq!(other.storm_preflight(&app, 100003221, 350, 0)?, None);
    other.session.selected = Some(character);
    assert_eq!(other.storm_preflight(&app, 100003221, 350, 0)?, None);
    app.db.change(character, |saved| { saved.level = 109; Ok(()) })?;
    client.session.loc = wire::town::Location::new(174, 1, 0, 0);
    assert_eq!(client.storm_preflight(&app, 100003221, 350, 0)?, None);
    assert_eq!(client.storm_preflight(&app, 400002193, 350, 1)?, None);
    other.session.instance = None;
    assert!(other.storm_preflight(&app, 100003221, 350, 0).is_err());
    Ok(())
}
