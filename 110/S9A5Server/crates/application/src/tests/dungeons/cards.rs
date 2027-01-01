use super::*;
use crate::{diagnostics::observe, replay::RecentRequests, session::Session};
use anyhow::Result;
use game::Repository;

const DUNGEON: u32 = 976;

fn fixture(tournament: bool, clear: u32) -> Result<App> {
    let path = std::env::temp_dir().join(format!("solo-cards-{}.json", Session::serial()));
    std::fs::write(
        &path,
        br#"{"id":976,"town":39,"area":0,"rooms":[
        {"cell":[0,0],"map":1101,"monsters":[
            {"ordinal":1,"template":7301,"level":1},
            {"ordinal":2,"template":7302,"level":1},
            {"ordinal":3,"template":7303,"level":1},
            {"ordinal":4,"template":7304,"level":1,"boss":true}]}]}"#,
    )?;
    let loaded = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        solo_dungeon: Some(SoloConfig::File(path.clone())),
        ..Default::default()
    });
    std::fs::remove_file(path)?;
    let mut app = loaded?;
    app.resources.catalog.experience = (0..110).map(|n| n * 1000).collect();
    let route = &mut app.resources.solo_dungeons.get_mut(&DUNGEON).unwrap()[0];
    route.clear_experience = clear;
    if tournament {
        let mut bracket = [7399; 15];
        for (index, opponent) in [(0, 7301), (2, 7302), (6, 7303), (14, 7304)] {
            bracket[index] = opponent;
        }
        std::sync::Arc::make_mut(&mut route.rooms[0]).tournament = Some(Box::new(bracket));
    }
    Ok(app)
}

fn enter(app: &App, now: u64) -> Result<Session> {
    let (mut s, _) = login(app, 11, 0);
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&DUNGEON.to_le_bytes());
    app.dispatch(&mut s, 15, &[0; 4], now)?;
    app.dispatch(&mut s, 16, &entry, now)?;
    Ok(s)
}

fn clear(app: &App, s: &mut Session, now: u64) -> Result<Vec<Packet>> {
    app.dispatch(s, 37, &[], now)?;
    let mut result = Vec::new();
    for key in s.solo.as_ref().unwrap().keys().to_vec() {
        let mut report = u32::from(key).to_le_bytes().to_vec();
        report.extend(1u16.to_le_bytes());
        result = app.dispatch(s, 39, &report, now + 1)?;
    }
    Ok(result)
}

fn reject_ordinary_result(app: &App, s: &mut Session) -> Result<()> {
    let before = app.db.solo_run(1, DUNGEON)?;
    let xp = app.db.get(1)?.experience;
    for (op, body) in [
        (46, &[][..]),
        (69, &[][..]),
        (70, &[][..]),
        (71, &[0, 0][..]),
        (1426, &[][..]),
    ] {
        let (result, facts) = observe(|| app.dispatch(s, op, body, 200));
        assert!(result.is_err(), "C{op}");
        assert_ne!(facts.operation, Some("fixed_reply"));
        assert_eq!(facts.commits, 0);
    }
    assert_eq!(app.db.solo_run(1, DUNGEON)?, before);
    assert_eq!(app.db.get(1)?.experience, xp);
    Ok(())
}

#[test]
fn boss_report_reads_current_clear_state_without_killing() -> Result<()> {
    let app = fixture(false, 0)?;
    let mut s = enter(&app, 100)?;
    let keys = s.solo.as_ref().unwrap().keys().to_vec();
    let [lo, hi] = keys[3].to_le_bytes();
    let mut report = [0; 39];
    report[..2].copy_from_slice(&1u16.to_le_bytes());
    report[2..4].copy_from_slice(&keys[3].to_le_bytes());
    assert!(app.dispatch(&mut s, 117, &report, 100)?.is_empty());
    app.dispatch(&mut s, 37, &[], 101)?;
    let before = s.solo.clone();
    assert_eq!(app.dispatch(&mut s, 117, &report, 102)?, [n(115, [1, 0, lo, hi])]);
    for (actor, key) in [(1u16, keys[0]), (2, keys[3])] {
        let mut wrong = report;
        wrong[..2].copy_from_slice(&actor.to_le_bytes());
        wrong[2..4].copy_from_slice(&key.to_le_bytes());
        assert!(app.dispatch(&mut s, 117, &wrong, 102)?.is_empty());
    }
    assert!(app.dispatch(&mut s, 117, &report[..38], 102)?.is_empty());
    assert_eq!(s.solo, before);
    assert_eq!(app.db.solo_run(1, DUNGEON)?, before);
    clear(&app, &mut s, 103)?;
    let cleared = s.solo.clone();
    assert_eq!(app.dispatch(&mut s, 117, &report, 105)?, [n(115, [1, 1, lo, hi])]);
    assert_eq!(app.db.solo_run(1, DUNGEON)?, cleared);
    Ok(())
}

