use super::*;
use resources::{dungeons::Monster, quests::quest_progress_id};

fn targets<'a>(app: &'a App, s: &Session) -> Vec<(u16, &'a Monster)> {
    let run = s.solo.as_ref().unwrap();
    let room = &app.frozen_solo_route(run).unwrap().rooms[run.room];
    run.keys()
        .iter()
        .copied()
        .zip(run.current_monsters(room))
        .filter(|(_, m)| !m.nonblocking && m.deferred_parent.is_none())
        .collect()
}

fn story_start(id: u16, level: u8) -> Result<(App, Session)> {
    story_start_from(id, level, 2, None)
}

fn story_start_from(id: u16, level: u8, stage: u8, history: Option<Vec<u32>>) -> Result<(App, Session)> {
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    })?;
    let role = app.db.role_at_slot(1)?;
    app.db.change(role.id, |role| {
        role.level = level;
        role.stage = stage;
        role.experience = None;
        role.skills.clear();
        Ok(())
    })?;
    let history = history.unwrap_or_else(|| {
        sweep::prior(&app.resources.quests.native_quests, id, role.job, role.grow)
            .into_iter()
            .map(u32::from)
            .collect()
    });
    *app.wire.characters[1]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .unwrap() = quests::completed(&history)?;
    let (mut s, _) = login(&app, 11, 1);
    command(&app, &mut s, 31, id, &[])?;
    Ok((app, s))
}

fn reach_final_room(app: &App, s: &mut Session, id: u16, dungeon: u32, maze: u8) -> Result<()> {
    let (d, _, _) = enter_battle(app, s, id, dungeon)?;
    assert_eq!(d.maze, maze);
    reach_room(app, s, d, d.rooms.len() - 1)
}

