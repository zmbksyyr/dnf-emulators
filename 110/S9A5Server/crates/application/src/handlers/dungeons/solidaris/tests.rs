use super::*;
use crate::{Config, SoloConfig, tests::login};
use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
use resources::{dungeons::PvfDungeon, quests::quest_progress_id};

#[test]
#[ignore = "需要本版原始资源"]
fn solidaris_bound_role_prepares_and_reads_original_route_without_writes() -> Result<()> {
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into(),
        }),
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
    assert!(app.resources.solo_dungeons.contains_key(&100003221));
    assert!(!app.resources.solo_dungeons.contains_key(&100003318));
    let mut client = ClientSession::new(11, 33102);
    client.session = login(&app, 11, 1).0;
    let role = client.session.selected.unwrap();
    let plan = {
        let route = app.resources.solidaris_routes[0].as_ref().context("缺少普通档航路")?;
        route.stages.iter().map(|stage| stage.cells[..stage.minimum].to_vec()).collect::<Vec<_>>()
    };
    let dungeon = 100003318;
    let gate = 354;
    let run = 1;
    client.session.loc = wire::town::Location::new(168, 7, 0, 0);
    app.resources.catalog.fame = 54098;
    assert!(client.solidaris_prepare_visit(&app, dungeon, gate, 0, run, &plan).is_err());
    for quest in [21194, 21237] {
        let id = quest_progress_id(quest);
        assert!(app.quest_progress_ids().any(|progress| progress == id));
        app.db.record_progress(role, id, |progress| {
            progress.accepted = true;
            progress.completed = 1;
            progress.claimed = true;
            Ok(())
        })?;
    }
    let assets = app.db.assets(role)?;
    let saved_role = serde_json::to_value(app.db.get(role)?)?;
    let quests = app.db.quest_progress(role, app.quest_progress_ids())?;
    let (checked, writes) = store::observe_writes(|| -> Result<()> {
        for (tier, fame) in [36132, 47624, 54098].into_iter().enumerate() {
            let tier = tier as u8;
            let route = app.resources.solidaris_routes[usize::from(tier)].as_ref().context("缺少档位航路")?;
            let plan = route.stages.iter().map(|stage| stage.cells[..stage.minimum].to_vec()).collect::<Vec<_>>();
            let id = u64::from(tier) + 1;
            app.resources.catalog.fame = fame - 1;
            client.session.epic_fame_floor = fame;
            assert!(client.solidaris_prepare_visit(&app, dungeon, gate, tier, id, &plan).is_err());
            app.resources.catalog.fame = fame;
            let visit = client.solidaris_prepare_visit(&app, dungeon, gate, tier, id, &plan)?;
            assert_eq!(visit, client.solidaris_prepare_visit(&app, dungeon, 0, tier, id, &plan)?);
            assert_eq!(visit, client.solidaris_prepare_visit(&app, dungeon, gate, tier, id, &plan)?);
            let original = client.solidaris_resume_visit(&app, &visit, tier, id)?.to_vec();
            assert_eq!(original.len(), 9);
            assert!(original.iter().flatten().all(|ship| ship.ship_type.is_some() && ship.kind.is_some()));
            assert!(client.solidaris_resume_visit(&app, &visit, (tier + 1) % 3, id).is_err());
            assert!(client.solidaris_resume_visit(&app, &visit, tier, id + 1).is_err());
            assert!(client.solidaris_prepare_visit(&app, 100003312, gate, tier, id, &plan).is_err());
            assert!(client.solidaris_prepare_visit(&app, 100003384, gate, tier, id, &plan).is_err());
            assert!(client.solidaris_prepare_visit(&app, dungeon, 352, tier, id, &plan).is_err());
            assert!(client.solidaris_prepare_visit(&app, dungeon, gate, 3, id, &plan).is_err());
            assert!(client.solidaris_prepare_visit(&app, dungeon, gate, tier, id, &plan[..8]).is_err());
            client.session.loc = wire::town::Location::new(168, 5, 0, 0);
            app.resources.catalog.fame = fame - 1;
            assert!(client.solidaris_prepare_visit(&app, dungeon, gate, tier, id, &plan).is_err());
            assert_eq!(client.solidaris_resume_visit(&app, &visit, tier, id)?, original);
            client.session.loc = wire::town::Location::new(168, 7, 0, 0);
        }
        Ok(())
    });
    checked?;
    assert_eq!((writes.commits, writes.rollbacks, writes.failures), (0, 0, 0));
    assert_eq!(app.db.assets(role)?, assets);
    assert_eq!(serde_json::to_value(app.db.get(role)?)?, saved_role);
    assert_eq!(app.db.quest_progress(role, app.quest_progress_ids())?, quests);

    app.resources.catalog.fame = 54098;
    let visit = client.solidaris_prepare_visit(&app, dungeon, gate, 0, run, &plan)?;
    let mut other = ClientSession::new(11, 33102);
    other.session = login(&app, 11, 2).0;
    other.session.loc = client.session.loc;
    assert!(other.solidaris_resume_visit(&app, &visit, 0, run).is_err());
    other.session.selected = Some(role);
    assert!(other.solidaris_resume_visit(&app, &visit, 0, run).is_err());
    let mut rebound = ClientSession::new(11, 33102);
    rebound.session = login(&app, 11, 1).0;
    assert_eq!(rebound.solidaris_resume_visit(&app, &visit, 0, run)?,
        client.solidaris_resume_visit(&app, &visit, 0, run)?);
    let route = app.resources.solidaris_routes[0].take();
    assert!(client.white_sea_preflight(&app, dungeon, gate, 0)?);
    assert!(client.solidaris_resume_visit(&app, &visit, 0, run).is_err());
    assert!(client.solidaris_prepare_visit(&app, dungeon, gate, 0, run, &plan).is_err());
    app.resources.solidaris_routes[0] = route;
    Ok(())
}
