use super::*;
use game::{inventory::AssetRepository, quests::ProgressRepository};
use resources::{dungeons::PvfDungeon, quests::quest_progress_id};

fn native_app() -> anyhow::Result<App> {
    App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").expect("缺少 PVF").into(),
        }),
        solo_dungeon: Some(crate::SoloConfig::Pvf(PvfDungeon {
            id: 100003221, town: 162, area: 1, selection: 0, maze: 0,
            drops: Default::default(), clear_experience: None,
        })),
        ..crate::Config::default()
    })
}

fn clear_history(app: &mut App, quests: &[u32]) -> anyhow::Result<()> {
    for template in &mut app.wire.characters {
        if let Some(history) = template.town.iter_mut().find(|p| p.id == 342) {
            let mut completed = wire::quests::known_completed(&history.body)?;
            completed.retain(|id| !quests.contains(id));
            history.body = (completed.len() as u32).to_le_bytes().to_vec();
            history.body.extend(completed.into_iter().flat_map(u32::to_le_bytes));
        }
    }
    Ok(())
}

fn claim(app: &App, character: u16, quest: u16) -> anyhow::Result<()> {
    app.db.record_progress(character, quest_progress_id(quest), |progress| {
        progress.accepted = true;
        progress.claimed = true;
        Ok(())
    })?;
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
fn island_channel_entrance_requires_actual_completed_quest_and_level_without_losing_cleanup()
-> anyhow::Result<()> {
    let mut app = native_app()?;
    let c = &app.resources.catalog;
    assert!(c.island_entrance.allows(100, &[], &[]));
    assert!(!c.island_entrance.allows_channel_entry(100, &[21284], &[]));
    assert!(!c.island_entrance.allows_channel_entry(110, &[], &[21284]));
    assert!(c.island_entrance.allows_channel_entry(110, &[21284], &[]));
    assert!(app.quest_progress_ids().any(|id| id == quest_progress_id(21284)));
    clear_history(&mut app, &[21284])?;
    let (session, entered) = login(&app, 91, 3);
    let mut client = crate::ClientSession::new(91, 33104);
    client.session = session;
    let character = client.session.selected.unwrap();
    let c = &app.resources.catalog;
    assert!(app.town_entry(character)?.fame >= c.island_required_fame(0));
    assert!(!client.session.island_admitted);
    assert_eq!(client.town_presence(&app), None);
    assert!(entered.contains(&wire::town::permission(c, false)));
    let assets = app.db.assets(character)?;
    let recruit = c.island_entrance.recruit;
    let camp = c.island_entrance.camp;
    assert_eq!(client.session.town_position(), Some(recruit));
    assert!(app.dispatch(&mut client.session, 12, &recruit_request(), 100)?.is_empty());
    assert!(app.db.resume(character)?.is_none());
    app.db.record_progress(character, quest_progress_id(21284), |p| {
        p.accepted = true;
        p.completed = 1;
        Ok(())
    })?;
    assert!(app.dispatch(&mut client.session, 12, &recruit_request(), 101)?.is_empty());
    assert!(app.db.resume(character)?.is_none());
    claim(&app, character, 21284)?;
    let created = app.dispatch(&mut client.session, 12, &recruit_request(), 102)?;
    assert!(created.contains(&wire::a(12, [1])));
    assert!(client.session.island_admitted);
    assert_eq!(client.session.town_position(), Some(camp));
    assert_eq!(client.session.island.stage, Stage::Waiting);
    assert!(app.db.resume(character)?.is_some());

    // 已有队伍失去频道资格时仍可解散，不能由该清理权限建立新队伍。
    app.db.change(character, |saved| {
        saved.level = 109;
        Ok(())
    })?;
    assert!(app.dispatch(&mut client.session, 13, &[], 103)?.contains(&wire::a(13, [1])));
    assert_eq!(client.session.town_position(), Some(recruit));
    assert!(app.db.resume(character)?.is_none());
    assert!(app.dispatch(&mut client.session, 12, &recruit_request(), 104)?.is_empty());
    assert!(app.db.resume(character)?.is_none());
    let (_, entered) = login(&app, 91, 3);
    assert!(entered.contains(&wire::town::permission(&app.resources.catalog, false)));
    app.db.change(character, |saved| {
        saved.level = 110;
        Ok(())
    })?;
    let (session, entered) = login(&app, 91, 3);
    client.session = session;
    assert!(entered.contains(&wire::town::permission(&app.resources.catalog, true)));
    assert!(client.town_presence(&app).is_some());
    assert_eq!(app.db.assets(character)?, assets);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
fn legion_entrances_bootstrap_preserves_distinct_native_roles_and_portals()
-> anyhow::Result<()> {
    use resources::dungeons::advanced::{bakal, cloister, forest, gaebolg, ispins, warpath};

    let mut app = native_app()?;
    for quest in [13763, 21092, 22735, 21245, 21019] {
        assert!(app.quest_progress_ids().any(|id| id == quest_progress_id(quest)));
    }
    assert!(app.resources.bakal.is_some());
    assert!(app.resources.cloister.is_some());
    assert!(app.resources.forest.is_some());
    assert!(app.resources.ispins.is_some());
    assert!(app.resources.gaebolg.is_some());
    assert!(app.resources.warpath.is_some());
    for id in [100003165, 100003219, 100003213, 100003223, 100003876, 100003322] {
        assert!(!app.resources.solo_dungeons.contains_key(&id));
    }
    clear_history(&mut app, &[13763, 21092, 22735, 21245, 21019, 21284])?;
    let (session, _) = login(&app, 11, 3);
    let mut client = crate::ClientSession::new(11, 33102);
    client.session = session;
    let character = client.session.selected.unwrap();
    app.resources.catalog.fame = 60_000;
    assert!(app.town_entry(character)?.fame >= 55034);
    client.session.channel = 96;
    client.session.loc = wire::town::Location::new(198, 1, 0, 0);
    claim(&app, character, 21284)?;
    assert_eq!(client.forest_preflight(&app)?, None);
    for quest in [13763, 21092, 22735, 21245, 21019] {
        claim(&app, character, quest)?;
    }
    let assets = app.db.assets(character)?;
    let role = serde_json::to_value(app.db.get(character)?)?;
    let quests = app.db.quest_progress(character, app.quest_progress_ids())?;
    let (checked, writes) = store::observe_writes(|| -> anyhow::Result<()> {
        for area in [1, 2] {
            client.session.channel = 81;
            client.session.loc = wire::town::Location::new(146, area, 0, 0);
            assert_eq!(client.ispins_preflight(&app)?, Some(if area == 1 { ispins::Area::Recruiting } else { ispins::Area::Waiting }));
            client.session.channel = 84;
            client.session.loc = wire::town::Location::new(160, area, 0, 0);
            assert_eq!(client.cloister_preflight(&app)?, Some(if area == 1 { cloister::Area::Recruiting } else { cloister::Area::Waiting }));
            client.session.channel = 83;
            client.session.loc = wire::town::Location::new(161, area, 0, 0);
            assert_eq!(client.warpath_preflight(&app)?, Some(if area == 1 { warpath::Area::Recruiting } else { warpath::Area::Waiting }));
            client.session.channel = 88;
            client.session.loc = wire::town::Location::new(170, area, 0, 0);
            assert_eq!(client.gaebolg_preflight(&app)?, Some(if area == 1 { gaebolg::Area::Recruiting } else { gaebolg::Area::Waiting }));
            assert_eq!(client.warpath_preflight(&app)?, None);
            assert_eq!(client.bakal_preflight(&app)?, None);
        }
        client.session.channel = 96;
        client.session.loc = wire::town::Location::new(178, 1, 0, 0);
        assert_eq!(client.forest_preflight(&app)?, None);
        for (area, expected) in [
            (1, forest::Area::Recruiting),
            (2, forest::Area::Waiting(forest::Mode::Normal)),
            (3, forest::Area::Waiting(forest::Mode::Hard)),
        ] {
            client.session.loc = wire::town::Location::new(198, area, 0, 0);
            assert_eq!(client.forest_preflight(&app)?, Some(expected));
        }
        client.session.channel = 82;
        for (area, expected) in [
            (0, bakal::Area::Arrival), (1, bakal::Area::Waiting),
            (2, bakal::Area::Portal(198)), (3, bakal::Area::Portal(118)),
            (4, bakal::Area::Portal(119)),
        ] {
            client.session.loc = wire::town::Location::new(152, area, 0, 0);
            assert_eq!(client.bakal_preflight(&app)?, Some(expected));
            assert_eq!(client.warpath_preflight(&app)?, None);
        }
        client.session.channel = 91;
        assert_eq!(client.bakal_preflight(&app)?, None);
        Ok(())
    });
    checked?;
    assert_eq!((writes.commits, writes.rollbacks, writes.failures), (0, 0, 0));
    assert_eq!(app.db.assets(character)?, assets);
    assert_eq!(serde_json::to_value(app.db.get(character)?)?, role);
    assert_eq!(app.db.quest_progress(character, app.quest_progress_ids())?, quests);
    assert!(app.db.resume(character)?.is_none());
    Ok(())
}