fn reach_room(app: &App, s: &mut Session, d: &SoloDungeon, target: usize) -> Result<()> {
    for i in path(d)? {
        if i != 0 {
            let mut move_to = [0; 11];
            move_to[..2].copy_from_slice(&d.rooms[i].cell);
            app.dispatch(s, 45, &move_to, 102)?;
        }
        app.dispatch(s, 37, &[], 102)?;
        if i == target {
            return Ok(());
        }
        for (key, actor) in targets(app, s) {
            defeat_actor(app, s, key, actor)?;
        }
    }
    anyhow::bail!("剧情路线未经过目标房间")
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 Q5945 首领影片的原生联动"]
fn v50_story_5945_retires_seven_on_the_native_boss_movie() -> Result<()> {
    const QUEST: u16 = 5945;
    const DUNGEON: u32 = 291100293;
    for (early, legacy) in [(0, false), (1, false), (1, true)] {
        let (app, mut s) = story_start(QUEST, 84)?;
        let (d, _, _) = enter_battle(&app, &mut s, QUEST, DUNGEON)?;
        assert_eq!(d.story_quest(), Some(u32::from(QUEST)));
        reach_room(&app, &mut s, d, d.rooms.len() - 1)?;
        let hero = s.selected.unwrap();
        let run = s.solo.as_ref().unwrap();
        let room = &d.rooms[run.room];
        let keys = run.keys().to_vec();
        let run_id = run.id;
        let progress = || app.db.progress(hero, quest_progress_id(QUEST));
        assert_eq!((room.map, room.cell, keys.len()), (292105319, [3, 0], 11));
        assert_eq!(room.monsters.iter().map(|m| m.template).collect::<Vec<_>>(), [
            107009940, 107009940, 107010498, 107010498, 107001892, 107001892,
            107001892, 107009939, 63821, 107009948, 107002751,
        ]);
        assert!(room.monsters.iter().enumerate().all(|(i, m)| m.nonblocking == (i >= 8)));
        assert_eq!(progress()?.completed, 0);
        for (i, &key) in keys[..early].iter().enumerate() {
            defeat_actor(&app, &mut s, key, &room.monsters[i])?;
        }
        let mut report = [0; 88];
        report[..4].copy_from_slice(&u32::from(keys[7]).to_le_bytes());
        report[4..6].copy_from_slice(&hero.to_le_bytes());
        report[30] = 1;
        let reply = if legacy {
            // 旧局已经独立击倒一名随从和首领，缺少影片联动。恢复不能再记击杀和奖励。
            let before = s.solo.as_ref().unwrap();
            let mut data = json!(before);
            data["killed"] = json!([keys[0], keys[7]]);
            let old: Run = serde_json::from_value(data)?;
            old.validate_route(d)?;
            app.db.checkpoint_solo(hero, Some(before), Some(&old))?;
            let assets = app.db.assets(hero)?;
            let role = json!(app.db.get(hero)?);
            s = login(&app, 11, 1).0;
            enter_battle(&app, &mut s, QUEST, DUNGEON)?;
            assert!(s.solo.as_ref().unwrap().cleared.is_none());
            let packets = app.dispatch(&mut s, 37, &[], 102)?;
            assert_eq!(app.db.assets(hero)?, assets);
            assert_eq!(json!(app.db.get(hero)?), role);
            assert_eq!(s.solo.as_ref().unwrap().experience, old.experience);
            let saved = app.db.solo_run(hero, DUNGEON)?;
            assert!(!app.dispatch(&mut s, 37, &[], 102)?.iter().any(|p| p.kind == 0 && p.id == 31));
            assert_eq!(app.db.solo_run(hero, DUNGEON)?, saved);
            packets
        } else {
            app.dispatch(&mut s, 39, &report, 102)?
        };
        assert_eq!(reply.iter().filter(|p| p.kind == 0 && p.id == 31).count(), 1,
            "首领归零后未完成原生联动清场");
        assert_eq!(room.boss_retirements, (0..7).collect::<Vec<_>>());
        let retired = reply.iter().filter(|p| p.kind == 0 && p.id == 38).collect::<Vec<_>>();
        if legacy {
            assert_eq!(retired.len(), 8);
            for &key in &keys[..8] {
                assert_eq!(retired.iter().filter(|p| wire::u16at(&p.body, 0).ok() == Some(key)).count(), 1);
            }
        } else {
            assert_eq!(retired.len(), 8 - early);
            assert_eq!(wire::u16at(&retired[0].body, 0)?, keys[7]);
            for (p, &key) in retired[1..].iter().zip(&keys[early..7]) {
                assert_eq!(**p, wire::solo::monster_drops(hero, key, &[], &app.resources.items)?);
            }
        }
        let after = s.solo.clone().unwrap();
        assert!(after.cleared.is_some() && keys[..8].iter().all(|&key| after.defeated_actor(key)));
        assert!(keys[8..].iter().all(|&key| !after.defeated_actor(key)));
        after.validate_route(d)?;
        assert_eq!(app.db.solo_run(hero, DUNGEON)?.as_ref(), Some(&after));
        let done = progress()?;
        let assets = app.db.assets(hero)?;
        assert_eq!(done.completed, app.resources.quests.native_quests.get(QUEST).unwrap().progress.target);
        let duplicate = app.dispatch(&mut s, 39, &report, 102)?;
        assert_eq!(duplicate, [wire::a(39, [1]), wire::solo::monster_drops(hero, keys[7], &[], &app.resources.items)?]);
        assert_eq!(s.solo.as_ref(), Some(&after));
        assert_eq!(progress()?, done);
        assert_eq!(app.db.assets(hero)?, assets);
        if early == 0 {
            s = login(&app, 11, 1).0;
            enter_battle(&app, &mut s, QUEST, DUNGEON)?;
            app.dispatch(&mut s, 37, &[], 102)?;
            let resumed = s.solo.as_ref().unwrap();
            assert_eq!((resumed.id, resumed.keys()), (run_id, keys.as_slice()));
            assert!(keys[..8].iter().all(|&key| resumed.defeated_actor(key)));
            assert_eq!(progress()?, done);
            assert_eq!(app.db.assets(hero)?, assets);
        }
        app.dispatch(&mut s, 46, &[], 103)?;
        let saved = s.solo.clone();
        let before_actors = app.db.assets(hero)?;
        for &index in &[9, 8] {
            let mut scene = [0; 74];
            scene[..4].copy_from_slice(&u32::from(keys[index]).to_le_bytes());
            scene[4..6].fill(255);
            scene[68] = 7;
            assert_eq!(app.dispatch(&mut s, 39, &scene, 104)?, [wire::a(39, [1]),
                wire::solo::monster_drops(hero, keys[index], &[], &app.resources.items)?]);
        }
        assert_eq!(s.solo, saved);
        assert_eq!(progress()?, done);
        assert_eq!(app.db.assets(hero)?, before_actors);
        for (op, body) in [(71, &[0, 0][..]), (69, &[]), (70, &[])] {
            app.dispatch(&mut s, op, body, 104)?;
        }
        command(&app, &mut s, 33, QUEST, &[0; 5])?;
        let claim = [255, 255, 1, 0, 255, 255];
        command(&app, &mut s, 34, QUEST, &claim)?;
        assert!(progress()?.claimed);
        let claimed = app.db.assets(hero)?;
        command(&app, &mut s, 34, QUEST, &claim)?;
        assert_eq!(app.db.assets(hero)?, claimed);
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 Q6209 清图目标与相邻房间回访首领"]
fn v50_story_6209_clears_the_goal_then_returns_to_the_hunt_boss() -> Result<()> {
    story_6209_checkpoint(GoalCheckpoint::Current)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 Q6209 未结算旧检查点恢复"]
fn v50_story_6209_old_unsettled_checkpoint_requires_the_hunt_boss() -> Result<()> {
    story_6209_checkpoint(GoalCheckpoint::OldUnsettled)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 Q6209 已结算旧检查点恢复"]
fn v50_story_6209_old_settled_checkpoint_can_confirm_and_leave() -> Result<()> {
    story_6209_checkpoint(GoalCheckpoint::OldSettled)
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum GoalCheckpoint {
    Current,
    OldUnsettled,
    OldSettled,
}

fn story_6209_checkpoint(checkpoint: GoalCheckpoint) -> Result<()> {
    const QUEST: u16 = 6209;
    const DUNGEON: u32 = 291100374;
    let (app, mut s) = story_start(QUEST, 87).context("Q6209 原生任务接取")?;
    let character = s.selected.unwrap();
    let quest = app.resources.quests.native_quests.get(QUEST).context("缺少原生 Q6209")?;
    assert!(matches!(quest.objective, Objective::Battle(SoloObjective::ClearMap {
        dungeon: DUNGEON, map: 292106195,
    })));
    let (history, active) = app.entry_quest_states(character)?;
    assert!(history.contains(&6208) && active.contains(&u32::from(QUEST)));
    let progress = || app.db.progress(character, quest.progress.id);
    assert_eq!(progress()?.completed, 0);
    let (d, entry, _) = enter_battle(&app, &mut s, QUEST, DUNGEON).context("Q6209 原生迷宫 0")?;
    assert_eq!(d.maze, 0);
    assert_eq!(d.rooms.len(), 5);
    let hunt_rule = d.adjacent_hunt().context("缺少原生 Q6209 回访首领条件")?;
    assert_eq!((hunt_rule.goal_room, hunt_rule.boss_room, hunt_rule.boss_index), (4, 3, 6));
    for (x, map) in (0..5).zip(292106191..=292106195) {
        assert!(d.rooms.iter().any(|room| room.cell == [x, 0] && room.map == map));
    }
    let move_to = |s: &mut Session, x| {
        let mut body = [0; 11];
        body[0] = x;
        app.dispatch(s, 45, &body, 102)
    };
    for (x, count) in [(0, 2), (1, 6), (2, 8), (3, 9)] {
        if x != 0 {
            move_to(&mut s, x)?;
        }
        app.dispatch(&mut s, 37, &[], 102)?;
        assert_eq!(s.solo.as_ref().unwrap().current_map(), 292106191 + u32::from(x));
        let ordinary = targets(&app, &s).into_iter().filter(|(_, actor)| !actor.boss).collect::<Vec<_>>();
        assert_eq!(ordinary.len(), count);
        for (key, actor) in ordinary {
            defeat_actor(&app, &mut s, key, actor)?;
        }
    }
    let first = s.solo.as_ref().unwrap().clone();
    let room = &d.rooms[first.room];
    assert_eq!(room.monsters.len(), 10);
    let hunt = &room.monsters[6];
    assert_eq!((hunt.ordinal, hunt.template, hunt.boss), (6, 107009977, true));
    assert!(hunt.nonblocking);
    let boss_key = first.keys()[6];
    // 实际回访 C39 为带奖励标志的 74B 无个人击杀者报告。
    let mut hunt_report = [0; 74];
    hunt_report[..4].copy_from_slice(&u32::from(boss_key).to_le_bytes());
    hunt_report[4..6].copy_from_slice(&u16::MAX.to_le_bytes());
    let before = app.db.assets(character)?;
    assert!(app.dispatch(&mut s, 39, &hunt_report, 102).is_err());
    assert_eq!(s.solo.as_ref(), Some(&first));
    assert_eq!(app.db.solo_run(character, DUNGEON)?.as_ref(), Some(&first));
    assert_eq!(app.db.assets(character)?, before);
    assert_eq!(progress()?.completed, 0);

    move_to(&mut s, 4).context("到达 QST 清图目标房")?;
    app.dispatch(&mut s, 37, &[], 102)?;
    let run = s.solo.as_ref().unwrap();
    assert_eq!(run.current_map(), 292106195);
    let goal = &d.rooms[run.room];
    assert_eq!(goal.monsters.len(), 1);
    assert_eq!((goal.monsters[0].ordinal, goal.monsters[0].template), (0, 107009966));
    // 实际该对象报告为 88B、一个掉落行、本人归属，需保留奖励标志语义。
    let mut goal_report = [0; 88];
    goal_report[..4].copy_from_slice(&u32::from(run.keys()[0]).to_le_bytes());
    goal_report[4..6].copy_from_slice(&character.to_le_bytes());
    goal_report[30] = 1;
    let packets = app.dispatch(&mut s, 39, &goal_report, 102).context("QST 目标对象死亡")?;
    assert_eq!(progress()?.completed, quest.progress.target);
    assert!(!packets.iter().any(|packet| packet.kind == 0 && packet.id == 31), "QST 目标房不可提前通关");
    let goal_state = s.solo.clone();
    assert!(goal_state.as_ref().unwrap().cleared.is_none());
    assert!(command(&app, &mut s, 33, QUEST, &[0; 5]).is_err());
    assert!(app.dispatch(&mut s, 46, &[], 103).is_err());
    assert_eq!(s.solo, goal_state);
    assert_eq!(app.db.solo_run(character, DUNGEON)?, goal_state);
    let ready_progress = progress()?;
    let ready_assets = app.db.assets(character)?;
    let repeated = app.dispatch(&mut s, 39, &goal_report, 102)?;
    assert!(!repeated.iter().any(|p| p.kind == 0 && p.id == 31));
    assert_eq!(s.solo, goal_state);
    assert_eq!(progress()?, ready_progress);
    assert_eq!(app.db.assets(character)?, ready_assets);
    // 旧版目标格清场的检查点只恢复真实原局；死亡、无首访和非法时间仍拒绝。
    let mut premature = goal_state.as_ref().unwrap().clone();
    premature.cleared = Some(102);
    let mut invalid = premature.clone();
    invalid.dead = true;
    assert!(invalid.resume(d, 103).is_err());
    let mut invalid = premature.clone();
    invalid.cleared = Some(103);
    assert!(invalid.resume(d, 103).is_err());
    let mut invalid = premature.clone();
    invalid.experience.clear = 1;
    assert!(invalid.resume(d, 103).is_err());
    let mut invalid = json!(premature);
    invalid["visited"].as_object_mut().unwrap().remove("3");
    let mut invalid: Run = serde_json::from_value(invalid)?;
    assert!(invalid.resume(d, 103).is_err());
    let mut invalid = json!(premature);
    invalid["killed"] = json!([boss_key]);
    let mut invalid: Run = serde_json::from_value(invalid)?;
    assert!(invalid.resume(d, 103).is_err());
    let mut direct = premature.clone();
    assert!(direct.settle(d).is_err());
    assert_eq!(direct, premature);
    assert_eq!(app.db.solo_run(character, DUNGEON)?, goal_state);

    if checkpoint == GoalCheckpoint::Current {
        // 同连接回到已创建的左邻房时，原生回访使用34字节的基础层短包。
        let returned = move_to(&mut s, 3).context("真实左邻格回访")?;
        assert!(returned.iter().any(|packet| packet.kind == 0 && packet.id == 29
            && packet.body.len() == 34 && packet.body[..3] == [3, 0, 0] && packet.body[31..] == [0, 0, 255]));
        app.dispatch(&mut s, 37, &[], 102)?;
        let run = s.solo.as_ref().unwrap();
        assert_eq!(run.keys(), first.keys());
        assert!(run.keys().iter().enumerate().all(|(i, &key)| run.defeated_actor(key) == (i != 6)));
        move_to(&mut s, 4)?;
        app.dispatch(&mut s, 37, &[], 102)?;
    } else {
        let base = d.clear_reward(premature.difficulty);
        if base != 0 {
            premature.experience.capture_clear_potion(&app.db.get(character)?, 102);
        }
        app.db.checkpoint_solo(character, goal_state.as_ref(), Some(&premature))?;
        if checkpoint == GoalCheckpoint::OldSettled {
            // 使用旧清场条件及现有入账事务保存结算，而非仅修改会话标志。
            use game::dungeons::experience::{Benefits, Reward, Rules};
            let mut settled = premature.clone();
            settled.settled = true;
            if base == 0 {
                app.db.checkpoint_solo(character, Some(&premature), Some(&settled))?;
            } else {
                let reward = Reward::Clear { base, dungeon: DUNGEON, difficulty: premature.difficulty,
                    elapsed_ms: (102 - premature.started) * 1000, members: 1 };
                app.db.settle_solo(character, &premature, &mut settled, true, |role, ledger, worn, _| {
                    ledger.credit(role, Rules {
                        catalog: &app.resources.catalog, tables: &app.resources.experience,
                        items: &app.resources.items,
                    }, reward, Benefits::default(), worn, 102)
                })?;
            }
            premature = settled;
            assert!(premature.settled_in_last_room(d));
        }
        assert_eq!(app.db.solo_run(character, DUNGEON)?.as_ref(), Some(&premature));
    }

    // 同一原局重选后的目标房、已完成任务进度和可回访对象应继续有效。
    let previous_role = app.db.get(character)?;
    s = login(&app, 11, 1).0;
    s.loc = Location::new(d.town, d.area, 1, 1);
    app.dispatch(&mut s, 15, &d.selection.to_le_bytes(), 102)?;
    app.dispatch(&mut s, 16, &entry, 102)?;
    assert_eq!(s.solo.as_ref().unwrap().id, first.id);
    assert_eq!(s.solo.as_ref().unwrap().current_map(), 292106195);
    let loaded = app.dispatch(&mut s, 37, &[], 102)?;
    assert_eq!(progress()?, ready_progress);
    assert_eq!(app.db.assets(character)?, ready_assets);
    assert_eq!(app.db.get(character)?.cumulative_experience(&app.resources.catalog)?,
        previous_role.cumulative_experience(&app.resources.catalog)?);
    if checkpoint == GoalCheckpoint::OldSettled {
        assert!(loaded.contains(&wire::n(31, [0])));
        assert_eq!(s.solo.as_ref(), Some(&premature));
        assert_eq!(app.db.solo_run(character, DUNGEON)?.as_ref(), Some(&premature));
        for _ in 0..2 {
            let (reply, writes) = store::observe_writes(|| app.dispatch(&mut s, 46, &[], 103));
            reply?;
            assert_eq!(writes.commits, 0);
            assert!(s.at_solo_result());
            assert_eq!(app.db.solo_run(character, DUNGEON)?.as_ref(), Some(&premature));
            assert_eq!(app.db.get(character)?.cumulative_experience(&app.resources.catalog)?,
                previous_role.cumulative_experience(&app.resources.catalog)?);
        }
        app.dispatch(&mut s, 70, &[], 103)?;
        app.dispatch(&mut s, 71, &[0, 0], 103)?;
        app.dispatch(&mut s, 72, &[1, 2, 1], 104)?;
        assert_eq!(s.town_region(), Some((60, 2)));
        assert!(app.db.solo_run(character, DUNGEON)?.is_none());
        assert_eq!(progress()?, ready_progress);
        assert_eq!(app.db.assets(character)?, ready_assets);
        return Ok(());
    }
    assert!(!loaded.contains(&wire::n(31, [0])));
    if checkpoint == GoalCheckpoint::OldUnsettled {
        premature.cleared = None;
        premature.experience.clear_potion_bp = None;
        assert_eq!(s.solo.as_ref(), Some(&premature));
        assert_eq!(app.db.solo_run(character, DUNGEON)?.as_ref(), Some(&premature));
        assert!(app.dispatch(&mut s, 46, &[], 103).is_err());
        assert_eq!(app.db.solo_run(character, DUNGEON)?.as_ref(), Some(&premature));
    }
    let returned = move_to(&mut s, 3).context("重选后的左邻格回访")?;
    let rebuilt = returned.iter().find(|packet| packet.kind == 0 && packet.id == 29).context("缺少重建原图")?;
    assert!(rebuilt.body.len() > 37);
    assert_eq!((rebuilt.body[2], wire::u32at(&rebuilt.body, 32)?, rebuilt.body[36]), (0, 292106194, 10));
    app.dispatch(&mut s, 37, &[], 102)?;
    let run = s.solo.as_ref().unwrap();
    assert_eq!(run.current_map(), 292106194);
    assert_eq!(run.keys(), first.keys());
    assert!(run.keys().iter().enumerate().all(|(i, &key)| run.defeated_actor(key) == (i != 6)));
    let returned_run = run.clone();
    assert!(app.dispatch(&mut s, 39, &goal_report, 102).is_err());
    assert_eq!(s.solo.as_ref(), Some(&returned_run));
    assert_eq!(progress()?, ready_progress);
    let packets = app.dispatch(&mut s, 39, &hunt_report, 102).context("回访首领真实死亡")?;
    assert!(packets.contains(&wire::n(31, [0])));
    assert!(packets.contains(&wire::solo::monster_drops(character, boss_key, &[], &app.resources.items)?));
    assert_eq!(progress()?, ready_progress);
    let run = s.solo.as_ref().unwrap();
    assert!(run.cleared.is_some() && run.defeated_actor(boss_key));
    assert_eq!(app.db.solo_run(character, DUNGEON)?.as_ref(), Some(run));
    let cleared = run.clone();
    let assets = app.db.assets(character)?;
    let repeated = app.dispatch(&mut s, 39, &hunt_report, 102)?;
    assert!(!repeated.iter().any(|p| p.kind == 0 && p.id == 31));
    assert_eq!(s.solo.as_ref(), Some(&cleared));
    assert_eq!(progress()?, ready_progress);
    assert_eq!(app.db.assets(character)?, assets);
    app.dispatch(&mut s, 46, &[], 103)?;
    assert!(s.at_solo_result());
    assert!(s.solo.as_ref().unwrap().settled_in_last_room(d));
    let claim = [255, 255, 1, 0, 255, 255];
    let before_claim = app.db.assets(character)?;
    let before_progress = progress()?;
    let role = app.db.get(character)?;
    let rewards = quest.progress.items.iter().chain(quest.rewards_for_character(role.job, role.grow))
        .collect::<Vec<_>>();
    assert_eq!(rewards.len(), 2);
    assert!(rewards.iter().all(|reward| reward.quantity == 1));
    assert!(before_claim.items.iter().filter(|item| item.position.container == Container::Bag
        && item.position.slot < game::inventory::BAG_EQUIPMENT_PAGE).count()
        <= usize::from(game::inventory::BAG_EQUIPMENT_PAGE) - rewards.len());
    assert!(command(&app, &mut s, 34, QUEST, &claim).is_err());
    assert_eq!(app.db.assets(character)?, before_claim);
    assert_eq!(progress()?, before_progress);
    assert_eq!(json!(app.db.get(character)?), json!(role));
    app.dispatch(&mut s, 72, &[1, 2, 1], 104)?;
    assert_eq!(s.town_region(), Some((60, 2)));
    command(&app, &mut s, 34, QUEST, &claim)?;
    assert!(progress()?.claimed);
    let claimed = app.db.assets(character)?;
    for reward in rewards {
        let quantity = |assets| wire::inventory::visible_bag_quantity(assets, &app.resources.items, reward.template);
        assert_eq!(quantity(&claimed), quantity(&before_claim) + 1);
    }
    command(&app, &mut s, 34, QUEST, &claim)?;
    assert_eq!(app.db.assets(character)?, claimed);
    command(&app, &mut s, 31, 6210, &[])?;
    assert!(app.db.progress(character, quest_progress_id(6210))?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，本版 Q3292 末房奖励联动"]
fn v50_story_3292_rewarded_retirements_collect_once_and_rollback() -> Result<()> {
    use game::inventory::{Assets, BAG_QUEST_SLOTS};
    const FILLER: u32 = 900000001;
    const QUEST: u16 = 3292;
    const DUNGEON: u32 = 46;
    let (mut app, mut s) = story_start_from(QUEST, 51, 1, None)?;
    app.resources.items.append_debug_items(br#"[{
        "template":900000001,"name":"Test task filler","max_stack":1,
        "client_material":900000001,"bag_page":"quest"
    }]"#)?;
    let hero = s.selected.unwrap();
    let catalog = &app.resources.items;
    let (history, active) = app.entry_quest_states(hero)?;
    assert!(history.contains(&3289) && active.contains(&u32::from(QUEST)));
    let held = |assets: &Assets| -> [u32; 6] {
        std::array::from_fn(|index| {
            game::quests::collection_held(assets, catalog.get(10165048 + index as u32).unwrap())
        })
    };
    assert_eq!(held(&app.db.assets(hero)?), [0; 6]);
    let (d, _, _) = enter_battle(&app, &mut s, QUEST, DUNGEON)?;
    assert_eq!(d.rooms.len(), 7);
    reach_room(&app, &mut s, d, 6)?;
    assert_eq!(held(&app.db.assets(hero)?), [0, 0, 1, 1, 1, 1]);
    let before = s.solo.as_ref().unwrap().clone();
    let room = &d.rooms[before.room];
    assert_eq!(before.current_map(), 92046);
    assert_eq!(room.monsters.iter().map(|actor| (
        actor.ordinal, actor.template, actor.boss, actor.nonblocking, actor.cinematic_retirement,
    )).collect::<Vec<_>>(), [
        (0, 109015047, false, false, false),
        (1, 109015214, true, false, false),
        (2, 109015211, false, false, false),
        (3, 109015048, false, false, false),
        (4, 63821, true, true, true),
        (5, 109015679, true, true, true),
    ]);
    assert_eq!(room.boss_retirements, [0, 2, 3]);
    assert_eq!(room.boss_collection_retirements, [0, 2, 3]);
    let boss = before.keys()[1];
    let followers = [before.keys()[0], before.keys()[2], before.keys()[3]];
    assert!(followers.iter().all(|&key| !before.defeated_actor(key)));

    // 无奖励报告，或资源未登记奖励标志的普通联动，都不能产生收集来源。
    let mut no_reward = before.clone();
    assert!(no_reward.kill(d, boss, 102, false, false)?.unwrap().collection_retirements.is_empty());
    let mut unmarked = (*d).clone();
    std::sync::Arc::make_mut(&mut unmarked.rooms[before.room]).boss_collection_retirements.clear();
    let mut no_marker = before.clone();
    assert!(no_marker.kill(&unmarked, boss, 102, true, false)?.unwrap().collection_retirements.is_empty());

    // 修复前的存档已有首领死亡，但三名随从仍活着。按新资源恢复时保留原击杀事实，
    // 不把已经完成的首领报告重新记为任务奖励。
    std::sync::Arc::make_mut(&mut unmarked.rooms[before.room]).boss_retirements.clear();
    let mut legacy = before.clone();
    let defeated = legacy.kill(&unmarked, boss, 102, true, false)?.unwrap();
    assert!(defeated.retired_keys.is_empty() && defeated.collection_retirements.is_empty());
    assert!(legacy.cleared.is_none());
    let mut legacy: Run = serde_json::from_slice(&serde_json::to_vec(&legacy)?)?;
    legacy.resume(d, 103)?;
    assert!(legacy.confirm_loaded());
    assert!(legacy.defeated_actor(boss));
    assert!(followers.iter().all(|&key| !legacy.defeated_actor(key)));
    assert!(legacy.kill(d, boss, 103, true, false)?.is_none());
    for key in followers {
        let defeated = legacy.kill(d, key, 103, true, false)?.unwrap();
        assert!(defeated.collection_retirements.is_empty());
    }
    assert!(legacy.cleared.is_some());

    // 仅留一个任务格，使联动的首件可临时入包、第二件失败，必须整体回滚。
    let packed = app.db.edit_assets(hero, app.db.asset_revision(hero)?, |assets, _| {
        let used = assets.items.iter().filter(|item| item.position.container == Container::Bag
            && BAG_QUEST_SLOTS.contains(&item.position.slot)).count();
        assets.grant(catalog.get(FILLER)?, u32::try_from(BAG_QUEST_SLOTS.len() - used - 1)?,
            serde_json::Value::Null)
    })?;
    let progress = app.db.progress(hero, quest_progress_id(QUEST))?;
    let mut stale = s.clone();
    let failure = defeat_actor(&app, &mut s, boss, &room.monsters[1]).unwrap_err();
    assert_eq!(failure.root_cause().to_string(), "背包空间不足");
    assert_eq!(app.db.assets(hero)?, packed);
    assert_eq!(app.db.progress(hero, quest_progress_id(QUEST))?, progress);
    assert_eq!(s.solo.as_ref(), Some(&before));
    assert_eq!(app.db.solo_run(hero, DUNGEON)?.as_ref(), Some(&before));
    let freed = app.db.edit_assets(hero, packed.revision, |assets, _| {
        let index = assets.items.iter().position(|item| item.template == FILLER).unwrap();
        assets.take(index, 1)
    })?;
    let reply = defeat_actor(&app, &mut s, boss, &room.monsters[1])?;
    assert_eq!(reply[0], wire::a(39, [1]));
    let retired: Vec<_> = reply.iter().filter(|p| p.id == 38).map(|p| wire::u16at(&p.body, 0)).collect::<Result<_>>()?;
    assert_eq!(retired, [boss, followers[0], followers[1], followers[2]]);
    assert!(reply.contains(&wire::n(31, [0])));
    let acquired = reply.iter().find(|p| p.id == 14 && p.body.first() == Some(&0)).unwrap();
    assert_eq!(wire::u16at(&acquired.body, 1)?, 2);
    let mut templates = acquired.body[3..].chunks_exact(203)
        .map(|row| wire::u32at(row, 2)).collect::<Result<Vec<_>>>()?;
    templates.sort_unstable();
    assert_eq!(templates, [10165048, 10165049]);
    let snapshots = app.quest_snapshots(hero)?;
    let active = snapshots.iter().find(|p| p.id == 291).context("缺少实际收集进度")?;
    assert!(reply.contains(active));
    let completed = app.db.assets(hero)?;
    assert_eq!(held(&completed), [1; 6]);
    assert_eq!(completed.revision, freed.revision + 1);
    let cleared = s.solo.as_ref().unwrap().clone();
    assert!(cleared.cleared.is_some() && followers.iter().all(|&key| cleared.defeated_actor(key)));
    for ordinal in [1, 0, 2, 3] {
        defeat_actor(&app, &mut s, before.keys()[ordinal], &room.monsters[ordinal])?;
        assert_eq!(app.db.assets(hero)?, completed);
        assert_eq!(app.db.solo_run(hero, DUNGEON)?.as_ref(), Some(&cleared));
    }
    app.dispatch(&mut s, 46, &[], 103)?;
    for ordinal in [4, 5] {
        defeat_actor(&app, &mut s, before.keys()[ordinal], &room.monsters[ordinal])?;
        assert_eq!(held(&app.db.assets(hero)?), [1; 6]);
    }
    let settled = s.solo.as_ref().unwrap().clone();
    let settled_assets = app.db.assets(hero)?;
    let settled_progress = app.db.progress(hero, quest_progress_id(QUEST))?;
    s = login(&app, 11, 1).0;
    enter_battle(&app, &mut s, QUEST, DUNGEON)?;
    assert_eq!(s.solo.as_ref().unwrap().id, settled.id);
    app.dispatch(&mut s, 37, &[], 104)?;
    assert_eq!(app.db.assets(hero)?, settled_assets);
    assert_eq!(app.db.progress(hero, quest_progress_id(QUEST))?, settled_progress);
    let resumed = s.solo.clone();
    let mut report = u32::from(boss).to_le_bytes().to_vec();
    report.extend(hero.to_le_bytes());
    let mut recent = crate::replay::RecentRequests::default();
    let repeated = recent.dispatch(&app, &mut s, 39, 70, &report, 104)?;
    assert_eq!(repeated, [wire::a(39, [1]), wire::solo::monster_drops(hero, boss, &[], catalog)?]);
    assert_eq!(app.db.assets(hero)?, settled_assets);
    assert_eq!(app.db.solo_run(hero, DUNGEON)?, resumed);

    recent.dispatch(&app, &mut s, 42, 71, &[], 105)?;
    let hero_assets = app.db.assets(hero)?;
    let other_slot = 2u16;
    let other = app.db.role_at_slot(other_slot)?.id;
    let other_assets = app.db.assets(other)?;
    let other_progress = app.db.progress(other, quest_progress_id(QUEST))?;
    let other_run = app.db.solo_run(other, DUNGEON)?;
    // 同一连接换人后，即使旧死亡报告和序号完全一致，也没有原局收益。
    recent.dispatch(&app, &mut s, 7, 72, &[], 105)?;
    recent.dispatch(&app, &mut s, 4, 73, &other_slot.to_le_bytes(), 105)?;
    recent.dispatch(&app, &mut s, 666, 74, &[], 105)?;
    assert_eq!(s.selected, Some(other));
    assert_eq!(s.scene, crate::session::Scene::Town);
    assert!(s.solo.is_none());
    assert!(recent.dispatch(&app, &mut s, 39, 70, &report, 105)?.is_empty());
    assert_eq!(app.db.assets(other)?, other_assets);
    assert_eq!(app.db.progress(other, quest_progress_id(QUEST))?, other_progress);
    assert_eq!(app.db.solo_run(other, DUNGEON)?, other_run);
    recent.dispatch(&app, &mut s, 7, 75, &[], 105)?;
    recent.dispatch(&app, &mut s, 4, 76, &1u16.to_le_bytes(), 105)?;
    recent.dispatch(&app, &mut s, 666, 77, &[], 105)?;
    assert_eq!(s.selected, Some(hero));
    assert_eq!(app.db.assets(hero)?, hero_assets);

    // 同一未交付任务再次进入，先单独打掉一个奖励随从，首领联动只补齐剩余材料。
    app.db.edit_assets(hero, app.db.asset_revision(hero)?, |assets, _| {
        for template in [10165048, 10165049] {
            let index = assets.items.iter().position(|item| item.template == template).unwrap();
            assets.take(index, 1)?;
        }
        Ok(())
    })?;
    enter_battle(&app, &mut s, QUEST, DUNGEON)?;
    reach_room(&app, &mut s, d, 6)?;
    let current = s.solo.as_ref().unwrap().clone();
    assert_ne!(current.id, before.id);
    let assets = app.db.assets(hero)?;
    assert!(defeat_actor(&app, &mut stale, boss, &room.monsters[1]).is_err());
    assert_eq!(app.db.assets(hero)?, assets);
    assert_eq!(app.db.solo_run(hero, DUNGEON)?.as_ref(), Some(&current));
    defeat_actor(&app, &mut s, current.keys()[0], &room.monsters[0])?;
    assert_eq!(held(&app.db.assets(hero)?), [1, 0, 1, 1, 1, 1]);
    let reply = defeat_actor(&app, &mut s, current.keys()[1], &room.monsters[1])?;
    assert!(reply.contains(&wire::n(31, [0])));
    assert_eq!(held(&app.db.assets(hero)?), [1; 6]);
    app.dispatch(&mut s, 46, &[], 106)?;
    command(&app, &mut s, 34, QUEST, &[255, 255, 1, 0, 255, 255])?;
    assert_eq!(held(&app.db.assets(hero)?), [0; 6]);
    assert!(app.db.progress(hero, quest_progress_id(QUEST))?.claimed);
    command(&app, &mut s, 31, 3293, &[])?;
    assert!(app.db.progress(hero, quest_progress_id(3293))?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对神界剧情 Q21232 原任务及实际 d2/d3"]
fn v50_seon_story_21232_enters_two_native_difficulties_and_preserves_the_run() -> Result<()> {
    const QUEST: u16 = 21232;
    const DUNGEON: u32 = 100003391;
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into() }),
        ..Config::default()
    })?;
    let role = app.db.role_at_slot(1)?;
    let history: Vec<_> = sweep::prior(&app.resources.quests.native_quests, QUEST, role.job, role.grow)
        .into_iter().map(u32::from).collect();
    assert!(history.contains(&21231) && history.contains(&21194));
    *app.wire.characters[1].town.iter_mut().find(|p| p.id == 342).unwrap() = quests::completed(&history)?;
    // 用旧测试角色的名望底值满足原 QST 前置；不改变任务接取或剧情名望机制。
    app.resources.catalog.fame = 23259;
    let permission = |packets: &[wire::Packet]| {
        packets.iter().filter(|packet| packet.kind == 0 && packet.id == 5)
            .flat_map(|packet| packet.body[2..].chunks_exact(5))
            .find(|row| wire::u32at(row, 0).ok() == Some(DUNGEON)).map(|row| row[4])
    };
    let travel = |s: &mut Session| {
        let mut region = [0; 13];
        region[..4].copy_from_slice(&168u32.to_le_bytes());
        region[4..8].copy_from_slice(&7u32.to_le_bytes());
        app.dispatch(s, 36, &region, 100)
    };
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&DUNGEON.to_le_bytes());
    entry[4] = 2;
    entry[16..20].copy_from_slice(&u32::from(QUEST).to_le_bytes());
    let (mut s, _) = login(&app, 11, 1);
    assert_eq!(permission(&travel(&mut s)?), None);
    assert_eq!(permission(&app.dispatch(&mut s, 15, &[0; 4], 100)?), None);
    assert!(app.dispatch(&mut s, 16, &entry, 100).is_err());
    app.dispatch(&mut s, 132, &[], 100)?;
    assert_eq!(s.town_region(), Some((168, 7)));
    let mut accept = 31u16.to_le_bytes().to_vec();
    accept.extend(QUEST.to_le_bytes());
    let accepted = app.dispatch(&mut s, 31, &accept, 100)?;
    assert!(accepted.iter().any(|packet| packet.kind == 1 && packet.id == 31 && packet.body.first() == Some(&1)));
    let progress = app.db.progress(role.id, quest_progress_id(QUEST))?;
    assert!(progress.accepted && !progress.claimed && progress.completed == 0);
    let (completed, active) = app.entry_quest_states(role.id)?;
    assert!(completed.contains(&21194) && completed.contains(&21231) && active.contains(&u32::from(QUEST)));
    // 接取事务已经刷新当前区域的 N5。同区重复 C36 不会重新发送选图许可。
    assert_eq!(permission(&accepted), Some(3));

    let check_map = |packets: &[wire::Packet], map, actors| -> Result<()> {
        let packet = packets.iter().find(|p| p.kind == 0 && p.id == 29).context("缺少剧情 N29")?;
        assert_eq!((wire::u32at(&packet.body, 32)?, packet.body[36]), (map, actors));
        assert!(packet.body[37..37 + usize::from(actors) * 22].chunks_exact(22).all(|row| row[12] == 110));
        Ok(())
    };
    for difficulty in [2, 3] {
        entry[4] = difficulty;
        let opened = app.dispatch(&mut s, 15, &[0; 4], 101)?;
        assert_eq!(permission(&opened), Some(3));
        let mut wrong = entry;
        wrong[4] = 4;
        assert!(app.dispatch(&mut s, 16, &wrong, 101).is_err());
        wrong = entry;
        wrong[16..20].copy_from_slice(&21231u32.to_le_bytes());
        assert!(app.dispatch(&mut s, 16, &wrong, 101).is_err());
        assert!(app.db.solo_run(role.id, DUNGEON)?.is_none());
        let entered = app.dispatch(&mut s, 16, &entry, 102)?;
        assert!(entered.contains(&wire::a(16, [1])));
        let start = entered.iter().find(|p| p.id == 28).context("缺少剧情 N28")?;
        assert_eq!((wire::u32at(&start.body, 0)?, start.body[4], start.body[7]), (DUNGEON, difficulty, 0));
        let route = app.frozen_solo_route(s.solo.as_ref().unwrap()).unwrap();
        assert_eq!(route.story_quest(), Some(u32::from(QUEST)));
        assert_eq!(s.solo.as_ref().unwrap().current_map(), 100009820);
        app.dispatch(&mut s, 37, &[], 102)?;
        for (key, actor) in targets(&app, &s) {
            defeat_actor(&app, &mut s, key, actor)?;
        }
        let mut room = [0; 118];
        check_map(&app.dispatch(&mut s, 45, &room, 102)?, 100009821, 13)?;
        app.dispatch(&mut s, 37, &[], 102)?;
        room[10] = 1;
        let mut next = app.dispatch(&mut s, 45, &room, 103)?;
        for (key, actor) in targets(&app, &s) {
            next.extend(defeat_actor(&app, &mut s, key, actor)?);
        }
        check_map(&next, 100009826, 15)?;
        let saved = app.db.solo_run(role.id, DUNGEON)?.context("缺少剧情原局")?;
        assert_eq!((saved.current_map(), saved.difficulty), (100009826, difficulty));
        assert!(saved.cleared.is_none());
        (s, _) = login(&app, 11, 1);
        travel(&mut s)?;
        app.dispatch(&mut s, 15, &[0; 4], 104)?;
        wrong = entry;
        wrong[4] = if difficulty == 2 { 3 } else { 2 };
        assert!(app.dispatch(&mut s, 16, &wrong, 104).is_err());
        assert_eq!(app.db.solo_run(role.id, DUNGEON)?.as_ref(), Some(&saved));
        check_map(&app.dispatch(&mut s, 16, &entry, 104)?, 100009826, 15)?;
        assert_eq!(s.solo.as_ref().unwrap().id, saved.id);
        app.dispatch(&mut s, 42, &[], 105)?;
        assert!(app.db.solo_run(role.id, DUNGEON)?.is_none());
        let progress = app.db.progress(role.id, quest_progress_id(QUEST))?;
        assert!(progress.accepted && !progress.claimed && progress.completed == 0);
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 Q22572 原生难度3及实际入口"]
fn v50_story_22572_publishes_and_enters_native_difficulty_three() -> Result<()> {
    const QUEST: u16 = 22572;
    const DUNGEON: u32 = 100003885;
    let (mut app, mut s) = story_start_from(QUEST, 110, 3, None).context("Q22572 未能接取")?;
    app.resources.catalog.fame = 23259;
    s.loc = Location::new(184, 1, 1, 1);
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&DUNGEON.to_le_bytes());
    entry[4] = 3;
    entry[16..20].copy_from_slice(&u32::from(QUEST).to_le_bytes());
    let opened = app.dispatch(&mut s, 15, &[0; 4], 101)?;
    let permission = opened.iter().filter(|p| p.kind == 0 && p.id == 5)
        .flat_map(|p| p.body[2..].chunks_exact(5))
        .find(|row| wire::u32at(row, 0).ok() == Some(DUNGEON)).map(|row| row[4]);
    let hero = s.selected.unwrap();
    let before = app.db.assets(hero)?;
    let result = app.dispatch(&mut s, 16, &entry, 101);
    if result.is_err() {
        assert!(s.solo.is_none() && app.db.solo_run(hero, DUNGEON)?.is_none());
        assert_eq!(app.db.assets(hero)?, before);
    }
    assert_eq!(permission, Some(3), "Q22572 选图档位不符，实际 C16 是否成功：{}", result.is_ok());
    let packets = result.context("Q22572 已声明难度3但不能进入原生剧情")?;
    assert!(packets.contains(&wire::a(16, [1])));
    let start = packets.iter().find(|p| p.kind == 0 && p.id == 28).context("缺少剧情副本信息")?;
    assert_eq!((wire::u32at(&start.body, 0)?, start.body[4]), (DUNGEON, 3));
    let run = s.solo.as_ref().unwrap();
    assert_eq!((run.difficulty, run.current_map()), (3, 100011611));
    let route = app.frozen_solo_route(run).context("缺少实际难度3路线")?;
    assert_eq!(route.story_quest(), Some(u32::from(QUEST)));
    app.dispatch(&mut s, 42, &[], 102)?;
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，原难度0独立复现 Q22572 中途房同格往返及右门"]
fn v50_story_22572_original_room_requires_both_layer_transitions() -> Result<()> {
    const QUEST: u16 = 22572;
    const DUNGEON: u32 = 100003885;
    const MAP: u32 = 100011616;
    let (app, mut s) = story_start_from(QUEST, 110, 3, None).context("Q22572 未能接取")?;
    let (d, entry, _) = enter_battle(&app, &mut s, QUEST, DUNGEON).context("Q22572 原难度0路线未装配")?;
    assert_eq!(entry[4], 0, "不以缺失的新难度阻塞原有房间的独立验证");
    let room_index = d.rooms.iter().position(|room| room.map == MAP).context("原生路线缺少中途回访房")?;
    let room = &d.rooms[room_index];
    assert_eq!(room.cell, [3, 0]);
    assert_eq!(room.monsters.iter().map(|m| m.template).collect::<Vec<_>>(),
        [109016719, 109016290, 109016531, 109016503, 109016535]);
    reach_room(&app, &mut s, d, room_index)?;
    let hero = s.selected.unwrap();
    let run = s.solo.as_ref().unwrap();
    let keys = run.keys().to_vec();
    assert_eq!((run.current_map(), keys.len()), (MAP, 5));
    let mut door = [0; 118];
    door[..2].copy_from_slice(&[4, 0]);
    let mut layer = [0; 118];
    layer[..2].copy_from_slice(&[3, 0]);
    layer[10] = 1;
    let state = || -> Result<_> {
        let role = app.db.get(hero)?;
        Ok((app.db.assets(hero)?, role.level, role.experience, app.db.progress(hero, quest_progress_id(QUEST))?))
    };
    let before = s.solo.clone();
    let before_reward = state()?;
    assert!(app.dispatch(&mut s, 45, &door, 102).is_err());
    assert_eq!(s.solo, before);
    assert_eq!(app.db.solo_run(hero, DUNGEON)?, before);
    assert_eq!(state()?, before_reward);

    // 使用既有兼容死亡报告确认真实首领，不构造额外伤害明细或地面物。
    let death = |key| [u32::from(key).to_le_bytes().as_slice(), hero.to_le_bytes().as_slice()].concat();
    let boss = app.dispatch(&mut s, 39, &death(keys[1]), 102)?;
    assert!(boss.contains(&wire::a(39, [1])));
    assert!(s.solo.as_ref().unwrap().defeated_actor(keys[1]));
    let after_boss = state()?;
    for index in [4, 2, 3] {
        let mut report = [0; 74];
        report[..4].copy_from_slice(&u32::from(keys[index]).to_le_bytes());
        report[4..6].fill(255);
        report[68] = 7;
        assert_eq!(app.dispatch(&mut s, 39, &report, 102)?, [wire::a(39, [1]),
            wire::solo::monster_drops(hero, keys[index], &[], &app.resources.items)?]);
        assert_eq!(state()?, after_boss);
    }
    let before_layer = s.solo.clone();
    assert!(app.dispatch(&mut s, 45, &door, 102).is_err(), "首领倒下后仍须经过绑定的演出子图");
    assert_eq!(s.solo, before_layer);
    let entered = app.dispatch(&mut s, 45, &layer, 102)?;
    let child = entered.iter().find(|p| p.kind == 0 && p.id == 29).context("缺少第一次切层的子图")?;
    assert_eq!((child.body[2], wire::u32at(&child.body, 32)?, child.body[36]), (1, 100012321, 1));
    assert!(s.solo.as_ref().unwrap().keys().iter().all(|key| !keys.contains(key)));
    app.dispatch(&mut s, 37, &[], 102)?;
    let child_state = s.solo.clone();
    assert!(app.dispatch(&mut s, 39, &death(keys[0]), 102).is_err(), "在子图不能确认原图的迟到目标");
    assert_eq!(s.solo, child_state);
    assert_eq!(app.db.solo_run(hero, DUNGEON)?, child_state);
    assert!(app.dispatch(&mut s, 45, &door, 102).is_err(), "演出子图不能替代原图的相邻门");
    assert_eq!(state()?, after_boss);

    // 子图本身在自然流程中没有独立死亡成功，直接完成第二次同格回访。
    let reply = app.dispatch(&mut s, 45, &layer, 102)?;
    let [ack, origin] = reply.as_slice() else { anyhow::bail!("第二次同格切层未恢复原图") };
    assert_eq!(ack, &wire::a(45, [1]));
    assert_eq!((origin.id, origin.body[2], origin.body.len()), (29, 2, 34));
    app.dispatch(&mut s, 37, &[], 102)?;
    let run = s.solo.as_ref().unwrap();
    assert_eq!((run.current_map(), run.keys()), (MAP, keys.as_slice()));
    assert!(run.defeated_actor(keys[1]));
    assert_eq!(app.db.solo_run(hero, DUNGEON)?.as_ref(), Some(run));
    assert_eq!(state()?, after_boss);
    let moved = app.dispatch(&mut s, 45, &door, 102)?;
    assert_eq!(moved[0], wire::a(45, [1]));
    let map = moved.iter().find(|p| p.kind == 0 && p.id == 29).context("原图右门缺少目标图")?;
    assert_eq!(wire::u32at(&map.body, 32)?, 100011623);
    assert_eq!(state()?, after_boss);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 6305 末房两次击杀间的同格切层"]
fn v50_story_6305_waits_for_both_targets_before_switching() -> Result<()> {
    let (app, mut s) = story_start(6305, 90)?;
    reach_final_room(&app, &mut s, 6305, 9610, 0)?;
    let character = s.selected.unwrap();
    let progress = || app.db.progress(character, quest_progress_id(6305));
    let run = s.solo.as_ref().unwrap();
    assert_eq!(run.current_map(), 655507);
    let route = app.frozen_solo_route(run).unwrap();
    assert_eq!(route.rooms[run.room].cell, [2, 0]);
    assert!(route.destination(run.room, [1, 0]).is_some());
    let mut actors = targets(&app, &s);
    actors.sort_by_key(|(_, m)| !m.boss);
    let [(boss, first), (other, second)] = actors[..] else {
        anyhow::bail!("655507 应有两个必需目标");
    };
    assert!(first.boss && !second.boss);
    defeat_actor(&app, &mut s, boss, first)?;
    // 主动构造合法的同格请求，并与向左走门的普通请求分开验证。
    let mut layer = [0; 11];
    layer[0] = 2;
    layer[10] = 1;
    assert_eq!(app.dispatch(&mut s, 45, &layer, 102)?, [wire::a(45, [1])]);
    let before = s.solo.clone();
    let mut left = [0; 11];
    left[0] = 1;
    assert!(app.dispatch(&mut s, 45, &left, 102).is_err());
    assert_eq!(s.solo, before);
    assert_eq!(app.db.solo_run(character, 9610)?, before);
    let reply = defeat_actor(&app, &mut s, other, second)?;
    let maps: Vec<_> = reply.iter().filter(|p| p.id == 29).collect();
    assert_eq!(maps.len(), 1);
    assert_eq!(wire::u32at(&maps[0].body, 32)?, 655508);
    assert_eq!(progress()?.completed, 0);
    assert_eq!(app.db.solo_run(character, 9610)?, s.solo);
    app.dispatch(&mut s, 37, &[], 102)?;
    let [(key, target)] = targets(&app, &s)[..] else {
        anyhow::bail!("655508 应有一个必需目标");
    };
    assert!(command(&app, &mut s, 33, 6305, &[0; 5]).is_err());
    defeat_actor(&app, &mut s, key, target)?;
    assert_eq!(progress()?.completed, 1);
    command(&app, &mut s, 33, 6305, &[0; 5])
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12165 首访拒绝后回访通关和交付"]
fn v50_story_12165_returns_to_the_boss_and_claims_once() -> Result<()> {
    let (app, mut s) = story_start(12165, 97)?;
    reach_final_room(&app, &mut s, 12165, 100000006, 3)?;
    let character = s.selected.unwrap();
    let progress = || app.db.progress(character, quest_progress_id(12165));
    let state = || -> Result<_> {
        Ok((app.db.assets(character)?, json!(app.db.get(character)?)))
    };
    let [(key, boss)] = targets(&app, &s)[..] else {
        anyhow::bail!("12165 缺少唯一回访目标");
    };
    // 以本次分配的对象键提前上报，首访不能记击杀或达标。
    let original = s.solo.clone();
    let before = state()?;
    assert!(defeat_actor(&app, &mut s, key, boss).is_err());
    assert!(command(&app, &mut s, 33, 12165, &[0; 5]).is_err());
    assert_eq!(s.solo, original);
    assert_eq!(app.db.solo_run(character, 100000006)?, original);
    assert_eq!(progress()?.completed, 0);
    assert_eq!(state()?, before);

    let layer = [2, 2, 0, 0, 0, 0, 0, 0, 0, 0, 1];
    for map in [100000295, 292106929] {
        let reply = app.dispatch(&mut s, 45, &layer, 102)?;
        assert!(reply.iter().any(|p| p.kind == 0 && p.id == 29));
        app.dispatch(&mut s, 37, &[], 102)?;
        assert_eq!(s.solo.as_ref().unwrap().current_map(), map);
    }
    defeat_actor(&app, &mut s, key, boss)?;
    assert_eq!(progress()?.completed, 1);
    app.dispatch(&mut s, 46, &[], 103)?;
    assert!(s.at_solo_result());
    assert_eq!(app.db.solo_run(character, 100000006)?, s.solo);
    command(&app, &mut s, 33, 12165, &[0; 5])?;
    let claim = [255, 255, 1, 0, 255, 255];
    command(&app, &mut s, 34, 12165, &claim)?;
    assert!(progress()?.claimed);
    let paid = state()?;
    command(&app, &mut s, 34, 12165, &claim)?;
    assert_eq!(state()?, paid);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 13551 末房敌对 APC 的独立击杀条件"]
fn v50_story_13551_requires_the_hostile_apc_after_four_monsters() -> Result<()> {
    let (app, mut s) = story_start(13551, 90)?;
    reach_final_room(&app, &mut s, 13551, 5107, 0)?;
    let character = s.selected.unwrap();
    let progress = || app.db.progress(character, quest_progress_id(13551));
    assert_eq!(s.solo.as_ref().unwrap().current_map(), 35916);
    let (apcs, ordinary): (Vec<_>, Vec<_>) = targets(&app, &s)
        .into_iter()
        .partition(|(_, m)| m.ai_character);
    assert_eq!(ordinary.len(), 4);
    let [(key, apc)] = apcs[..] else {
        anyhow::bail!("35916 应有一个必需 APC");
    };
    assert_eq!(apc.template, 25003);
    assert!(!apc.cinematic_retirement);
    for (key, actor) in ordinary {
        defeat_actor(&app, &mut s, key, actor)?;
    }
    assert!(s.solo.as_ref().unwrap().cleared.is_none());
    assert_eq!(progress()?.completed, 0);
    assert!(command(&app, &mut s, 33, 13551, &[0; 5]).is_err());
    assert_eq!(app.db.solo_run(character, 5107)?, s.solo);
    defeat_actor(&app, &mut s, key, apc)?;
    assert!(s.solo.as_ref().unwrap().cleared.is_some());
    assert_eq!(progress()?.completed, 1);
    command(&app, &mut s, 33, 13551, &[0; 5])
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 13560 接续迷宫和 13561 末房空层"]
fn v50_story_13561_switches_an_empty_layer_but_requires_the_last_target() -> Result<()> {
    let (app, mut s) = story_start(13560, 91)?;
    let character = s.selected.unwrap();
    let claim = [255, 255, 1, 0, 255, 255];
    battle(&app, &mut s, 13560, 291100335)?;
    let run = s.solo.as_ref().unwrap();
    assert_eq!((run.maze(), run.current_map()), (Some(0), 292105282));
    command(&app, &mut s, 34, 13560, &claim)?;
    command(&app, &mut s, 31, 13561, &[])?;
    app.dispatch(&mut s, 42, &[], 104)?;

    reach_final_room(&app, &mut s, 13561, 291100335, 1)?;
    assert_eq!(s.solo.as_ref().unwrap().current_map(), 100006215);
    assert!(targets(&app, &s).is_empty());
    let mut layer = [0; 11];
    layer[10] = 1;
    let reply = app.dispatch(&mut s, 45, &layer, 105)?;
    assert_eq!(reply[0], wire::a(45, [1]));
    assert_eq!(reply[1].id, 29);
    assert_eq!(wire::u32at(&reply[1].body, 32)?, 100006216);
    app.dispatch(&mut s, 37, &[], 105)?;
    let [(key, target)] = targets(&app, &s)[..] else {
        anyhow::bail!("100006216 应有一个必需目标");
    };
    assert!(command(&app, &mut s, 34, 13561, &claim).is_err());
    let progress = || app.db.progress(character, quest_progress_id(13561));
    assert_eq!(progress()?.completed, 0);
    defeat_actor(&app, &mut s, key, target)?;
    app.dispatch(&mut s, 46, &[], 106)?;
    command(&app, &mut s, 33, 13561, &[0; 5])?;
    command(&app, &mut s, 34, 13561, &claim)?;
    assert!(progress()?.claimed);
    Ok(())
}

fn quest_client(session: Session) -> crate::ClientSession {
    let mut client = crate::ClientSession::new(session.channel, session.port);
    client.session = session;
    client
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12945 清图后回赛丽亚房间领取三件装备"]
fn v50_town_12945_claims_equipment_after_reselection() -> Result<()> {
    use wire::inventory;
    let (app, mut s) = story_start(12945, 105)?;
    let hero = s.selected.unwrap();
    s.refresh_role(app.db.change(hero, |role| {
        role.stage = 3;
        Ok(role.clone())
    })?);
    let catalog = &app.resources.quests.native_quests;
    let q = catalog.get(12945).unwrap();
    for id in [3168, 13351] {
        let other = catalog.get(id).unwrap();
        assert!(!other.fixed_story_accessories && !other.fixed_story_special_equipment);
        assert!(catalog.gold(other, other.level.0).unwrap() > 0);
    }
    let matching: Vec<_> = catalog.definitions()
        .filter_map(|(&id, q)| q.fixed_story_accessories.then_some(id)).collect();
    assert_eq!(matching, [12945]);
    assert!(!q.fixed_story_special_equipment);
    assert_eq!(catalog.gold(q, 105), Some(0));
    let [lo, hi] = 12945u16.to_le_bytes();
    let claim = [34, 0, lo, hi, 255, 255, 1, 0, 255, 255];
    s.loc = Location::new(38, 1, 1, 1);
    let premature = quest_client(s.clone()).dispatch(&app, 34, 1, &claim, 100).unwrap_err();
    assert!(!premature.is::<game::inventory::BagFull>());
    battle(&app, &mut s, 12945, 100002766)?;
    let run = s.solo.as_ref().unwrap();
    assert!(run.settled && run.current_map() == 100004675);
    app.dispatch(&mut s, 42, &[], 105)?;
    let (mut s, _) = login(&app, 11, 1);
    assert!(s.selected == Some(hero) && s.solo.is_none());
    let ready = app.db.progress(hero, q.progress.id)?;
    assert!(ready.accepted && !ready.claimed && ready.completed == q.progress.target);
    let role = app.db.get(hero)?;
    assert_eq!((role.job, role.grow, role.stage, role.level), (16, 1, 3, 105));
    let occupied = |assets: &game::inventory::Assets| assets.items.iter().filter(|item|
        item.position.container == Container::Bag && item.position.slot < game::inventory::BAG_EQUIPMENT_PAGE
    ).count();
    let initial = app.db.assets(hero)?;
    let filler = app.resources.items.get(100301567)?;
    assert!(occupied(&initial) < 54);
    let packed = app.db.edit_assets(hero, initial.revision, |assets, _| {
        assets.grant(filler, (54 - occupied(&initial)).try_into()?, serde_json::Value::Null)
    })?;
    s.loc = Location::new(38, 1, 1, 1);
    let err = app.dispatch(&mut s, 34, &claim, 106).unwrap_err();
    assert_eq!(err.root_cause().to_string(), "背包空间不足");
    assert!(err.is::<game::inventory::BagFull>());
    assert_eq!(occupied(&packed), 54);
    let mut client = quest_client(s.clone());
    let (reply, facts) = crate::diagnostics::observe(|| client.dispatch(&app, 34, 1, &claim, 106));
    assert_eq!(reply?, [wire::a(34, [0, 4, 0])]);
    assert_eq!((facts.commits, facts.rollbacks, facts.transaction_failures), (0, 1, 0));
    assert_eq!(facts.reason, Some("quest_equipment_bag_full"));
    assert_eq!(json!(app.db.get(hero)?), json!(role));
    assert_eq!(app.db.assets(hero)?, packed);
    assert_eq!(app.db.progress(hero, q.progress.id)?, ready);
    // 直接移除三个占位实例，保留空位之间的旧装备。
    let slots = [21, 22, 24];
    let before = app.db.edit_assets(hero, packed.revision, |assets, _| {
        for slot in slots {
            let index = assets.items.iter().position(|item| item.identity().1 >= initial.next_item_id
                && inventory::client_bag_slot(item) == Some(slot)).context("缺少占位装备")?;
            assets.take(index, 1)?;
        }
        Ok(())
    })?;
    assert_eq!(occupied(&before), 51);
    let mut other = s.clone();
    other.loc.area = 0;
    assert!(app.dispatch(&mut other, 34, &claim, 107).is_err());
    other = s.clone();
    other.channel = 91;
    assert!(app.dispatch(&mut other, 34, &claim, 107).is_err());
    assert_eq!(app.db.assets(hero)?, before);
    assert_eq!(app.db.progress(hero, q.progress.id)?, ready);
    let reply = client.dispatch(&app, 34, 1, &claim, 107)?;
    let paid = app.db.assets(hero)?;
    assert_eq!(occupied(&paid), 54);
    assert_eq!(paid.next_item_id - before.next_item_id, 3);
    assert_eq!(paid.gold, before.gold);
    assert!(before.items.iter().all(|old| paid.items.contains(old)));
    assert_eq!(reply[0], quests::ordinary_claim(12945, 13920444));
    for (i, template) in [100301567, 100313277, 100323161].into_iter().enumerate() {
        let item = paid.items.iter().find(|item| item.identity() == (hero, before.next_item_id + i as i64))
            .context("缺少新增装备")?;
        assert_eq!((item.template, item.quantity, inventory::client_bag_slot(item)), (template, 1, Some(slots[i])));
        assert_eq!(reply[i + 1], inventory::bag_slot_update(slots[i], item.position, &paid, &app.resources.items)?);
    }
    assert_eq!(reply[4].id, 37);
    assert!(!reply.iter().any(|p| p.id == 13));
    assert_eq!(reply.iter().filter(|p| p.id == 14).count(), 3);
    assert!(app.db.progress(hero, q.progress.id)?.claimed);
    assert!(!app.db.progress(hero, quest_progress_id(13111))?.accepted);
    let grown = app.db.get(hero)?;
    let xp = |r: &game::Role| r.cumulative_experience(&app.resources.catalog);
    assert_eq!(xp(&grown)? - xp(&role)?, 13920444);
    let repeat = client.dispatch(&app, 34, 1, &claim, 108)?;
    assert!(!repeat.iter().any(|p| matches!(p.id, 14 | 37)));
    let replay = client.dispatch(&app, 34, 2, &claim, 109)?;
    assert_eq!(replay[0], quests::ordinary_claim(12945, 0));
    assert_eq!(replay[1].id, 13);
    assert!(!replay.iter().any(|p| matches!(p.id, 14 | 37)));
    assert_eq!(app.db.assets(hero)?, paid);
    assert_eq!(json!(app.db.get(hero)?), json!(grown));
    command(&app, &mut client.session, 31, 13111, &[])?;
    assert!(app.db.progress(hero, quest_progress_id(13111))?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要原生任务资源，核对 13130 满包拒绝、两次出售和三件特殊装备入账"]
fn v50_town_13130_credits_only_new_equipment_after_two_sales() -> Result<()> {
    use game::inventory::{Assets, BAG_EQUIPMENT_PAGE};
    use wire::inventory;
    let (app, mut s) = story_start(13130, 106)?;
    let hero = s.selected.unwrap();
    s.refresh_role(app.db.change(hero, |role| {
        role.stage = 3;
        Ok(role.clone())
    })?);
    let [lo, hi] = 13130u16.to_le_bytes();
    let claim = [34, 0, lo, hi, 255, 255, 1, 0, 255, 255];
    let premature = quest_client(s.clone()).dispatch(&app, 34, 1, &claim, 100).unwrap_err();
    assert!(!premature.is::<game::inventory::BagFull>());
    battle(&app, &mut s, 13130, 100002783)?;
    let catalog = &app.resources.quests.native_quests;
    let q = catalog.get(13130).unwrap();
    let matching: Vec<_> = catalog.definitions()
        .filter_map(|(&id, q)| q.fixed_story_special_equipment.then_some(id)).collect();
    assert_eq!(matching, [13130]);
    assert!(q.fixed_story_special_equipment && !q.fixed_story_accessories);
    let ready = app.db.progress(hero, q.progress.id)?;
    assert!(ready.accepted && !ready.claimed && ready.completed == q.progress.target);
    let role = app.db.get(hero)?;
    let occupied = |a: &Assets| a.items.iter().filter(|item|
        item.position.container == Container::Bag && item.position.slot < BAG_EQUIPMENT_PAGE
    ).count();
    let initial = app.db.assets(hero)?;
    let gear = app.resources.items.get(100301567)?;
    // 结算时仅剩两格，第三件放不下时前两件也不能入账。
    let packed = app.db.edit_assets(hero, initial.revision, |a, _| {
        a.grant(gear, (54 - occupied(&initial)).try_into()?, serde_json::Value::Null)
    })?;
    let mut client = quest_client(s);
    assert_eq!(client.dispatch(&app, 34, 2, &claim, 104)?, [wire::a(34, [0, 4, 0])]);
    assert_eq!(app.db.assets(hero)?, packed);
    assert_eq!(app.db.progress(hero, q.progress.id)?, ready);
    assert_eq!(json!(app.db.get(hero)?), json!(role));
    app.dispatch(&mut client.session, 42, &[], 104)?;
    let (mut s, _) = login(&app, 11, 1);
    let room = app.resources.catalog.starting_town.context("缺少赛丽亚房间")?;
    s.loc = Location::new(room.town, room.area, room.x, room.y);
    let full = app.db.edit_assets(hero, packed.revision, |a, _| {
        a.grant(gear, 2, serde_json::Value::Null)
    })?;
    assert_eq!(occupied(&full), 56);
    let err = town_quest_claim(&app, &mut s, 13130).unwrap_err();
    assert_eq!(err.root_cause().to_string(), "背包空间不足");
    let mut client = quest_client(s);
    let (reply, facts) = crate::diagnostics::observe(|| client.dispatch(&app, 34, 3, &claim, 105));
    assert_eq!(reply?, [wire::a(34, [0, 4, 0])]);
    assert_eq!((facts.commits, facts.rollbacks, facts.transaction_failures), (0, 1, 0));
    assert_eq!(facts.reason, Some("quest_equipment_bag_full"));
    assert_eq!(app.db.assets(hero)?, full);
    assert_eq!(app.db.progress(hero, q.progress.id)?, ready);

    // 两笔卖单保留第 13 格，交付时必须按真实空格刷新。
    let mut goods: Vec<_> = full.items.iter().filter(|item|
        item.identity().1 >= initial.next_item_id
            && inventory::client_bag_slot(item).is_some_and(|i| i >= 11 && i != 13)
    ).collect();
    goods.sort_by_key(|item| inventory::client_bag_slot(item));
    let goods = goods.get(..45).context("可出售的占位装备不足")?;
    let first = first_job::sell_gear(&app, &mut client.session, &goods[..40])?;
    assert_eq!(occupied(&first), 16);
    let before = first_job::sell_gear(&app, &mut client.session, &goods[40..])?;
    assert_eq!(occupied(&before), 11);
    assert!(before.gold > first.gold && first.gold > full.gold);
    assert_eq!(app.db.progress(hero, q.progress.id)?, ready);
    assert_eq!(json!(app.db.get(hero)?), json!(role));

    let reply = client.dispatch(&app, 34, 3, &claim, 108)?;
    let paid = app.db.assets(hero)?;
    assert_eq!(paid.gold, before.gold);
    assert_eq!(paid.next_item_id - before.next_item_id, 3);
    assert_eq!(occupied(&paid), 14);
    assert!(before.items.iter().all(|it| paid.items.contains(it)));
    assert_eq!(reply[0], quests::ordinary_claim(13130, 14288916));
    for (i, (slot, template)) in [(11, 100345692), (12, 100353832), (14, 100390744)].into_iter().enumerate() {
        let item = paid.items.iter().find(|it| it.identity() == (hero, before.next_item_id + i as i64))
            .context("没有新装备")?;
        assert_eq!((item.template, item.quantity, inventory::client_bag_slot(item)), (template, 1, Some(slot)));
        assert_eq!(reply[i + 1], inventory::bag_slot_update(slot, item.position, &paid, &app.resources.items)?);
    }
    assert_eq!(reply[4].id, 37);
    assert!(!reply.iter().any(|p| p.id == 13));
    assert_eq!(reply.iter().filter(|p| p.id == 14).count(), 3);
    let grown = app.db.get(hero)?;
    let experience = |r: &game::Role| r.cumulative_experience(&app.resources.catalog);
    assert_eq!(experience(&grown)? - experience(&role)?, 14288916);
    assert!(app.db.progress(hero, q.progress.id)?.claimed);
    let repeat = client.dispatch(&app, 34, 3, &claim, 109)?;
    assert!(!repeat.iter().any(|p| matches!(p.id, 14 | 37)));
    assert_eq!(app.db.assets(hero)?, paid);
    assert_eq!(json!(app.db.get(hero)?), json!(grown));
    command(&app, &mut client.session, 31, 13132, &[])?;
    assert!(app.db.progress(hero, quest_progress_id(13132))?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要原生任务资源，核对 13132 结算交付的消耗品、经验与后继任务"]
fn v50_settled_13132_updates_consumable_stacks_once() -> Result<()> {
    verify_settled_supplies(false)
}

#[test]
#[ignore = "需要原生任务资源，核对 13132 结算领奖跨堆时保留完整背包快照"]
fn v50_settled_13132_split_stack_keeps_inventory_snapshot() -> Result<()> {
    verify_settled_supplies(true)
}

fn verify_settled_supplies(split: bool) -> Result<()> {
    use wire::inventory;
    let (app, mut s) = story_start(13132, 106)?;
    let hero = s.selected.unwrap();
    s.refresh_role(app.db.change(hero, |role| {
        role.stage = 3;
        Ok(role.clone())
    })?);
    battle(&app, &mut s, 13132, 100002785)?;
    assert!(s.at_solo_result());
    assert_eq!(s.solo.as_ref().unwrap().current_map(), 100004817);
    for op in [69, 70] {
        let reply = app.dispatch(&mut s, op, &[], 104)?;
        assert!(reply.iter().any(|p| p.kind == 1 && p.id == op && p.body.first() == Some(&1)));
    }
    let catalog = &app.resources.quests.native_quests;
    let q = catalog.get(13132).unwrap();
    let matching: Vec<_> = catalog.definitions()
        .filter_map(|(&id, q)| q.fixed_story_supplies.then_some(id)).collect();
    assert_eq!(matching, [13132]);
    let ready = app.db.progress(hero, q.progress.id)?;
    assert!(ready.accepted && !ready.claimed && ready.completed == q.progress.target);
    let role = app.db.get(hero)?;
    // 先放声明顺序靠后的药剂；跨堆时，其他物品也须跟随完整快照刷新。
    let max = app.resources.items.get(10000049)?.max_stack;
    let count = if split { max - 1 } else { 40 };
    let supplies = [(10000049, count, if split { max } else { 50 }), (10000048, 40, 50), (10343633, 2, 3)];
    let before = app.db.edit_assets(hero, app.db.asset_revision(hero)?, |assets, _| {
        for (template, count, _) in supplies {
            assets.grant(app.resources.items.get(template)?, count, serde_json::Value::Null)?;
        }
        Ok(())
    })?;
    let [lo, hi] = 13132u16.to_le_bytes();
    let claim = [34, 0, lo, hi, 255, 255, 1, 0, 255, 255];
    let reply = app.dispatch(&mut s, 34, &claim, 105)?;
    let paid = app.db.assets(hero)?;
    let grown = app.db.get(hero)?;
    assert_eq!(reply[0], quests::ordinary_claim(13132, 14663448));
    let updates: Vec<_> = reply.iter().filter(|p| matches!(p.id, 13 | 14 | 37)).map(|p| p.id).collect();
    assert_eq!(paid.gold, before.gold);
    assert_eq!(updates, if split { vec![13, 37] } else { vec![14, 14, 14, 37] });
    assert_eq!(catalog.gold(q, role.level), Some(0));
    for id in [13133, 13134] {
        assert_eq!(catalog.gold(catalog.get(id).unwrap(), role.level), Some(12240), "任务 {id}");
    }
    assert_eq!(paid.next_item_id, before.next_item_id + i64::from(split));
    if split {
        let new = paid.items.iter().find(|it| it.identity() == (hero, before.next_item_id)).unwrap();
        assert_eq!((new.template, new.quantity), (10000049, 9));
        assert!(!before.items.iter().any(|it| it.position == new.position));
    }
    for (i, (template, _, quantity)) in supplies.into_iter().enumerate() {
        let old = before.items.iter().find(|it| it.template == template).unwrap();
        let item = paid.items.iter().find(|it| it.identity() == old.identity()).unwrap();
        assert_eq!((item.template, item.position, item.quantity), (template, old.position, quantity));
        if !split {
            let slot = inventory::client_bag_slot(item).unwrap();
            assert_eq!(reply[1 + i], inventory::bag_slot_update(slot, item.position, &paid, &app.resources.items)?);
        }
    }
    assert_eq!(reply[updates.len()], wire::character::experience(&grown, &app.resources.catalog)?);
    let xp = |r: &game::Role| r.cumulative_experience(&app.resources.catalog);
    assert_eq!(xp(&grown)? - xp(&role)?, 14663448);
    assert!(app.db.progress(hero, q.progress.id)?.claimed);
    let repeat = app.dispatch(&mut s, 34, &claim, 106)?;
    assert_eq!(repeat[0], quests::ordinary_claim(13132, 0));
    assert_eq!(repeat[1].id, 13);
    assert!(!repeat.iter().any(|p| matches!(p.id, 14 | 37)));
    assert_eq!(app.db.assets(hero)?, paid);
    assert_eq!(json!(app.db.get(hero)?), json!(grown));
    assert!(!app.db.progress(hero, quest_progress_id(13133))?.accepted);
    command(&app, &mut s, 31, 13133, &[])?;
    assert!(s.at_solo_result() && app.db.progress(hero, quest_progress_id(13133))?.accepted);
    Ok(())
}

fn town_quest_claim(app: &App, s: &mut Session, id: u16) -> Result<Vec<wire::Packet>> {
    let [lo, hi] = id.to_le_bytes();
    app.dispatch(s, 34, &[34, 0, lo, hi, 255, 255, 1, 0, 255, 255], 108)
}

fn check_town_gold(
    app: &App,
    s: &mut Session,
    id: u16,
    next: u16,
    ack: fn(u16, u32) -> wire::Packet,
) -> Result<()> {
    let hero = s.selected.unwrap();
    let before = app.db.assets(hero)?;
    let role = app.db.get(hero)?;
    assert!(town_quest_claim(app, s, id).is_err());
    assert!(command(app, s, 31, next, &[]).is_err());
    command(app, s, 33, id, &[0; 5])?;
    assert_eq!(app.db.assets(hero)?, before);
    let reply = town_quest_claim(app, s, id)?;
    let paid = app.db.assets(hero)?;
    let grown = app.db.get(hero)?;
    assert_eq!(reply[0], ack(id, 357222));
    let updates: Vec<_> = reply.iter().filter(|p| p.id == 14 || p.id == 37).collect();
    assert_eq!(updates, [
        &wire::inventory::gold_update(&paid),
        &wire::character::experience(&grown, &app.resources.catalog)?,
    ]);
    assert_eq!(paid.items, before.items);
    assert_eq!(paid.next_item_id, before.next_item_id);
    assert_eq!(paid.gold - before.gold, 11952);
    let xp = |r: &game::Role| r.cumulative_experience(&app.resources.catalog);
    assert_eq!(xp(&grown)? - xp(&role)?, 357222);
    assert!(app.db.progress(hero, quest_progress_id(id))?.claimed);
    let replay = town_quest_claim(app, s, id)?;
    assert_eq!(replay[0], ack(id, 0));
    assert_eq!(replay[1].id, 13);
    assert!(!replay.iter().any(|p| matches!(p.id, 14 | 37)));
    assert_eq!(app.db.assets(hero)?, paid);
    assert_eq!(json!(app.db.get(hero)?), json!(grown));
    assert!(!app.db.progress(hero, quest_progress_id(next))?.accepted);
    command(app, s, 31, next, &[])?;
    assert!(app.db.progress(hero, quest_progress_id(next))?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要原生任务资源，核对根特 13111 会面与 13112 区域达标后的交付"]
fn v50_gent_13111_meeting_and_13112_range_handoff() -> Result<()> {
    use wire::inventory;
    let (app, mut s) = story_start(13111, 105)?;
    let hero = s.selected.unwrap();
    let before = app.db.edit_assets(hero, app.db.asset_revision(hero)?, |assets, _| {
        for (template, amount) in [(10000048, 30), (10000049, 30), (10343633, 1)] {
            assets.grant(app.resources.items.get(template)?, amount, serde_json::Value::Null)?;
        }
        Ok(())
    })?;
    s.loc = Location::new(6, 2, 562, 295);
    assert!(town_quest_claim(&app, &mut s, 13111).is_err());
    command(&app, &mut s, 33, 13111, &[0; 5])?;
    let reply = town_quest_claim(&app, &mut s, 13111)?;
    let supplies = app.db.assets(hero)?;
    assert_eq!(reply[0], quests::ordinary_claim(13111, 357222));
    assert_eq!(before.gold, supplies.gold);
    assert_eq!(before.next_item_id, supplies.next_item_id);
    for (i, (template, quantity)) in [(10000048, 40), (10000049, 40), (10343633, 2)].into_iter().enumerate() {
        let old = before.items.iter().find(|it| it.template == template).unwrap();
        let item = supplies.items.iter().find(|it| it.identity() == old.identity()).unwrap();
        assert_eq!((item.position, item.quantity), (old.position, quantity));
        let slot = inventory::client_bag_slot(item).unwrap();
        assert_eq!(reply[1 + i], inventory::bag_slot_update(slot, item.position, &supplies, &app.resources.items)?);
    }
    assert_eq!(reply[4].id, 37);
    assert_eq!(reply.iter().filter(|p| p.id == 14).count(), 3);
    let repeat = town_quest_claim(&app, &mut s, 13111)?;
    assert_eq!(repeat[0], quests::ordinary_claim(13111, 0));
    assert!(!repeat.iter().any(|p| matches!(p.id, 14 | 37)));
    assert_eq!(app.db.assets(hero)?, supplies);
    assert!(!reply.iter().any(|p| p.id == 13));
    assert!(app.db.progress(hero, quest_progress_id(13111))?.claimed);
    assert!(!app.db.progress(hero, quest_progress_id(13112))?.accepted);
    command(&app, &mut s, 31, 13112, &[])?;
    assert!(command(&app, &mut s, 33, 13112, &[0; 5]).is_err());
    s.loc = Location::new(6, 3, 196, 268);
    check_town_gold(&app, &mut s, 13112, 13115, quests::range_claim)
}

#[test]
#[ignore = "需要原生任务资源，核对根特 13116 会面与 13117 区域交接"]
fn v50_gent_13116_and_13117_credit_gold_once() -> Result<()> {
    let (app, mut s) = story_start(13116, 105)?;
    s.loc = Location::new(6, 2, 562, 295);
    check_town_gold(&app, &mut s, 13116, 13117, quests::ordinary_claim)?;
    assert!(command(&app, &mut s, 33, 13117, &[0; 5]).is_err());
    s.loc = Location::new(137, 0, 302, 215);
    check_town_gold(&app, &mut s, 13117, 13118, quests::range_claim)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 13563 城镇演出重选后的确认、交付和重发"]
fn v50_story_13563_reconfirms_the_town_movie_after_reselect() -> Result<()> {
    let (app, mut s) = story_start(13563, 91)?;
    let character = s.selected.unwrap();
    let quest = app.resources.quests.native_quests.get(13563).unwrap();
    let Objective::Cinematic {
        town,
        area,
        npc,
        movie,
    } = quest.objective
    else {
        anyhow::bail!("13563 应为城镇演出");
    };
    assert_eq!((town, area, npc, movie), (14, 1, 100001497, 13523));
    assert_eq!(quest.complete_npc, Some(npc));
    let progress = || app.db.progress(character, quest.progress.id);
    let confirm = |s: &mut Session| -> Result<()> {
        let mut body = 33u16.to_le_bytes().to_vec();
        body.extend(13563u16.to_le_bytes());
        body.extend([0; 5]);
        let reply = app.dispatch(s, 33, &body, 100)?;
        assert_eq!(reply.iter().map(|p| p.id).collect::<Vec<_>>(), [33]);
        assert_eq!(reply[0], quests::acknowledgment(33, 13563, 0));
        Ok(())
    };
    s.loc = Location::new(14, 0, 1, 1);
    assert!(confirm(&mut s).is_err());
    assert_eq!(progress()?.completed, 0);
    s.loc = Location::new(town, area, 1, 1);
    assert!(command(&app, &mut s, 33, 13563, &[0, 0, 0, 0, 1]).is_err());
    assert_eq!(progress()?.completed, 0);
    confirm(&mut s)?;
    let ready = progress()?;
    assert!(ready.accepted && !ready.claimed && ready.completed == quest.progress.target);

    let (mut s, _) = login(&app, 11, 1);
    assert_eq!(s.selected, Some(character));
    assert_eq!(progress()?, ready);
    let role = app.db.get(character)?;
    let state = app.character_quests(&role)?;
    assert!(state.active.contains(&13563) && state.completed.contains(&13562));
    assert!(quest.progress.items.is_empty());
    assert!(
        quest
            .rewards_for_character(role.job, role.grow)
            .next()
            .is_none()
    );
    let mut body = 34u16.to_le_bytes().to_vec();
    body.extend(13563u16.to_le_bytes());
    body.extend([255, 255, 1, 0, 255, 255]);
    s.loc = Location::new(14, 0, 1, 1);
    assert!(app.dispatch(&mut s, 34, &body, 100).is_err());
    assert_eq!(progress()?, ready);
    s.loc = Location::new(town, area, 1, 1);
    confirm(&mut s)?;
    assert_eq!(progress()?, ready);
    let reply = app.dispatch(&mut s, 34, &body, 101)?;
    assert_eq!(reply[0], quests::cinematic_claim(13563));
    for packet in app.quest_snapshots(character)? {
        assert!(reply.contains(&packet));
    }
    let saved = progress()?;
    assert!(saved.claimed);
    let assets = app.db.assets(character)?;
    let role = app.db.get(character)?;
    let retry = app.dispatch(&mut s, 34, &body, 102)?;
    assert_eq!(retry[0], reply[0]);
    assert_eq!(progress()?, saved);
    assert_eq!(app.db.assets(character)?, assets);
    assert_eq!(json!(app.db.get(character)?), json!(role));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 3754 首房及 3864 中间房的同格切层"]
fn v50_story_early_layer_waits_for_native_targets() -> Result<()> {
    for (id, level, dungeon, cell, exit, first, second, count) in [
        (3754, 77, 104, [0, 2], [1, 2], 76650, 76662, 6),
        (3864, 80, 194, [1, 1], [1, 2], 100008497, 70524, 5),
    ] {
        let (app, mut s) = story_start(id, level)?;
        let (d, _, _) = enter_battle(&app, &mut s, id, dungeon)?;
        assert_eq!(d.maze, 5);
        let target = d.rooms.iter().position(|room| room.cell == cell).unwrap();
        reach_room(&app, &mut s, d, target)?;
        let run = s.solo.as_ref().unwrap();
        assert_eq!(run.current_map(), first);
        assert!(d.destination(run.room, exit).is_some());
        // 3864 原图只有一个阻塞目标。两条路线均在首个必需对象确认前请求切层。
        let actors = targets(&app, &s);
        assert_eq!(actors.len(), if id == 3754 { 12 } else { 1 });
        let mut layer = [0; 11];
        layer[..2].copy_from_slice(&cell);
        layer[10] = 1;
        assert_eq!(app.dispatch(&mut s, 45, &layer, 102)?, [wire::a(45, [1])]);
        let mut door = [0; 11];
        door[..2].copy_from_slice(&exit);
        let character = s.selected.unwrap();
        for (i, &(key, actor)) in actors.iter().enumerate() {
            let template = match (id, i) {
                (3864, _) => 69722,
                (_, 3..=8) => 61634,
                _ => 64016,
            };
            assert_eq!((actor.ordinal, actor.template), (i as u32, template));
            assert_eq!(actor.cinematic_retirement, id == 3754);
            let last = i + 1 == actors.len();
            if last {
                let before = s.solo.clone();
                assert!(app.dispatch(&mut s, 45, &door, 102).is_err());
                assert_eq!(s.solo, before);
                assert_eq!(app.db.solo_run(character, dungeon)?, before);
            }
            let reply = defeat_actor(&app, &mut s, key, actor)?;
            assert_eq!(reply[0], wire::a(39, [1]));
            let maps: Vec<_> = reply.iter().filter(|p| p.id == 29).collect();
            assert_eq!(maps.len(), usize::from(last));
            if last {
                assert_eq!(wire::u32at(&maps[0].body, 32)?, second);
            }
        }
        let run = s.solo.as_ref().unwrap();
        assert_eq!(run.current_map(), second);
        assert!(!run.loaded);
        assert_eq!(app.db.solo_run(character, dungeon)?, s.solo);
        let next = targets(&app, &s);
        assert_eq!(next.len(), count);
        let (key, actor) = next[0];
        assert!(defeat_actor(&app, &mut s, key, actor).is_err());
        assert_eq!(app.dispatch(&mut s, 45, &layer, 102)?, [wire::a(45, [1])]);
        assert!(!s.solo.as_ref().unwrap().loaded);
        app.dispatch(&mut s, 37, &[], 102)?;
        assert!(app.dispatch(&mut s, 45, &door, 102).is_err());
        defeat_actor(&app, &mut s, key, actor)?;
        assert!(s.solo.as_ref().unwrap().defeated_actor(key));
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 70 级剧情 3623 结算交付与后继 3625"]
fn v50_story_3623_turns_in_at_level_70_and_opens_3625() -> Result<()> {
    use game::inventory::{Assets, BAG_EQUIPMENT_PAGE};

    let (app, mut s) = story_start(3623, 70)?;
    let character = s.selected.unwrap();
    let catalog = &app.resources.quests.native_quests;
    let quest = catalog.get(3623).unwrap();
    let progress = || app.db.progress(character, quest.progress.id);
    reach_final_room(&app, &mut s, 3623, 515, 0)?;
    assert_eq!(s.solo.as_ref().unwrap().current_map(), 91703);
    for (key, actor) in targets(&app, &s) {
        defeat_actor(&app, &mut s, key, actor)?;
    }
    let result = app.dispatch(&mut s, 46, &[], 103)?;
    assert!(result.contains(&wire::a(46, [1])));
    assert!(s.solo.as_ref().unwrap().can_confirm_result());
    command(&app, &mut s, 33, 3623, &[0; 5])?;
    let ready = progress()?;
    assert!(ready.accepted && !ready.claimed);
    assert_eq!(ready.completed, quest.progress.target);
    for (op, body) in [(71, &[0, 0][..]), (69, &[]), (70, &[])] {
        let reply = app.dispatch(&mut s, op, body, 104)?;
        assert!(reply.iter().any(|p| p.kind == 1 && p.id == op && p.body.first() == Some(&1)));
    }
    let before = app.db.get(character)?;
    assert_eq!(before.level, 70);
    let rewards: Vec<_> = quest
        .progress
        .items
        .iter()
        .chain(quest.rewards_for_character(before.job, before.grow))
        .collect();
    assert_eq!(rewards.len(), 3);
    for reward in &rewards {
        assert_eq!(reward.quantity, 1);
        let item = app.resources.items.get(reward.template)?;
        assert!(item.ordinary_shop_equipment());
    }
    // 仅改变测试库存，保持同一个已结算战局、目标进度和交付请求。
    let free = |assets: &Assets| {
        let used = assets.items.iter().filter(|item| {
            item.position.container == Container::Bag && item.position.slot < BAG_EQUIPMENT_PAGE
        });
        usize::from(BAG_EQUIPMENT_PAGE) - used.count()
    };
    let filler = app.resources.items.get(rewards[0].template)?;
    let initial = app.db.assets(character)?;
    let mut assets = app.db.edit_assets(character, initial.revision, |assets, _| {
        assets.grant(filler, free(assets).try_into()?, serde_json::Value::Null)
    })?;
    let claim = |s: &mut Session| command(&app, s, 34, 3623, &[255, 255, 1, 0, 255, 255]);
    for slots in 0..rewards.len() {
        assert_eq!(free(&assets), slots);
        let error = claim(&mut s).unwrap_err();
        assert_eq!(error.root_cause().to_string(), "背包空间不足");
        assert_eq!(app.db.assets(character)?, assets);
        assert_eq!(json!(app.db.get(character)?), json!(before));
        assert_eq!(progress()?, ready);
        assets = app.db.edit_assets(character, assets.revision, |assets, _| {
            let identity = (character, initial.next_item_id + slots as i64);
            let index = assets.items.iter().position(|item| item.identity() == identity).unwrap();
            assert_eq!(assets.items[index].template, filler.template);
            assets.take(index, 1)?;
            Ok(())
        })?;
    }
    assert_eq!(free(&assets), 3);
    claim(&mut s).context("结算交付 3623")?;
    assert!(progress()?.claimed);
    let saved = app.db.assets(character)?;
    assert_eq!(free(&saved), 0);
    assert!(assets.items.iter().all(|old| saved.items.contains(old)));
    for reward in rewards {
        let quantity = |assets: &Assets| {
            wire::inventory::visible_bag_quantity(assets, &app.resources.items, reward.template)
        };
        assert_eq!(quantity(&saved), quantity(&assets) + 1);
    }
    assert_eq!(saved.gold - assets.gold, catalog.gold(quest, 70).unwrap());
    let role = app.db.get(character)?;
    assert_eq!(
        role.cumulative_experience(&app.resources.catalog)?
            - before.cumulative_experience(&app.resources.catalog)?,
        u64::from(catalog.experience(quest, 70).unwrap())
    );
    claim(&mut s)?;
    assert_eq!(app.db.assets(character)?, saved);
    assert_eq!(json!(app.db.get(character)?), json!(role));
    command(&app, &mut s, 31, 3625, &[]).context("接取后继 3625")?;
    assert!(app.db.progress(character, quest_progress_id(3625))?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 3623 满包返城、重选及腾位交付"]
fn v50_story_3623_full_bag_reentry_preserves_claim() -> Result<()> {
    use game::inventory::{Assets, BAG_EQUIPMENT_PAGE};

    let (app, mut s) = story_start(3623, 70)?;
    let character = s.selected.unwrap();
    let quest = app.resources.quests.native_quests.get(3623).unwrap();
    reach_final_room(&app, &mut s, 3623, 515, 0)?;
    for (key, actor) in targets(&app, &s) {
        defeat_actor(&app, &mut s, key, actor)?;
    }
    app.dispatch(&mut s, 46, &[], 103)?;
    command(&app, &mut s, 33, 3623, &[0; 5])?;
    let progress = || app.db.progress(character, quest.progress.id);
    let ready = progress()?;
    assert!(ready.accepted && !ready.claimed);
    assert_eq!(ready.completed, quest.progress.target);
    let role = app.db.get(character)?;
    let rewards: Vec<_> = quest
        .progress
        .items
        .iter()
        .chain(quest.rewards_for_character(role.job, role.grow))
        .collect();
    assert_eq!(rewards.len(), 3);
    let filler = app.resources.items.get(rewards[0].template)?;
    let free = |assets: &Assets| {
        let used = assets.items.iter().filter(|item| {
            item.position.container == Container::Bag && item.position.slot < BAG_EQUIPMENT_PAGE
        });
        usize::from(BAG_EQUIPMENT_PAGE) - used.count()
    };
    let initial = app.db.assets(character)?;
    let full = app.db.edit_assets(character, initial.revision, |assets, _| {
        assets.grant(filler, free(assets).try_into()?, serde_json::Value::Null)
    })?;
    assert_eq!(free(&full), 0);
    let claim = |s: &mut Session| command(&app, s, 34, 3623, &[255, 255, 1, 0, 255, 255]);
    let reject = |s: &mut Session| -> Result<()> {
        let error = claim(s).unwrap_err();
        assert_eq!(error.root_cause().to_string(), "背包空间不足");
        assert_eq!(app.db.assets(character)?, full);
        assert_eq!(progress()?, ready);
        assert_eq!(json!(app.db.get(character)?), json!(role));
        Ok(())
    };
    reject(&mut s).context("结算满包")?;
    app.dispatch(&mut s, 72, &[1, 2, 1], 104)?;
    assert_eq!(s.town_region(), Some((12, 0)));
    assert!(app.db.solo_run(character, 515)?.is_none());
    for _ in 0..3 {
        reject(&mut s).context("城镇满包")?;
    }
    let (mut s, _) = login(&app, 11, 1);
    // 该离线前置角色没有实际走图；将会话恢复到已证实的城镇位置核验交付。
    s.loc = Location::new(38, 1, 1, 1);
    for _ in 0..4 {
        reject(&mut s).context("重选满包")?;
    }
    let available = app.db.edit_assets(character, full.revision, |assets, _| {
        for offset in 0..3 {
            let identity = (character, initial.next_item_id + offset);
            let index = assets
                .items
                .iter()
                .position(|item| item.identity() == identity)
                .unwrap();
            assets.take(index, 1)?;
        }
        Ok(())
    })?;
    assert_eq!(free(&available), 3);
    claim(&mut s).context("重选腾位后交付")?;
    assert!(progress()?.claimed);
    let saved = app.db.assets(character)?;
    assert_eq!(free(&saved), 0);
    assert_eq!(
        saved.gold - available.gold,
        app.resources.quests.native_quests.gold(quest, 70).unwrap()
    );
    for reward in rewards {
        let quantity = |assets: &Assets| {
            wire::inventory::visible_bag_quantity(assets, &app.resources.items, reward.template)
        };
        assert_eq!(quantity(&saved), quantity(&available) + u64::from(reward.quantity));
    }
    let paid = app.db.get(character)?;
    claim(&mut s)?;
    assert_eq!(app.db.assets(character)?, saved);
    assert_eq!(json!(app.db.get(character)?), json!(paid));
    command(&app, &mut s, 31, 3625, &[])?;
    assert!(app.db.progress(character, quest_progress_id(3625))?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 13570 末房连续切层、结算升级和接续 13572"]
fn v50_story_13570_levels_on_clear_before_accepting_13572() -> Result<()> {
    let (app, mut s) = story_start(13570, 92)?;
    reach_final_room(&app, &mut s, 13570, 291100420, 2)?;
    let character = s.selected.unwrap();
    let run = s.solo.as_ref().unwrap();
    assert_eq!(run.current_map(), 292106366);
    let mut layer = [0; 11];
    layer[..2].copy_from_slice(&app.frozen_solo_route(run).unwrap().rooms[run.room].cell);
    layer[10] = 1;
    for map in [292106367, 100007016] {
        assert!(targets(&app, &s).is_empty());
        let reply = app.dispatch(&mut s, 45, &layer, 102)?;
        assert_eq!(reply[0], wire::a(45, [1]));
        assert_eq!(reply[1].id, 29);
        assert_eq!(wire::u32at(&reply[1].body, 32)?, map);
        app.dispatch(&mut s, 37, &[], 102)?;
    }
    let mut actors = targets(&app, &s);
    assert_eq!(actors.len(), 5);
    let (last, target) = actors.pop().unwrap();
    for (key, actor) in actors {
        defeat_actor(&app, &mut s, key, actor)?;
    }
    assert!(app.dispatch(&mut s, 46, &[], 103).is_err());
    defeat_actor(&app, &mut s, last, target)?;

    // 只预置距升级差一点经验，升级和任务刷新由正式结算触发。
    let catalog = &app.resources.catalog;
    s.refresh_role(app.db.change(character, |role| {
        assert_eq!(role.level, 92);
        role.experience = Some(catalog.experience[92] - 1);
        Ok(role.clone())
    })?);
    let result = app.dispatch(&mut s, 46, &[], 103)?;
    let grown = app.db.get(character)?;
    assert_eq!((grown.level, s.level()), (93, Some(93)));
    assert!(result.contains(&wire::character::experience(&grown, catalog)?));
    let mut updates = app.quest_snapshots(character)?.to_vec();
    updates.push(app.solo_permissions(&s)?);
    assert!(result.ends_with(&updates));
    command(&app, &mut s, 33, 13570, &[0; 5])?;
    let claim = [255, 255, 1, 0, 255, 255];
    command(&app, &mut s, 34, 13570, &claim)?;
    assert!(app.db.progress(character, quest_progress_id(13570))?.claimed);
    let assets = app.db.assets(character)?;
    let saved = app.db.get(character)?;
    command(&app, &mut s, 34, 13570, &claim)?;
    assert_eq!(app.db.assets(character)?, assets);
    assert_eq!(json!(app.db.get(character)?), json!(saved));
    command(&app, &mut s, 31, 13572, &[])?;
    assert!(app.db.progress(character, quest_progress_id(13572))?.accepted);
    assert!(s.at_solo_result());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12415 中途传送、末房清场和返城"]
fn v50_story_12415_can_leave_the_warp_without_a_kill() -> Result<()> {
    let (app, mut s) = story_start(12415, 100)?;
    let hero = s.selected.unwrap();
    let (d, _, _) = enter_battle(&app, &mut s, 12415, 100002476)?;
    let room = d.rooms.iter().position(|r| r.map == 100003288).context("缺少传送房")?;
    assert_eq!((d.maze, d.rooms[room].cell), (0, [5, 0]));
    reach_room(&app, &mut s, d, room)?;
    let original = s.solo.clone();
    let state = || -> Result<_> {
        Ok((
            app.db.assets(hero)?,
            json!(app.db.get(hero)?),
            app.db.progress(hero, quest_progress_id(12415))?,
        ))
    };
    let before = state()?;
    assert!(before.2.accepted && before.2.completed == 0 && !before.2.claimed);

    // 首次加载在 102 秒。重复确认不能重置传送计时，到时也只能去指定格。
    let right = [6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
    for now in [105, 106, 109] {
        assert!(app.dispatch(&mut s, 45, &right, now).is_err());
        assert_eq!(app.db.solo_run(hero, d.id)?, original);
        assert_eq!(state()?, before);
    }
    app.dispatch(&mut s, 37, &[], 115)?;
    assert!(app.dispatch(&mut s, 45, &right, 117).is_err());
    let mut wrong = right;
    wrong[0] = 4;
    assert!(app.dispatch(&mut s, 45, &wrong, 122).is_err());
    assert_eq!(s.solo, original);
    assert_eq!(app.db.solo_run(hero, d.id)?, original);
    assert_eq!(state()?, before);

    let reply = app.dispatch(&mut s, 45, &right, 122)?;
    assert_eq!(reply.len(), 2);
    assert_eq!(reply[0], wire::a(45, [1]));
    assert_eq!((reply[1].id, wire::u32at(&reply[1].body, 32)?), (29, 100003289));
    let saved = app.db.solo_run(hero, d.id)?.context("缺少传送后存档")?;
    saved.validate_route(d)?;
    assert_eq!(s.solo.as_ref(), Some(&saved));
    assert_eq!(saved.experience, original.unwrap().experience);
    assert_eq!(state()?, before);

    app.dispatch(&mut s, 37, &[], 123)?;
    assert!(app.dispatch(&mut s, 46, &[], 123).is_err());
    for (key, actor) in targets(&app, &s) {
        let mut body = u32::from(key).to_le_bytes().to_vec();
        if actor.cinematic_retirement {
            body.extend([255, 255]);
            body.resize(70, 0);
            body[68] = 7;
        } else {
            body.extend(hero.to_le_bytes());
        }
        app.dispatch(&mut s, 39, &body, 124)?;
    }
    app.dispatch(&mut s, 46, &[], 125)?;
    assert!(s.at_solo_result());
    for (op, id, tail) in [
        (33u16, 12415u16, &[0; 5][..]),
        (34, 12415, &[255, 255, 1, 0, 255, 255]),
        (31, 12416, &[]),
    ] {
        let mut body = op.to_le_bytes().to_vec();
        body.extend(id.to_le_bytes());
        body.extend_from_slice(tail);
        let reply = app.dispatch(&mut s, op, &body, 126)?;
        assert!(reply.iter().any(|p| p.kind == 1 && p.id == op && p.body.first() == Some(&1)));
    }
    app.dispatch(&mut s, 72, &[1, 2, 1], 127)?;
    assert_eq!((s.loc.town, s.loc.area), (97, 0));
    assert!(s.solo.is_none() && app.db.solo_run(hero, d.id)?.is_none());
    assert!(app.db.progress(hero, quest_progress_id(12415))?.claimed);
    assert!(app.db.progress(hero, quest_progress_id(12416))?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12898 首格往返、原房清场与回走"]
fn v50_story_12898_returns_to_the_opening_before_crossing() -> Result<()> {
    // 12912 开放 143/2 的入口，12896 是本次接取的直接前置。
    let (app, mut s) = story_start_from(12898, 103, 3, Some(vec![12912, 12896]))?;
    let (d, _, _) = enter_battle(&app, &mut s, 12898, 100002726)?;
    assert_eq!((d.town, d.area, d.maze, d.rooms[0].cell), (143, 2, 0, [0, 0]));
    let hero = s.selected.unwrap();
    let mut layer = [0; 11];
    layer[10] = 1;
    let mut right = [0; 11];
    right[0] = 1;
    app.dispatch(&mut s, 37, &[], 102)?;
    let original = targets(&app, &s);
    assert_eq!(original.len(), 6);
    assert_eq!(s.solo.as_ref().unwrap().current_map(), 100004362);
    assert!(app.dispatch(&mut s, 45, &right, 102).is_err());

    let mut recent = crate::replay::RecentRequests::default();
    for (op, map) in [(1u8, 100004553), (2, 100004362)] {
        let seq = u16::from(op);
        let reply = recent.dispatch(&app, &mut s, 45, seq, &layer, 102)?;
        let [ack, start] = reply.as_slice() else {
            anyhow::bail!("首格切层应确认并下发地图 {map}");
        };
        assert_eq!(ack, &wire::a(45, [1]));
        let body = &start.body;
        assert_eq!((start.kind, start.id, body[2]), (0, 29, op));
        if op == 1 {
            assert_eq!((body[31], wire::u32at(body, 32)?, body[36]), (1, map, 3));
            assert!(targets(&app, &s).is_empty());
        } else {
            assert_eq!(body.len(), 34);
            assert_eq!(&body[31..], &[0, 0, 255]);
        }
        // 未确认加载前的重复请求不能跳过子图，也不能再开一次演出。
        assert_eq!(app.dispatch(&mut s, 45, &layer, 102)?, [wire::a(45, [1])]);
        let run = s.solo.as_ref().unwrap();
        assert_eq!(run.current_map(), map);
        assert!(!run.loaded);
        run.validate_route(d)?;
        assert_eq!(app.db.solo_run(hero, d.id)?, s.solo);
        app.dispatch(&mut s, 37, &[], 102)?;
        // 加载后的旧序号仍只确认，下一次切图必须来自新请求。
        assert_eq!(recent.dispatch(&app, &mut s, 45, seq, &layer, 102)?, [wire::a(45, [1])]);
        assert_eq!(s.solo.as_ref().unwrap().current_map(), map);
    }
    assert!(targets(&app, &s) == original);
    let run = s.solo.as_ref().unwrap();
    assert!(original.iter().all(|(key, _)| !run.defeated_actor(*key)));
    assert!(app.dispatch(&mut s, 45, &right, 102).is_err());

    // 继续模拟清场和相邻房回走，已清房不重播开场。
    for (door, map) in [(right, 100004363), ([0; 11], 100004362)] {
        for (key, actor) in targets(&app, &s) {
            defeat_actor(&app, &mut s, key, actor)?;
        }
        app.dispatch(&mut s, 45, &door, 102)?;
        app.dispatch(&mut s, 37, &[], 102)?;
        assert_eq!(s.solo.as_ref().unwrap().current_map(), map);
    }
    assert_eq!(app.dispatch(&mut s, 45, &layer, 102)?, [wire::a(45, [1])]);
    let run = s.solo.as_ref().unwrap();
    assert!(original.iter().all(|(key, _)| run.defeated_actor(*key)));
    run.validate_route(d)?;
    assert_eq!(app.db.solo_run(hero, d.id)?, s.solo);
    Ok(())
}

fn cross_story_doors(
    app: &App, s: &mut Session, d: &SoloDungeon, first: u32, counts: [usize; 7],
) -> Result<()> {
    let hero = s.selected.unwrap();
    let route = path(d)?;
    assert_eq!(route.len(), counts.len() + 1);
    for (i, (&index, count)) in route[1..].iter().zip(counts).enumerate() {
        let map = first + i as u32;
        assert_eq!(s.solo.as_ref().unwrap().current_map(), map);
        let mut door = [0; 11];
        door[..2].copy_from_slice(&d.rooms[index].cell);
        let mut actors = targets(app, s);
        assert_eq!(actors.len(), count, "地图 {map}");
        let (last, target) = actors.pop().unwrap();
        for (key, actor) in actors {
            defeat_actor(app, s, key, actor)?;
        }
        // 分层房剩一个战斗目标时不能走，清完后再走同一扇门。
        if matches!(map, 100004364 | 100004367 | 100004380 | 100004383 | 100004398 | 100004413 | 100004450) {
            let before = s.solo.clone();
            assert!(app.dispatch(s, 45, &door, 102).is_err());
            assert_eq!(s.solo, before);
            assert_eq!(app.db.solo_run(hero, d.id)?, before);
        }
        defeat_actor(app, s, last, target)?;
        let reply = app.dispatch(s, 45, &door, 102).with_context(|| format!("地图 {map} 过门"))?;
        assert_eq!(reply[0], wire::a(45, [1]));
        assert_eq!((reply[1].id, wire::u32at(&reply[1].body, 32)?), (29, map + 1));
        let saved = app.db.solo_run(hero, d.id)?.context("缺少过门后存档")?;
        saved.validate_route(d)?;
        assert_eq!(s.solo.as_ref(), Some(&saved));
        assert_eq!(saved.current_map(), map + 1);
        app.dispatch(s, 37, &[], 102)?;
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12898 原图清场过门、交付及 12900 直达末房"]
fn v50_story_12898_crosses_two_original_rooms_and_accepts_12900() -> Result<()> {
    let (app, mut s) = story_start_from(12898, 103, 3, Some(vec![12912, 12896]))?;
    let (d, _, _) = enter_battle(&app, &mut s, 12898, 100002726)?;
    let hero = s.selected.unwrap();
    let mut layer = [0; 11];
    layer[10] = 1;
    app.dispatch(&mut s, 37, &[], 102)?;
    for map in [100004553, 100004362] {
        app.dispatch(&mut s, 45, &layer, 102)?;
        app.dispatch(&mut s, 37, &[], 102)?;
        assert_eq!(s.solo.as_ref().unwrap().current_map(), map);
    }

    cross_story_doors(&app, &mut s, d, 100004362, [6, 8, 10, 8, 7, 9, 8])?;
    let [(key, boss)] = targets(&app, &s)[..] else {
        anyhow::bail!("12898 末房应仅有一个必需目标");
    };
    defeat_actor(&app, &mut s, key, boss)?;
    app.dispatch(&mut s, 46, &[], 103)?;
    command(&app, &mut s, 33, 12898, &[0; 5])?;
    for (op, body) in [(71, &[0, 0][..]), (69, &[]), (70, &[])] {
        let reply = app.dispatch(&mut s, op, body, 104)?;
        assert!(reply.iter().any(|p| p.kind == 1 && p.id == op && p.body.first() == Some(&1)));
    }
    command(&app, &mut s, 34, 12898, &[255, 255, 1, 0, 255, 255])?;
    command(&app, &mut s, 31, 12900, &[])?;
    assert!(s.at_solo_result());
    assert!(app.db.progress(hero, quest_progress_id(12898))?.claimed);
    let state = app.character_quests(&app.db.get(hero)?)?;
    assert_eq!(state.completed.iter().filter(|&&id| id == 12898).count(), 1);
    assert!(state.active.contains(&12900));

    app.dispatch(&mut s, 42, &[], 105)?;
    assert_eq!((s.loc.town, s.loc.area), (143, 2));
    assert!(s.solo.is_none() && app.db.solo_run(hero, d.id)?.is_none());
    let (next, _, _) = enter_battle(&app, &mut s, 12900, 100002728)?;
    assert_eq!((next.town, next.area, next.maze), (143, 2, 0));
    app.dispatch(&mut s, 37, &[], 102)?;
    cross_story_doors(&app, &mut s, next, 100004378, [5, 9, 11, 11, 8, 10, 9])?;
    assert_eq!(targets(&app, &s).len(), 1);
    assert!(s.solo.as_ref().unwrap().cleared.is_none());
    assert!(!app.db.progress(hero, quest_progress_id(12900))?.claimed);
    Ok(())
}

fn verify_display_clear(
    app: &App, s: &mut Session, d: &SoloDungeon, id: u16, ordinal: u32,
) -> Result<()> {
    let hero = s.selected.unwrap();
    let [(key, boss)] = targets(app, s)[..] else {
        anyhow::bail!("任务 {id} 末房应仅有一个战斗目标");
    };
    assert!(boss.boss && boss.ordinal == ordinal && !boss.cinematic_retirement);
    let run = s.solo.as_ref().unwrap();
    let (display, actor) = run.keys().iter().copied()
        .zip(run.current_monsters(&d.rooms[run.room]))
        .find(|(_, actor)| actor.ordinal == 3 && actor.boss)
        .context("末房缺少展示首领")?;
    assert!(actor.nonblocking && actor.cinematic_retirement);
    let state = || -> Result<_> {
        Ok((
            app.db.solo_run(hero, d.id)?, app.db.progress(hero, quest_progress_id(id))?,
            app.db.assets(hero)?, json!(app.db.get(hero)?),
        ))
    };
    let before = state()?;
    let empty = wire::solo::monster_drops(hero, display, &[], &app.resources.items)?;
    let retired = defeat_actor(app, s, display, actor)?;
    assert_eq!(retired, [wire::a(39, [1]), empty]);
    let mut report = [0; 39];
    report[..2].copy_from_slice(&hero.to_le_bytes());
    report[2..4].copy_from_slice(&key.to_le_bytes());
    assert_eq!(app.dispatch(s, 117, &report, 102)?, [wire::solo::boss_status(key, false)]);
    assert_eq!(s.solo, before.0);
    assert_eq!(state()?, before);

    // 战斗首领倒下时重发同一条无奖励退场通知，展示首领不计入击杀。
    let clear = defeat_actor(app, s, key, boss)?;
    let [ack, drops, replay, status, done, rest @ ..] = clear.as_slice() else {
        anyhow::bail!("末房缺少清场通知");
    };
    assert_eq!(ack, &wire::a(39, [1]));
    assert_eq!((drops.kind, drops.id, wire::u16at(&drops.body, 0)?), (0, 38, key));
    assert_eq!(replay, &retired[1]);
    assert_eq!(status, &wire::solo::boss_status(key, true));
    assert_eq!(done, &wire::solo::cleared());
    assert!(!rest.iter().any(|p| matches!(p.id, 38 | 115 | 31)));
    let saved = state()?;
    let run = saved.0.as_ref().context("缺少末房清场存档")?;
    run.validate_route(d)?;
    assert!(run.cleared.is_some() && run.defeated_actor(key) && !run.defeated_actor(display));
    assert_eq!(app.dispatch(s, 117, &report, 102)?, [wire::solo::boss_status(key, true)]);
    for (object, monster) in [(key, boss), (display, actor)] {
        let empty = wire::solo::monster_drops(hero, object, &[], &app.resources.items)?;
        assert_eq!(defeat_actor(app, s, object, monster)?, [wire::a(39, [1]), empty]);
    }
    assert_eq!(s.solo, saved.0);
    assert_eq!(state()?, saved);
    Ok(())
}

fn settle_and_continue_story(app: &App, s: &mut Session, id: u16, next: u16) -> Result<()> {
    let hero = s.selected.unwrap();
    app.dispatch(s, 46, &[], 103)?;
    command(app, s, 33, id, &[0; 5])?;
    for (op, body) in [(71, &[0, 0][..]), (69, &[]), (70, &[])] {
        let reply = app.dispatch(s, op, body, 104)?;
        assert!(reply.iter().any(|p| p.kind == 1 && p.id == op && p.body.first() == Some(&1)));
    }
    command(app, s, 34, id, &[255, 255, 1, 0, 255, 255])?;
    command(app, s, 31, next, &[])?;
    assert!(s.at_solo_result());
    assert!(app.db.progress(hero, quest_progress_id(id))?.claimed);
    assert!(app.db.progress(hero, quest_progress_id(next))?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12900 展示首领退场、清场重报与接续 12902"]
fn v50_story_12900_replays_display_retirement_once() -> Result<()> {
    let (app, mut s) = story_start_from(12900, 103, 3, Some(vec![12912, 12896, 12898]))?;
    let (d, _, _) = enter_battle(&app, &mut s, 12900, 100002728)?;
    app.dispatch(&mut s, 37, &[], 102)?;
    cross_story_doors(&app, &mut s, d, 100004378, [5, 9, 11, 11, 8, 10, 9])?;
    verify_display_clear(&app, &mut s, d, 12900, 1)?;
    settle_and_continue_story(&app, &mut s, 12900, 12902)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12902 单首领、12904 展示首领与后继接取"]
fn v50_story_12902_and_12904_keep_distinct_boss_notices() -> Result<()> {
    let (app, mut s) = story_start_from(12902, 103, 3, Some(vec![12912, 12896, 12898, 12900]))?;
    let (d, _, _) = enter_battle(&app, &mut s, 12902, 100002730)?;
    app.dispatch(&mut s, 37, &[], 102)?;
    cross_story_doors(&app, &mut s, d, 100004394, [4, 11, 9, 7, 8, 9, 9])?;
    let [(key, boss)] = targets(&app, &s)[..] else {
        anyhow::bail!("12902 末房应只有一个战斗目标");
    };
    let reply = defeat_actor(&app, &mut s, key, boss)?;
    let mut drops = reply.iter().filter(|p| p.kind == 0 && p.id == 38);
    assert_eq!(wire::u16at(&drops.next().context("缺少战斗首领掉落")?.body, 0)?, key);
    assert!(drops.next().is_none());
    assert!(s.solo.as_ref().unwrap().display_retirement().is_none());
    settle_and_continue_story(&app, &mut s, 12902, 12904)?;
    app.dispatch(&mut s, 42, &[], 105)?;
    assert_eq!((s.loc.town, s.loc.area), (143, 2));

    let (d, _, _) = enter_battle(&app, &mut s, 12904, 100002732)?;
    app.dispatch(&mut s, 37, &[], 102)?;
    cross_story_doors(&app, &mut s, d, 100004410, [4, 9, 11, 8, 7, 8, 10])?;
    verify_display_clear(&app, &mut s, d, 12904, 1)?;
    settle_and_continue_story(&app, &mut s, 12904, 12907)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12934 和 12936 定时任务物件只应答且不代替战斗"]
fn v50_story_12934_and_12936_acknowledge_only_the_placed_quest_object() -> Result<()> {
    let (app, mut s) = story_start_from(12934, 104, 3, None)?;
    let hero = s.selected.unwrap();
    let mut report = [0; 74];
    report[..4].copy_from_slice(&13099u32.to_le_bytes());
    report[4..6].fill(255);
    for (id, dungeon, next, maps) in [
        (12934, 100002755, 12936, &[100004591, 100004593][..]),
        (12936, 100002757, 12937, &[100004601][..]),
    ] {
        let (d, _, _) = enter_battle(&app, &mut s, id, dungeon)?;
        let route = path(d)?;
        assert_eq!(route.len(), 8);
        let mut placed = Vec::new();
        for (step, &i) in route.iter().enumerate() {
            let room = &d.rooms[i];
            if step > 0 {
                let mut door = [0; 11];
                door[..2].copy_from_slice(&room.cell);
                app.dispatch(&mut s, 45, &door, 102)?;
            }
            assert!(app.dispatch(&mut s, 39, &report, 102).is_err());
            app.dispatch(&mut s, 37, &[], 102)?;
            let actors = targets(&app, &s);
            let keys = s.solo.as_ref().unwrap().keys();
            let mut wrong = report;
            let free = (13099..=u16::MAX)
                .find(|n| Some(*n) != room.quest_scene_dummy && !keys.contains(n)).unwrap();
            wrong[..4].copy_from_slice(&u32::from(free).to_le_bytes());
            if maps.contains(&room.map) {
                assert!(!keys.contains(&13099));
                placed.push(room.map);
                assert_eq!(room.quest_scene_dummy, Some(13099));
                assert_eq!(actors.len(), 1);
                let state = || -> Result<_> {
                    Ok((app.db.solo_run(hero, dungeon)?, app.db.assets(hero)?,
                        json!(app.db.get(hero)?), app.db.progress(hero, quest_progress_id(id))?))
                };
                let before = state()?;
                let mut owned = report;
                owned[4..6].copy_from_slice(&hero.to_le_bytes());
                let mut movie = report;
                movie[68] = 7;
                let mut other = report;
                other[68] = 1;
                for body in [&wrong[..], &owned, &movie, &other, &report[..6], &report[..70]] {
                    assert!(app.dispatch(&mut s, 39, body, 102).is_err());
                }
                let mut dead = s.clone();
                dead.solo.as_mut().unwrap().dead = true;
                assert!(app.dispatch(&mut dead, 39, &report, 102).is_err());
                for _ in 0..2 {
                    let (reply, facts) = crate::diagnostics::observe(|| app.dispatch(&mut s, 39, &report, 102));
                    assert_eq!(reply?, [wire::a(39, [1])]);
                    assert_eq!(facts.commits, 0);
                }
                let scripted: &[u32] = match room.map {
                    100004591 => &[0, 2, 1],
                    100004593 => &[4, 1],
                    100004601 => &[4, 0],
                    _ => unreachable!(),
                };
                assert_eq!(room.scripted_retirements.len(), scripted.len());
                for &ordinal in scripted {
                    assert!(room.scripted_retirements.contains(&(room.map, ordinal)));
                    reject_scripted_actor(&app, &mut s, d, ordinal)?;
                }
                if let Some(&j) = route.get(step + 1) {
                    let mut door = [0; 11];
                    door[..2].copy_from_slice(&d.rooms[j].cell);
                    assert!(app.dispatch(&mut s, 45, &door, 102).is_err());
                } else {
                    assert!(app.dispatch(&mut s, 46, &[], 102).is_err());
                }
                assert_eq!(s.solo, before.0);
                assert_eq!(state()?, before);
            } else {
                assert!(room.quest_scene_dummy.is_none() && room.scripted_retirements.is_empty());
                assert!(app.dispatch(&mut s, 39, &wrong, 102).is_err());
            }
            for (key, actor) in actors {
                let reply = if maps.contains(&room.map) {
                    // 三处必需目标分别由演出、角色击杀、演出完成。
                    let mut body = report;
                    body[..4].copy_from_slice(&u32::from(key).to_le_bytes());
                    if room.map == 100004593 {
                        body[4..6].copy_from_slice(&hero.to_le_bytes());
                    } else {
                        body[68] = 7;
                    }
                    app.dispatch(&mut s, 39, &body, 102)?
                } else {
                    defeat_actor(&app, &mut s, key, actor)?
                };
                assert!(reply.iter().any(|p| p.kind == 0 && p.id == 38 && wire::u16at(&p.body, 0).ok() == Some(key)));
            }
            let finished = if room.quest_scene_dummy.is_some() { &report } else { &wrong };
            assert!(app.dispatch(&mut s, 39, finished, 102).is_err());
            if room.map == 100004593 {
                // 影片自行移除的展示首领仍能响应通关后的首领状态查询。
                let run = s.solo.as_ref().unwrap();
                let (&key, _) = run.keys().iter().zip(&room.monsters)
                    .find(|(_, m)| m.boss && m.ordinal == 1).context("缺少展示首领")?;
                let mut status = [0; 39];
                status[..2].copy_from_slice(&hero.to_le_bytes());
                status[2..4].copy_from_slice(&key.to_le_bytes());
                assert_eq!(app.dispatch(&mut s, 117, &status, 102)?, [wire::n(115, [0, 0])]);
            }
        }
        assert_eq!(placed, maps);
        settle_and_continue_story(&app, &mut s, id, next)?;
        assert!(app.dispatch(&mut s, 39, &report, 105).is_err());
        app.dispatch(&mut s, 42, &[], 105)?;
    }
    Ok(())
}

fn occupied_equipment_slots(assets: &game::inventory::Assets) -> usize {
    assets.items.iter().filter(|item| {
        item.position.container == Container::Bag && item.position.slot < game::inventory::BAG_EQUIPMENT_PAGE
    }).count()
}

fn story_12945_with_two_free_slots() -> Result<(App, Session, i64)> {
    use game::inventory::BAG_EQUIPMENT_PAGE;
    let (app, mut s) = story_start_from(12945, 105, 3, None)?;
    let hero = s.selected.unwrap();
    let catalog = &app.resources.quests.native_quests;
    let q = catalog.get(12945).context("缺少装备奖励任务")?;
    let followup = catalog.get(13111).context("缺少接续任务")?;
    assert!(followup.requires_quest(12945));
    battle(&app, &mut s, 12945, 100002766)?;
    let run = s.solo.as_ref().unwrap();
    assert!(run.settled && run.current_map() == 100004675);
    let role = app.db.get(hero)?;
    assert_eq!((role.job, role.grow, role.stage), (16, 1, 3));
    let rewards = q.progress.items.iter().chain(q.rewards_for_character(role.job, role.grow))
        .map(|r| (r.template, r.quantity)).collect::<Vec<_>>();
    assert_eq!(rewards, [(100301567, 1), (100313277, 1), (100323161, 1)]);
    let progress = || app.db.progress(hero, q.progress.id);
    let ready = progress()?;
    assert!(ready.accepted && !ready.claimed && ready.completed == q.progress.target);
    let initial = app.db.assets(hero)?;
    assert_eq!(BAG_EQUIPMENT_PAGE, 56);
    assert!(occupied_equipment_slots(&initial) < 54);
    let filler = app.resources.items.get(rewards[0].0)?;
    let packed = app.db.edit_assets(hero, initial.revision, |assets, _| {
        assets.grant(filler, (54 - occupied_equipment_slots(&initial)).try_into()?, serde_json::Value::Null)
    })?;
    assert_eq!(occupied_equipment_slots(&packed), 54);
    let saved = s.solo.clone();
    let err = command(&app, &mut s, 34, 12945, &[255, 255, 1, 0, 255, 255]).unwrap_err();
    assert_eq!(err.root_cause().to_string(), "背包空间不足");
    assert_eq!(app.db.assets(hero)?, packed);
    assert_eq!(json!(app.db.get(hero)?), json!(role));
    assert_eq!(app.db.solo_run(hero, 100002766)?, saved);
    assert_eq!(s.solo, saved);
    assert_eq!(progress()?, ready);
    assert!(command(&app, &mut s, 31, 13111, &[]).is_err());
    assert!(!app.db.progress(hero, followup.progress.id)?.accepted);

    Ok((app, s, initial.next_item_id))
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12945 交付失败后返城和重新登录"]
fn v50_story_12945_keeps_the_completed_objective_after_a_failed_claim_and_return() -> Result<()> {
    let (app, mut s, _) = story_12945_with_two_free_slots()?;
    let hero = s.selected.unwrap();
    let before = app.db.assets(hero)?;
    let ready = app.db.progress(hero, quest_progress_id(12945))?;
    let xp = app.db.get(hero)?.experience;
    app.dispatch(&mut s, 42, &[], 105)?;
    assert!(s.solo.is_none() && app.db.solo_run(hero, 100002766)?.is_none());
    let (mut s, _) = login(&app, 11, 1);
    assert_eq!(s.selected, Some(hero));
    assert_eq!(app.db.progress(hero, quest_progress_id(12945))?, ready);
    assert_eq!(app.db.get(hero)?.experience, xp);
    assert_eq!(app.db.assets(hero)?, before);
    assert!(command(&app, &mut s, 31, 13111, &[]).is_err());
    assert!(!app.db.progress(hero, quest_progress_id(13111))?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12945 三件装备占格、回滚与同一战局重试"]
fn v50_story_12945_retries_three_equipment_rewards_in_the_same_result() -> Result<()> {
    let (app, mut s, filler) = story_12945_with_two_free_slots()?;
    let hero = s.selected.unwrap();
    let saved = s.solo.clone();
    let role = app.db.get(hero)?;
    let [lo, hi] = 12945u16.to_le_bytes();
    let claim = [34, 0, lo, hi, 255, 255, 1, 0, 255, 255];
    let rewards = [(100301567, 1), (100313277, 1), (100323161, 1)];
    // 只移除一个占位实例，保持角色、迷宫和奖励选择不变。
    let before = app.db.edit_assets(hero, app.db.asset_revision(hero)?, |assets, _| {
        let index = assets.items.iter().position(|item| item.identity() == (hero, filler))
            .context("缺少占位装备")?;
        assets.take(index, 1)
    })?;
    assert_eq!(occupied_equipment_slots(&before), 53);
    let reply = app.dispatch(&mut s, 34, &claim, 105)?;
    assert!(reply[0].kind == 1 && reply[0].id == 34 && reply[0].body[0] == 1);
    let paid = app.db.assets(hero)?;
    assert_eq!(occupied_equipment_slots(&paid), 56);
    assert_eq!(paid.next_item_id - before.next_item_id, 3);
    assert!(before.items.iter().all(|old| paid.items.contains(old)));
    for (index, (template, quantity)) in rewards.into_iter().enumerate() {
        let identity = (hero, before.next_item_id + index as i64);
        let item = paid.items.iter().find(|it| it.identity() == identity).context("缺少新增装备")?;
        assert_eq!((item.template, item.quantity), (template, quantity));
    }
    let grown = app.db.get(hero)?;
    assert!(grown.cumulative_experience(&app.resources.catalog)? > role.cumulative_experience(&app.resources.catalog)?);
    assert!(app.db.progress(hero, quest_progress_id(12945))?.claimed);
    let replay = app.dispatch(&mut s, 34, &claim, 106)?;
    assert!(replay[0].kind == 1 && replay[0].id == 34 && replay[0].body[0] == 1);
    assert_eq!(app.db.assets(hero)?, paid);
    assert_eq!(json!(app.db.get(hero)?), json!(grown));
    assert_eq!(s.solo, saved);
    assert_eq!(app.db.solo_run(hero, 100002766)?, saved);
    command(&app, &mut s, 31, 13111, &[])?;
    assert!(app.db.progress(hero, quest_progress_id(13111))?.accepted);
    Ok(())
}

fn check_background_exit(
    app: &App, s: &mut Session, d: &SoloDungeon, map: &wire::Packet, ordinal: u32,
) -> Result<()> {
    let hero = s.selected.unwrap();
    let run = s.solo.as_ref().unwrap();
    let (key, actor) = run.keys().iter().copied().zip(run.current_monsters(&d.rooms[run.room]))
        .find(|(_, actor)| actor.ordinal == ordinal).context("演出对象未登记")?;
    assert!(actor.nonblocking && actor.cinematic_retirement && !actor.ai_character);
    assert_eq!((map.kind, map.id, wire::u32at(&map.body, 32)?), (0, 29, run.current_map()));
    let row = map.body[37..].chunks_exact(22).take(usize::from(map.body[36]))
        .find(|row| wire::u16at(row, 6).ok() == Some(key)).context("缺少地图对象")?;
    assert_eq!((wire::u32at(row, 2)?, wire::u32at(row, 8)?, row[21]), (ordinal, actor.template, 1));
    let state = || -> Result<_> {
        Ok((app.db.solo_run(hero, d.id)?, app.db.assets(hero)?, json!(app.db.get(hero)?),
            app.db.progress(hero, quest_progress_id(d.story_quest().unwrap().try_into()?))?))
    };
    let before = state()?;
    let expected = [wire::a(39, [1]), wire::solo::monster_drops(hero, key, &[], &app.resources.items)?];
    assert_eq!(defeat_actor(app, s, key, actor)?, expected);
    assert_eq!(defeat_actor(app, s, key, actor)?, expected);
    assert_eq!(state()?, before);
    assert_eq!(s.solo, before.0);
    Ok(())
}

#[test]
#[ignore = "需要原生任务资源，核对 13118 首房、过场与末房的退场条件"]
fn v50_story_13118_distinguishes_background_and_required_actors() -> Result<()> {
    let (app, mut s) = story_start_from(13118, 105, 3, None)?;
    let (d, _, enter) = enter_battle(&app, &mut s, 13118, 100002772)?;
    let route = path(d)?;
    let hero = s.selected.unwrap();
    assert_eq!(route.len(), 8);
    let map = enter.iter().find(|p| p.kind == 0 && p.id == 29).context("缺少首图")?;
    app.dispatch(&mut s, 37, &[], 102)?;
    assert_eq!(s.solo.as_ref().unwrap().current_map(), 100004706);
    assert!(targets(&app, &s).is_empty());
    check_background_exit(&app, &mut s, d, map, 0)?;
    for (step, &index) in route.iter().enumerate().skip(1) {
        let mut door = [0; 11];
        door[..2].copy_from_slice(&d.rooms[index].cell);
        app.dispatch(&mut s, 45, &door, 102)?;
        app.dispatch(&mut s, 37, &[], 102)?;
        let actors = targets(&app, &s);
        assert_eq!(actors.len(), [0, 7, 9, 8, 0, 11, 10, 1][step]);
        let run = s.solo.as_ref().unwrap();
        if step == 4 {
            assert_eq!(run.current_map(), 100004721);
        } else if step == 7 {
            let (key, actor) = actors[0];
            assert_eq!((run.current_map(), actor.ordinal, actor.template), (100004713, 1, 63821));
            assert!(app.dispatch(&mut s, 46, &[], 103).is_err());
            assert!(actor.cinematic_retirement);
            let reply = defeat_actor(&app, &mut s, key, actor)?;
            assert_eq!(reply[0], wire::a(39, [1]));
            assert_eq!(reply[1], wire::solo::monster_drops(hero, key, &[], &app.resources.items)?);
            assert!(reply.iter().any(|p| p.kind == 0 && p.id == 31));
        } else {
            for (key, actor) in actors {
                defeat_actor(&app, &mut s, key, actor)?;
            }
        }
    }
    settle_and_continue_story(&app, &mut s, 13118, 13121)
}

#[test]
#[ignore = "需要原生任务资源，核对 13132 战斗首领和七名随从"]
fn v50_story_13132_separates_seven_followers_from_the_display_boss() -> Result<()> {
    clear_escort(13132, 100002785, 100004817, 6, &[0, 1, 2, 3, 4, 5, 7], &[9], 13133)
}

#[test]
#[ignore = "需要原生任务资源，核对 13133 战斗首领和三名随从"]
fn v50_story_13133_keeps_the_three_actors_out_of_the_combat_group() -> Result<()> {
    clear_escort(13133, 100002786, 100004825, 0, &[4, 5, 6], &[1], 13134)
}

#[test]
#[ignore = "需要原生任务资源，核对 13134 开场演员退场和战斗清场"]
fn v50_story_13134_waits_for_the_combat_boss_after_the_opening() -> Result<()> {
    clear_escort(13134, 100002787, 100004833, 0, &[2, 3, 4], &[1], 13135)
}

#[test]
#[ignore = "需要原生任务资源，核对 13146 击败首领后六名随从退场"]
fn v50_story_13146_retires_six_and_acknowledges_the_display_boss() -> Result<()> {
    clear_escort(13146, 100002797, 100004913, 1, &[4, 5, 6, 7, 8, 9], &[3], 13147)
}

#[test]
#[ignore = "需要原生任务资源，核对 13439 击败首领后五名随从退场"]
fn v50_story_13439_retires_five_after_the_last_combat_actor_falls() -> Result<()> {
    clear_escort(13439, 100002887, 100005577, 13, &[8, 9, 10, 11, 12], &[7], 13441)
}

#[test]
#[ignore = "需要原生任务资源，核对 13147 同模板的演员与战斗首领"]
fn v50_story_13147_keeps_the_double_and_retires_four_followers() -> Result<()> {
    clear_escort(13147, 100002798, 100004921, 4, &[0, 1, 2, 3], &[6, 7], 13148)
}

#[test]
#[ignore = "需要原生任务资源，核对 13155 四名随从和两名演出对象"]
fn v50_story_13155_acknowledges_both_actors_after_the_four_followers() -> Result<()> {
    clear_escort(13155, 100002804, 100004969, 4, &[0, 1, 2, 3], &[6, 7], 13157)
}

#[test]
#[ignore = "需要原生任务资源，核对 13438 开场两名演员与战斗随从"]
fn v50_story_13438_checks_both_opening_actors_before_the_three_followers() -> Result<()> {
    clear_escort(13438, 100002886, 100005569, 5, &[2, 3, 4], &[6, 7], 13439)
}

#[test]
#[ignore = "需要原生任务资源，核对 13441 九名战斗随从和其余演出角色"]
fn v50_story_13441_retires_nine_without_touching_the_actors() -> Result<()> {
    clear_escort(13441, 100002889, 100005593, 19, &[9, 10, 11, 12, 13, 14, 15, 16, 17], &[], 13442)
}

#[test]
#[ignore = "需要原生任务资源，核对 13462 六名开场演员和五名随从"]
fn v50_story_13462_separates_the_opening_from_the_five_followers() -> Result<()> {
    clear_escort(13462, 100002907, 100005737, 2, &[3, 4, 15, 16, 17], &[10, 12, 13, 11, 0, 14], 13463)
}

#[test]
#[ignore = "需要原生任务资源，核对 13462 首领先倒下时仍须击败独立敌人"]
fn v50_story_13462_boss_first_preserves_the_independent_enemy() -> Result<()> {
    let (app, mut s) = story_start_from(13462, 109, 3, None)?;
    let (d, _, _) = enter_battle(&app, &mut s, 13462, 100002907)?;
    reach_room(&app, &mut s, d, d.rooms.len() - 1)?;
    let run = s.solo.as_ref().unwrap();
    let room = &d.rooms[run.room];
    let (enemy, boss) = (run.keys()[1], run.keys()[2]);
    let reply = defeat_actor(&app, &mut s, boss, &room.monsters[2])?;
    assert!(!reply.iter().any(|p| p.kind == 0 && p.id == 31));
    let run = s.solo.as_ref().unwrap();
    assert!(run.cleared.is_none() && !run.defeated_actor(enemy));
    assert!([2, 3, 4, 15, 16, 17].iter().all(|&i| run.defeated_actor(run.keys()[i])));
    assert_eq!(app.db.solo_run(s.selected.unwrap(), d.id)?.as_ref(), Some(run));
    let reply = defeat_actor(&app, &mut s, enemy, &room.monsters[1])?;
    assert_eq!(reply.iter().filter(|p| p.kind == 0 && p.id == 31).count(), 1);
    assert!(s.solo.as_ref().unwrap().cleared.is_some());
    Ok(())
}

#[test]
#[ignore = "需要原生任务资源，核对 13480 演出首领和十四名随从"]
fn v50_story_13480_waits_for_three_enemies_before_retiring_fourteen() -> Result<()> {
    clear_escort(13480, 100002925, 100005881, 4, &[5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18], &[0], 13481)
}

#[test]
#[ignore = "需要原生任务资源，核对 21172 六名随从与场景对象的退场区别"]
fn v50_story_21172_retires_six_without_counting_the_dummy() -> Result<()> {
    let (app, mut s) = story_start_from(21172, 110, 3, None)?;
    let (d, _, _) = enter_battle(&app, &mut s, 21172, 100003343)?;
    reach_room(&app, &mut s, d, d.rooms.len() - 1)?;
    let run = s.solo.as_ref().unwrap();
    let room = &d.rooms[run.room];
    assert_eq!(run.current_map(), 100009012);
    assert_eq!(room.boss_retirements, [1, 2, 4, 5, 6, 7]);
    assert_eq!(room.monsters[3].template, 75099);
    let dummy = run.keys()[3];
    verify_group_retirement(&app, &mut s, d, 0, 0, 6)?;
    assert!(!s.solo.as_ref().unwrap().defeated_actor(dummy));
    let hero = s.selected.unwrap();
    let progress = app.db.progress(hero, quest_progress_id(21172))?;
    reject_scripted_actor(&app, &mut s, d, 3)?;
    assert_eq!(app.db.progress(hero, quest_progress_id(21172))?, progress);
    settle_and_continue_story(&app, &mut s, 21172, 21173)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 21180 前置房的首领、无奖励退场与过门时序"]
fn v50_story_21180_checks_the_scene_exit_before_and_after_retirement() -> Result<()> {
    const QUEST: u16 = 21180;
    const DUNGEON: u32 = 100003349;
    const MAP: u32 = 100009061;
    let (mut app, mut s) = story_start_from(QUEST, 110, 3, None)?;
    app.resources.catalog.fame = 23259;
    let hero = s.selected.context("缺少剧情角色")?;
    let d = app.resources.solo_dungeons[&DUNGEON].iter().find(|route| {
        route.story_quest() == Some(u32::from(QUEST)) && route.designated_difficulty() == Some(2)
    }).context("缺少原生剧情难度2")?;
    let room_index = d.rooms.iter().position(|room| room.map == MAP).context("缺少剧情前置房")?;
    let room = &d.rooms[room_index];
    assert_eq!(room.cell, [3, 0]);
    assert_eq!(room.monsters.iter().map(|m| (m.ordinal, m.template)).collect::<Vec<_>>(), [
        (0, 109015765), (1, 75099), (2, 109016067), (3, 109016061),
        (4, 109016060), (5, 109016168), (6, 109015766),
    ]);
    assert!(room.monsters[0].boss && !room.monsters[0].nonblocking);
    assert!(room.monsters[1].cinematic_retirement && room.monsters[2..6].iter().all(|m| m.nonblocking));
    assert_eq!(room.post_boss_retirement, Some(6));
    assert!(room.monsters[6].cinematic_retirement && !room.monsters[6].nonblocking);

    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&DUNGEON.to_le_bytes());
    entry[4] = 2;
    entry[16..20].copy_from_slice(&u32::from(QUEST).to_le_bytes());
    let mut door = [0; 118];
    door[..2].copy_from_slice(&[3, 1]);
    let enter = |s: &mut Session| -> Result<Vec<wire::Packet>> {
        s.loc = Location::new(d.town, d.area, 1, 1);
        app.dispatch(s, 15, &d.selection.to_le_bytes(), 102)?;
        app.dispatch(s, 16, &entry, 102)
    };
    let state = || -> Result<_> {
        let role = app.db.get(hero)?;
        Ok((app.db.assets(hero)?, role.level, role.experience, app.db.progress(hero, quest_progress_id(QUEST))?))
    };
    let report = |key: u16, reward: bool| {
        let mut body = vec![0; if reward { 88 } else { 74 }];
        body[..4].copy_from_slice(&u32::from(key).to_le_bytes());
        if reward {
            body[4..6].copy_from_slice(&hero.to_le_bytes());
            body[30] = 1;
        } else {
            body[4..6].fill(255);
            body[68] = 7;
        }
        body
    };
    let check_door = |packets: &[wire::Packet]| -> Result<()> {
        assert_eq!(packets[0], wire::a(45, [1]));
        let map = packets.iter().find(|p| p.kind == 0 && p.id == 29).context("过门缺少目标地图")?;
        assert_eq!((map.body[..2].to_vec(), wire::u32at(&map.body, 32)?), (vec![3, 1], 100009062));
        Ok(())
    };

    for (confirm_exit, reload) in [(false, false), (false, true), (true, true)] {
        enter(&mut s)?;
        reach_room(&app, &mut s, d, room_index)?;
        let run = s.solo.as_ref().unwrap();
        assert_eq!((run.current_map(), run.difficulty, run.keys().len()), (MAP, 2, 7));
        let keys = run.keys().to_vec();
        let before_boss = s.solo.clone();
        let before_award = state()?;
        assert!(app.dispatch(&mut s, 45, &door, 102).is_err());
        assert_eq!(s.solo, before_boss);
        assert_eq!(app.db.solo_run(hero, DUNGEON)?, before_boss);
        assert_eq!(state()?, before_award);
        if !reload {
            // 原生退场影片以首领归零为条件。提前报告不能记作影片已经完成。
            assert!(app.dispatch(&mut s, 39, &report(keys[6], false), 102).is_err());
            assert_eq!(s.solo, before_boss);
            assert_eq!(app.db.solo_run(hero, DUNGEON)?, before_boss);
            assert_eq!(state()?, before_award);
        }

        let boss = app.dispatch(&mut s, 39, &report(keys[0], true), 102)?;
        assert_eq!(boss[0], wire::a(39, [1]));
        assert_eq!(wire::u16at(&boss[1].body, 0)?, keys[0]);
        assert!(!boss.iter().any(|p| p.kind == 0 && p.id == 31));
        assert!(s.solo.as_ref().unwrap().defeated_actor(keys[0]));
        let after_boss = s.solo.clone();
        let after_award = state()?;

        // 演出目标的带奖励报告不能替代随后合法的无奖励退场。
        assert!(app.dispatch(&mut s, 39, &report(keys[6], true), 102).is_err());
        assert_eq!(s.solo, after_boss);
        assert_eq!(app.db.solo_run(hero, DUNGEON)?, after_boss);
        assert_eq!(state()?, after_award);
        for _ in 0..2 {
            let expected = [wire::a(39, [1]), wire::solo::monster_drops(hero, keys[1], &[], &app.resources.items)?];
            assert_eq!(app.dispatch(&mut s, 39, &report(keys[1], false), 102)?, expected);
            assert_eq!(state()?, after_award);
        }
        // 阵营0的四个对象均无需作为门的击杀条件，且任何报告都不能产生收益。
        for &key in &keys[2..6] {
            let before = s.solo.clone();
            assert!(app.dispatch(&mut s, 39, &report(key, true), 102).is_err());
            if let Ok(reply) = app.dispatch(&mut s, 39, &report(key, false), 102) {
                assert_eq!(reply, [wire::a(39, [1]), wire::solo::monster_drops(hero, key, &[], &app.resources.items)?]);
            }
            assert_eq!(s.solo, before);
            assert_eq!(app.db.solo_run(hero, DUNGEON)?, before);
            assert_eq!(state()?, after_award);
        }

        if confirm_exit {
            let empty = wire::solo::monster_drops(hero, keys[6], &[], &app.resources.items)?;
            let expected = [wire::a(39, [1]), empty];
            assert_eq!(app.dispatch(&mut s, 39, &report(keys[6], false), 102)?, expected);
            assert!(s.solo.as_ref().unwrap().defeated_actor(keys[6]));
            let saved = s.solo.clone();
            assert_eq!(app.db.solo_run(hero, DUNGEON)?, saved);
            assert_eq!(app.dispatch(&mut s, 39, &report(keys[6], false), 102)?, expected);
            assert_eq!(app.db.solo_run(hero, DUNGEON)?, saved);
            assert_eq!(s.solo, saved);
            assert_eq!(state()?, after_award);
        }
        let before_reload = s.solo.clone().unwrap();
        assert_eq!(before_reload.defeated_actor(keys[6]), confirm_exit);
        if reload {
            s = login(&app, 11, 1).0;
            let resumed = enter(&mut s)?;
            let map = resumed.iter().find(|p| p.kind == 0 && p.id == 29).context("重选缺少原图")?;
            assert_eq!((wire::u32at(&map.body, 32)?, map.body[36]), (MAP, 7));
            assert_eq!(map.body[37..37 + 7 * 22].chunks_exact(22).map(|row| row[21]).collect::<Vec<_>>(), [0, 1, 1, 1, 1, 1, 0]);
            let loaded = app.dispatch(&mut s, 37, &[], 102)?;
            let run = s.solo.as_ref().unwrap();
            assert_eq!((run.id, run.current_map(), run.keys()), (before_reload.id, MAP, keys.as_slice()));
            assert!(run.defeated_actor(keys[0]));
            assert_eq!(run.defeated_actor(keys[6]), confirm_exit);
            assert!(loaded.iter().any(|p| p.kind == 0 && p.id == 38 && wire::u16at(&p.body, 0).ok() == Some(keys[0])));
            let empty = wire::solo::monster_drops(hero, keys[6], &[], &app.resources.items)?;
            assert_eq!(loaded.contains(&empty), confirm_exit);
            assert_eq!(app.db.solo_run(hero, DUNGEON)?.as_ref(), Some(run));
            assert_eq!(state()?, after_award);
        }

        let before_door = s.solo.clone();
        let result = app.dispatch(&mut s, 45, &door, 102);
        if confirm_exit {
            check_door(&result.context("合法无奖励退场后仍无法过门")?)?;
        } else {
            assert!(result.is_err(), "未确认序号6退场即能通过剧情房间");
            assert_eq!(s.solo, before_door);
            assert_eq!(app.db.solo_run(hero, DUNGEON)?, before_door);
        }
        assert_eq!(state()?, after_award);
        app.dispatch(&mut s, 42, &[], 102)?;
        assert!(app.db.solo_run(hero, DUNGEON)?.is_none());
    }
    Ok(())
}

#[test]
#[ignore = "需要原生任务资源，核对 13473 五名独立敌人与同模板随从"]
fn v50_story_13473_keeps_the_first_five_enemies_separate() -> Result<()> {
    clear_airship(13473, 100002918, 100005825, &[17], 5, 13476)
}

#[test]
#[ignore = "需要原生任务资源，核对 13483 六名随从的战斗迟报"]
fn v50_story_13483_retires_six_without_a_second_reward() -> Result<()> {
    clear_airship(13483, 100002928, 100005905, &[13, 14, 15, 16, 17, 18], 0, 13485)
}

fn clear_airship(id: u16, dungeon: u32, map: u32, group: &[u32], early: usize, next: u16) -> Result<()> {
    let (app, mut s) = story_start_from(id, 109, 3, None)?;
    let (d, _, _) = enter_battle(&app, &mut s, id, dungeon)?;
    reach_room(&app, &mut s, d, d.rooms.len() - 1)?;
    let run = s.solo.as_ref().unwrap();
    let room = &d.rooms[run.room];
    assert_eq!(run.current_map(), map);
    assert_eq!(room.boss_retirements, group);
    assert!(room.monsters[6].boss && room.monsters[6].nonblocking);
    let display = run.keys()[6];
    let combat = run.keys()[5];
    let hero = s.selected.unwrap();
    let (reports, refused): (&[u32], &[u32]) = match id {
        13473 => (&[10, 9, 8, 11, 6], &[8, 9, 10, 11]),
        13483 => (&[11, 10, 9, 8, 7, 12, 6], &[6]),
        _ => unreachable!(),
    };
    let check_actors = |s: &mut Session, settled: bool| -> Result<()> {
        let before = s.solo.clone().unwrap();
        assert_eq!(before.settled, settled);
        let state = || -> Result<_> {
            Ok((app.db.solo_run(hero, d.id)?, app.db.assets(hero)?, json!(app.db.get(hero)?),
                app.db.progress(hero, quest_progress_id(id))?))
        };
        let saved = state()?;
        for &ordinal in reports {
            if settled && refused.contains(&ordinal) {
                reject_scripted_actor(&app, s, d, ordinal)?;
            } else {
                let actor = &room.monsters[ordinal as usize];
                assert!(actor.nonblocking && actor.cinematic_retirement);
                let key = before.keys()[ordinal as usize];
                let empty = wire::solo::monster_drops(hero, key, &[], &app.resources.items)?;
                assert_eq!(defeat_actor(&app, s, key, actor)?, [wire::a(39, [1]), empty]);
            }
        }
        assert_eq!(state()?, saved);
        assert_eq!(s.solo.as_ref(), Some(&before));
        Ok(())
    };
    query_combat_boss(&app, &mut s, combat, false)?;
    check_actors(&mut s, false)?;
    verify_group_retirement(&app, &mut s, d, 5, early, group.len())?;
    query_combat_boss(&app, &mut s, combat, true)?;
    assert!(!s.solo.as_ref().unwrap().defeated_actor(display));
    check_actors(&mut s, false)?;
    app.dispatch(&mut s, 46, &[], 103)?;
    check_actors(&mut s, true)?;
    app.dispatch(&mut s, 71, &[0, 0], 104)?;
    check_actors(&mut s, true)?;
    command(&app, &mut s, 33, id, &[0; 5])?;
    app.dispatch(&mut s, 69, &[], 104)?;
    app.dispatch(&mut s, 70, &[], 104)?;
    check_actors(&mut s, true)?;
    command(&app, &mut s, 34, id, &[255, 255, 1, 0, 255, 255])?;
    command(&app, &mut s, 31, next, &[])?;
    assert!(s.at_solo_result());
    assert!(app.db.progress(hero, quest_progress_id(id))?.claimed);
    assert!(app.db.progress(hero, quest_progress_id(next))?.accepted);
    Ok(())
}

fn clear_escort(
    id: u16, dungeon: u32, map: u32, boss: usize, group: &[u32], actors: &[usize], next: u16,
) -> Result<()> {
    let level = if id >= 13438 { 109 } else { 106 };
    let (app, mut s) = story_start_from(id, level, 3, None)?;
    let (d, _, _) = enter_battle(&app, &mut s, id, dungeon)?;
    reach_room(&app, &mut s, d, d.rooms.len() - 1)?;
    let run = s.solo.as_ref().unwrap();
    let room = &d.rooms[run.room];
    assert_eq!(run.current_map(), map);
    assert_eq!(room.boss_retirements, group);
    let extras = run.keys().iter().copied().zip(&room.monsters)
        .filter_map(|(k, m)| m.nonblocking.then_some(k)).collect::<Vec<_>>();
    let opening = matches!(id, 13134 | 13438 | 13462 | 13480);
    let early = match id { 13462 => 1, 13480 => 3, _ => 0 };
    let display = !opening && !actors.is_empty();
    let has_display_boss = !matches!(id, 13134 | 13438 | 13441);
    assert_eq!(actors.iter().filter(|&&i| room.monsters[i].boss).count(), usize::from(has_display_boss));
    if id == 13147 {
        assert_eq!(room.monsters[boss].template, room.monsters[6].template);
    }
    let check_exit = |s: &mut Session| -> Result<()> {
        let before = s.solo.clone().unwrap();
        let hero = s.selected.unwrap();
        let assets = app.db.assets(hero)?;
        let progress = app.db.progress(hero, quest_progress_id(id))?;
        for &actor in actors {
            let display = &room.monsters[actor];
            assert!(display.nonblocking && display.cinematic_retirement);
            let key = before.keys()[actor];
            let expected = wire::solo::monster_drops(hero, key, &[], &app.resources.items)?;
            assert_eq!(defeat_actor(&app, s, key, display)?, [wire::a(39, [1]), expected]);
            assert_eq!(s.solo.as_ref(), Some(&before));
        }
        assert_eq!(app.db.assets(hero)?, assets);
        assert_eq!(app.db.progress(hero, quest_progress_id(id))?, progress);
        Ok(())
    };
    if matches!(id, 13133 | 13147) {
        // 普通演员的确认不能推进战斗，即使它与战斗首领同模板。
        let actor = if id == 13133 { 3 } else { 6 };
        let actor_key = run.keys()[actor];
        let before = s.solo.clone();
        let exit = defeat_actor(&app, &mut s, actor_key, &room.monsters[actor])?;
        assert_eq!(exit, [wire::a(39, [1]),
            wire::solo::monster_drops(s.selected.unwrap(), actor_key, &[], &app.resources.items)?]);
        assert_eq!(s.solo, before);
    }
    if opening {
        check_exit(&mut s)?;
        assert!(s.solo.as_ref().unwrap().cleared.is_none());
    }
    let combat = s.solo.as_ref().unwrap().keys()[boss];
    query_combat_boss(&app, &mut s, combat, false)?;
    verify_group_retirement(&app, &mut s, d, boss, early, group.len())?;
    query_combat_boss(&app, &mut s, combat, true)?;
    assert!(extras.iter().all(|k| !s.solo.as_ref().unwrap().defeated_actor(*k)));
    if !display {
        return settle_and_continue_story(&app, &mut s, id, next);
    }
    app.dispatch(&mut s, 46, &[], 103)?;
    app.dispatch(&mut s, 71, &[0, 0], 104)?;
    if matches!(id, 13146 | 13147 | 13439) {
        check_exit(&mut s)?;
    }
    app.dispatch(&mut s, 69, &[], 104)?;
    app.dispatch(&mut s, 70, &[], 104)?;
    check_exit(&mut s)?;
    if id == 13133 {
        let hero = s.selected.unwrap();
        let progress = app.db.progress(hero, quest_progress_id(id))?;
        reject_scripted_actor(&app, &mut s, d, 3)?;
        assert_eq!(app.db.progress(hero, quest_progress_id(id))?, progress);
    }
    command(&app, &mut s, 33, id, &[0; 5])?;
    command(&app, &mut s, 34, id, &[255, 255, 1, 0, 255, 255])?;
    command(&app, &mut s, 31, next, &[])?;
    assert!(s.at_solo_result());
    Ok(())
}

fn verify_group_retirement(
    app: &App, s: &mut Session, d: &SoloDungeon, boss: usize, early: usize, count: usize,
) -> Result<()> {
    let hero = s.selected.unwrap();
    let mut actors = targets(app, s);
    assert_eq!(actors.len(), early + 1 + count);
    let index = actors.iter().position(|(_, m)| m.ordinal as usize == boss).context("缺少战斗首领")?;
    let (key, actor) = actors.remove(index);
    for &(other, target) in &actors[..early] {
        defeat_actor(app, s, other, target)?;
    }
    assert!(actor.boss && actor.ordinal as usize == boss);
    let clear = defeat_actor(app, s, key, actor)?;
    assert_eq!(clear[0], wire::a(39, [1]));
    assert!(clear.len() >= count + 4, "缺少随从退场或清场通知");
    let drops = &clear[1..count + 2];
    assert!(drops.iter().all(|p| p.kind == 0 && p.id == 38));
    assert_eq!(wire::u16at(&drops[0].body, 0)?, key);
    assert_eq!(clear[count + 2], wire::solo::boss_status(key, true));
    assert_eq!((clear[count + 3].kind, clear[count + 3].id), (0, 31));
    assert!(!clear[count + 4..].iter().any(|p| p.kind == 0 && matches!(p.id, 31 | 38)));
    let state = || -> Result<_> {
        Ok((app.db.solo_run(hero, d.id)?, app.db.assets(hero)?, json!(app.db.get(hero)?),
            app.db.progress(hero, quest_progress_id(d.story_quest().unwrap().try_into()?))?))
    };
    let saved = state()?;
    assert_eq!(s.solo, saved.0);
    let run = s.solo.as_ref().unwrap();
    assert!(run.cleared.is_some() && run.defeated_actor(key) && actors.iter().all(|(key, _)| run.defeated_actor(*key)));
    for (&(other, target), drop) in actors[early..].iter().zip(&drops[1..]) {
        let empty = wire::solo::monster_drops(hero, other, &[], &app.resources.items)?;
        assert_eq!(*drop, empty);
        if matches!(d.id, 100002918 | 100002928) {
            // 随从的战斗上报可能在首领清场后才到达，仍只确认一次空掉落。
            assert_eq!(defeat_actor(app, s, other, target)?, [wire::a(39, [1]), empty]);
            continue;
        }
        let mut report = [0; 70];
        report[..4].copy_from_slice(&u32::from(other).to_le_bytes());
        report[4..6].fill(255);
        assert_eq!(app.dispatch(s, 39, &report, 102)?, [wire::a(39, [1]), empty]);
    }
    assert_eq!(state()?, saved);
    assert_eq!(s.solo, saved.0);
    Ok(())
}

#[test]
#[ignore = "需要原生任务资源，核对 13115 开场换图、四个随从撤场和结算交付"]
fn v50_story_13115_leaves_the_opening_and_retires_four_once() -> Result<()> {
    clear_13115(3, 4)
}

#[test]
#[ignore = "需要原生任务资源，核对 13115 先击败首领时七名随从全部撤场"]
fn v50_story_13115_retires_all_followers_when_the_boss_falls_first() -> Result<()> {
    clear_13115(0, 7)
}

fn clear_13115(early: usize, count: usize) -> Result<()> {
    let (app, mut s) = story_start_from(13115, 105, 3, None)?;
    let (d, _, _) = enter_battle(&app, &mut s, 13115, 100002771)?;
    app.dispatch(&mut s, 37, &[], 102)?;
    let run = s.solo.as_ref().unwrap();
    assert_eq!(run.current_map(), 100005058);
    assert!(targets(&app, &s).is_empty());
    let mut action = [0; 11];
    action[..2].copy_from_slice(&d.rooms[run.room].cell);
    action[10] = 1;
    let moved = app.dispatch(&mut s, 45, &action, 102)?;
    assert_eq!(wire::u32at(&moved[1].body, 32)?, 100004698);
    app.dispatch(&mut s, 37, &[], 102)?;
    cross_story_doors(&app, &mut s, d, 100004698, [4, 6, 9, 8, 9, 8, 9])?;
    verify_group_retirement(&app, &mut s, d, 3, early, count)?;
    settle_and_continue_story(&app, &mut s, 13115, 13116)
}

#[test]
#[ignore = "需要原生任务资源，核对 13121 七个战斗目标、五个演出对象和末房六名随从"]
fn v50_story_13121_distinguishes_background_actors_from_boss_followers() -> Result<()> {
    let (app, mut s) = story_start_from(13121, 106, 3, None)?;
    let (d, _, _) = enter_battle(&app, &mut s, 13121, 100002775)?;
    let route = path(d)?;
    assert_eq!(route.len(), 8);
    reach_room(&app, &mut s, d, route[1])?;
    for (key, actor) in targets(&app, &s) {
        defeat_actor(&app, &mut s, key, actor)?;
    }
    let mut door = [0; 11];
    door[..2].copy_from_slice(&d.rooms[route[2]].cell);
    let enter = app.dispatch(&mut s, 45, &door, 102)?;
    let map = enter.iter().find(|p| p.id == 29 && p.kind == 0).context("缺少第三房")?;
    app.dispatch(&mut s, 37, &[], 102)?;
    assert_eq!((wire::u32at(&map.body, 32)?, map.body[36]), (100004732, 12));
    let actors = targets(&app, &s);
    assert_eq!(actors.len(), 7);
    let same = &d.rooms[route[2]].monsters;
    assert_eq!(same[8].template, same[9].template);
    assert!(!same[8].nonblocking && same[9].nonblocking);
    door[..2].copy_from_slice(&d.rooms[route[3]].cell);
    for ordinal in [3, 5, 8, 1, 4, 2, 6] {
        if ordinal == 6 {
            assert!(app.dispatch(&mut s, 45, &door, 102).is_err());
        }
        let &(key, actor) = actors.iter().find(|(_, a)| a.ordinal == ordinal).unwrap();
        defeat_actor(&app, &mut s, key, actor)?;
    }
    for ordinal in [0, 7, 9, 10, 11] {
        check_background_exit(&app, &mut s, d, map, ordinal)?;
    }
    let next = app.dispatch(&mut s, 45, &door, 102)?;
    assert_eq!(next[0], wire::a(45, [1]));
    assert_eq!(wire::u32at(&next[1].body, 32)?, 100004733);
    assert_eq!(app.db.solo_run(s.selected.unwrap(), d.id)?, s.solo);
    for (&index, count) in route[4..].iter().zip([9, 10, 10, 9]) {
        app.dispatch(&mut s, 37, &[], 102)?;
        let actors = targets(&app, &s);
        assert_eq!(actors.len(), count);
        for (key, actor) in actors {
            defeat_actor(&app, &mut s, key, actor)?;
        }
        door[..2].copy_from_slice(&d.rooms[index].cell);
        app.dispatch(&mut s, 45, &door, 102)?;
    }
    app.dispatch(&mut s, 37, &[], 102)?;
    verify_group_retirement(&app, &mut s, d, 0, 0, 6)?;
    settle_and_continue_story(&app, &mut s, 13121, 13124)
}

#[test]
#[ignore = "需要原生任务资源，核对 13140 开场切层和五名随从退场"]
fn v50_story_13140_uses_the_opening_layer_before_the_boss_group() -> Result<()> {
    clear_after_opening(13140, 100002791, 100004858, 100005060, 100004865, 13141)
}

#[test]
#[ignore = "需要原生任务资源，核对 13150 开场切回原图和五名随从退场"]
fn v50_story_13150_returns_to_the_original_map_before_the_boss_group() -> Result<()> {
    clear_after_opening(13150, 100002800, 100005061, 100004930, 100004937, 13152)
}

fn clear_after_opening(id: u16, dungeon: u32, first: u32, battle: u32, end: u32, next: u16) -> Result<()> {
    let (app, mut s) = story_start_from(id, 107, 3, None)?;
    let (d, _, _) = enter_battle(&app, &mut s, id, dungeon)?;
    app.dispatch(&mut s, 37, &[], 102)?;
    let run = s.solo.as_ref().unwrap();
    assert_eq!(run.current_map(), first);
    assert!(targets(&app, &s).is_empty());
    let mut opening = [0; 11];
    opening[..2].copy_from_slice(&d.rooms[run.room].cell);
    opening[10] = 1;
    let moved = app.dispatch(&mut s, 45, &opening, 102)?;
    assert_eq!(wire::u32at(&moved[1].body, 32)?, battle);
    assert_eq!(s.solo.as_ref().unwrap().current_map(), battle);
    reach_room(&app, &mut s, d, d.rooms.len() - 1)?;
    assert_eq!(s.solo.as_ref().unwrap().current_map(), end);
    verify_group_retirement(&app, &mut s, d, 0, 0, 5)?;
    settle_and_continue_story(&app, &mut s, id, next)
}

#[test]
#[ignore = "需要原生任务资源，核对 13152 不使用首领随从联动"]
fn v50_story_13152_waits_for_separate_kills_and_the_last_boss() -> Result<()> {
    let (app, mut s) = story_start_from(13152, 107, 3, None)?;
    let (d, _, _) = enter_battle(&app, &mut s, 13152, 100002802)?;
    reach_room(&app, &mut s, d, d.rooms.len() - 1)?;
    let run = s.solo.as_ref().unwrap();
    assert_eq!(run.current_map(), 100004953);
    assert!(d.rooms[run.room].boss_retirements.is_empty());
    let group = targets(&app, &s);
    assert_eq!(group.len(), 5);
    for (i, (key, actor)) in group.into_iter().enumerate() {
        assert_eq!(actor.boss, i == 4);
        let result = defeat_actor(&app, &mut s, key, actor)?;
        assert_eq!(result.iter().filter(|p| p.kind == 0 && p.id == 38).count(), 1);
        assert_eq!(result.iter().any(|p| p.kind == 0 && p.id == 31), i == 4);
    }
    settle_and_continue_story(&app, &mut s, 13152, 13153)
}

#[test]
#[ignore = "需要原生任务资源，核对 12954 先击败两名普通敌人后的末房退场"]
fn v50_story_12954_retires_two_after_the_first_pair() -> Result<()> {
    clear_with_early_kills(12954, 100002845, 100005273, 2, 2, 12956)
}

#[test]
#[ignore = "需要原生任务资源，核对 12970 同模板普通敌人与首领的退场顺序"]
fn v50_story_12970_distinguishes_the_same_template_from_the_boss() -> Result<()> {
    clear_with_early_kills(12970, 100002861, 100005401, 1, 3, 12971)
}

#[test]
#[ignore = "需要原生任务资源，核对 13456 先击败一名普通敌人后的七名随从"]
fn v50_story_13456_retires_seven_after_the_first_enemy() -> Result<()> {
    clear_with_early_kills(13456, 100002901, 100005689, 1, 7, 13458)
}

#[test]
#[ignore = "需要原生任务资源，核对 13467 先击败两名普通敌人后的五名随从退场"]
fn v50_story_13467_retires_five_after_the_first_pair() -> Result<()> {
    clear_with_early_kills(13467, 100002912, 100005777, 2, 5, 13469)
}

#[test]
#[ignore = "需要原生任务资源，核对 13471 首领与六名随从退场"]
fn v50_story_13471_retires_six_escorts_with_the_boss() -> Result<()> {
    clear_with_early_kills(13471, 100002916, 100005809, 0, 6, 13473)
}

#[test]
#[ignore = "需要原生任务资源，核对 13477 先击败一名普通敌人后的两名随从退场"]
fn v50_story_13477_retires_two_after_the_first_enemy() -> Result<()> {
    clear_with_early_kills(13477, 100002922, 100005857, 1, 2, 13479)
}

#[test]
#[ignore = "需要原生任务资源，核对 13481 首领与三名随从退场"]
fn v50_story_13481_retires_three_escorts_with_the_boss() -> Result<()> {
    clear_with_early_kills(13481, 100002926, 100005889, 0, 3, 13483)
}

fn clear_with_early_kills(id: u16, dungeon: u32, map: u32, early: usize, count: usize, next: u16) -> Result<()> {
    let (app, mut s) = story_start_from(id, 109, 3, None)?;
    let (d, _, _) = enter_battle(&app, &mut s, id, dungeon)?;
    reach_room(&app, &mut s, d, d.rooms.len() - 1)?;
    let run = s.solo.as_ref().unwrap();
    assert_eq!(run.current_map(), map);
    let first = early as u32 + 1;
    assert!(d.rooms[run.room].boss_retirements.iter().copied().eq(first..first + count as u32));
    if id == 12970 {
        let actors = targets(&app, &s);
        assert_eq!(actors[0].1.template, actors[1].1.template);
        assert!(!actors[0].1.boss && actors[1].1.boss);
    }
    verify_group_retirement(&app, &mut s, d, early, early, count)?;
    settle_and_continue_story(&app, &mut s, id, next)
}

#[test]
#[ignore = "需要原生任务资源，核对 12970 同模板的普通敌人不能被首领替代"]
fn v50_story_12970_keeps_the_first_enemy_when_the_boss_falls_early() -> Result<()> {
    let (app, mut s) = story_start_from(12970, 109, 3, None)?;
    let (d, _, _) = enter_battle(&app, &mut s, 12970, 100002861)?;
    reach_room(&app, &mut s, d, d.rooms.len() - 1)?;
    let targets = targets(&app, &s);
    let (first, normal) = targets[0];
    let (key, boss) = targets[1];
    assert_eq!(normal.template, boss.template);
    let reply = defeat_actor(&app, &mut s, key, boss)?;
    assert!(!reply.iter().any(|p| p.kind == 0 && p.id == 31));
    let run = s.solo.as_ref().unwrap();
    assert!(!run.defeated_actor(first) && run.cleared.is_none());
    assert!(targets[1..].iter().all(|(key, _)| run.defeated_actor(*key)));
    let finish = defeat_actor(&app, &mut s, first, normal)?;
    assert_eq!(finish.iter().filter(|p| p.kind == 0 && p.id == 31).count(), 1);
    Ok(())
}

fn query_combat_boss(app: &App, s: &mut Session, key: u16, cleared: bool) -> Result<()> {
    let mut report = [0; 39];
    report[..2].copy_from_slice(&s.selected.unwrap().to_le_bytes());
    report[2..4].copy_from_slice(&key.to_le_bytes());
    let before = s.solo.clone();
    assert_eq!(app.dispatch(s, 117, &report, 102)?, [wire::solo::boss_status(key, cleared)]);
    assert_eq!(s.solo, before);
    Ok(())
}

#[test]
#[ignore = "需要原生任务资源，核对 13124 战斗首领与演出首领分离、随从撤场和直接交付"]
fn v50_story_13124_retires_only_the_combat_group_and_claims_after_clear() -> Result<()> {
    let (app, mut s) = story_start_from(13124, 106, 3, None)?;
    let (d, _, _) = enter_battle(&app, &mut s, 13124, 100002777)?;
    let hero = s.selected.unwrap();
    app.dispatch(&mut s, 37, &[], 102)?;
    cross_story_doors(&app, &mut s, d, 100004746, [5, 7, 7, 9, 7, 7, 12])?;
    let run = s.solo.as_ref().unwrap();
    let room = &d.rooms[run.room];
    assert_eq!((run.current_map(), room.monsters.len()), (100004753, 9));
    let actors = targets(&app, &s);
    assert_eq!(actors.iter().map(|(_, m)| m.ordinal).collect::<Vec<_>>(), [0, 1, 4, 5]);
    let (key, boss) = actors[0];
    assert!(boss.boss && !boss.cinematic_retirement);
    let others: Vec<_> = run.keys().iter().copied().zip(&room.monsters)
        .filter_map(|(k, m)| m.nonblocking.then_some(k)).collect();
    assert_eq!(others.len(), 5);
    query_combat_boss(&app, &mut s, key, false)?;
    verify_group_retirement(&app, &mut s, d, 0, 0, 3)?;
    query_combat_boss(&app, &mut s, key, true)?;
    assert!(others.iter().all(|k| !s.solo.as_ref().unwrap().defeated_actor(*k)));
    let progress = || app.db.progress(hero, quest_progress_id(13124));
    app.dispatch(&mut s, 46, &[], 103)?;
    assert_eq!(progress()?.completed, 1);
    for (op, body) in [(71, &[0, 0][..]), (69, &[]), (70, &[])] {
        let reply = app.dispatch(&mut s, op, body, 104)?;
        assert!(reply.iter().any(|p| p.kind == 1 && p.id == op && p.body.first() == Some(&1)));
    }
    command(&app, &mut s, 34, 13124, &[255, 255, 1, 0, 255, 255])?;
    command(&app, &mut s, 31, 13126, &[])?;
    assert!(s.at_solo_result() && progress()?.claimed);
    assert!(app.db.progress(hero, quest_progress_id(13126))?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要原生任务资源，核对 13126 八个过场对象退场后仍须击败战斗首领"]
fn v50_story_13126_waits_for_the_boss_after_eight_cinematic_reports() -> Result<()> {
    let (app, mut s) = story_start_from(13126, 106, 3, None)?;
    let (d, _, _) = enter_battle(&app, &mut s, 13126, 100002780)?;
    let route = path(d)?;
    assert_eq!(route.len(), 8);
    reach_room(&app, &mut s, d, route[6])?;
    for (key, actor) in targets(&app, &s) {
        defeat_actor(&app, &mut s, key, actor)?;
    }
    let mut door = [0; 11];
    door[..2].copy_from_slice(&d.rooms[route[7]].cell);
    let enter = app.dispatch(&mut s, 45, &door, 102)?;
    let map = enter.iter().find(|p| p.id == 29 && p.kind == 0).context("缺少末房")?;
    assert_eq!((wire::u32at(&map.body, 32)?, map.body[36]), (100004777, 9));
    app.dispatch(&mut s, 37, &[], 102)?;
    for ordinal in [0, 1, 3, 8, 4, 2, 7, 6] {
        check_background_exit(&app, &mut s, d, map, ordinal)?;
    }
    let [(key, boss)] = targets(&app, &s)[..] else { anyhow::bail!("末房应有唯一战斗目标") };
    assert!(boss.boss && boss.ordinal == 5 && !boss.cinematic_retirement);
    assert!(app.dispatch(&mut s, 46, &[], 103).is_err());
    let clear = defeat_actor(&app, &mut s, key, boss)?;
    assert_eq!(clear[0], wire::a(39, [1]));
    assert_eq!(clear[2], wire::solo::boss_status(key, true));
    assert_eq!(clear[3], wire::solo::cleared());
    assert_eq!(clear.iter().filter(|p| p.kind == 0 && p.id == 38).count(), 1);
    query_combat_boss(&app, &mut s, key, true)?;
    settle_and_continue_story(&app, &mut s, 13126, 13128)
}

#[test]
#[ignore = "需要原生任务资源，核对 13128 同格切换前后的对象身份和退场报告"]
fn v50_story_13128_rejects_only_the_actor_retired_before_the_layer_change() -> Result<()> {
    finish_13128(false)
}

#[test]
#[ignore = "需要原生任务资源，核对 13128 切层前后重选和上层迟到报告"]
fn v50_story_13128_resumes_each_layer_with_its_own_actor_keys() -> Result<()> {
    finish_13128(true)
}

fn finish_13128(rejoin: bool) -> Result<()> {
    let (app, mut s) = story_start_from(13128, 106, 3, None)?;
    let (d, entry, _) = enter_battle(&app, &mut s, 13128, 100002781)?;
    let hero = s.selected.unwrap();
    let resume = |s: &mut Session| -> Result<()> {
        if rejoin {
            let before = s.solo.clone();
            *s = login(&app, 11, 1).0;
            s.loc = Location::new(d.town, d.area, 1, 1);
            app.dispatch(s, 15, &d.selection.to_le_bytes(), 102)?;
            app.dispatch(s, 16, &entry, 102)?;
            app.dispatch(s, 37, &[], 102)?;
            assert_eq!(s.solo, before);
            assert_eq!(app.db.solo_run(hero, d.id)?, before);
        }
        Ok(())
    };
    let route = path(d)?;
    assert_eq!(route.len(), 8);
    reach_room(&app, &mut s, d, route[6])?;
    for (key, actor) in targets(&app, &s) {
        defeat_actor(&app, &mut s, key, actor)?;
    }
    let mut door = [0; 11];
    door[..2].copy_from_slice(&d.rooms[route[7]].cell);
    let enter = app.dispatch(&mut s, 45, &door, 102)?;
    let map = enter.iter().find(|p| p.kind == 0 && p.id == 29).context("缺少原图")?;
    assert_eq!((wire::u32at(&map.body, 32)?, map.body[36]), (100004785, 4));
    app.dispatch(&mut s, 37, &[], 102)?;
    let [(key, boss)] = targets(&app, &s)[..] else { anyhow::bail!("原图应有唯一战斗目标") };
    let room = &d.rooms[route[7]];
    assert!(boss.boss && boss.ordinal == 0 && !boss.cinematic_retirement);
    assert_eq!([map.body[58], map.body[80], map.body[102], map.body[124]], [0, 1, 1, 1]);
    assert_eq!(&*room.scripted_retirements, &[(100004785, 2)]);
    check_background_exit(&app, &mut s, d, map, 2)?;
    door[10] = 1;
    let mut pending = s.solo.clone().unwrap();
    assert!(!pending.switch_layer(d, room.cell)?);
    assert_eq!(pending.current_map(), room.map);
    let reply = defeat_actor(&app, &mut s, key, boss)?;
    assert_eq!(reply[0], wire::a(39, [1]));
    assert_eq!((reply[1].id, wire::u16at(&reply[1].body, 0)?), (38, key));
    assert!(!reply.iter().any(|p| p.kind == 0 && matches!(p.id, 29 | 31)));
    let original = s.solo.as_ref().unwrap();
    let old_key = original.keys()[2];
    let (_, drops) = original.defeated().find(|(k, _)| *k == key).context("缺少原图首领记录")?;
    assert_eq!(reply[1], wire::solo::monster_drops(hero, key, &drops, &app.resources.items)?);
    resume(&mut s)?;
    let state = || app.db.progress(hero, quest_progress_id(13128));
    let before = state()?;
    assert_eq!(before.completed, 0);
    reject_scripted_actor(&app, &mut s, d, 2)?;
    check_background_exit(&app, &mut s, d, map, 1)?;
    assert_eq!(state()?, before);
    let moved = app.dispatch(&mut s, 45, &door, 102)?;
    assert_eq!(moved[0], wire::a(45, [1]));
    let next = &moved[1].body;
    assert_eq!((wire::u32at(next, 32)?, next[36]), (100005059, 3));
    assert_eq!([next[58], next[80], next[102]], [0, 1, 0]);
    app.dispatch(&mut s, 37, &[], 102)?;
    resume(&mut s)?;
    let active = s.solo.clone();
    assert!(!active.as_ref().unwrap().keys().contains(&old_key));
    assert!(defeat_actor(&app, &mut s, old_key, &room.monsters[2]).is_err());
    assert_eq!(s.solo, active);
    assert_eq!(app.db.solo_run(hero, d.id)?, active);
    let [(actor_key, actor), (boss_key, last)] = targets(&app, &s)[..] else {
        anyhow::bail!("末层应保留两个独立目标")
    };
    assert!(actor.ordinal == 0 && actor.cinematic_retirement && !actor.boss);
    assert_eq!(actor.template, room.monsters[2].template);
    assert!(last.ordinal == 2 && last.boss && !last.cinematic_retirement);
    let empty = wire::solo::monster_drops(hero, actor_key, &[], &app.resources.items)?;
    assert_eq!(defeat_actor(&app, &mut s, actor_key, actor)?, [wire::a(39, [1]), empty]);
    assert!(app.dispatch(&mut s, 46, &[], 102).is_err());
    let mut report = [0; 74];
    report[..4].copy_from_slice(&u32::from(boss_key).to_le_bytes());
    report[4..6].fill(255);
    let clear = app.dispatch(&mut s, 39, &report, 102)?;
    assert_eq!(clear[0], wire::a(39, [1]));
    assert_eq!((clear[1].id, wire::u16at(&clear[1].body, 0)?), (38, boss_key));
    assert_eq!(clear[2], wire::solo::boss_status(boss_key, true));
    assert_eq!(clear[3], wire::solo::cleared());
    query_combat_boss(&app, &mut s, boss_key, true)?;
    let assets = app.db.assets(hero)?;
    let saved = app.db.solo_run(hero, d.id)?;
    let (_, drops) = saved.as_ref().unwrap().defeated()
        .find(|(k, _)| *k == boss_key).context("缺少末层首领记录")?;
    assert_eq!(clear[1], wire::solo::monster_drops(hero, boss_key, &drops, &app.resources.items)?);
    assert_eq!(app.dispatch(&mut s, 39, &report, 102)?, [
        wire::a(39, [1]), wire::solo::monster_drops(hero, boss_key, &[], &app.resources.items)?,
    ]);
    assert_eq!(app.db.assets(hero)?, assets);
    assert_eq!(app.db.solo_run(hero, d.id)?, saved);
    assert_eq!(s.solo, saved);
    settle_and_continue_story(&app, &mut s, 13128, 13130)
}

#[test]
#[ignore = "需要原生任务资源，核对 13130 缓存回访不计入过门条件"]
fn v50_story_13130_counts_distinct_rooms_even_after_backtracking() -> Result<()> {
    let (app, mut s) = story_start_from(13130, 106, 3, None)?;
    let (d, _, _) = enter_battle(&app, &mut s, 13130, 100002783)?;
    let route = path(d)?;
    assert_eq!(route.len(), 8);
    reach_room(&app, &mut s, d, route[6])?;
    for (key, actor) in targets(&app, &s) {
        defeat_actor(&app, &mut s, key, actor)?;
    }
    // 只在任务判定处模拟通关，实际战局仍需进入末房击败首领。
    let mut clear = crate::handlers::dungeons::BattleProgress::default();
    clear.cleared = true;
    let id = quest_progress_id(13130);
    for (step, rooms) in [(5, 7), (6, 7), (7, 8)] {
        let mut door = [0; 11];
        door[..2].copy_from_slice(&d.rooms[route[step]].cell);
        app.dispatch(&mut s, 45, &door, 102)?;
        app.dispatch(&mut s, 37, &[], 102)?;
        let run = s.solo.as_ref().unwrap();
        assert_eq!(run.room, route[step]);
        assert_eq!(run.initialized_rooms(), rooms);
        let advances = app.solo_quest_advances(run, &clear);
        assert_eq!(advances.iter().any(|row| row.0 == id), rooms == 8);
        assert_eq!(app.db.progress(s.selected.unwrap(), id)?.completed, 0);
    }
    Ok(())
}

#[test]
#[ignore = "需要原生任务资源，核对 13130 八房通关、满包返城和腾格交付"]
fn v50_story_13130_retires_seven_and_preserves_the_claim_until_three_slots_are_free() -> Result<()> {
    let (app, mut s) = story_start_from(13130, 106, 3, None)?;
    let hero = s.selected.unwrap();
    let catalog = &app.resources.quests.native_quests;
    let q = catalog.get(13130).context("缺少条件通关任务")?;
    assert_eq!(q.minimum_room_transitions, 7);
    let (d, _, _) = enter_battle(&app, &mut s, 13130, 100002783)?;
    app.dispatch(&mut s, 37, &[], 102)?;
    cross_story_doors(&app, &mut s, d, 100004794, [4, 7, 8, 7, 10, 9, 11])?;
    assert_eq!(s.solo.as_ref().unwrap().initialized_rooms(), 8);
    let progress = || app.db.progress(hero, q.progress.id);
    assert_eq!(progress()?.completed, 0);
    verify_group_retirement(&app, &mut s, d, 0, 0, 7)?;
    app.dispatch(&mut s, 46, &[], 103)?;
    for (op, body) in [(71, &[0, 0][..]), (69, &[]), (70, &[])] {
        let reply = app.dispatch(&mut s, op, body, 104)?;
        assert!(reply.iter().any(|p| p.kind == 1 && p.id == op && p.body.first() == Some(&1)));
    }
    let ready = progress()?;
    assert!(ready.accepted && !ready.claimed && ready.completed == q.progress.target);
    let role = app.db.get(hero)?;
    let rewards: Vec<_> = q.progress.items.iter().chain(q.rewards_for_character(role.job, role.grow))
        .map(|r| (r.template, r.quantity)).collect();
    assert_eq!(rewards, [(100345692, 1), (100353832, 1), (100390744, 1)]);
    let initial = app.db.assets(hero)?;
    let filler = app.resources.items.get(rewards[0].0)?;
    let full = app.db.edit_assets(hero, initial.revision, |assets, _| {
        assets.grant(filler, (56 - occupied_equipment_slots(&initial)).try_into()?, serde_json::Value::Null)
    })?;
    assert_eq!(occupied_equipment_slots(&full), 56);
    let [lo, hi] = 13130u16.to_le_bytes();
    let claim = [34, 0, lo, hi, 255, 255, 1, 0, 255, 255];
    let blocked = |s: &mut Session, before: &game::inventory::Assets| -> Result<()> {
        let battle = s.solo.clone();
        let current = json!(app.db.get(hero)?);
        let err = app.dispatch(s, 34, &claim, 105).unwrap_err();
        assert_eq!(err.root_cause().to_string(), "背包空间不足");
        assert_eq!(app.db.assets(hero)?, *before);
        assert_eq!(json!(app.db.get(hero)?), current);
        assert_eq!(s.solo, battle);
        assert_eq!(app.db.solo_run(hero, d.id)?, battle);
        assert_eq!(progress()?, ready);
        assert!(!app.db.progress(hero, quest_progress_id(13132))?.accepted);
        Ok(())
    };
    blocked(&mut s, &full)?;
    app.dispatch(&mut s, 42, &[], 105)?;
    assert!(s.solo.is_none() && app.db.solo_run(hero, d.id)?.is_none());
    let (mut town, _) = login(&app, 11, 1);
    assert_eq!(town.selected, Some(hero));
    let home = app.resources.catalog.starting_town.context("缺少赛丽亚房间")?;
    town.loc = Location::new(home.town, home.area, home.x, home.y);
    assert_eq!(town.town_region(), Some((38, 1)));
    assert!(town.solo.is_none());
    assert_eq!(progress()?, ready);
    assert_eq!(app.db.get(hero)?.experience, role.experience);
    blocked(&mut town, &full)?;
    let free = |count: usize| {
        app.db.edit_assets(hero, app.db.asset_revision(hero)?, |assets, _| {
            for _ in 0..count {
                let index = assets.items.iter().position(|item| item.identity().1 >= initial.next_item_id)
                    .context("缺少占位装备")?;
                assets.take(index, 1)?;
            }
            Ok(())
        })
    };
    let two = free(2)?;
    assert_eq!(occupied_equipment_slots(&two), 54);
    blocked(&mut town, &two)?;
    assert!(command(&app, &mut town, 31, 13132, &[]).is_err());
    assert!(!app.db.progress(hero, quest_progress_id(13132))?.accepted);
    let before = free(1)?;
    assert_eq!(occupied_equipment_slots(&before), 53);
    let reply = app.dispatch(&mut town, 34, &claim, 106)?;
    assert!(reply[0].kind == 1 && reply[0].id == 34 && reply[0].body[0] == 1);
    let paid = app.db.assets(hero)?;
    assert_eq!(paid.next_item_id - before.next_item_id, 3);
    assert_eq!(occupied_equipment_slots(&paid), 56);
    assert!(before.items.iter().all(|old| paid.items.contains(old)));
    for (i, expected) in rewards.iter().enumerate() {
        let item = paid.items.iter().find(|it| it.identity() == (hero, before.next_item_id + i as i64))
            .context("缺少交付的装备")?;
        assert_eq!((item.template, item.quantity), *expected);
    }
    assert_eq!(paid.gold - before.gold, catalog.gold(q, role.level).unwrap());
    let grown = app.db.get(hero)?;
    assert!(grown.cumulative_experience(&app.resources.catalog)? > role.cumulative_experience(&app.resources.catalog)?);
    assert!(progress()?.claimed);
    let again = app.dispatch(&mut town, 34, &claim, 107)?;
    assert!(again[0].kind == 1 && again[0].id == 34 && again[0].body[0] == 1);
    assert_eq!(app.db.assets(hero)?, paid);
    assert_eq!(json!(app.db.get(hero)?), json!(grown));
    assert!(!app.db.progress(hero, quest_progress_id(13132))?.accepted);
    command(&app, &mut town, 31, 13132, &[])?;
    assert!(app.db.progress(hero, quest_progress_id(13132))?.accepted);
    Ok(())
}

fn reject_scripted_actor(app: &App, s: &mut Session, d: &SoloDungeon, ordinal: u32) -> Result<()> {
    let hero = s.selected.unwrap();
    let run = s.solo.as_ref().unwrap();
    let (key, actor) = run.keys().iter().copied().zip(run.current_monsters(&d.rooms[run.room]))
        .find(|(_, actor)| actor.ordinal == ordinal && !actor.ai_character)
        .context("当前地图缺少指定演出对象")?;
    assert!(actor.nonblocking);
    assert_eq!(actor.cinematic_retirement, run.current_map() != 100009012);
    assert_eq!(actor.boss, matches!((run.current_map(), ordinal), (100004593, 1) | (100005905, 6)));
    let before = run.clone();
    let assets = app.db.assets(hero)?;
    let mut body = [0; 74];
    body[..4].copy_from_slice(&u32::from(key).to_le_bytes());
    body[4..6].copy_from_slice(&u16::MAX.to_le_bytes());
    body[68] = 7;
    assert!(app.dispatch(s, 39, &body, 102).is_err(), "地图 {} 对象 {ordinal}", before.current_map());
    let [lo, hi] = key.to_le_bytes();
    assert_eq!(wire::rejected(39, &body), [wire::a(39, [0, 18, 0, lo, hi])]);
    assert_eq!(s.solo.as_ref(), Some(&before));
    assert_eq!(app.db.solo_run(hero, d.id)?, Some(before));
    assert_eq!(app.db.assets(hero)?, assets);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12907 和 12908 末房的两种演出对象"]
fn v50_story_12907_and_12908_only_notify_the_display_boss() -> Result<()> {
    let history = vec![12912, 12896, 12898, 12900, 12902, 12904];
    let (app, mut s) = story_start_from(12907, 103, 3, Some(history))?;
    let (d, _, _) = enter_battle(&app, &mut s, 12907, 100002735)?;
    app.dispatch(&mut s, 37, &[], 102)?;
    cross_story_doors(&app, &mut s, d, 100004434, [5, 9, 7, 8, 11, 8, 7])?;
    reject_scripted_actor(&app, &mut s, d, 1)?;
    verify_display_clear(&app, &mut s, d, 12907, 0)?;
    settle_and_continue_story(&app, &mut s, 12907, 12908)?;
    app.dispatch(&mut s, 42, &[], 105)?;
    assert_eq!((s.loc.town, s.loc.area), (143, 2));

    let (d, _, _) = enter_battle(&app, &mut s, 12908, 100002736)?;
    app.dispatch(&mut s, 37, &[], 102)?;
    cross_story_doors(&app, &mut s, d, 100004442, [6, 7, 10, 8, 9, 8, 9])?;
    verify_display_clear(&app, &mut s, d, 12908, 2)?;
    reject_scripted_actor(&app, &mut s, d, 0)?;
    settle_and_continue_story(&app, &mut s, 12908, 12909)
}

fn return_from_story_opening(rejoin: bool) -> Result<(App, Session)> {
    let history = vec![12912, 12896, 12898, 12900, 12902, 12904, 12907, 12908];
    let (app, mut s) = story_start_from(12909, 104, 3, Some(history))?;
    let (d, entry, _) = enter_battle(&app, &mut s, 12909, 100002737)?;
    assert_eq!((d.town, d.area, d.maze, d.rooms[0].cell), (143, 2, 0, [4, 1]));
    let hero = s.selected.unwrap();
    app.dispatch(&mut s, 37, &[], 102)?;
    let original = targets(&app, &s);
    assert_eq!(original.len(), 5);
    let assets = app.db.assets(hero)?;
    let xp = app.db.get(hero)?.experience;
    let mut layer = [0; 11];
    layer[..2].copy_from_slice(&[4, 1]);
    layer[10] = 1;
    let mut door = [0; 11];
    door[..2].copy_from_slice(&[3, 1]);
    let reply = app.dispatch(&mut s, 45, &layer, 102)?;
    assert_eq!(reply[0], wire::a(45, [1]));
    let child = &reply.get(1).context("首房演出层未加载")?.body;
    assert_eq!((reply[1].id, child[2], child[31], wire::u32at(child, 32)?, child[36]),
        (29, 1, 1, 100004550, 5));
    assert_eq!(app.dispatch(&mut s, 45, &layer, 102)?, [wire::a(45, [1])]);
    app.dispatch(&mut s, 37, &[], 102)?;
    if rejoin {
        s = login(&app, 11, 1).0;
        s.loc = Location::new(d.town, d.area, 1, 1);
        app.dispatch(&mut s, 15, &d.selection.to_le_bytes(), 102)?;
        app.dispatch(&mut s, 16, &entry, 102)?;
        app.dispatch(&mut s, 37, &[], 102)?;
        assert!(s.solo_rebuild_original);
    }
    assert_eq!(s.solo.as_ref().unwrap().current_map(), 100004550);
    assert!(app.dispatch(&mut s, 45, &door, 102).is_err());
    reject_scripted_actor(&app, &mut s, d, 1)?;
    let reply = app.dispatch(&mut s, 45, &layer, 102)?;
    let [ack, origin] = reply.as_slice() else { anyhow::bail!("演出返回缺少原房通知") };
    assert_eq!(ack, &wire::a(45, [1]));
    assert_eq!((origin.id, origin.body[2], origin.body[31]), (29, 2, u8::from(rejoin)));
    if rejoin {
        assert_eq!((wire::u32at(&origin.body, 32)?, origin.body[36]), (100004450, 5));
    } else {
        assert_eq!(&origin.body[31..], &[0, 0, 255]);
    }
    assert_eq!(app.dispatch(&mut s, 45, &layer, 102)?, [wire::a(45, [1])]);
    app.dispatch(&mut s, 37, &[], 102)?;
    assert!(targets(&app, &s) == original);
    let run = s.solo.as_ref().unwrap();
    run.validate_route(d)?;
    assert!(original.iter().all(|(key, _)| !run.defeated_actor(*key)));
    assert_eq!(app.db.solo_run(hero, d.id)?, s.solo);
    assert_eq!(app.db.assets(hero)?, assets);
    assert_eq!(app.db.get(hero)?.experience, xp);
    assert!(app.dispatch(&mut s, 45, &door, 102).is_err());
    Ok((app, s))
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12909 首格无奖励回访和末房剧情清场"]
fn v50_story_12909_returns_without_combat_and_accepts_12911() -> Result<()> {
    let (app, mut s) = return_from_story_opening(false)?;
    let d = app.frozen_solo_route(s.solo.as_ref().unwrap()).context("战局缺少任务迷宫")?;
    cross_story_doors(&app, &mut s, d, 100004450, [5, 6, 7, 8, 9, 7, 10])?;
    let [(key, boss)] = targets(&app, &s)[..] else { anyhow::bail!("末房需要唯一演出首领") };
    assert!(boss.boss && boss.ordinal == 9 && boss.cinematic_retirement);
    let reply = defeat_actor(&app, &mut s, key, boss)?;
    assert_eq!(reply[0], wire::a(39, [1]));
    assert_eq!(reply[1], wire::solo::monster_drops(s.selected.unwrap(), key, &[], &app.resources.items)?);
    assert_eq!(reply[2], wire::solo::boss_status(key, true));
    assert_eq!(reply[3], wire::solo::cleared());
    settle_and_continue_story(&app, &mut s, 12909, 12911)?;
    app.dispatch(&mut s, 42, &[], 105)?;
    assert_eq!((s.loc.town, s.loc.area), (143, 2));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12909 在子层重选后重建原房"]
fn v50_story_12909_rejoins_the_opening_and_rebuilds_original() -> Result<()> {
    return_from_story_opening(true).map(drop)
}
