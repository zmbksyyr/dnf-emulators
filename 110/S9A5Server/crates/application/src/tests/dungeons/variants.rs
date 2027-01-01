use super::*;
use crate::{session::Session, tests::mainline::path};
use anyhow::Result;

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_arbitrator_menu_permission_reject_cancel_reopen() -> Result<()> {
    const ARBITRATOR: u32 = 100003305;
    const STORY: u32 = 100003395;
    use game::Repository;
    use resources::quests::quest_progress_id;
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })?;
    assert!(app.resources.arbitrator_menu.is_some());
    assert!(!app.resources.solo_dungeons.contains_key(&ARBITRATOR));
    let history = app.wire.characters[1].town.iter_mut().find(|p| p.id == 342).unwrap();
    let mut completed = wire::quests::known_completed(&history.body)?;
    completed.retain(|id| !matches!(*id, 12122 | 21237 | 21116 | 21117));
    completed.push(12122);
    history.body = (completed.len() as u32).to_le_bytes().to_vec();
    history.body.extend(completed.into_iter().flat_map(u32::to_le_bytes));
    let row = |packet: &Packet| {
        assert_eq!(packet.id, 5);
        let (rows, tail) = packet.body[2..].as_chunks::<5>();
        assert!(tail.is_empty() && rows.len() == usize::from(packet.body[0]));
        let mut matching = rows.iter().filter(|row| row[..4] == ARBITRATOR.to_le_bytes());
        let tier = matching.next().map(|row| row[4]);
        assert!(matching.next().is_none());
        tier
    };
    let menu_packet = |packets: &[Packet]| packets.iter().find(|p| p.kind == 0 && p.id == 5).unwrap().clone();
    app.resources.catalog.fame = 40047;
    let (mut s, _) = login(&app, 11, 1);
    let id = s.selected.unwrap();
    let mut destination = [0; 13];
    destination[..4].copy_from_slice(&78u32.to_le_bytes());
    let moved = app.dispatch(&mut s, 36, &destination, 100)?;
    assert_eq!(s.town_region(), Some((78, 0)));
    assert_eq!(row(&menu_packet(&moved)), None);
    app.db.record_progress(id, quest_progress_id(21237), |state| {
        state.claimed = true;
        Ok(())
    })?;
    app.resources.catalog.fame = 40046;
    s.epic_fame_floor = 58539;
    assert_eq!(row(&app.solo_permissions(&s)?), None);
    app.resources.catalog.fame = 40047;
    // 剧情 21116 尚未完成时，共用菜单就可以预览正式仲裁者。
    assert_eq!(row(&app.solo_permissions(&s)?), Some(1));
    let opened = app.dispatch(&mut s, 15, &0u32.to_le_bytes(), 101)?;
    assert!(opened.contains(&a(15, [1])));
    assert_eq!(row(&menu_packet(&opened)), Some(1));
    assert_eq!(s.scene, Scene::SoloSelection);
    assert!(!s.solo_choices().contains(&ARBITRATOR));
    let assets = app.db.assets(id)?;
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&ARBITRATOR.to_le_bytes());
    for difficulty in [0, 1, 2] {
        entry[4] = difficulty;
        assert!(app.dispatch(&mut s, 16, &entry, 102).is_err());
        assert_eq!(s.scene, Scene::SoloSelection);
        assert!(s.solo.is_none() && app.db.solo_run(id, ARBITRATOR)?.is_none());
        assert_eq!(app.db.assets(id)?, assets);
    }
    let canceled = app.dispatch(&mut s, 132, &[], 103)?;
    assert!(canceled.contains(&a(132, [1])));
    assert_eq!(s.town_region(), Some((78, 0)));
    assert_eq!(row(&menu_packet(&canceled)), Some(1));

    // 正式权限与剧情进度无关，拒绝错误剧情选择并保持任务、资产和菜单状态。
    app.db.record_progress(id, quest_progress_id(21116), |state| {
        state.claimed = true;
        Ok(())
    })?;
    let active = app.db.record_progress(id, quest_progress_id(21117), |state| {
        state.accepted = true;
        Ok(())
    })?;
    let reopened = app.dispatch(&mut s, 15, &0u32.to_le_bytes(), 104)?;
    assert_eq!(row(&menu_packet(&reopened)), Some(1));
    entry[..4].copy_from_slice(&STORY.to_le_bytes());
    entry[4] = 0;
    entry[16..20].copy_from_slice(&21117u32.to_le_bytes());
    for _ in 0..2 {
        assert!(app.dispatch(&mut s, 16, &entry, 105).is_err());
        assert_eq!(s.scene, Scene::SoloSelection);
        assert_eq!(app.db.progress(id, quest_progress_id(21117))?, active);
        assert!(s.solo.is_none() && app.db.solo_run(id, STORY)?.is_none());
        assert_eq!(app.db.assets(id)?, assets);
    }
    let canceled = app.dispatch(&mut s, 132, &[], 106)?;
    assert!(canceled.contains(&a(132, [1])));
    assert_eq!(row(&menu_packet(&canceled)), Some(1));
    let reopened = app.dispatch(&mut s, 15, &0u32.to_le_bytes(), 107)?;
    assert_eq!(row(&menu_packet(&reopened)), Some(1));
    let canceled = app.dispatch(&mut s, 132, &[], 108)?;
    assert!(canceled.contains(&a(132, [1])));
    assert_eq!(row(&menu_packet(&canceled)), Some(1));
    assert_eq!(s.town_region(), Some((78, 0)));
    assert!(s.solo.is_none() && app.db.solo_run(id, ARBITRATOR)?.is_none());
    assert_eq!(app.db.progress(id, quest_progress_id(21117))?, active);
    assert_eq!(app.db.assets(id)?, assets);

    // 菜单打开后存档角色状态改变，取消和下次预览须读取同一份最新资格快照。
    assert_eq!(row(&menu_packet(&app.dispatch(&mut s, 15, &0u32.to_le_bytes(), 109)?)), Some(1));
    app.db.change(id, |role| {
        role.level = 109;
        Ok(())
    })?;
    assert_eq!(s.level(), Some(110));
    let canceled = app.dispatch(&mut s, 132, &[], 110)?;
    assert!(canceled.contains(&a(132, [1])));
    assert_eq!(row(&menu_packet(&canceled)), None);
    assert_eq!(row(&app.solo_permissions(&s)?), None);
    if let Ok(opened) = app.dispatch(&mut s, 15, &0u32.to_le_bytes(), 111) {
        assert_eq!(row(&menu_packet(&opened)), None);
        assert_eq!(row(&menu_packet(&app.dispatch(&mut s, 132, &[], 112)?)), None);
    }
    assert_eq!(s.scene, Scene::Town);
    s.refresh_role(app.db.get(id)?);
    app.db.change(id, |role| {
        role.level = 110;
        Ok(())
    })?;
    assert_eq!(s.level(), Some(109));
    assert_eq!(row(&app.solo_permissions(&s)?), Some(1));
    let current = app.town_entry(id)?;
    assert_eq!(row(&app.solo_permissions_with_state(
        &s, &current.quests.completed, &current.quests.active, current.fame, Some(current.role.level),
    )?), Some(1));
    let mut unbound = s.clone();
    unbound.selected = None;
    assert!(app.arbitrator_menu_here(&unbound, None).is_none());
    let reopened = app.dispatch(&mut s, 15, &0u32.to_le_bytes(), 113)?;
    assert!(reopened.contains(&a(15, [1])));
    assert_eq!(row(&menu_packet(&reopened)), Some(1));
    let canceled = app.dispatch(&mut s, 132, &[], 114)?;
    assert_eq!(row(&menu_packet(&canceled)), Some(1));
    assert!(s.solo.is_none() && app.db.solo_run(id, ARBITRATOR)?.is_none());
    assert_eq!(app.db.assets(id)?, assets);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地原始资源"]