#[test]
fn return_movie_boss_can_only_be_defeated_after_revisiting() -> Result<()> {
    let mut app = fixture(false, 0)?;
    let route = &mut app.resources.solo_dungeons.get_mut(&DUNGEON).unwrap()[0];
    let room = std::sync::Arc::make_mut(&mut route.rooms[0]);
    room.monsters.retain(|m| matches!(m.ordinal, 1 | 4));
    room.monsters[1].experience = 30;
    room.return_to_original = true;
    room.return_gate = Some(1);
    room.return_movie = Some(Box::new(resources::dungeons::ReturnMovie {
        id: 5,
        monsters: [(4, true)].into(),
    }));
    room.layers.push(resources::dungeons::Layer {
        map: 1102,
        monsters: vec![],
        key_offset: 2,
        object_rewards: vec![],
    });
    let mut s = enter(&app, 100)?;
    app.dispatch(&mut s, 37, &[], 101)?;
    let keys = s.solo.as_ref().unwrap().keys().to_vec();
    let hit = |key| [u32::from(key).to_le_bytes().as_slice(), &1u16.to_le_bytes()].concat();
    app.dispatch(&mut s, 39, &hit(keys[0]), 102)?;
    let boss = hit(keys[1]);
    let saved = s.solo.clone();
    let before = app.db.get(1)?.experience;
    assert!(app.dispatch(&mut s, 39, &boss, 103).is_err());
    let [lo, hi] = keys[1].to_le_bytes();
    assert_eq!(wire::rejected(39, &boss), [a(39, [0, 18, 0, lo, hi])]);
    assert_eq!(s.solo, saved);
    assert_eq!(app.db.solo_run(1, DUNGEON)?, saved);
    assert_eq!(app.db.get(1)?.experience, before);

    let mut change = [0; 11];
    change[10] = 1;
    app.dispatch(&mut s, 45, &change, 104)?;
    app.dispatch(&mut s, 37, &[], 105)?;
    let back = app.dispatch(&mut s, 45, &change, 106)?;
    let map = &back.iter().find(|p| p.id == 29).unwrap().body;
    assert_eq!((map[2], map[31]), (2, 1));
    assert_eq!((u32at(map, 32)?, map[36]), (1101, 2));
    let loaded = app.dispatch(&mut s, 37, &[], 107)?;
    let dead = loaded.iter().find(|p| p.id == 38).unwrap();
    assert_eq!(u16at(&dead.body, 0)?, keys[0]);
    // 没有回访演出时仍复用已缓存的原房，子层续局则重建。
    let mut cached = app.resources.solo_dungeons[&DUNGEON][0].clone();
    std::sync::Arc::make_mut(&mut cached.rooms[0]).return_movie = None;
    let run = s.solo.as_ref().unwrap();
    let build = |resume| wire::solo::layer_packet(run, &cached, &app.resources.items, resume);
    assert_eq!(&build(false)?.body[31..], &[0, 0, 0xff]);
    assert_eq!(build(true)?.body, *map);
    assert_eq!(s.solo.as_ref().unwrap().keys(), keys);
    let cleared = app.dispatch(&mut s, 39, &boss, 108)?;
    assert!(cleared.contains(&n(31, [0])));
    let credited = Some(before.unwrap_or(0) + 30);
    assert_eq!(app.db.get(1)?.experience, credited);
    let repeated = app.dispatch(&mut s, 39, &boss, 109)?;
    assert!(!repeated.iter().any(|p| matches!(p.id, 31 | 37 | 115)));
    assert_eq!(app.db.get(1)?.experience, credited);
    Ok(())
}

