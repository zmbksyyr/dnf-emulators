use super::*;
use crate::{session::Session, tests::mainline::path};
use anyhow::Result;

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
