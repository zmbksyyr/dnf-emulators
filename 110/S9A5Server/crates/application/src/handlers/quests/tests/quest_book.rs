use super::*;
use resources::quests::quest_progress_id;

fn fixture(database: &std::path::Path) -> Result<App> {
    App::fixture_from_config(&Config {
        database: database.into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    })
}

fn delivery_role(app: &App) -> Result<Session> {
    let (mut session, _) = login(app, 11, 3);
    let id = session.selected.context("未选角")?;
    let quest = app
        .resources
        .quests
        .native_quests
        .get(3173)
        .context("缺少任务3173")?;
    assert!(matches!(quest.objective, Objective::Deliver(_)) && quest.delivery_dungeon.is_none());
    session.refresh_role(app.db.change(id, |role| {
        role.level = quest.level.0;
        role.experience = None;
        role.skills.clear();
        Ok(role.clone())
    })?);
    for prior in [3160, 3168, 21094, 3169, 3170, 3171, 3172] {
        app.db
            .record_progress(id, quest_progress_id(prior), |progress| {
                progress.claimed = true;
                Ok(())
            })?;
    }
    request(app, &mut session, 31, 3173, &[])?;
    Ok(session)
}

fn request(
    app: &App,
    session: &mut Session,
    op: u16,
    quest: u16,
    tail: &[u8],
) -> Result<Vec<Packet>> {
    let mut body = op.to_le_bytes().to_vec();
    body.extend(quest.to_le_bytes());
    body.extend(tail);
    app.dispatch(session, op, &body, 20)
}