#[test]
fn boss_report_waits_for_the_final_battle_layer() -> Result<()> {
    for ai in [false, true] {
        let mut app = fixture(false, 0)?;
        let route = &mut app.resources.solo_dungeons.get_mut(&DUNGEON).unwrap()[0];
        let room = std::sync::Arc::make_mut(&mut route.rooms[0]);
        let mut boss = room.monsters.pop().unwrap();
        room.layers.push(resources::dungeons::Layer {
            map: 1102,
            monsters: vec![boss.clone()],
            key_offset: 1,
            object_rewards: vec![],
        });
        boss.ai_character = ai;
        room.monsters = vec![boss];
        let mut s = enter(&app, 100)?;
        app.dispatch(&mut s, 37, &[], 101)?;
        let key = s.solo.as_ref().unwrap().keys()[0];
        let mut report = [0; 39];
        report[..2].copy_from_slice(&1u16.to_le_bytes());
        report[2..4].copy_from_slice(&key.to_le_bytes());
        let saved = s.solo.clone();
        assert_eq!(app.dispatch(&mut s, 117, &report, 102)?, [n(115, [0, 0])]);
        assert_eq!(s.solo, saved);
        let mut death = u32::from(key).to_le_bytes().to_vec();
        death.extend(1u16.to_le_bytes());
        let killed = app.dispatch(&mut s, 39, &death, 103)?;
        assert!(!killed.iter().any(|p| matches!(p.id, 31 | 115)));
        assert_eq!(app.dispatch(&mut s, 117, &report, 104)?, [n(115, [0, 0])]);

        let mut change = [0; 11];
        change[10] = 1;
        let moved = app.dispatch(&mut s, 45, &change, 105)?;
        assert_eq!(moved[1].id, 29);
        assert_eq!(u32at(&moved[1].body, 32)?, 1102);
        app.dispatch(&mut s, 37, &[], 106)?;
        assert!(app.dispatch(&mut s, 117, &report, 107)?.is_empty());
        let end = s.solo.as_ref().unwrap().keys()[0];
        report[2..4].copy_from_slice(&end.to_le_bytes());
        let [lo, hi] = end.to_le_bytes();
        assert_eq!(app.dispatch(&mut s, 117, &report, 108)?, [n(115, [1, 0, lo, hi])]);
        death[..4].copy_from_slice(&u32::from(end).to_le_bytes());
        let clear = app.dispatch(&mut s, 39, &death, 109)?;
        assert!(clear.ends_with(&[n(115, [1, 1, lo, hi]), n(31, [0])]));
    }
    Ok(())
}

#[test]
fn cinematic_boss_does_not_replace_a_combat_boss_on_clear() -> Result<()> {
    for (mixed, linked, early) in [
        (false, false, false), (true, false, false), (true, true, false), (true, true, true),
    ] {
        let mut app = fixture(false, 100)?;
        let route = &mut app.resources.solo_dungeons.get_mut(&DUNGEON).unwrap()[0];
        let room = std::sync::Arc::make_mut(&mut route.rooms[0]);
        room.boss_display_retirement = linked.then_some(room.monsters[3].ordinal);
        let actors = &mut room.monsters;
        actors[2].boss = mixed;
        actors[3].nonblocking = true;
        actors[3].cinematic_retirement = true;
        let mut s = enter(&app, 100)?;
        app.dispatch(&mut s, 37, &[], 101)?;
        let keys = s.solo.as_ref().unwrap().keys().to_vec();
        let mut report = [0; 39];
        report[..2].copy_from_slice(&1u16.to_le_bytes());
        report[2..4].copy_from_slice(&keys[3].to_le_bytes());
        assert!(app.dispatch(&mut s, 117, &report, 101)?.is_empty());
        let mut retirement = [0; 74];
        retirement[..2].copy_from_slice(&keys[3].to_le_bytes());
        retirement[4..6].copy_from_slice(&u16::MAX.to_le_bytes());
        retirement[68] = 7;
        // 演出对象可能先单独退场。战斗首领清场时仍可联动通知同一对象。
        let first = if early {
            let before = s.solo.clone();
            let experience = app.db.get(1)?.experience;
            let mut reply = app.dispatch(&mut s, 39, &retirement, 101)?;
            assert_eq!(s.solo, before);
            assert_eq!(app.db.get(1)?.experience, experience);
            assert_eq!(reply.len(), 2);
            assert_eq!(reply[0], a(39, [1]));
            reply.pop()
        } else {
            None
        };
        let mut notices = Vec::new();
        for key in &keys[..3] {
            let mut body = u32::from(*key).to_le_bytes().to_vec();
            body.extend(1u16.to_le_bytes());
            notices.extend(app.dispatch(&mut s, 39, &body, 102)?);
        }
        let drops: Vec<_> = notices.iter().filter(|p| p.id == 38).collect();
        assert_eq!(drops.len(), if linked { 4 } else { 3 });
        if linked {
            assert_eq!(u16at(&drops[3].body, 0)?, keys[3]);
            assert_eq!(u16at(&drops[3].body, 2)?, 0);
            if let Some(first) = first {
                assert_eq!(&first, drops[3]);
            }
            let at = notices.iter().position(|p| p.id == 115).unwrap();
            assert_eq!(&notices[at - 1], drops[3]);
        }
        notices.retain(|p| matches!(p.id, 115 | 31));
        let [lo, hi] = keys[2].to_le_bytes();
        if mixed {
            assert_eq!(notices, [n(115, [1, 1, lo, hi]), n(31, [0])]);
        } else {
            assert_eq!(notices, [n(31, [0])]);
        }
        let saved = s.solo.clone();
        for _ in 0..2 {
            assert_eq!(app.dispatch(&mut s, 117, &report, 103)?, [n(115, [0, 0])]);
        }
        assert_eq!(s.solo, saved);
        assert_eq!(app.db.solo_run(1, DUNGEON)?, saved);
        let mut resumed = enter(&app, 104)?;
        let mut replay = app.dispatch(&mut resumed, 37, &[], 105)?;
        let replayed: Vec<_> = replay.iter().filter(|p| p.id == 38).collect();
        assert_eq!(replayed.len(), if linked { 4 } else { 3 });
        if linked {
            assert_eq!(u16at(&replayed[3].body, 0)?, keys[3]);
            assert_eq!(u16at(&replayed[3].body, 2)?, 0);
            assert!(!resumed.solo.as_ref().unwrap().defeated_actor(keys[3]));
        }
        assert_eq!(app.dispatch(&mut resumed, 37, &[], 106)?, [a(37, [1])]);
        replay.retain(|p| matches!(p.id, 115 | 31));
        assert_eq!(replay, notices);

        // 已登记的演出对象在结算后、选牌后退场，都不能再次清场或入账。
        app.dispatch(&mut resumed, 46, &[], 107)?;
        let settled = app.db.solo_run(1, DUNGEON)?;
        let wallet = app.assets(1)?;
        for now in [108, 110] {
            if now == 110 {
                app.dispatch(&mut resumed, 71, &[0, 0], 109)?;
            }
            let (reply, facts) = observe(|| app.dispatch(&mut resumed, 39, &retirement, now));
            let empty = wire::solo::monster_drops(1, keys[3], &[], &app.resources.items)?;
            assert_eq!(reply?, [a(39, [1]), empty]);
            assert_eq!(facts.commits, 0);
        }
        assert!(app.dispatch(&mut resumed, 39, &retirement[..6], 111).is_err());
        assert_eq!(resumed.solo, settled);
        assert_eq!(app.db.solo_run(1, DUNGEON)?, settled);
        assert_eq!(app.db.get(1)?.experience, Some(100));
        assert_eq!(app.assets(1)?, wallet);
    }
    Ok(())
}