fn arbitrator_menu_second_region_keeps_original_rows_rejects_entry_and_reopens() -> Result<()> {
    use game::Repository;
    use resources::{dungeons::arbitrator, quests::quest_progress_id};
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })?;
    let native = app.resources.arbitrator_menu.as_ref().unwrap();
    assert!(arbitrator::MENU_REGIONS.iter().all(|&region| native.supports_region(region)));
    assert!(!app.resources.solo_dungeons.contains_key(&arbitrator::MENU_DUNGEON));
    for quest in [12122, 21115, 21237] {
        assert!(app.quest_progress_ids().any(|id| id == quest_progress_id(quest)));
    }
    let history = app.wire.characters[1].town.iter_mut().find(|p| p.id == 342).unwrap();
    let mut completed = wire::quests::known_completed(&history.body)?;
    completed.retain(|id| !matches!(*id, 12122 | 21115 | 21237));
    completed.push(12122);
    history.body = (completed.len() as u32).to_le_bytes().to_vec();
    history.body.extend(completed.into_iter().flat_map(u32::to_le_bytes));
    let rows = |packet: &Packet| {
        assert_eq!((packet.kind, packet.id), (0, 5));
        let (rows, tail) = packet.body[2..].as_chunks::<5>();
        assert!(tail.is_empty() && rows.len() == usize::from(packet.body[0]));
        rows.iter().map(|row| (u32::from_le_bytes(row[..4].try_into().unwrap()), row[4]))
            .collect::<Vec<_>>()
    };
    let menu_packet = |packets: &[Packet]| packets.iter().find(|p| p.kind == 0 && p.id == 5).unwrap().clone();
    let shown = |packet: &Packet| rows(packet).into_iter().find(|(id, _)| *id == arbitrator::MENU_DUNGEON);
    let mut destination = [0; 13];
    destination[..4].copy_from_slice(&174u32.to_le_bytes());
    destination[4..8].copy_from_slice(&1u32.to_le_bytes());
    app.resources.catalog.fame = 40047;
    let (mut s, _) = login(&app, 11, 1);
    let id = s.selected.unwrap();
    let moved = app.dispatch(&mut s, 36, &destination, 100)?;
    assert_eq!(s.town_region(), Some((174, 1)));
    assert_eq!(shown(&menu_packet(&moved)), None);
    app.db.record_progress(id, quest_progress_id(21237), |state| {
        state.claimed = true;
        Ok(())
    })?;
    assert_eq!(shown(&app.solo_permissions(&s)?), None);
    app.db.record_progress(id, quest_progress_id(21115), |state| {
        state.accepted = true;
        Ok(())
    })?;
    assert_eq!(shown(&app.solo_permissions(&s)?), None);
    app.db.record_progress(id, quest_progress_id(21115), |state| {
        state.claimed = true;
        Ok(())
    })?;
    app.resources.catalog.fame = 40046;
    s.epic_fame_floor = 40047;
    assert_eq!(shown(&app.solo_permissions(&s)?), None);
    app.resources.catalog.fame = 40047;
    let expected = Some((arbitrator::MENU_DUNGEON, 1));
    assert_eq!(shown(&app.solo_permissions(&s)?), expected);
    // 独立比较同门原有普通与剧情权限及实际选图列表。
    let native = app.resources.arbitrator_menu.take();
    let original = rows(&app.solo_permissions(&s)?);
    let original_choices = {
        let mut same = s.clone();
        if app.dispatch(&mut same, 15, &0u32.to_le_bytes(), 101).is_err() {
            assert_eq!(same.scene, Scene::Town);
            assert!(same.solo_choices().is_empty());
        }
        same.solo_choices().to_vec()
    };
    app.resources.arbitrator_menu = native;
    let projected = rows(&app.solo_permissions(&s)?);
    assert_eq!(projected.iter().filter(|row| row.0 == arbitrator::MENU_DUNGEON).count(), 1);
    assert_eq!(projected.into_iter().filter(|row| row.0 != arbitrator::MENU_DUNGEON).collect::<Vec<_>>(), original);
    let assets = app.db.assets(id)?;
    let role = serde_json::to_value(app.db.get(id)?)?;
    let quests = app.db.quest_progress(id, app.quest_progress_ids())?;
    let (checked, writes) = store::observe_writes(|| -> Result<()> {
        for _ in 0..2 {
            let opened = app.dispatch(&mut s, 15, &0u32.to_le_bytes(), 102)?;
            assert!(opened.contains(&a(15, [1])));
            assert_eq!(shown(&menu_packet(&opened)), expected);
            assert_eq!(s.scene, Scene::SoloSelection);
            assert_eq!(s.solo_choices(), original_choices.as_slice());
            assert!(!s.solo_choices().contains(&arbitrator::MENU_DUNGEON));
            let mut selected = [0; 25];
            selected[..4].copy_from_slice(&arbitrator::MENU_DUNGEON.to_le_bytes());
            for difficulty in [0, 1, 2] {
                selected[4] = difficulty;
                assert!(app.dispatch(&mut s, 16, &selected, 103).is_err());
                assert_eq!(s.scene, Scene::SoloSelection);
                assert!(s.solo.is_none() && app.db.solo_run(id, arbitrator::MENU_DUNGEON)?.is_none());
            }
            let canceled = app.dispatch(&mut s, 132, &[], 104)?;
            assert!(canceled.contains(&a(132, [1])));
            assert_eq!(shown(&menu_packet(&canceled)), expected);
            assert_eq!(s.town_region(), Some((174, 1)));
            assert!(s.solo.is_none() && s.solo_choices().is_empty());
        }
        Ok(())
    });
    checked?;
    assert_eq!((writes.commits, writes.rollbacks, writes.failures), (0, 0, 0));
    assert_eq!(app.db.assets(id)?, assets);
    assert_eq!(serde_json::to_value(app.db.get(id)?)?, role);
    assert_eq!(app.db.quest_progress(id, app.quest_progress_ids())?, quests);
    assert!(app.db.solo_run(id, arbitrator::MENU_DUNGEON)?.is_none());
    app.db.change(id, |role| {
        role.level = 109;
        Ok(())
    })?;
    assert_eq!(s.level(), Some(110));
    assert_eq!(shown(&app.solo_permissions(&s)?), None);
    app.db.change(id, |role| {
        role.level = 110;
        Ok(())
    })?;
    assert_eq!(shown(&app.solo_permissions(&s)?), expected);
    destination[4..8].copy_from_slice(&0u32.to_le_bytes());
    let moved = app.dispatch(&mut s, 36, &destination, 105)?;
    assert_eq!(shown(&menu_packet(&moved)), None);
    assert_eq!(s.town_region(), Some((174, 0)));
    Ok(())
}