fn ordinary_run(app: &App) -> Result<Run> {
    let route = app
        .resources
        .solo_dungeons
        .values()
        .flatten()
        .find(|route| {
            route.story_quest().is_none() && !route.has_entry_quests() && route.tutorial.is_none()
        })
        .context("缺少普通无任务门槛迷宫")?;
    let mut run = Run::new(7, 10, route);
    run.loaded = true;
    Ok(run)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对任务簿跨场景放弃和当前剧情保护"]
fn quest_book_abandon_preserves_current_run_and_persists() -> Result<()> {
    let path = std::env::temp_dir().join(format!("s9a5-quest-book-{}.sqlite", std::process::id()));
    let app = fixture(&path)?;
    let mut session = delivery_role(&app)?;
    let id = session.selected.unwrap();
    let key = quest_progress_id(3173);
    let run = ordinary_run(&app)?;
    app.db.checkpoint_solo(id, None, Some(&run))?;
    session.scene = Scene::Solo;
    session.solo = Some(run.clone());
    let mut client = crate::session::ClientSession::new(session.channel, session.port);
    client.session = session;
    let [low, high] = 3173u16.to_le_bytes();
    let body = [32, 0, low, high];
    let assets = app.db.assets(id)?;
    let before = app.db.progress(id, key)?;
    let book = client.session.town_quests.clone();
    let sql = rusqlite::Connection::open(&path)?;
    sql.execute_batch(
        "CREATE TRIGGER reject_abandon AFTER UPDATE ON character_progress
        BEGIN SELECT RAISE(ABORT, 'test abandon'); END;",
    )?;
    assert!(client.dispatch(&app, 32, 7, &body, 20).is_err());
    assert_eq!(app.db.progress(id, key)?, before);
    assert_eq!(client.session.town_quests, book);
    assert_eq!(client.session.solo.as_ref(), Some(&run));
    assert_eq!(app.db.assets(id)?, assets);
    sql.execute_batch("DROP TRIGGER reject_abandon;")?;
    drop(sql);
    for _ in 0..2 {
        let reply = client.dispatch(&app, 32, 7, &body, 20)?;
        assert!(reply.contains(&quests::acknowledgment(32, 3173, 0)));
        assert_eq!(app.db.progress(id, key)?, Progress::default());
        assert_eq!(app.db.assets(id)?, assets);
        assert_eq!(client.session.solo.as_ref(), Some(&run));
        assert_eq!(app.db.solo_run(id, run.dungeon_id())?.as_ref(), Some(&run));
        assert!(
            !client
                .session
                .town_quests
                .as_ref()
                .unwrap()
                .1
                .contains(&3173)
        );
    }
    assert!(request(&app, &mut client.session, 32, 3169, &[]).is_err());
    let (resumed, _) = login(&app, 11, 3);
    assert_eq!(resumed.selected, Some(id));
    assert!(!resumed.town_quests.as_ref().unwrap().1.contains(&3173));
    assert_eq!(app.db.progress(id, key)?, Progress::default());

    let (mut story, _) = login(&app, 11, 0);
    let other = story.selected.unwrap();
    let route = app.resources.solo_dungeons[&12]
        .iter()
        .find(|r| r.story_quest() == Some(3169))
        .context("缺少3169迷宫")?;
    let current = Run::new(8, 10, route);
    app.db.checkpoint_solo(other, None, Some(&current))?;
    app.db
        .record_progress(other, quest_progress_id(3169), |p| {
            p.accepted = true;
            Ok(())
        })?;
    let before = app.db.progress(other, quest_progress_id(3169))?;
    story.scene = Scene::Solo;
    story.solo = Some(current.clone());
    assert!(request(&app, &mut story, 32, 3169, &[]).is_err());
    assert_eq!(app.db.progress(other, quest_progress_id(3169))?, before);
    assert_eq!(story.solo.as_ref(), Some(&current));
    assert_eq!(
        app.db.solo_run(other, current.dungeon_id())?.as_ref(),
        Some(&current)
    );
    drop(client);
    drop(app);
    let reopened = fixture(&path)?;
    assert_eq!(reopened.db.progress(id, key)?, Progress::default());
    assert_eq!(reopened.db.assets(id)?, assets);
    assert_eq!(
        reopened.db.solo_run(id, run.dungeon_id())?.as_ref(),
        Some(&run)
    );
    drop(reopened);
    std::fs::remove_file(path)?;
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对非 NPC 的携物检查和重置"]
fn quest_book_inventory_confirmation_keeps_delivery_location() -> Result<()> {
    let app = fixture(std::path::Path::new(":memory:"))?;
    let mut session = delivery_role(&app)?;
    let id = session.selected.unwrap();
    let key = quest_progress_id(3173);
    let inventory = [16, 0, 0, 0, 0, 0];
    let reset = [32, 0, 0, 0, 1, 0];
    let meet = [32, 0, 0, 0, 0, 0];
    let claim = [255, 255, 1, 0, 255, 255];
    let Objective::Deliver(items) = &app
        .resources
        .quests
        .native_quests
        .get(3173)
        .unwrap()
        .objective
    else {
        unreachable!()
    };
    let missing = items.iter().map(|item| item.quantity).sum();
    session.scene = Scene::Solo;
    let run = ordinary_run(&app)?;
    app.db.checkpoint_solo(id, None, Some(&run))?;
    session.solo = Some(run.clone());
    assert_eq!(
        request(&app, &mut session, 33, 3173, &inventory)?[0],
        quests::acknowledgment(33, 3173, quests::delivery_remaining(missing, false))
    );
    app.db
        .edit_assets(id, app.db.asset_revision(id)?, |assets, _| {
            for item in items {
                assets.grant(
                    app.resources.items.get(item.template)?,
                    item.quantity,
                    serde_json::Value::Null,
                )?;
            }
            Ok(())
        })?;
    let assets = app.db.assets(id)?;
    assert_eq!(
        request(&app, &mut session, 33, 3173, &inventory)?[0],
        quests::acknowledgment(33, 3173, 512)
    );
    let before = app.db.progress(id, key)?;
    assert!(request(&app, &mut session, 33, 3173, &meet)?.is_empty());
    assert!(request(&app, &mut session, 34, 3173, &claim)?.is_empty());
    assert_eq!(app.db.progress(id, key)?, before);
    assert_eq!(app.db.assets(id)?, assets);
    assert_eq!(session.solo.as_ref(), Some(&run));
    session.scene = Scene::Town;
    session.solo = None;
    session.loc = wire::town::Location::new(2, 5, 1, 1);
    request(&app, &mut session, 33, 3173, &meet)?;
    assert_eq!(app.db.progress(id, key)?.completed, 1);
    session.scene = Scene::Training;
    assert_eq!(
        request(&app, &mut session, 33, 3173, &reset)?[0],
        quests::acknowledgment(33, 3173, 512)
    );
    assert_eq!(app.db.progress(id, key)?.completed, 0);
    assert_eq!(app.db.assets(id)?, assets);
    assert_eq!(app.db.solo_run(id, run.dungeon_id())?.as_ref(), Some(&run));
    Ok(())
}