#[test]
fn unowned_long_death_keeps_drops_without_personal_experience() -> Result<()> {
    let mut app = fixture(false, 50)?;
    let route = &mut app.resources.solo_dungeons.get_mut(&DUNGEON).unwrap()[0];
    let room = std::sync::Arc::make_mut(&mut route.rooms[0]);
    for actor in &mut room.monsters {
        actor.experience = 10;
    }
    room.monsters[0].drops = Box::new([resources::quests::milestones::RewardItem {
        template: 0, quantity: 5,
    }]);
    let mut s = enter(&app, 100)?;
    app.dispatch(&mut s, 37, &[], 101)?;
    let keys = s.solo.as_ref().unwrap().keys().to_vec();
    // 即使场景物件模板号恰好等于真实战斗键，也保留掉落及重复击杀规则。
    let route = &mut app.resources.solo_dungeons.get_mut(&DUNGEON).unwrap()[0];
    std::sync::Arc::make_mut(&mut route.rooms[0]).quest_scene_dummy = Some(keys[0]);
    let before = app.db.get(1)?.experience;
    for (index, owner) in [(0, u16::MAX), (1, 1), (2, 1), (3, u16::MAX)] {
        let mut report = u32::from(keys[index]).to_le_bytes().to_vec();
        report.extend(owner.to_le_bytes());
        report.resize(74, 0);
        let reply = app.dispatch(&mut s, 39, &report, 102)?;
        assert_eq!(reply[1].id, 38);
        assert_eq!(u16at(&reply[1].body, 2)?, u16::from(index == 0));
        assert_eq!(reply.iter().any(|p| p.id == 37), owner == 1);
        assert_eq!(reply.iter().any(|p| p.id == 31), index == 3);
        if index == 0 {
            assert_eq!(app.db.get(1)?.experience, before);
            let repeat = app.dispatch(&mut s, 39, &report, 103)?;
            assert_eq!(u16at(&repeat[1].body, 2)?, 0);
            assert!(!repeat.iter().any(|p| p.id == 37));
        }
    }
    assert_eq!(s.solo.as_ref().unwrap().experience.kill_total(), 20);
    app.dispatch(&mut s, 46, &[], 104)?;
    assert_eq!(app.db.get(1)?.experience, Some(70));
    Ok(())
}

