use super::*;
use crate::{diagnostics::observe, replay::RecentRequests, session::Scene};

fn selection(value: u16) -> Vec<u8> {
    let mut input = fields(&[2]);
    input.extend(value.to_le_bytes());
    input
}

#[test]
fn island_pick_replays_same_slot_or_id_on_new_sequence_and_reconnect() -> anyhow::Result<()> {
    let app = app();
    let (mut s, _) = login(&app, 91, 3);
    create(&app, &mut s);
    let mut recent = RecentRequests::default();
    let slot = selection(0);
    let card = s.island.choices[0];
    let first = recent.dispatch(&app, &mut s, 2143, 1, &slot, 10)?;
    assert_eq!(
        first.iter().map(|p| p.id).collect::<Vec<_>>(),
        [2143, 2474, 2475]
    );
    assert_eq!(wire::u16at(&first[0].body, 5)?, card.id);
    assert_eq!(wire::u16at(&first[2].body, 0)?, card.id);
    let ready = s.island.clone();
    assert_eq!(ready.selected[0], Some(card));
    assert_eq!(
        recent.dispatch(&app, &mut s, 2143, 1, &slot, 11)?,
        &first[..1]
    );
    for (seq, input) in [(2, slot.clone()), (3, selection(card.id))] {
        let (result, facts) = observe(|| recent.dispatch(&app, &mut s, 2143, seq, &input, 12));
        assert_eq!(result?, first);
        assert!(!facts.replayed);
        assert_eq!(facts.commits, 0);
        assert_eq!(s.island, ready);
    }
    let (mut s, _) = login(&app, 91, 3);
    assert_eq!(dispatch(&app, &mut s, 2143, &slot), first);
    for other in [ready.choices[1].id, u16::MAX] {
        assert!(app.dispatch(&mut s, 2143, &selection(other), 13).is_err());
        assert_eq!(s.island, ready);
        assert_eq!(app.db.resume(4)?.as_ref(), Some(&ready));
    }
    Ok(())
}

#[test]
fn island_pick_prioritizes_card_id_over_a_different_slot() -> anyhow::Result<()> {
    let mut app = app();
    // 牌号 1 对应第四档，槽 1 则是第二档。其余牌号不与槽位重叠。
    let cards = &mut app.resources.catalog.cards;
    for (index, card) in cards.iter_mut().enumerate() {
        card.id = 100 + index as u16;
    }
    cards.iter_mut().find(|c| c.tier == 3).unwrap().id = 1;
    app.resources.catalog.validate()?;
    let (mut s, _) = login(&app, 91, 3);
    create(&app, &mut s);
    let first = dispatch(&app, &mut s, 2143, &selection(1));
    assert_eq!(s.island.selected[0], Some(s.island.choices[3]));
    assert_eq!(dispatch(&app, &mut s, 2143, &selection(3)), first);
    let mut redraw = fields(&[4]);
    redraw.extend(u16::MAX.to_le_bytes());
    dispatch(&app, &mut s, 2143, &redraw);
    choose(&app, &mut s, 1);
    let ready = s.island.clone();
    assert!(app.dispatch(&mut s, 2143, &selection(1), 14).is_err());
    assert_eq!(s.island, ready);
    assert_eq!(app.db.resume(4)?, Some(ready));
    Ok(())
}