fn finish(app: &App, s: &mut Session) -> Result<()> {
    let route = app.frozen_solo_route(s.solo.as_ref().unwrap()).unwrap();
    let character = s.selected.unwrap();
    for index in path(route)? {
        let room = &route.rooms[index];
        if index != 0 {
            let mut target = [0; 11];
            target[..2].copy_from_slice(&room.cell);
            app.dispatch(s, 45, &target, 110)?;
        }
        app.dispatch(s, 37, &[], 110)?;
        let run = s.solo.as_ref().unwrap();
        assert_eq!(run.room, index);
        for (key, enemy) in run
            .keys()
            .to_vec()
            .into_iter()
            .zip(run.current_monsters(room))
        {
            if enemy.nonblocking || s.solo.as_ref().unwrap().defeated_actor(key) {
                continue;
            }
            let mut report = u32::from(key).to_le_bytes().to_vec();
            if enemy.cinematic_retirement {
                report.extend([255, 255]);
                report.resize(70, 0);
                report[68] = 7;
            } else {
                report.extend(character.to_le_bytes());
            }
            app.dispatch(s, 39, &report, 110)?;
        }
    }
    app.dispatch(s, 46, &[], 111)?;
    app.dispatch(s, 72, &[1, 0, 1], 112)?;
    assert_eq!(s.scene, Scene::Town);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_ordinary_variants_keep_the_selected_maze_on_resume_and_retry() -> Result<()> {
    const DUNGEON: u32 = 7153;
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        // 须按 DGN 原序选最小可用编号，不能默认迷宫 0 或取配置列表第一条。
        solo_dungeon: Some(serde_json::from_value(serde_json::json!([
            {"id":DUNGEON,"town":14,"area":2,"maze":2},
            {"id":DUNGEON,"town":14,"area":2,"maze":1}
        ]))?),
        ..Config::default()
    })?;
    // 能源中心城镇门还要求已经完成 3697。
    let history = app.wire.characters[1]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .unwrap();
    let count = u32at(&history.body, 0)? + 1;
    history.body[..4].copy_from_slice(&count.to_le_bytes());
    history.body.extend(3697u32.to_le_bytes());
    let routes = &app.resources.solo_dungeons[&DUNGEON];
    let target = routes
        .iter()
        .find(|d| d.maze == 2 && (d.town, d.area) == (14, 2))
        .unwrap();
    let open = |now| -> Result<Session> {
        let (mut s, _) = login(&app, 11, 1);
        let mut travel = [0; 13];
        travel[..4].copy_from_slice(&target.town.to_le_bytes());
        travel[4..8].copy_from_slice(&target.area.to_le_bytes());
        app.dispatch(&mut s, 36, &travel, now)?;
        let selection = app.dispatch(&mut s, 15, &19u32.to_le_bytes(), now)?;
        assert_eq!(
            s.solo_choices().iter().filter(|&&id| id == DUNGEON).count(),
            1
        );
        assert!(
            selection[1].body[7..]
                .chunks_exact(5)
                .any(|row| u32at(row, 0).unwrap() == DUNGEON && row[4] == 0)
        );
        Ok(s)
    };
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&DUNGEON.to_le_bytes());
    let mut s = open(100)?;
    entry[4] = 1;
    assert!(app.dispatch(&mut s, 16, &entry, 102).is_err());
    entry[4] = 0;
    assert!(app.db.solo_run(2, DUNGEON)?.is_none());
    let entered = app.dispatch(&mut s, 16, &entry, 102)?;
    assert_eq!(entered[1].body[7], 1);
    let first = s.solo.as_ref().unwrap().id;
    let mut s = open(103)?;
    assert_eq!(app.dispatch(&mut s, 16, &entry, 103)?, entered);
    assert_eq!(s.solo.as_ref().unwrap().id, first);
    app.dispatch(&mut s, 42, &[], 104)?;

    // 已有非零迷宫的检查点时，续局、再次挑战都不能回到首条。
    let saved = game::dungeons::Run::new(Session::serial(), 105, target);
    // 首房相同的旧档缺失迷宫号时，不能用新局规则猜测。
    let mut legacy = serde_json::to_value(&saved)?;
    legacy.as_object_mut().unwrap().remove("maze");
    let legacy: game::dungeons::Run = serde_json::from_value(legacy)?;
    assert!(
        routes
            .iter()
            .filter(|r| legacy.validate_route(r).is_ok())
            .count()
            > 1
    );
    app.db.checkpoint_solo(2, None, Some(&legacy))?;
    let mut s = open(106)?;
    assert!(app.dispatch(&mut s, 16, &entry, 106).is_err());
    assert_eq!(app.db.solo_run(2, DUNGEON)?.as_ref(), Some(&legacy));
    app.db.checkpoint_solo(2, Some(&legacy), Some(&saved))?;
    let resumed = app.dispatch(&mut s, 16, &entry, 106)?;
    assert_eq!(resumed[1].body[7], 2);
    assert_eq!(s.solo.as_ref().unwrap().id, saved.id);
    finish(&app, &mut s)?;
    assert!(app.db.solo_run(2, DUNGEON)?.is_none());
    app.dispatch(&mut s, 15, &DUNGEON.to_le_bytes(), 113)?;
    let retried = app.dispatch(&mut s, 16, &entry, 114)?;
    assert_eq!(retried[1].body[7], 2);
    assert_ne!(s.solo.as_ref().unwrap().id, saved.id);
    assert_eq!(s.solo.as_ref().unwrap().current_map(), target.rooms[0].map);
    assert_eq!(s.solo, app.db.solo_run(2, DUNGEON)?);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_sudden_base_route_rechecks_fame_on_selection_resume_and_retry() -> Result<()> {
    const DUNGEON: u32 = 100002964;
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })?;
    for id in [100002950, 100002676, 400001565, 100002962, 100002705, 100002964, 100002965] {
        assert!(app.resources.solo_dungeons.get(&id).is_some_and(|routes| routes.iter().any(|d|
            d.maze == 0 && d.story_quest().is_none() && d.minimum_fame == 4176 && d.minimum_level == 110
        )), "默认发现缺少普通路线 {id}");
    }
    let history = app.wire.characters[1]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .unwrap();
    let count = u32at(&history.body, 0)? + 2;
    history.body[..4].copy_from_slice(&count.to_le_bytes());
    history
        .body
        .extend([3779u32, 12989].into_iter().flat_map(u32::to_le_bytes));
    let travel = |app: &App, now| -> Result<Session> {
        let (mut s, _) = login(app, 11, 1);
        let mut region = [0; 13];
        region[..4].copy_from_slice(&22u32.to_le_bytes());
        region[4..8].copy_from_slice(&2u32.to_le_bytes());
        app.dispatch(&mut s, 36, &region, now)?;
        Ok(s)
    };
    let gate = 326u32.to_le_bytes();
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&DUNGEON.to_le_bytes());
    // 旧样本角色按原有名望底值投影。主线补足只影响显示，不能越过副本要求。
    app.resources.catalog.fame = 4175;
    let mut s = travel(&app, 100)?;
    s.epic_fame_floor = 10000;
    // 同一个门还可能有其他已满足条件的入口，只核对当前路线的可见性。
    if app.dispatch(&mut s, 15, &gate, 101).is_ok() {
        assert!(!s.solo_choices().contains(&DUNGEON));
    } else {
        assert_eq!(s.scene, Scene::Town);
    }
    app.resources.catalog.fame = 4176;
    let mut s = travel(&app, 102)?;
    app.dispatch(&mut s, 15, &gate, 102)?;
    assert!(s.solo_choices().contains(&DUNGEON));
    let mut higher = entry;
    higher[4] = 1;
    assert!(app.dispatch(&mut s, 16, &higher, 103).is_err());
    app.resources.catalog.fame = 4175;
    assert!(app.dispatch(&mut s, 16, &entry, 103).is_err());
    assert_eq!(s.scene, Scene::SoloSelection);
    assert!(app.db.solo_run(2, DUNGEON)?.is_none());
    app.resources.catalog.fame = 4176;
    let opened = app.dispatch(&mut s, 16, &entry, 104)?;
    assert_eq!(u32at(&opened[2].body, 32)?, 100006168);
    let saved = app.db.solo_run(2, DUNGEON)?.unwrap();
    let mut resumed = travel(&app, 105)?;
    app.dispatch(&mut resumed, 15, &gate, 106)?;
    app.resources.catalog.fame = 4175;
    assert!(app.dispatch(&mut resumed, 16, &entry, 107).is_err());
    assert_eq!(app.db.solo_run(2, DUNGEON)?.as_ref(), Some(&saved));
    app.resources.catalog.fame = 4176;
    app.dispatch(&mut resumed, 16, &entry, 108)?;
    assert_eq!(resumed.solo.as_ref().unwrap().id, saved.id);
    finish(&app, &mut resumed)?;
    assert!(app.db.solo_run(2, DUNGEON)?.is_none());
    app.resources.catalog.fame = 4175;
    assert!(
        app.dispatch(&mut resumed, 15, &DUNGEON.to_le_bytes(), 113)
            .is_err()
    );
    app.resources.catalog.fame = 4176;
    app.dispatch(&mut resumed, 15, &DUNGEON.to_le_bytes(), 114)?;
    app.dispatch(&mut resumed, 16, &entry, 115)?;
    assert_ne!(resumed.solo.as_ref().unwrap().id, saved.id);
    Ok(())
}