#[test]
fn boss_clear_notifies_only_new_scripted_retirements_before_clear() -> Result<()> {
    let mut app = fixture(false, 0)?;
    let route = &mut app.resources.solo_dungeons.get_mut(&DUNGEON).unwrap()[0];
    let room = std::sync::Arc::make_mut(&mut route.rooms[0]);
    room.boss_retirements = vec![1, 2, 3];
    for actor in &mut room.monsters {
        actor.experience = 10;
    }
    let mut s = enter(&app, 100)?;
    app.dispatch(&mut s, 37, &[], 101)?;
    let keys = s.solo.as_ref().unwrap().keys().to_vec();
    let death = |key: u16| {
        let mut report = u32::from(key).to_le_bytes().to_vec();
        report.extend(1u16.to_le_bytes());
        report
    };
    app.dispatch(&mut s, 39, &death(keys[0]), 102)?;
    let packets = app.dispatch(&mut s, 39, &death(keys[3]), 103)?;
    assert_eq!(
        packets.iter().take(6).map(|p| p.id).collect::<Vec<_>>(),
        [39, 38, 38, 38, 115, 31]
    );
    for (packet, expected) in packets[1..4].iter().zip([keys[3], keys[1], keys[2]]) {
        assert_eq!(u16at(&packet.body, 0)?, expected);
        assert_eq!(u16at(&packet.body, 2)?, 0);
    }
    let saved = app.db.solo_run(1, DUNGEON)?;
    for key in [keys[1], keys[3]] {
        let repeated = app.dispatch(&mut s, 39, &death(key), 104)?;
        assert_eq!(repeated.len(), 2);
        assert_eq!(u16at(&repeated[1].body, 0)?, key);
    }
    assert_eq!(app.db.solo_run(1, DUNGEON)?, saved);
    assert_eq!(app.db.get(1)?.experience, Some(20));
    Ok(())
}

#[test]
fn ordinary_multiple_bosses_resume_and_settle_only_after_every_enemy() -> Result<()> {
    let mut app = fixture(false, 100)?;
    let route = &mut app.resources.solo_dungeons.get_mut(&DUNGEON).unwrap()[0];
    let actors = &mut std::sync::Arc::make_mut(&mut route.rooms[0]).monsters;
    // 同模板首领也按对象键独立结算。先清首领，剩余普通敌人仍须上报。
    actors[0].boss = true;
    actors[0].template = actors[3].template;
    actors[0].experience = 20;
    actors[3].experience = 30;
    let mut s = enter(&app, 100)?;
    app.dispatch(&mut s, 37, &[], 101)?;
    let keys = s.solo.as_ref().unwrap().keys().to_vec();
    let death = |index: usize| {
        let mut report = u32::from(keys[index]).to_le_bytes().to_vec();
        report.extend(1u16.to_le_bytes());
        report
    };
    let notices = |packets: &[Packet]| {
        packets
            .iter()
            .filter(|p| p.kind == 0 && matches!(p.id, 115 | 31))
            .map(|p| p.id)
            .collect::<Vec<_>>()
    };
    assert!(notices(&app.dispatch(&mut s, 39, &death(0), 102)?).is_empty());
    assert!(app.dispatch(&mut s, 46, &[], 103).is_err());
    let first = s.solo.as_ref().unwrap();
    assert!(first.cleared.is_none() && first.defeated_actor(keys[0]));
    assert!(!first.defeated_actor(keys[3]));
    assert_eq!(app.db.get(1)?.experience, Some(20));
    let mut resumed = enter(&app, 104)?;
    assert!(notices(&app.dispatch(&mut resumed, 37, &[], 105)?).is_empty());
    assert_eq!(resumed.solo.as_ref().unwrap().id, first.id);
    for (index, expected) in [(0, 20), (3, 50), (3, 50), (1, 50)] {
        assert!(notices(&app.dispatch(&mut resumed, 39, &death(index), 106)?).is_empty());
        assert_eq!(app.db.get(1)?.experience, Some(expected));
        assert!(resumed.solo.as_ref().unwrap().cleared.is_none());
    }
    assert_eq!(
        notices(&app.dispatch(&mut resumed, 39, &death(2), 107)?),
        [115, 31]
    );
    assert!(notices(&app.dispatch(&mut resumed, 39, &death(2), 108)?).is_empty());
    let run = resumed.solo.as_ref().unwrap();
    assert_eq!((run.cleared, run.experience.boss), (Some(107), 50));
    app.dispatch(&mut resumed, 46, &[], 109)?;
    let paid = app.db.solo_run(1, DUNGEON)?;
    app.dispatch(&mut resumed, 46, &[], 110)?;
    assert_eq!(app.db.solo_run(1, DUNGEON)?, paid);
    assert_eq!(app.db.get(1)?.experience, Some(150));
    Ok(())
}