#[test]
fn island_exit_when_admission_lapses_keeps_the_checkpoint_until_commit() -> anyhow::Result<()> {
    let path = std::env::temp_dir().join(format!("island-exit-{}.sqlite", Session::serial()));
    let mut app = App::fixture(&path, None)?;
    let sql = rusqlite::Connection::open(&path)?;
    let allowed = app.resources.catalog.island_entrance.clone();
    let mut blocked = serde_json::to_value(&allowed)?;
    blocked["minimum"] = serde_json::json!(app.db.get(4)?.level + 1);
    for (op, body) in [(42, &[][..]), (72, &[1, 2, 1][..])] {
        let (mut s, _) = login(&app, 91, 3);
        enter_dusky_island_on_highest_tier(&app, &mut s);
        dispatch(&app, &mut s, 37, &[]);
        let before = s.island.clone();
        let assets = app.assets(4)?;
        app.resources.catalog.island_entrance = serde_json::from_value(blocked.clone())?;
        let mut recent = RecentRequests::default();
        sql.execute_batch(
            "CREATE TRIGGER ignore_return BEFORE UPDATE ON island_runs
             BEGIN SELECT RAISE(IGNORE); END;",
        )?;
        assert!(recent.dispatch(&app, &mut s, op, 11, body, 10).is_err());
        assert_eq!(s.scene, Scene::Island);
        assert_eq!(s.island, before);
        assert_eq!(app.db.resume(4)?.as_ref(), Some(&before));
        sql.execute_batch("DROP TRIGGER ignore_return")?;
        let camp = recent.dispatch(&app, &mut s, op, 11, body, 11)?;
        assert_eq!(s.scene, Scene::Town);
        assert!(!s.island_admitted);
        assert!(camp.contains(&wire::town::permission(&app.resources.catalog, false)));
        assert_eq!(s.island.stage, Stage::Ready);
        assert_eq!(s.island.run, before.run);
        assert_eq!(s.island.selected, before.selected);
        assert_eq!(s.island.cleared, 0);
        let ready = s.island.clone();
        assert_eq!(recent.dispatch(&app, &mut s, op, 11, body, 12)?, &camp[..1]);
        for (command, request) in [
            (2043, fields(&[103])),
            (2045, fields(&[103, 0])),
            (2143, selection(0)),
        ] {
            assert!(app.dispatch(&mut s, command, &request, 13)?.is_empty());
        }
        assert!(app.dispatch(&mut s, 15, &0u32.to_le_bytes(), 14).is_err());
        assert_eq!(s.scene, Scene::Town);
        assert_eq!(s.island, ready);
        assert_eq!(app.db.resume(4)?, Some(ready));
        dispatch(&app, &mut s, 2044, &fields(&[0]));
        assert_eq!(s.island.stage, Stage::Waiting);
        assert!(dispatch(&app, &mut s, 2043, &fields(&[103])).is_empty());
        sql.execute_batch(
            "CREATE TRIGGER ignore_disband BEFORE DELETE ON island_runs
             BEGIN SELECT RAISE(IGNORE); END;",
        )?;
        assert!(recent.dispatch(&app, &mut s, 13, 12, &[], 15).is_err());
        assert_eq!(s.island.stage, Stage::Waiting);
        assert_eq!(app.db.resume(4)?.as_ref(), Some(&s.island));
        sql.execute_batch("DROP TRIGGER ignore_disband")?;
        recent.dispatch(&app, &mut s, 13, 12, &[], 16)?;
        assert_eq!(s.island.stage, Stage::Recruiting);
        assert!(app.db.resume(4)?.is_none());
        assert_eq!(app.assets(4)?, assets);
        app.resources.catalog.island_entrance = allowed.clone();
    }
    drop((sql, app));
    std::fs::remove_file(path)?;
    Ok(())
}

#[test]
fn island_three_clears_resume_once_without_replaying_settlement() -> anyhow::Result<()> {
    let app = app();
    let (mut s, _) = login(&app, 91, 3);
    create(&app, &mut s);
    let original = app.assets(4)?;
    let run = s.island.run;
    for phase in 0..3 {
        let card = s.island.choices[0];
        dispatch(&app, &mut s, 2143, &selection(0));
        dispatch(&app, &mut s, 2045, &fields(&[103, phase as u32]));
        dispatch(&app, &mut s, 37, &[]);
        let dungeon = &app.resources.catalog.dungeons[phase];
        if dungeon.start != dungeon.boss {
            let mut step = [0; 11];
            step[..2].copy_from_slice(&dungeon.boss);
            dispatch(&app, &mut s, 45, &step);
            dispatch(&app, &mut s, 37, &[]);
        }
        let report = boss_report(s.island.object, 4);
        let kill = dispatch(&app, &mut s, 39, &report);
        for id in [2260, 2261] {
            assert_eq!(kill.iter().filter(|p| p.id == id).count(), 1);
        }
        let cleared = s.island.clone();
        assert_eq!(cleared.cleared, phase + 1);
        assert_eq!(cleared.stage, Stage::Cleared);
        assert_eq!(dispatch(&app, &mut s, 72, &[2, 2, 1]).len(), 1);
        assert_eq!(app.db.resume(4)?, Some(cleared));
        // 击杀后，尚未确认回营就掉线。再次登录只能完成这一次回营。
        let (resumed, town) = login(&app, 91, 3);
        assert!(!town.iter().any(|p| matches!(p.id, 2260 | 2261)));
        let mut entries = town.iter().filter(|p| p.id == 2262);
        assert_eq!(&entries.next().unwrap().body[40..48], &[0; 8]);
        assert!(entries.next().is_none());
        assert_eq!(resumed.island.run, run);
        assert_eq!(resumed.island.selected[phase], Some(card));
        assert_eq!(resumed.island.cleared, phase + 1);
        assert_eq!(
            resumed.island.stage,
            if phase == 2 {
                Stage::Finished
            } else {
                Stage::Picking
            }
        );
        assert_eq!(resumed.island.phase, (phase + 1).min(2));
        (s, _) = login(&app, 91, 3);
        assert_eq!(s.island, resumed.island);
        let mut query = fields(&[103, phase as u32]);
        query.push(0);
        let (result, facts) = observe(|| app.dispatch(&mut s, 2046, &query, 14));
        assert_eq!(result?[1], wire::n(2262, [0; 140]));
        assert_eq!(facts.commits, 0);
        assert_eq!(app.db.resume(4)?.as_ref(), Some(&s.island));
        assert_eq!(app.assets(4)?, original);
    }
    Ok(())
}