#[test]
fn solo_gate_reads_equipped_fame_after_selection_and_on_reconnect() -> Result<()> {
    let path = std::env::temp_dir().join(format!("solo-fame-{}.json", Session::serial()));
    std::fs::write(
        &path,
        br#"{"id":993,"town":39,"area":0,"rooms":[
        {"cell":[0,0],"map":1301,"monsters":[{"ordinal":1,"template":7,"level":1,"boss":true}]}]}"#,
    )?;
    let loaded = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        solo_dungeon: Some(SoloConfig::File(path.clone())),
        ..Config::default()
    });
    std::fs::remove_file(path)?;
    let mut app = loaded?;
    app.resources.solo_dungeons.get_mut(&993).unwrap()[0].minimum_fame = 325;
    app.resources.items.append_debug_items(br#"[{"template":101,"name":"Charm",
        "max_stack":1,"charm":true,"fame":325,"client_equipment":{"template":51,"durability":100}}]"#)?;
    app.db.edit_assets(1, 0, |assets, _| {
        assets.grant(app.resources.items.get(101)?, 1, serde_json::Value::Null)?;
        Ok(())
    })?;
    let (mut town, packets) = login(&app, 11, 0);
    let listed = |packets: &[Packet]| {
        packets.iter().any(|p| {
            p.kind == 0
                && p.id == 5
                && p.body[7..]
                    .chunks_exact(5)
                    .any(|row| u32at(row, 0).unwrap() == 993)
        })
    };
    assert!(!listed(&packets));
    town.epic_fame_floor = 500;
    assert!(app.dispatch(&mut town, 15, &[0; 4], 1).is_err());
    let mut wear = [0; 28];
    wear[1] = 9;
    wear[3] = 51;
    wear[12] = 8;
    wear[22..26].fill(255);
    app.dispatch(&mut town, 19, &wear, 2)?;
    let (mut selected, packets) = login(&app, 11, 0);
    assert!(listed(&packets));
    assert!(listed(&app.dispatch(&mut selected, 15, &[0; 4], 3)?));
    // 别处已卸下纹章，旧会话的选图结果不能代表当前装备。
    let mut remove = wear;
    remove[3] = 0;
    remove[14] = 51;
    app.dispatch(&mut town, 19, &remove, 4)?;
    let mut enter = [0; 25];
    enter[..4].copy_from_slice(&993u32.to_le_bytes());
    assert!(app.dispatch(&mut selected, 16, &enter, 5).is_err());
    assert!(app.db.solo_run(1, 993)?.is_none());
    app.dispatch(&mut town, 19, &wear, 6)?;
    let packets = app.dispatch(&mut selected, 16, &enter, 7)?;
    assert!(!packets.iter().any(|p| p.kind == 0 && p.id == 2));
    assert_eq!(selected.solo, app.db.solo_run(1, 993)?);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，逐个核对默认目录中七张普通图的清场与返城"]