#[test]
fn confirmed_run_can_retry_but_cannot_confirm_the_next_run() -> Result<()> {
    for reward in [0, 100] {
        let app = fixture(false, reward)?;
        let wallet = app.assets(1)?;
        let mut recent = RecentRequests::default();
        let mut s = enter(&app, 100)?;
        clear(&app, &mut s, 101)?;
        assert!(app.dispatch(&mut s, 71, &[0, 0], 102).is_err());
        let first = recent.dispatch(&app, &mut s, 46, 10, &[], 103)?;
        let paid = app.db.get(1)?.experience;
        let settled = s.solo.clone();
        // 本版可在 C46 后直接发 C71，无需强制先发 C69、C70。
        for seq in [11, 11, 12] {
            let (result, facts) = observe(|| recent.dispatch(&app, &mut s, 71, seq, &[0, 0], 104));
            assert_eq!(result?, [wire::solo_result::card_ack(71, true)]);
            assert_eq!(facts.commits, 0);
        }
        for body in [&[1, 0][..], &[0, 1], &[0], &[0, 0, 0]] {
            assert!(app.dispatch(&mut s, 71, body, 105).is_err());
        }
        assert!(app.dispatch(&mut s, 70, &[1], 105).is_err());
        assert_eq!(
            recent.dispatch(&app, &mut s, 46, 10, &[], 106)?[..3],
            first[..3]
        );
        assert_eq!(app.db.solo_run(1, DUNGEON)?, settled);
        assert_eq!(app.db.get(1)?.experience, paid);
        let mut stale = s.clone();
        app.dispatch(&mut s, 72, &[1, 2, 1], 107)?;
        assert!(app.db.solo_run(1, DUNGEON)?.is_none());
        reject_ordinary_result(&app, &mut stale)?;

        let mut next = enter(&app, 110)?;
        clear(&app, &mut next, 111)?;
        assert_ne!(
            next.solo.as_ref().unwrap().id,
            stale.solo.as_ref().unwrap().id
        );
        reject_ordinary_result(&app, &mut stale)?;
        assert!(!next.solo.as_ref().unwrap().settled);
        // 请求号可以复用。新局先独立结算，再确认自己的结果。
        recent.dispatch(&app, &mut next, 46, 10, &[], 113)?;
        assert!(next.solo.as_ref().unwrap().settled);
        assert_eq!(
            recent.dispatch(&app, &mut next, 71, 11, &[0, 0], 114)?,
            [wire::solo_result::card_ack(71, true)]
        );
        reject_ordinary_result(&app, &mut stale)?;
        assert_eq!(
            app.db.get(1)?.experience.unwrap_or_default(),
            u64::from(reward) * 2
        );
        assert_eq!(app.assets(1)?, wallet);
    }
    Ok(())
}

#[test]
fn result_preview_and_exit_recheck_the_current_run_even_when_numbers_repeat() -> Result<()> {
    for tournament in [false, true] {
        let app = fixture(tournament, 100)?;
        let mut recent = RecentRequests::default();
        let mut s = enter(&app, 100)?;
        let preview = &[2, 2, 1];
        let leave = &[1, 2, 1];
        let mut entry = [0; 25];
        entry[..4].copy_from_slice(&DUNGEON.to_le_bytes());
        for round in 1..=2u64 {
            let at = round * 100;
            if round == 2 {
                app.dispatch(&mut s, 15, &[0; 4], at)?;
                app.dispatch(&mut s, 16, &entry, at)?;
                // 上局的确认包不能代替本局的结算检查。
                for (seq, body) in [(20, preview), (21, leave)] {
                    assert!(recent.dispatch(&app, &mut s, 72, seq, body, at).is_err());
                }
            }
            clear(&app, &mut s, at + 1)?;
            app.dispatch(&mut s, 46, &[], at + 3)?;
            let mut stale = s.clone();
            let settled = app.db.solo_run(1, DUNGEON)?;
            for _ in 0..2 {
                let (result, facts) =
                    observe(|| recent.dispatch(&app, &mut s, 72, 20, preview, at + 4));
                assert_eq!(result?, [a(72, [1, 2, 2])]);
                assert_eq!(facts.commits, 0);
            }
            assert_eq!(app.db.solo_run(1, DUNGEON)?, settled);
            let exit = recent.dispatch(&app, &mut s, 72, 21, leave, at + 5)?;
            assert_eq!(exit[0], a(72, [1, 1, 2]));
            assert_eq!(s.scene, Scene::Town);
            assert!(app.db.solo_run(1, DUNGEON)?.is_none());
            let (result, facts) =
                observe(|| recent.dispatch(&app, &mut s, 72, 21, leave, at + 6));
            assert_eq!(result?, [exit[0].clone()]);
            assert!(facts.replayed);
            assert_eq!(facts.commits, 0);
            // 已回城，先前的结果预览没有可重放的回执。
            assert!(recent.dispatch(&app, &mut s, 72, 20, preview, at + 6)?.is_empty());
            for (seq, body) in [(20, preview), (21, leave)] {
                assert!(recent.dispatch(&app, &mut stale, 72, seq, body, at + 7).is_err());
            }
            assert_eq!(app.db.get(1)?.experience, Some(round * 100));
        }
    }
    Ok(())
}

