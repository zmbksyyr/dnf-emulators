use super::*;
use resources::quests::quest_progress_id;

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对原生引导任务与元素药剂原子消费"]
fn v50_guide_stackable_consumes_once_and_advances_native_quest() -> Result<()> {
    use crate::replay::RecentRequests;
    use wire::consumables::USE;
    let path = std::env::temp_dir().join(format!("s9a5-guide-consumable-{}.sqlite", std::process::id()));
    let app = fixture(&path)?;
    let catalog = &app.resources.items;
    let guide = app.resources.quests.native_quests.get(9165).context("缺少原生属性引导任务")?;
    let Objective::UseStackable(targets) = &guide.objective else { anyhow::bail!("引导目标格式错误") };
    assert_eq!(targets, &[10329185, 10329186, 10329187, 10329184, 1017, 1018, 1297, 1082,
        10333286, 10333287, 10333288, 10333289]);
    assert_eq!(guide.progress.target, 1);
    for &template in targets {
        assert!(catalog.get(template)?.use_recipe.as_ref().is_some_and(|recipe| recipe.scene.guided()));
    }
    let (mut session, _) = login(&app, 11, 3);
    let id = session.selected.unwrap();
    let key = quest_progress_id(9165);
    session.refresh_role(app.db.change(id, |role| {
        role.created = true;
        role.level = 40;
        role.experience = None;
        role.skills.clear();
        Ok(role.clone())
    })?);
    let original_role = app.db.get(id)?;
    assert!(request(&app, &mut session, 31, 9165, &[]).is_err());
    request(&app, &mut session, 31, 9164, &[])?;
    let states = app.character_quests(&original_role)?;
    let (town, area) = app.resources.town_shops.quest_npc_regions(4, 40, &states.completed, &states.active)
        .next().context("缺少引导 NPC 的可用区域")?;
    session.loc = wire::town::Location::new(town, area, 1, 1);
    request(&app, &mut session, 33, 9164, &[0; 5])?;
    let claim = [255, 255, 1, 0, 255, 255];
    let initial_assets = app.db.assets(id)?;
    let quantity = |assets: &Assets, template| assets.items.iter().filter(|item| item.template == template)
        .map(|item| item.quantity).sum::<u32>();
    request(&app, &mut session, 34, 9164, &claim)?;
    assert!(app.db.progress(id, quest_progress_id(9164))?.claimed);
    let after_grant = app.db.assets(id)?;
    let source = after_grant.items.iter().find(|item| item.template == 10329185)
        .context("没有收到前一引导任务奖励")?;
    assert_eq!(quantity(&after_grant, 10329185), quantity(&initial_assets, 10329185) + 3);
    let source_remaining = source.quantity - 1;
    let slot = inventory::client_bag_slot(source).context("药剂未在主包")?;
    let use_body = |slot: u16, template: u32| {
        let mut body = [0; 15];
        body[..2].copy_from_slice(&slot.to_le_bytes());
        body[7..11].copy_from_slice(&template.to_le_bytes());
        body
    };
    let body = use_body(slot, 10329185);
    let mut recent = RecentRequests::default();
    assert!(recent.dispatch(&app, &mut session, USE, 1, &body, 100).is_err());
    assert_eq!(app.db.assets(id)?, after_grant);
    request(&app, &mut session, 31, 9165, &[])?;
    assert_eq!(request(&app, &mut session, 33, 9165, &[0; 5])?[0], quests::acknowledgment(33, 9165, 1));
    assert!(request(&app, &mut session, 34, 9165, &claim).is_err());
    let pending = app.db.progress(id, key)?;
    let before_use_role = serde_json::to_value(app.db.get(id)?)?;
    assert!(pending.accepted && !pending.claimed && pending.completed == 0);
    assert!(recent.dispatch(&app, &mut session, USE, 1, &body, 100).is_err()); // waste 5 requires a loaded scene
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&5000u32.to_le_bytes());
    app.dispatch(&mut session, 15, &5000u32.to_le_bytes(), 100)?;
    app.dispatch(&mut session, 16, &entry, 100)?;
    assert!(recent.dispatch(&app, &mut session, USE, 1, &body, 100).is_err());
    app.dispatch(&mut session, 37, &[], 100)?;
    assert_eq!(session.scene, Scene::Training);
    assert!(recent.dispatch(&app, &mut session, USE, 1, &use_body(slot, 10329186), 100).is_err());
    assert_eq!(app.db.assets(id)?, after_grant);
    assert_eq!(app.db.progress(id, key)?, pending);

    let sql = rusqlite::Connection::open(&path)?;
    sql.execute_batch(&format!("CREATE TRIGGER reject_guide AFTER UPDATE ON character_progress
        WHEN NEW.milestone_id={key} BEGIN SELECT RAISE(ABORT,'guide rollback'); END;"))?;
    assert!(recent.dispatch(&app, &mut session, USE, 1, &body, 100).is_err());
    assert_eq!(app.db.assets(id)?, after_grant);
    assert_eq!(app.db.progress(id, key)?, pending);
    sql.execute_batch("DROP TRIGGER reject_guide")?;
    drop(sql);

    let reply = recent.dispatch(&app, &mut session, USE, 1, &body, 100)?;
    assert_eq!((reply[0].id, reply[0].body[0]), (USE, 1));
    assert_eq!((reply[1].id, wire::u32at(&reply[1].body, 9)?), (14, source_remaining));
    let saved = app.db.assets(id)?;
    assert_eq!(serde_json::to_value(app.db.get(id)?)?, before_use_role);
    assert_eq!(saved.cooldowns.get(&10), Some(&110));
    assert_eq!(app.db.progress(id, key)?.completed, 1);
    assert_eq!(&reply[2..], &app.quest_snapshots(id)?);
    let retry = recent.dispatch(&app, &mut session, USE, 1, &body, 101)?;
    assert_eq!(&retry[2..], &reply[2..]);
    assert_eq!(retry[1], reply[1]);
    assert_eq!(retry[0..1], wire::rejected(USE, &body)[..]);
    assert!(recent.dispatch(&app, &mut session, USE, 2, &body, 111).is_err());
    assert_eq!(app.db.assets(id)?, saved);

    app.dispatch(&mut session, 42, &[], 120)?;
    request(&app, &mut session, 34, 9165, &claim)?;
    assert!(app.db.progress(id, key)?.claimed);
    let final_assets = app.db.assets(id)?;
    for (template, quantity) in [(10329185, 12), (10329184, 10), (10329186, 10), (10329187, 10)] {
        let existing = initial_assets.items.iter().filter(|item| item.template == template).map(|item| item.quantity).sum::<u32>();
        assert_eq!(final_assets.items.iter().filter(|item| item.template == template).map(|item| item.quantity).sum::<u32>(), existing + quantity);
    }
    assert!(recent.dispatch(&app, &mut session, USE, 3, &body, 121).is_err());
    let final_role = serde_json::to_value(app.db.get(id)?)?;
    recent.dispatch(&app, &mut session, 7, 4, &[], 122)?;
    app.dispatch(&mut session, 4, &1u16.to_le_bytes(), 123)?;
    app.dispatch(&mut session, 666, &[], 124)?;
    let other = session.selected.unwrap();
    assert_ne!(other, id);
    let other_assets = app.db.assets(other)?;
    recent.dispatch(&app, &mut session, USE, 1, &body, 125)?;
    assert_eq!(app.db.assets(other)?, other_assets);
    assert_eq!(app.db.progress(other, key)?, Progress::default());
    assert_eq!(app.db.assets(id)?, final_assets);
    session.refresh_role(app.db.change(other, |role| {
        role.created = true;
        role.level = 40;
        role.experience = None;
        role.skills.clear();
        Ok(role.clone())
    })?);
    app.db.record_progress(other, quest_progress_id(9164), |p| { p.claimed = true; Ok(()) })?;
    request(&app, &mut session, 31, 9165, &[])?;
    let alternate = app.db.edit_assets(other, app.db.asset_revision(other)?, |assets, _| {
        assets.grant(catalog.get(1082)?, 1, serde_json::Value::Null)
    })?;
    let slot = alternate.items.iter().find(|item| item.template == 1082).and_then(inventory::client_bag_slot)
        .context("缺少城镇可用的四类药剂")?;
    let alternative = recent.dispatch(&app, &mut session, USE, 5, &use_body(slot, 1082), 126)?;
    assert_eq!((alternative[0].id, alternative[0].body[0]), (USE, 1));
    assert_eq!(app.db.progress(other, key)?.completed, 1);
    assert_eq!(quantity(&app.db.assets(other)?, 1082), quantity(&alternate, 1082) - 1);
    assert_eq!(app.db.assets(id)?, final_assets);
    drop(app);
    let reopened = fixture(&path)?;
    let (_, town) = login(&reopened, 11, 3);
    assert!(town.contains(&reopened.quest_snapshots(id)?[0]));
    assert_eq!(serde_json::to_value(reopened.db.get(id)?)?, final_role);
    assert_eq!(reopened.db.assets(id)?, final_assets);
    assert!(reopened.db.progress(id, key)?.claimed);
    drop(reopened);
    std::fs::remove_file(path)?;
    Ok(())
}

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