fn v50_sudden_routes_use_native_gates_and_clear_without_the_dummy() -> Result<()> {
    use anyhow::Context;
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })?;
    let history = app.wire.characters[1].town.iter_mut().find(|p| p.id == 342).unwrap();
    let completed = [12885u32, 12911, 13436, 13488, 13116, 13170, 3779, 12989];
    let count = u32at(&history.body, 0)? + completed.len() as u32;
    history.body[..4].copy_from_slice(&count.to_le_bytes());
    history.body.extend(completed.into_iter().flat_map(u32::to_le_bytes));
    app.resources.catalog.fame = 4176;
    for (id, town, area, gate) in [
        (100002950u32, 143u32, 0u32, 324u32),
        (100002676, 140, 1, 327),
        (400001565, 140, 1, 327),
        (100002962, 137, 1, 329),
        (100002705, 137, 1, 329),
        (100002964, 22, 2, 326),
        (100002965, 22, 2, 326),
    ] {
        let (mut session, _) = login(&app, 11, 1);
        let mut region = [0; 13];
        region[..4].copy_from_slice(&town.to_le_bytes());
        region[4..8].copy_from_slice(&area.to_le_bytes());
        app.dispatch(&mut session, 36, &region, 100).with_context(|| format!("副本 {id} 地区"))?;
        app.dispatch(&mut session, 15, &gate.to_le_bytes(), 101).with_context(|| format!("副本 {id} 选图"))?;
        assert!(session.solo_choices().contains(&id), "副本 {id} 未出现");
        let mut entry = [0; 25];
        entry[..4].copy_from_slice(&id.to_le_bytes());
        app.dispatch(&mut session, 16, &entry, 102).with_context(|| format!("副本 {id} 入场"))?;
        let dungeon = app.frozen_solo_route(session.solo.as_ref().unwrap()).unwrap();
        assert_eq!((dungeon.id, dungeon.maze), (id, 0));
        assert!(dungeon.rooms.iter().all(|r| r.map != 400004859));
        finish(&app, &mut session).with_context(|| format!("副本 {id} 清场"))?;
        assert!(app.db.solo_run(2, id)?.is_none());
    }
    Ok(())
}