#[test]
fn ordinary_card_skip_observes_current_result_without_claim() -> Result<()> {
    let app = fixture(false, 100)?;
    let mut s = enter(&app, 100)?;
    let before = app.db.solo_run(1, DUNGEON)?;
    assert!(app.dispatch(&mut s, 1426, &[], 100).is_err());
    assert_eq!(app.db.solo_run(1, DUNGEON)?, before);
    clear(&app, &mut s, 101)?;
    assert!(app.dispatch(&mut s, 1426, &[], 102).is_err());
    app.dispatch(&mut s, 46, &[], 103)?;
    let settled = app.db.solo_run(1, DUNGEON)?;
    let wallet = app.assets(1)?;
    let experience = app.db.get(1)?.experience;

    for (op, body) in [(69, &[][..]), (70, &[][..]), (71, &[0, 0][..])] {
        let (result, facts) = observe(|| app.dispatch(&mut s, 1426, &[], 105));
        assert!(result?.is_empty());
        assert_eq!(facts.operation, Some("card_skip"));
        assert_eq!(facts.commits, 0);
        assert_eq!(app.dispatch(&mut s, op, body, 105)?[0].body[0], 1);
    }
    assert!(app.dispatch(&mut s, 1426, &[0], 106).is_err());
    assert!(wire::rejected(1426, &[0]).is_empty());
    assert!(app.dispatch(&mut s, 1426, &[], 106)?.is_empty());
    assert_eq!(app.db.solo_run(1, DUNGEON)?, settled);
    assert_eq!(app.assets(1)?, wallet);
    assert_eq!(app.db.get(1)?.experience, experience);

    app.dispatch(&mut s, 72, &[1, 2, 1], 107)?;
    let (result, facts) = observe(|| app.dispatch(&mut s, 1426, &[], 108));
    assert!(result?.is_empty());
    assert_eq!(facts.commits, 0);
    assert!(app.db.solo_run(1, DUNGEON)?.is_none());
    assert_eq!(app.assets(1)?, wallet);
    Ok(())
}

#[test]
fn resume_requires_loaded_room_before_confirming_a_settled_free_card() -> Result<()> {
    let app = fixture(false, 100)?;
    let mut original = enter(&app, 100)?;
    clear(&app, &mut original, 101)?;
    app.dispatch(&mut original, 46, &[], 103)?;
    let mut resumed = enter(&app, 110)?;
    assert!(app.dispatch(&mut resumed, 46, &[], 111).is_err());
    assert!(app.dispatch(&mut resumed, 71, &[0, 0], 111).is_err());
    assert!(app.dispatch(&mut resumed, 1426, &[], 111).is_err());
    reject_ordinary_result(&app, &mut original)?;
    app.dispatch(&mut resumed, 37, &[], 112)?;
    let before = app.db.solo_run(1, DUNGEON)?;
    let current = app.db.get(1)?.experience;
    for (op, body) in [
        (71, &[0, 0][..]),
        (46, &[][..]),
        (69, &[][..]),
        (70, &[][..]),
        (71, &[0, 0][..]),
    ] {
        let (result, facts) = observe(|| app.dispatch(&mut resumed, op, body, 113));
        let replies = result?;
        let ack = &replies[0];
        assert_eq!((ack.id, ack.body[0]), (op, 1));
        assert_eq!(facts.commits, 0);
    }
    assert_eq!(app.db.solo_run(1, DUNGEON)?, before);
    assert_eq!(app.db.get(1)?.experience, current);
    let (result, facts) = observe(|| app.dispatch(&mut resumed, 1426, &[], 114));
    assert!(result?.is_empty());
    assert_eq!(facts.operation, Some("card_skip"));
    assert_eq!(facts.commits, 0);
    assert_eq!(app.db.solo_run(1, DUNGEON)?, before);
    Ok(())
}

