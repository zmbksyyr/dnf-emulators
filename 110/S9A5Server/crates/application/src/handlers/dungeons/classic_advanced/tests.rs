use super::*;
use crate::tests::login;
use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
use resources::{dungeons::PvfDungeon, quests::quest_progress_id};

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始资源"]
fn classic_advanced_preflight_checks_native_entries_and_bound_role_without_writes() -> Result<()> {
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
    let cases = [
        (100003315, 137, 1, 329, 13116, 13488, [12656, 22498, 28224]),
        (100002627, 22, 2, 326, 3779, 13488, [17612, 24472, 30267]),
        (400001561, 140, 2, 336, 13721, 13734, [26933, 31159, 33043]),
    ];
    assert_eq!(app.resources.classic_advanced.len(), 3);
    assert!(app.resources.solo_dungeons.contains_key(&100003221));
    for (dungeon, town, area, gate, local, unlock, fames) in cases {
        let entries = app.resources.classic_advanced.get(&dungeon).expect("高级入口未装配");
        for (difficulty, entry) in entries.iter().enumerate() {
            assert_eq!((entry.dungeon, entry.waiting.town, entry.waiting.area, entry.gate()),
                (dungeon, town, area, gate));
            assert_eq!((usize::from(entry.difficulty), entry.minimum_fame, entry.quest),
                (difficulty, fames[difficulty], unlock));
            for quest in [local, unlock] {
                assert!(app.quest_progress_ids().any(|id| id == quest_progress_id(quest as u16)));
            }
        }
        assert!(!app.resources.solo_dungeons.contains_key(&dungeon));
    }
    assert!(!app.resources.solo_dungeons.contains_key(&400001392));
    for template in &mut app.wire.characters {
        if let Some(history) = template.town.iter_mut().find(|p| p.id == 342) {
            let mut completed = wire::quests::known_completed(&history.body)?;
            completed.retain(|id| !matches!(*id, 13116 | 13488 | 3779 | 13721 | 13734));
            history.body = (completed.len() as u32).to_le_bytes().to_vec();
            history.body.extend(completed.into_iter().flat_map(u32::to_le_bytes));
        }
    }
    let mut client = ClientSession::new(11, 33102);
    client.session = login(&app, 11, 1).0;
    let character = client.session.selected.unwrap();
    app.resources.catalog.fame = 33043;
    for (dungeon, town, area, gate, ..) in cases {
        client.session.loc = wire::town::Location::new(town, area, 0, 0);
        assert!(!client.classic_advanced_preflight(&app, dungeon, gate, 0)?);
    }
    for quest in [13488u16, 13734] {
        app.db.record_progress(character, quest_progress_id(quest), |p| {
            p.accepted = true;
            p.claimed = true;
            Ok(())
        })?;
    }
    for (dungeon, town, area, gate, ..) in cases {
        client.session.loc = wire::town::Location::new(town, area, 0, 0);
        assert!(!client.classic_advanced_preflight(&app, dungeon, gate, 0)?);
    }
    for quest in [13116u16, 3779, 13721] {
        app.db.record_progress(character, quest_progress_id(quest), |p| {
            p.accepted = true;
            Ok(())
        })?;
    }
    for (dungeon, town, area, gate, ..) in cases {
        client.session.loc = wire::town::Location::new(town, area, 0, 0);
        assert!(!client.classic_advanced_preflight(&app, dungeon, gate, 0)?);
    }
    for quest in [13116u16, 3779, 13721] {
        app.db.record_progress(character, quest_progress_id(quest), |p| {
            p.claimed = true;
            Ok(())
        })?;
    }
    let assets = app.db.assets(character)?;
    let role = serde_json::to_value(app.db.get(character)?)?;
    let quests = app.db.quest_progress(character, app.quest_progress_ids())?;
    let (checked, writes) = store::observe_writes(|| -> Result<()> {
        for (dungeon, town, area, gate, _, _, fames) in cases {
            client.session.loc = wire::town::Location::new(town, area, 0, 0);
            for (difficulty, fame) in fames.into_iter().enumerate() {
                let difficulty = difficulty as u8;
                app.resources.catalog.fame = fame - 1;
                client.session.epic_fame_floor = fame;
                assert_eq!(app.town_entry(character)?.fame, fame - 1);
                assert!(!client.classic_advanced_preflight(&app, dungeon, gate, difficulty)?);
                app.resources.catalog.fame = fame;
                assert_eq!(app.town_entry(character)?.fame, fame);
                for channel in [11, 17, 19] {
                    client.session.channel = channel;
                    assert!(client.classic_advanced_preflight(&app, dungeon, gate, difficulty)?);
                    assert!(client.classic_advanced_preflight(&app, dungeon, 0, difficulty)?);
                }
                client.session.scene = Scene::SoloSelection;
                assert!(client.classic_advanced_preflight(&app, dungeon, gate, difficulty)?);
                client.session.scene = Scene::Selection;
                assert!(!client.classic_advanced_preflight(&app, dungeon, gate, difficulty)?);
                client.session.scene = Scene::Town;
                assert!(client.classic_advanced_preflight(&app, dungeon, gate, difficulty)?);
                assert!(!client.classic_advanced_preflight(&app, dungeon, gate + 1, difficulty)?);
                assert!(!client.classic_advanced_preflight(&app, 400001392, gate, difficulty)?);
            }
            for invalid in [3, 4, u8::MAX] {
                assert!(!client.classic_advanced_preflight(&app, dungeon, gate, invalid)?);
            }
            client.session.loc = wire::town::Location::new(town, area - 1, 0, 0);
            assert!(!client.classic_advanced_preflight(&app, dungeon, gate, 0)?);
            client.session.loc = wire::town::Location::new(141, 1, 0, 0);
            assert!(!client.classic_advanced_preflight(&app, dungeon, gate, 0)?);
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
    other.session.loc = wire::town::Location::new(140, 2, 0, 0);
    assert!(!other.classic_advanced_preflight(&app, 400001561, 336, 2)?);
    other.session.selected = Some(character);
    assert!(!other.classic_advanced_preflight(&app, 400001561, 336, 2)?);
    app.db.change(character, |saved| { saved.level = 109; Ok(()) })?;
    client.session.loc = wire::town::Location::new(140, 2, 0, 0);
    assert!(!client.classic_advanced_preflight(&app, 400001561, 336, 2)?);
    other.session.instance = None;
    assert!(other.classic_advanced_preflight(&app, 400001561, 336, 2).is_err());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始资源"]
fn noblesse_preflight_checks_native_recruiting_waiting_and_bound_role_without_fame_gate() -> Result<()> {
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
    let native = app.resources.noblesse.as_ref().expect("贵族机要入口未装配");
    for (difficulty, fame) in [16880, 23788, 27483].into_iter().enumerate() {
        let entry = &native[difficulty];
        assert_eq!((entry.recruiting, entry.waiting), ((141, 1), (141, 2)));
        assert_eq!((usize::from(entry.difficulty), entry.minimum_fame, entry.quest), (difficulty, fame, 13488));
    }
    for dungeon in [400001974, 400001978, 100003315] {
        assert!(!app.resources.solo_dungeons.contains_key(&dungeon));
    }
    assert!(app.resources.solo_dungeons.contains_key(&100003221));
    let progress = quest_progress_id(13488);
    assert!(app.quest_progress_ids().any(|id| id == progress));
    for template in &mut app.wire.characters {
        if let Some(history) = template.town.iter_mut().find(|p| p.id == 342) {
            let mut completed = wire::quests::known_completed(&history.body)?;
            completed.retain(|id| *id != 13488);
            history.body = (completed.len() as u32).to_le_bytes().to_vec();
            history.body.extend(completed.into_iter().flat_map(u32::to_le_bytes));
        }
    }
    app.resources.catalog.fame = 0;
    let mut client = ClientSession::new(11, 33102);
    client.session = login(&app, 11, 1).0;
    let character = client.session.selected.unwrap();
    client.session.channel = 80;
    client.session.loc = wire::town::Location::new(141, 1, 0, 0);
    assert_eq!(client.noblesse_preflight(&app, 0)?, None);
    app.db.record_progress(character, progress, |p| {
        p.accepted = true;
        Ok(())
    })?;
    assert_eq!(client.noblesse_preflight(&app, 0)?, None);
    app.db.record_progress(character, progress, |p| {
        p.claimed = true;
        Ok(())
    })?;
    assert!(app.town_entry(character)?.fame < 16880);
    let assets = app.db.assets(character)?;
    let role = serde_json::to_value(app.db.get(character)?)?;
    let quests = app.db.quest_progress(character, app.quest_progress_ids())?;
    let (checked, writes) = store::observe_writes(|| -> Result<()> {
        for difficulty in 0..=2 {
            client.session.loc = wire::town::Location::new(141, 1, 0, 0);
            assert_eq!(client.noblesse_preflight(&app, difficulty)?, Some(Area::Recruiting));
            assert_eq!(client.noblesse_preflight(&app, difficulty)?, Some(Area::Recruiting));
            client.session.scene = Scene::SoloSelection;
            assert_eq!(client.noblesse_preflight(&app, difficulty)?, Some(Area::Recruiting));
            client.session.scene = Scene::Town;
            client.session.loc = wire::town::Location::new(141, 2, 0, 0);
            assert_eq!(client.noblesse_preflight(&app, difficulty)?, Some(Area::Waiting));
            client.session.scene = Scene::Selection;
            assert_eq!(client.noblesse_preflight(&app, difficulty)?, None);
            client.session.scene = Scene::Town;
            client.session.channel = 11;
            assert_eq!(client.noblesse_preflight(&app, difficulty)?, None);
            client.session.channel = 80;
            client.session.loc = wire::town::Location::new(141, 0, 0, 0);
            assert_eq!(client.noblesse_preflight(&app, difficulty)?, None);
            client.session.loc = wire::town::Location::new(137, 1, 0, 0);
            assert_eq!(client.noblesse_preflight(&app, difficulty)?, None);
        }
        client.session.loc = wire::town::Location::new(141, 1, 0, 0);
        for difficulty in [3, 4, u8::MAX] {
            assert_eq!(client.noblesse_preflight(&app, difficulty)?, None);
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
    other.session.channel = 80;
    other.session.loc = wire::town::Location::new(141, 1, 0, 0);
    assert_eq!(other.noblesse_preflight(&app, 0)?, None);
    other.session.selected = Some(character);
    assert_eq!(other.noblesse_preflight(&app, 0)?, None);
    app.db.change(character, |saved| { saved.level = 109; Ok(()) })?;
    assert_eq!(client.noblesse_preflight(&app, 0)?, None);
    other.session.instance = None;
    assert!(other.noblesse_preflight(&app, 0).is_err());
    Ok(())
}
