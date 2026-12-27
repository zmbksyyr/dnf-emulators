use super::*;
use crate::session::Session;
use anyhow::{Context, Result};
use game::Repository;
use resources::{
    dungeons::PvfDungeon,
    quests::{milestones::RewardItem, quest_progress_id},
};

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地原生资源"]
fn v50_claimed_mission_resumes_only_the_saved_result() -> Result<()> {
    const QUEST: u16 = 7986;
    let routes = [(3, 0), (5, 1), (5, 2)]
        .into_iter()
        .map(|(id, maze)| {
            SoloConfig::Pvf(PvfDungeon {
                id,
                town: 38,
                area: 2,
                maze,
                selection: 0,
                drops: Default::default(),
                clear_experience: None,
            })
        })
        .collect();
    let mut app = App::fixture_from_config(&Config {
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        database: ":memory:".into(),
        solo_dungeon: Some(SoloConfig::Routes(routes)),
        ..Config::default()
    })?;
    // 末房保留一个确定的未拾取金币堆，避免依赖随机掉落。
    let route = app
        .resources
        .solo_dungeons
        .get_mut(&5)
        .unwrap()
        .iter_mut()
        .find(|r| r.maze == 2)
        .unwrap();
    assert_eq!(route.story_quest(), Some(u32::from(QUEST)));
    let boss = std::sync::Arc::make_mut(route.rooms.last_mut().unwrap());
    assert_eq!(boss.map, 655762);
    let actor = boss.monsters.iter_mut().find(|m| !m.nonblocking).unwrap();
    actor.drops = Box::new([RewardItem {
        template: 0,
        quantity: 23,
    }]);
    let history = app.wire.characters[1]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .unwrap();
    let mut completed = wire::quests::known_completed(&history.body)?;
    completed.retain(|id| *id != u32::from(QUEST));
    if !completed.contains(&7985) {
        completed.push(7985);
    }
    history.body = (completed.len() as u32).to_le_bytes().to_vec();
    history
        .body
        .extend(completed.into_iter().flat_map(u32::to_le_bytes));
    let select = |s: &mut Session| -> Result<()> {
        let mut travel = [0; 13];
        travel[..4].copy_from_slice(&38u32.to_le_bytes());
        travel[4..8].copy_from_slice(&2u32.to_le_bytes());
        app.dispatch(s, 36, &travel, 100)?;
        app.dispatch(s, 15, &2u32.to_le_bytes(), 101)?;
        Ok(())
    };
    let quest = |s: &mut Session, op: u16| {
        let mut body = op.to_le_bytes().to_vec();
        body.extend(QUEST.to_le_bytes());
        if op == 33 {
            body.extend([0; 5]);
        }
        if op == 34 {
            body.extend([255, 255, 1, 0, 255, 255]);
        }
        app.dispatch(s, op, &body, 103)
    };
    let progress = || app.db.progress(2, quest_progress_id(QUEST));
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&5u32.to_le_bytes());
    entry[16..20].copy_from_slice(&u32::from(QUEST).to_le_bytes());
    let (mut s, _) = login(&app, 11, 1);
    let mut unaccepted = s.clone();
    select(&mut unaccepted)?;
    assert!(app.dispatch(&mut unaccepted, 16, &entry, 102).is_err());
    assert!(app.db.solo_run(2, 5)?.is_none());
    quest(&mut s, 31).context("接取 7986")?;
    assert!(progress()?.accepted);
    select(&mut s)?;
    app.dispatch(&mut s, 16, &entry, 102).context("选图 7986")?;
    let run = s.solo.as_ref().unwrap();
    assert_eq!(run.maze(), Some(2));
    let run_id = run.id;
    app.dispatch(&mut s, 37, &[], 102)?;
    assert!(quest(&mut s, 33).is_err());
    drop(s);
    let (mut s, _) = login(&app, 11, 1);
    select(&mut s)?;
    app.dispatch(&mut s, 16, &entry, 102)?;
    assert_eq!(s.solo.as_ref().unwrap().id, run_id);
    let route = app.resources.solo_dungeons[&5]
        .iter()
        .find(|r| r.maze == 2)
        .unwrap();
    assert!(!route.allows_quest_result(4, &[7986], &[]));
    assert!(!route.allows_quest_result(110, &[7985], &[7986]));
    assert!(!route.allows_entry(110, &[7986], &[]));
    assert!(route.allows_quest_result(110, &[7986], &[]));
    for i in crate::tests::mainline::path(route)? {
        let room = &route.rooms[i];
        if i != 0 {
            let mut movement = [0; 11];
            movement[..2].copy_from_slice(&room.cell);
            app.dispatch(&mut s, 45, &movement, 103)?;
        }
        app.dispatch(&mut s, 37, &[], 103)?;
        let keys = s.solo.as_ref().unwrap().keys().to_vec();
        for (actor, key) in room
            .monsters
            .iter()
            .zip(keys)
            .filter(|(actor, _)| !actor.nonblocking)
        {
            assert!(!actor.cinematic_retirement);
            let mut death = u32::from(key).to_le_bytes().to_vec();
            death.extend(2u16.to_le_bytes());
            app.dispatch(&mut s, 39, &death, 103)?;
        }
        assert_eq!(progress()?.completed, u32::from(room.map == 655762));
    }
    quest(&mut s, 33).context("清图 7986")?;
    let settled = app.dispatch(&mut s, 46, &[], 103)?;
    let original = app.db.solo_run(2, 5)?.unwrap();
    assert!(original.can_confirm_result());
    let ground = original.defeated().collect::<Vec<_>>();
    let coin = ground
        .iter()
        .flat_map(|(_, drops)| drops)
        .find(|d| d.template == 0 && d.quantity == 23)
        .unwrap();

    // C72 前断开，城镇任务书交付后任务不再进行。门 2 同时允许多个副本。
    drop(s);
    let (mut s, _) = login(&app, 11, 1);
    quest(&mut s, 34).context("交付 7986")?;
    assert!(progress()?.claimed);
    let saved = app.db.assets(2)?;
    quest(&mut s, 34)?;
    assert_eq!(app.db.assets(2)?, saved);
    select(&mut s)?;
    assert_eq!(s.solo_choices(), [3, 5]);
    let mut plain = entry;
    plain[16..20].fill(0);
    let mut invalid = entry;
    invalid[16..20].copy_from_slice(&3146u32.to_le_bytes());
    assert!(app.dispatch(&mut s, 16, &invalid, 104).is_err());
    invalid = plain;
    invalid[4] = 1;
    assert!(app.dispatch(&mut s, 16, &invalid, 104).is_err());
    assert_eq!(app.db.solo_run(2, 5)?.as_ref(), Some(&original));

    // 仅有联动完成标记，没有本人接取记录，不能据此恢复专属迷宫。
    app.db.record_progress(2, quest_progress_id(QUEST), |p| {
        p.accepted = false;
        Ok(())
    })?;
    assert!(app.dispatch(&mut s, 16, &plain, 104).is_err());
    assert_eq!(app.db.solo_run(2, 5)?.as_ref(), Some(&original));
    app.db.record_progress(2, quest_progress_id(QUEST), |p| {
        p.accepted = true;
        Ok(())
    })?;

    let mut invalid = original.clone();
    invalid.settled = false;
    app.db.checkpoint_solo(2, Some(&original), Some(&invalid))?;
    assert!(app.dispatch(&mut s, 16, &plain, 104).is_err());
    assert_eq!(app.db.solo_run(2, 5)?, Some(invalid.clone()));
    app.db.checkpoint_solo(2, Some(&invalid), Some(&original))?;
    assert!(s.solo.is_none());

    // 并发恢复只允许一次替换原检查点。若在 C37 前再断线，仍可恢复。
    let mut stale = s.clone();
    let request = app.prepare_solo(&s, &mut stale, 16, &plain, 104, false)?;
    let mut first = s.clone();
    app.dispatch(&mut first, 16, &entry, 105)?;
    assert!(
        app.commit_solo(&s, &mut stale, request, None, 16, 106, &mut Vec::new())
            .is_err()
    );
    assert_eq!(app.db.solo_run(2, 5)?, first.solo);
    drop(first);
    app.dispatch(&mut s, 16, &plain, 107)?;
    let run = s.solo.as_ref().unwrap();
    assert_eq!(
        (run.id, run.maze(), run.current_map()),
        (run_id, Some(2), 655762)
    );
    assert_eq!(run.defeated().collect::<Vec<_>>(), ground);
    assert!(app.dispatch(&mut s, 46, &[], 107).is_err());
    app.dispatch(&mut s, 37, &[], 108)?;
    let role = app.db.get(2)?;
    let replay = app.dispatch(&mut s, 46, &[], 108)?;
    assert_eq!(replay[..3], settled[..3]);
    assert_eq!(app.db.get(2)?.experience, role.experience);
    assert_eq!(app.db.assets(2)?, saved);
    let mut pickup = [0; 20];
    pickup[..4].copy_from_slice(&coin.key.to_le_bytes());
    app.dispatch(&mut s, 43, &pickup, 109)?;
    assert!(app.dispatch(&mut s, 43, &pickup, 109).is_err());
    assert_eq!(app.db.assets(2)?.gold, saved.gold + 23);

    app.dispatch(&mut s, 72, &[1, 2, 1], 110)?;
    assert!(app.db.solo_run(2, 5)?.is_none());
    select(&mut s)?;
    assert!(app.dispatch(&mut s, 16, &entry, 111).is_err());
    app.dispatch(&mut s, 16, &plain, 111)?;
    assert_eq!(s.solo.as_ref().unwrap().maze(), Some(1));
    Ok(())
}