#[test]
fn tournament_without_clear_experience_still_confirms_its_own_result() -> Result<()> {
    let app = fixture(true, 0)?;
    let mut s = enter(&app, 100)?;
    let before = app.db.get(1)?.experience;
    assert!(app.dispatch(&mut s, 46, &[], 100).is_err());
    clear(&app, &mut s, 101)?;
    let reply = app.dispatch(&mut s, 46, &[], 103)?;
    assert_eq!(reply.len(), 3);
    assert_eq!(reply[0], a(46, [1]));
    assert_eq!(reply[1].id, 34);
    assert_eq!(reply[2], wire::solo::tournament_result(4, 0));
    assert_eq!(app.dispatch(&mut s, 46, &[], 104)?, reply);
    assert_eq!(app.db.get(1)?.experience, before);
    Ok(())
}

#[test]
fn tournament_uses_its_own_cards_before_and_after_reconnect() -> Result<()> {
    let app = fixture(true, 100)?;
    let mut s = enter(&app, 100)?;
    let before = app.db.get(1)?.experience;
    let result = clear(&app, &mut s, 101)?;
    assert_eq!(result.iter().filter(|p| p.id == 31).count(), 1);
    assert!(!result.iter().any(|p| matches!(p.id, 35 | 115 | 374)));
    assert!(!s.solo.as_ref().unwrap().can_confirm_result());
    assert_eq!(app.db.get(1)?.experience, before);
    assert!(app.dispatch(&mut s, 72, &[2, 2, 1], 103).is_err());
    // 已清场、未结算时重连，先恢复清场，再由 C46 确认通关收益。
    let mut s = enter(&app, 104)?;
    assert!(app.dispatch(&mut s, 46, &[], 104).is_err());
    let restored = app.dispatch(&mut s, 37, &[], 105)?;
    assert!(restored.iter().any(|p| p.id == 31));
    assert!(!restored.iter().any(|p| p.id == 374));
    let settled = app.dispatch(&mut s, 46, &[], 106)?;
    assert_eq!(settled[0], a(46, [1]));
    assert_eq!(settled[1].id, 34);
    assert_eq!(settled[2], wire::solo::tournament_result(4, 100));
    assert_eq!(settled[3].id, 37);
    assert!(!settled.iter().any(|p| p.id == 35));
    let saved = app.db.solo_run(1, DUNGEON)?;
    assert_eq!(app.dispatch(&mut s, 46, &[], 107)?, settled);
    assert_eq!(app.db.solo_run(1, DUNGEON)?, saved);
    assert_eq!(app.db.get(1)?.experience, Some(100));
    assert!(s.solo.as_ref().unwrap().can_confirm_result());
    for op in [69, 70, 71, 1426] {
        assert!(app.dispatch(&mut s, op, if op == 71 { &[0, 0] } else { &[] }, 108).is_err());
    }
    let mut original = s;
    let mut s = enter(&app, 110)?;
    // 旧连接已加载，存档在本次重登后须等新连接确认房间。
    for (op, body) in [(46, &[][..]), (449, &[][..]), (450, &[0, 0][..]), (72, &[2, 2, 1][..])] {
        assert!(app.dispatch(&mut original, op, body, 110).is_err());
    }
    let restored = app.dispatch(&mut s, 37, &[], 111)?;
    assert!(restored.iter().any(|p| p.id == 374));
    assert!(!restored.iter().any(|p| p.id == 31));
    assert_eq!(app.dispatch(&mut s, 46, &[], 111)?, settled);
    let wallet = app.assets(1)?;
    assert_eq!(
        app.dispatch(&mut s, 449, &[], 112)?,
        [wire::solo::tournament_cards(true)]
    );
    assert_eq!(
        app.dispatch(&mut s, 450, &[0, 0], 112)?,
        [a(450, [0, 0, 0])]
    );
    app.dispatch(&mut s, 72, &[1, 2, 1], 113)?;
    for (op, body) in [(449, &[][..]), (450, &[0, 0][..])] {
        assert!(app.dispatch(&mut original, op, body, 114).is_err());
    }
    assert_eq!(s.scene, Scene::Town);
    assert!(app.db.solo_run(1, DUNGEON)?.is_none());
    assert_eq!(app.db.get(1)?.experience, Some(100));
    assert_eq!(app.assets(1)?, wallet);
    Ok(())
}
