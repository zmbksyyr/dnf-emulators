use super::*;
use resources::{items::ItemCatalog, pvf::Archive};
use std::collections::VecDeque;

#[test]
fn post_boss_retirement_preserves_an_already_passed_legacy_room() -> Result<()> {
    let mut dungeon = SoloDungeon::parse(
        br#"{"id":17,"town":1,"area":0,"allow_backtracking":true,"rooms":[
            {"cell":[0,0],"map":100,"monsters":[
                {"ordinal":0,"template":1001,"level":1},
                {"ordinal":6,"template":1002,"level":1,"nonblocking":true}]},
            {"cell":[1,0],"map":101},
            {"cell":[2,0],"map":102,"monsters":[{"ordinal":0,"template":1003,"level":1,"boss":true}]}]}"#,
        &ItemCatalog::default(),
    )?;
    let room = std::sync::Arc::make_mut(&mut dungeon.rooms[0]);
    room.monsters[0].boss = true;
    room.monsters[1].cinematic_retirement = true;
    let mut run = Run::new(13, 1, &dungeon);
    run.confirm_loaded();
    let keys = run.keys().to_vec();
    run.kill(&dungeon, keys[0], 2, true, false)?;
    assert!(run.kill(&dungeon, keys[1], 2, false, true)?.is_none());
    run.walk(&dungeon, [1, 0])?;
    assert_eq!(run.visited[&0].killed, BTreeSet::from([keys[0]]));

    let room = std::sync::Arc::make_mut(&mut dungeon.rooms[0]);
    room.monsters[1].nonblocking = false;
    room.post_boss_retirement = Some(6);
    let ledger = run.experience.clone();
    run.resume(&dungeon, 3)?;
    assert_eq!(run.current_map(), 101);
    assert_eq!(run.visited[&0].killed, BTreeSet::from([keys[0]]));
    run.confirm_loaded();
    run.walk(&dungeon, [0, 0])?;
    assert_eq!(run.current_map(), 100);
    assert!(run.defeated_actor(keys[0]) && run.defeated_actor(keys[1]));
    assert!(run.ground.is_empty());
    assert_eq!(run.experience, ledger);
    run.confirm_loaded();
    let saved = run.clone();
    assert!(run.kill(&dungeon, keys[1], 4, false, true)?.is_none());
    assert_eq!(run, saved);
    run.walk(&dungeon, [1, 0])?;
    run.validate_route(&dungeon)?;
    Ok(())
}

#[test]
fn timed_story_warp_preserves_both_visited_room_histories() -> Result<()> {
    let mut dungeon = SoloDungeon::parse(
        br#"{"id":17,"town":1,"area":0,"rooms":[
            {"cell":[0,0],"map":100,"monsters":[{"ordinal":0,"template":1001,"level":1}]},
            {"cell":[1,0],"map":101,"monsters":[{"ordinal":0,"template":1002,"level":1,"boss":true}]}]}"#,
        &ItemCatalog::default(),
    )?;
    let room = std::sync::Arc::make_mut(&mut dungeon.rooms[0]);
    room.monsters[0].cinematic_retirement = true;
    let to = [1, 0];
    room.scripted_warp = Some(resources::dungeons::StoryWarp { to, delay_ms: 15_000 });
    let mut run = Run::new(9, 1, &dungeon);
    assert!(run.walk_after_loading(&dungeon, to, 20).is_err());
    run.confirm_loaded();
    let before = run.clone();
    assert!(run.walk_after_loading(&dungeon, to, 15).is_err());
    assert_eq!(run, before);
    let mut dead = before.clone();
    dead.die()?;
    assert!(dead.walk_after_loading(&dungeon, to, 20).is_err());

    // 旧战局有演出退场记录，新传送不生成击杀。两者都能从下一房恢复。
    let mut old = before.clone();
    old.kill(&dungeon, old.keys()[0], 2, false, true)?;
    old.walk(&dungeon, to)?;
    run.walk_after_loading(&dungeon, to, 16)?;
    assert!(run.visited[&0].killed.is_empty() && run.visited[&0].ground.is_empty());
    assert_eq!(old.visited[&0].killed.len(), 1);
    for state in [&mut run, &mut old] {
        state.resume(&dungeon, 30)?;
        assert_eq!(state.current_map(), 101);
        assert!(!state.loaded && state.cleared.is_none());
    }

    std::sync::Arc::make_mut(&mut dungeon.rooms[0]).scripted_warp = None;
    assert!(run.validate_route(&dungeon).is_err());
    old.validate_route(&dungeon)?;
    let mut ordinary = before;
    assert!(ordinary.walk_after_loading(&dungeon, to, 30).is_err());
    Ok(())
}

#[test]
fn middle_room_keeps_a_pending_layer_between_two_reports_and_requires_the_new_fight() -> Result<()> {
    let mut dungeon = SoloDungeon::parse(
        br#"{"id":17,"town":1,"area":0,"rooms":[
            {"cell":[0,1],"map":100},
            {"cell":[1,1],"map":101,"monsters":[
                {"ordinal":0,"template":1001,"level":1},
                {"ordinal":1,"template":1002,"level":1}]},
            {"cell":[1,2],"map":104,"monsters":[
                {"ordinal":0,"template":1003,"level":1,"boss":true}]}]}"#,
        &ItemCatalog::default(),
    )?;
    let room = std::sync::Arc::make_mut(&mut dungeon.rooms[1]);
    room.monsters[0].cinematic_retirement = true;
    room.layers.push(resources::dungeons::Layer {
        map: 102, monsters: vec![room.monsters[1].clone()], key_offset: 2, object_rewards: vec![],
    });
    let mut run = Run::new(513, 1, &dungeon);
    run.confirm_loaded();
    run.walk(&dungeon, [1, 1])?;
    run.confirm_loaded();
    let keys = run.keys().to_vec();
    run.kill(&dungeon, keys[0], 2, false, true)?;
    assert!(!run.switch_layer(&dungeon, [1, 1])?);
    assert!(run.walk(&dungeon, [1, 2]).is_err());
    assert!(!run.finish_requested_layer(&dungeon)?);
    run.kill(&dungeon, keys[1], 3, true, false)?;
    assert!(run.finish_requested_layer(&dungeon)?);
    assert_eq!(run.current_map(), 102);
    run.confirm_loaded();
    assert!(!run.finish_requested_layer(&dungeon)?);
    assert!(run.kill(&dungeon, keys[1], 4, true, false).is_err());
    assert!(run.walk(&dungeon, [1, 2]).is_err());
    run.kill(&dungeon, run.keys()[0], 5, true, false)?;
    run.walk(&dungeon, [1, 2])?;
    assert_eq!(run.current_map(), 104);
    Ok(())
}

#[test]
fn consecutive_empty_layers_each_need_a_loaded_room_and_a_new_request() -> Result<()> {
    let mut dungeon = SoloDungeon::parse(
        br#"{"id":17,"town":1,"area":0,"rooms":[
            {"cell":[0,0],"map":100},
            {"cell":[1,0],"map":103,"monsters":[
                {"ordinal":0,"template":1003,"level":1,"boss":true}]}]}"#,
        &ItemCatalog::default(),
    )?;
    let room = std::sync::Arc::make_mut(&mut dungeon.rooms[0]);
    for map in [101, 102] {
        room.layers.push(resources::dungeons::Layer {
            map, monsters: vec![], key_offset: 0, object_rewards: vec![],
        });
    }
    let mut run = Run::new(513, 1, &dungeon);
    run.confirm_loaded();
    assert!(run.switch_layer(&dungeon, [0, 0])?);
    assert!(!run.switch_layer(&dungeon, [0, 0])?);
    run.confirm_loaded();
    assert!(!run.finish_requested_layer(&dungeon)?);
    assert_eq!(run.current_map(), 101);
    assert!(run.walk(&dungeon, [1, 0]).is_err());
    assert!(run.switch_layer(&dungeon, [0, 0])?);
    assert_eq!(run.current_map(), 102);
    Ok(())
}

#[test]
fn monster_drops_stay_with_their_original_layer_on_resume() -> Result<()> {
    let items = ItemCatalog::parse(
        br#"[{"template":3,"name":"Clay","max_stack":20,"client_material":811003,"bag_page":"materials"}]"#,
    )?;
    let mut dungeon = SoloDungeon::parse(
        br#"{"id":17,"town":1,"area":0,"rooms":[
            {"cell":[0,0],"map":100,"monsters":[
                {"ordinal":19,"template":1002,"level":1,"drops":[{"template":3,"quantity":2}]},
                {"ordinal":42,"template":1003,"level":1,"boss":true}]}]}"#,
        &items,
    )?;
    let room = std::sync::Arc::make_mut(&mut dungeon.rooms[0]);
    room.return_to_original = true;
    room.return_gate = Some(19);
    room.object_rewards.push(resources::dungeons::ObjectReward {
        association: 2,
        attempts: 1,
        pool: vec![(3, OBJECT_REWARD_SCALE)],
    });
    room.layers.push(resources::dungeons::Layer {
        map: 101,
        monsters: vec![room.monsters[0].clone()],
        key_offset: MAX_ROOM_MONSTERS - 1,
        object_rewards: Vec::new(),
    });
    let mut run = Run::new(513, 1, &dungeon);
    run.confirm_loaded();
    let original = run.kill(&dungeon, run.keys()[0], 2, true, false)?.unwrap().drops[0];
    assert!(run.switch_layer(&dungeon, [0, 0])?);
    run.confirm_loaded();
    let child = run.kill(&dungeon, run.keys()[0], 3, true, false)?.unwrap().drops[0];
    assert_ne!(original.key, child.key);

    // 两层的怪物模板和序号相同，各自只接受本层的掉落。
    for stray in [original, Drop { key: OBJECT_DROP_END | child.key, ..child }] {
        let mut damaged = run.clone();
        damaged.ground.insert(stray.key, stray);
        assert!(damaged.resume(&dungeon, 4).is_err());
    }
    let mut damaged = run.clone();
    damaged.suspended.as_mut().unwrap().ground.insert(child.key, child);
    assert!(damaged.resume(&dungeon, 4).is_err());

    run.resume(&dungeon, 4)?;
    run.confirm_loaded();
    assert_eq!(run.pickup(child.key)?, child);
    assert!(run.switch_layer(&dungeon, [0, 0])?);
    run.resume(&dungeon, 5)?;
    run.confirm_loaded();
    assert_eq!(run.pickup(original.key)?, original);
    assert!(run.pickup(child.key).is_err());
    assert_eq!(run.object_drops().next().unwrap().1.key as u8, 0);
    Ok(())
}

#[test]
fn mirror_resume_uses_actor_keys_for_sparse_ordinals_and_optional_gates() -> Result<()> {
    let mut dungeon = SoloDungeon::parse(
        br#"{"id":17,"maze":3,"town":1,"area":0,"rooms":[
            {"cell":[0,0],"map":100,"monsters":[
                {"ordinal":3,"template":1001,"level":1,"nonblocking":true},
                {"ordinal":19,"template":1002,"level":1},
                {"ordinal":42,"template":1003,"level":1,"boss":true}]}]}"#,
        &ItemCatalog::default(),
    )?;
    for gate in [Some(19), None] {
        let room = std::sync::Arc::make_mut(&mut dungeon.rooms[0]);
        room.return_to_original = true;
        room.return_gate = gate;
        room.layers = vec![resources::dungeons::Layer {
            map: 101,
            monsters: Vec::new(),
            key_offset: MAX_ROOM_MONSTERS,
            object_rewards: Vec::new(),
        }];
        let mut run = Run::new(513, 1, &dungeon);
        let keys = run.keys().to_vec();
        run.confirm_loaded();
        if gate.is_some() {
            assert!(!run.switch_layer(&dungeon, [0, 0])?);
            run.kill(&dungeon, keys[1], 2, true, false)?;
        }
        assert!(run.switch_layer(&dungeon, [0, 0])?);
        run.maze = None;
        let mut resumed: Run = serde_json::from_slice(&serde_json::to_vec(&run)?)?;
        resumed.resume(&dungeon, 3)?;
        assert_eq!(resumed.maze(), Some(3));
        resumed.confirm_loaded();
        assert!(resumed.switch_layer(&dungeon, [0, 0])?);
        resumed.resume(&dungeon, 4)?;
        assert_eq!(resumed.keys(), keys);
        assert_eq!(resumed.defeated_actor(keys[1]), gate.is_some());
        assert!(!resumed.defeated_actor(keys[2]));
    }
    Ok(())
}

#[test]
#[ignore = "需要 V50 S9A5_PVF_INPUT"]
fn story_death_movie_only_retires_the_linked_display_boss() -> Result<()> {
    use resources::dungeons::{MonsterExperience, PvfDungeon};
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut items = ItemCatalog::default();
    let experience = MonsterExperience::load(&mut archive)?;
    for (id, maze, town, area, goal, expected, scripted) in [
        (35, 3, 41, 2, 91442, Some(9), None),
        (151, 7, 41, 2, 91393, None, None),
        (239, 1, 42, 3, 70161, None, None),
        (239, 2, 42, 3, 70168, None, None),
        (33, 0, 42, 3, 70145, None, None),
        (153, 1, 42, 3, 70100, None, None),
        (100002728, 0, 143, 2, 100004385, Some(3), None),
        (100002730, 0, 143, 2, 100004401, None, None),
        (100002732, 0, 143, 2, 100004417, Some(3), None),
        (100002735, 0, 143, 2, 100004441, Some(3), Some(1)),
        (100002736, 0, 143, 2, 100004449, Some(3), Some(0)),
    ] {
        let route = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
            id, maze, town, area, selection: 0, drops: Default::default(), clear_experience: None,
        }, &mut items, None, experience.as_ref())?;
        let room = route.rooms.last().unwrap();
        assert_eq!(room.final_map(), goal);
        assert_eq!(room.boss_display_retirement, expected, "地图 {goal}");
        assert_eq!(&*room.scripted_retirements, scripted.map(|ordinal| (goal, ordinal)).as_slice(), "地图 {goal}");
        assert_eq!(room.epilogue_retirement, (goal == 70145).then_some(2));
        if goal == 70145 {
            assert!(room.battle_layers().is_empty());
            assert!(room.enemies().any(|a| a.ordinal == 2 && a.cinematic_retirement));
        }
        if goal == 70100 {
            let mid = route.rooms.iter().find(|r| r.map == 70095).unwrap();
            assert_eq!(mid.enemies().count(), 6);
            assert!(mid.enemies().all(|m| m.experience == 0));
            let next = route.rooms.iter().find(|r| r.map == 70096).unwrap();
            assert!(next.enemies().any(|m| m.experience > 0));
        }
        if matches!(goal, 100004385 | 100004417) {
            let tail = if goal == 100004385 { 100004548 } else { 100004549 };
            assert!(matches!(room.layers.as_slice(), [layer] if layer.map == tail));
            assert!(room.battle_layers().is_empty());
        }
        if goal == 100004401 {
            assert!(room.layers.is_empty());
        }
        let mut run = Run::new(123, 0, &route);
        replay_from(&mut run, &route, goal)?;
        let linked = run.keys().iter().zip(run.current_monsters(room))
            .find_map(|(&key, actor)| (Some(key) == run.display_retirement()).then_some(actor.ordinal));
        assert_eq!(linked, expected, "地图 {goal} 读档后的展示首领");
        if scripted.is_some() {
            // 旧配置已经清场的战局，恢复时不追记退场或改写击杀、掉落。
            let mut previous = route.clone();
            let last = std::sync::Arc::make_mut(previous.rooms.last_mut().unwrap());
            last.boss_display_retirement = None;
            last.scripted_retirements = Box::new([]);
            let mut old = Run::new(123, 0, &previous);
            replay_from(&mut old, &previous, goal)?;
            assert!(old.display_retirement().is_none());
            let mut resumed = old.clone();
            resumed.resume(&route, 2)?;
            assert!(resumed.confirm_loaded());
            old.mark_checkpoint(2);
            assert_eq!(resumed, old);
        }
    }
    Ok(())
}

#[test]
fn epilogue_waits_for_original_retirement_and_never_clears_twice() -> Result<()> {
    let mut dungeon = SoloDungeon::parse(
        br#"{"id":17,"town":1,"area":0,"rooms":[{"cell":[0,0],"map":100,"monsters":[
            {"ordinal":0,"template":10,"level":1,"boss":true},
            {"ordinal":2,"template":20,"level":1,"nonblocking":true}]}]}"#,
        &ItemCatalog::default(),
    )?;
    let room = std::sync::Arc::make_mut(&mut dungeon.rooms[0]);
    // 资源层将纯演出尾层排除在战斗层之外，此处只重放原房两次回执。
    room.monsters[1].boss = true;
    room.monsters[1].nonblocking = false;
    room.monsters[1].cinematic_retirement = true;
    room.epilogue_retirement = Some(2);
    let mut run = Run::new(1, 10, &dungeon);
    run.confirm_loaded();
    let keys = run.keys().to_vec();
    assert!(!run.kill(&dungeon, keys[0], 11, true, false)?.unwrap().cleared);
    assert!(run.cleared.is_none());
    let pending = run.clone();
    assert!(run.kill(&dungeon, keys[1], 12, true, false).is_err());
    assert!(run.kill(&dungeon, keys[1], 12, false, false).is_err());
    assert_eq!(run, pending);
    let end = run.kill(&dungeon, keys[1], 12, false, true)?.unwrap();
    assert!(end.cleared && end.drops.is_empty() && end.experience == 0);
    assert!(run.kill(&dungeon, keys[1], 13, false, true)?.is_none());
    assert_eq!((run.current_map(), run.cleared), (100, Some(12)));
    Ok(())
}

#[test]
#[ignore = "需要 V50 S9A5_PVF_INPUT"]
fn story_layers_return_to_the_right_map_and_clear_once() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut items = ItemCatalog::default();
    items.merge_from_pvf(&mut archive)?;
    let routes = SoloDungeon::discover(&mut archive, &mut items, None, None)?;
    for (quest, goal) in [
        (3185, 57962),
        (3204, 53493),
        (3211, 53515),
        (3214, 53544),
        (3215, 53543),
        (3232, 91337),
        (3244, 91437),
        (3271, 70145),
        (3350, 76377),
        (3362, 100008696),
        (6348, 500194),
        (12165, 292106929),
        (12900, 100004385),
        (21096, 100008696),
        (22607, 100008696),
    ] {
        let dungeon = routes
            .iter()
            .find(|d| d.story_quest() == Some(quest))
            .with_context(|| format!("任务 {quest} 迷宫未登记"))?;
        let last = dungeon.rooms.last().unwrap();
        match quest {
            6348 => assert_eq!(last.scripted_clear_delay_ms, Some(5100)),
            12165 => assert!(last.return_to_original && last.return_gate.is_none()),
            3271 | 12900 => assert!(!last.layers.is_empty() && last.battle_layers().is_empty()),
            _ => (),
        }
        replay(dungeon, goal).with_context(|| format!("任务 {quest}"))?;
    }
    Ok(())
}

#[test]
#[ignore = "需要 V50 S9A5_PVF_INPUT"]
fn story_12165_early_report_preserves_the_original_target_for_return() -> Result<()> {
    use resources::dungeons::PvfDungeon;
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let dungeon = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
        id: 100000006, maze: 3, town: 40, area: 7, selection: 0,
        drops: Default::default(), clear_experience: None,
    }, &mut ItemCatalog::default(), None, None)?;
    assert_eq!(dungeon.story_quest(), Some(12165));
    let room = dungeon.rooms.last().unwrap();
    assert_eq!((room.cell, room.map), ([2, 2], 292106929));
    assert!(room.return_to_original && room.return_gate.is_none() && room.return_movie.is_none());
    let [boss] = room.monsters.as_slice() else { anyhow::bail!("回访原图应只有一个首领") };
    assert!(boss.boss && !boss.ai_character && !boss.nonblocking && !boss.cinematic_retirement);
    assert!(boss.deferred_parent.is_none());
    let mut run = Run::new(1, 1, &dungeon);
    run.set_room(dungeon.rooms.len() - 1, room);
    assert!(run.confirm_loaded());
    // 用本关唯一必需目标构造首访早报，验证回访仍可击杀同一对象。
    let key = run.keys()[0];
    let before = run.clone();
    let rejected = run.kill(&dungeon, key, 2, true, false).is_err();
    let unchanged = run == before;
    assert!(run.settle(&dungeon).is_err());
    for map in [100000295, room.map] {
        assert!(run.switch_layer(&dungeon, room.cell)?);
        assert!(run.confirm_loaded());
        assert_eq!(run.current_map(), map);
        run.validate_route(&dungeon)?;
    }
    assert!(run.restored);
    assert_eq!(run.keys(), &[key]);
    let hit = run.kill(&dungeon, key, 3, true, false)?;
    assert!(
        hit.is_some_and(|h| h.cleared && h.cleared_map == Some(room.map)),
        "回访击杀未清场，首访拒绝={rejected}，首访状态未变={unchanged}"
    );
    assert!(rejected && unchanged);
    assert_eq!(run.settle(&dungeon)?, 3);
    assert!(run.kill(&dungeon, key, 4, true, false)?.is_none());
    assert_eq!(run.cleared, Some(3));
    Ok(())
}

fn opening_dungeon(id: u32) -> Result<SoloDungeon> {
    use resources::dungeons::PvfDungeon;
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
        id, maze: 0, town: 143, area: 2, selection: 0,
        drops: Default::default(), clear_experience: None,
    }, &mut ItemCatalog::default(), None, None)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对中间房直达和旧版子图存档的过门与折返"]
fn story_12898_preserves_cleared_originals_and_earlier_empty_layers() -> Result<()> {
    let dungeon = opening_dungeon(100002726)?;
    for (map, next) in [(100004364, [2, 1]), (100004367, [4, 0])] {
        let index = dungeon.rooms.iter().position(|r| r.map == map).unwrap();
        let room = &dungeon.rooms[index];
        let mut original = Run::new(28, 1, &dungeon);
        original.set_room(index, room);
        original.confirm_loaded();
        for key in original.keys().to_vec() {
            original.kill(&dungeon, key, 2, true, false)?;
        }
        // 原图可以直达，已经按旧路线切入空子图的战局也能原样恢复。
        let mut child = original.clone();
        assert!(child.switch_layer(&dungeon, room.cell)?);
        assert_eq!(child.current_map(), room.layers[0].map);
        for mut run in [original, child] {
            let saved = run.clone();
            run.resume(&dungeon, 3)?;
            run.confirm_loaded();
            assert!(run.walk(&dungeon, [9, 9]).is_err());
            run.walk(&dungeon, next)?;
            run.resume(&dungeon, 4)?;
            if saved.current_map() == room.map {
                let mut damaged = run.clone();
                damaged.visited.get_mut(&index).unwrap().killed.pop_first();
                assert!(damaged.validate_route(&dungeon).is_err());
            }
            run.confirm_loaded();
            for key in run.keys().to_vec() {
                run.kill(&dungeon, key, 5, true, false)?;
            }
            run.walk(&dungeon, room.cell)?;
            run.validate_route(&dungeon)?;
            assert_eq!(run.current_map(), saved.current_map());
            assert_eq!((run.keys, run.killed, run.ground), (saved.keys, saved.killed, saved.ground));
        }
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12898 首房新旧存档与回走"]
fn story_12898_preserves_old_linear_checkpoints_and_requires_new_originals() -> Result<()> {
    opening_checkpoints(opening_dungeon(100002726)?, [0, 0], [1, 0], 6, 100004553, None)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12909 首格演出退场和旧子图清场记录"]
fn story_12909_returns_from_the_scripted_opening_and_preserves_old_checkpoints() -> Result<()> {
    let dungeon = opening_dungeon(100002737)?;
    let room = &dungeon.rooms[0];
    let (home, next) = ([4, 1], [3, 1]);
    assert_eq!(&*room.scripted_retirements, &[(100004550, 1)]);
    let mut run = Run::new(31, 1, &dungeon);
    run.confirm_loaded();
    let keys = run.keys().to_vec();
    assert!(run.switch_layer(&dungeon, home)?);
    assert_eq!(run.current_map(), 100004550);
    run.resume(&dungeon, 2)?;
    run.confirm_loaded();
    let before = run.clone();
    let actor = run.current_monsters(room).iter().position(|a| a.ordinal == 1).unwrap();
    assert!(run.kill(&dungeon, run.keys()[actor], 3, false, true).is_err());
    let unloaded = run.current_monsters(room).iter().position(|a| a.ordinal == 2).unwrap();
    assert!(run.kill(&dungeon, run.keys()[unloaded], 3, true, false).is_err());
    assert!(run.kill(&dungeon, run.keys()[unloaded], 3, false, true)?.is_none());
    assert_eq!(run, before);
    assert!(run.switch_layer(&dungeon, home)?);
    run.confirm_loaded();
    assert_eq!(run.current_map(), 100004450);
    assert_eq!(run.keys(), keys);
    for key in keys {
        assert!(run.walk(&dungeon, next).is_err());
        assert!(run.kill(&dungeon, key, 4, true, false)?.is_some());
    }
    run.walk(&dungeon, next)?;
    opening_checkpoints(dungeon, home, next, 5, 100004550, Some(2))
}

fn opening_checkpoints(
    dungeon: SoloDungeon, home: [u8; 2], next: [u8; 2], count: usize, child_map: u32, old_target: Option<u32>,
) -> Result<()> {
    let mut previous = dungeon.clone();
    let first = std::sync::Arc::make_mut(&mut previous.rooms[0]);
    first.return_to_original = false;
    first.scripted_retirements = Box::new([]);
    let mut old = Run::new(27, 1, &previous);
    old.confirm_loaded();
    let keys = old.keys().to_vec();
    assert_eq!(keys.len(), count);
    for &key in &keys {
        assert!(old.kill(&previous, key, 2, true, false)?.is_some());
    }

    // 还在原房的旧战局保留现场。即使已清场也要先完整往返，不能抢过门。
    let mut run = old.clone();
    run.resume(&dungeon, 3)?;
    run.confirm_loaded();
    assert!(run.walk(&dungeon, next).is_err());
    assert!(run.switch_layer(&dungeon, home)?);
    let mut lost = run.clone();
    lost.suspended = None;
    assert!(lost.resume(&dungeon, 4).is_err());
    run.resume(&dungeon, 4)?;
    run.confirm_loaded();
    assert!(run.walk(&dungeon, next).is_err());
    assert!(run.switch_layer(&dungeon, home)?);
    run.confirm_loaded();
    assert_eq!((run.keys(), &run.killed, &run.ground), (keys.as_slice(), &old.killed, &old.ground));
    assert!(run.kill(&dungeon, keys[0], 5, true, false)?.is_none());
    run.walk(&dungeon, next)?;

    // 旧版进子图时已经丢弃原图，存档往返须与仓储按原文比对的格式一致。
    assert!(old.switch_layer(&previous, home)?);
    let json = serde_json::to_string(&old)?;
    assert!(!json.contains("opening_return"));
    let mut child: Run = serde_json::from_str(&json)?;
    child.validate_route(&dungeon)?;
    assert_eq!(serde_json::to_string(&child)?, json);
    child.resume(&dungeon, 4)?;
    child.confirm_loaded();
    assert!(!child.switch_layer(&dungeon, home)?);
    assert_eq!(child.current_map(), child_map);
    assert!(child.killed.is_empty() && child.ground.is_empty());
    old.confirm_loaded();
    if let Some(ordinal) = old_target {
        // 旧线性子图仍需原有目标退场，新局的切回条件不能用来放行旧局。
        let index = child.current_monsters(&dungeon.rooms[0]).iter().position(|a| a.ordinal == ordinal).unwrap();
        let key = child.keys()[index];
        assert!(child.walk(&dungeon, next).is_err());
        assert!(child.kill(&dungeon, key, 5, false, true)?.is_some());
        assert!(old.kill(&previous, key, 5, false, true)?.is_some());
        old.validate_route(&dungeon)?;
    }
    let retired = child.killed.clone();
    child.walk(&dungeon, next)?;
    child.validate_route(&dungeon)?;

    // 在下一房保存后仍可折返，不重建原图和奖励。子图对象不匹配仍拒绝。
    old.walk(&previous, next)?;
    let mut damaged = old.clone();
    damaged.visited.get_mut(&0).unwrap().monsters.pop();
    assert!(damaged.validate_route(&dungeon).is_err());
    old.resume(&dungeon, 6)?;
    old.confirm_loaded();
    for key in old.keys().to_vec() {
        old.kill(&dungeon, key, 7, true, false)?;
    }
    old.walk(&dungeon, home)?;
    old.confirm_loaded();
    assert_eq!(old.current_map(), child_map);
    assert_eq!(old.killed, retired);
    assert!(old.ground.is_empty());
    assert!(!old.switch_layer(&dungeon, home)?);
    old.validate_route(&dungeon)?;
    Ok(())
}

#[test]
#[ignore = "需要 V50 S9A5_PVF_INPUT"]
fn ordinary_candidate_rooms_replay_the_selected_map_until_clear() -> Result<()> {
    use resources::dungeons::PvfDungeon;
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut items = ItemCatalog::default();
    let mut loader = resources::dungeons::DungeonLoader::new(&mut archive, None, None);
    for (id, town, area, maze, gate, level, count, start, boss) in [
        (86, 9, 1, 0, 15, 61, 9, 20307, 20314),
        (86, 9, 1, 1, 15, 61, 9, 20303, 20310),
        (87, 9, 1, 0, 15, 62, 9, 20321, 20329),
        (92, 9, 1, 0, 15, 63, 14, 95149, 95164),
        (92, 9, 1, 1, 15, 63, 14, 95149, 95162),
        (154, 123, 2, 0, 5, 38, 14, 58864, 58877),
    ] {
        let source = PvfDungeon {
            id,
            town,
            area,
            maze,
            selection: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let dungeon = loader
            .configured(&source, &mut items)
            .with_context(|| format!("副本 {id} 迷宫 {maze} 装配"))?;
        assert_eq!(dungeon.story_quest(), None);
        assert_eq!(dungeon.maximum_difficulty(), 0);
        assert!(dungeon.matches_selection(gate));
        assert!(!dungeon.allows_entry(level - 1, &[], &[]));
        if id == 87 {
            assert!(dungeon.rooms.iter().any(|room| room.map == 20322));
            assert!(!dungeon.rooms.iter().any(|room| room.map == 20323));
        }
        assert_eq!((dungeon.rooms.len(), dungeon.rooms[0].map), (count, start));
        assert_eq!(dungeon.rooms.last().unwrap().map, boss);
        replay(&dungeon, boss).with_context(|| format!("副本 {id} 迷宫 {maze}"))?;
    }
    Ok(())
}

#[test]
#[ignore = "需要 V50 S9A5_PVF_INPUT"]
fn ordinary_multiple_bosses_replay_fixed_map_actors_until_clear() -> Result<()> {
    use resources::dungeons::{DungeonLoader, PvfDungeon};
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for (id, town, area, level, goal, leaders) in [
        (17, 40, 7, 19, 58638, &[(751u32, 19u8), (752, 19)][..]),
        (21, 40, 4, 22, 58656, &[(265, 24), (266, 24)]),
        (34, 123, 3, 34, 58838, &[(762, 34), (761, 34), (760, 34)]),
        (40, 43, 1, 49, 5611, &[(1017, 50), (1014, 53)]),
        (83, 6, 1, 58, 21339, &[(61458, 59), (61804, 59)]),
    ] {
        let source = PvfDungeon {
            id,
            town,
            area,
            maze: 0,
            selection: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let dungeon = loader
            .configured(&source, &mut items)
            .with_context(|| format!("副本 {id} 普通迷宫装配"))?;
        assert_eq!(dungeon.story_quest(), None);
        assert_eq!(dungeon.maximum_difficulty(), 0);
        assert!(!dungeon.allows_entry(level - 1, &[], &[]));
        let last = dungeon.rooms.last().unwrap();
        assert_eq!(last.map, goal);
        assert!(last.boss_retirements.is_empty());
        let bosses = last.enemies().filter(|m| m.boss).map(|m| {
            assert!(!m.cinematic_retirement && !m.ai_character);
            (m.template, m.level)
        });
        assert_eq!(bosses.collect::<Vec<_>>(), leaders);
        replay(&dungeon, goal).with_context(|| format!("副本 {id} 多首领"))?;
    }
    Ok(())
}

fn replay(dungeon: &SoloDungeon, goal: u32) -> Result<()> {
    replay_from(&mut Run::new(123, 0, dungeon), dungeon, goal)
}

pub(super) fn replay_from(run: &mut Run, dungeon: &SoloDungeon, goal: u32) -> Result<()> {
    let mut path = vec![dungeon.rooms.len() - 1];
    let mut previous = BTreeMap::new();
    let mut queue = VecDeque::from([0]);
    while let Some(room) = queue.pop_front() {
        for next in dungeon
            .rooms
            .iter()
            .filter_map(|r| dungeon.destination(room, r.cell))
        {
            if next != 0 && !previous.contains_key(&next) {
                previous.insert(next, room);
                queue.push_back(next);
            }
        }
    }
    while path.last() != Some(&0) {
        path.push(*previous.get(path.last().unwrap()).context("结算房不可达")?);
    }
    let mut clears = 0;
    let mut reached = false;
    for (i, index) in path.into_iter().rev().enumerate() {
        let room = &dungeon.rooms[index];
        if i > 0 {
            run.walk(dungeon, room.cell)?;
        }
        let mut maps = vec![room.map];
        maps.extend(room.battle_layers().iter().map(|layer| layer.map));
        if room.return_to_original {
            maps.push(room.map);
        }
        for (layer, map) in maps.into_iter().enumerate() {
            if layer > 0 {
                assert!(run.switch_layer(dungeon, room.cell)?);
            }
            assert!(run.confirm_loaded());
            assert_eq!(run.current_map(), map);
            assert_eq!(run.initialized_rooms(), i + 1);
            run.validate_route(dungeon)?;
            let gate = room.return_gate.filter(|_| layer == 0);
            if gate.is_some() {
                assert!(!run.switch_layer(dungeon, room.cell)?);
            }
            for (key, actor) in run
                .keys()
                .to_vec()
                .into_iter()
                .zip(run.current_monsters(room))
            {
                if actor.nonblocking
                    || actor.deferred_parent.is_some()
                    || layer == 0 && !room.awaits_before_return(actor)
                {
                    continue;
                }
                let cinematic = actor.cinematic_retirement;
                let hit = run.kill(dungeon, key, 1, !cinematic, cinematic)?;
                if run.restored && Some(actor.ordinal) == room.return_gate && !actor.ai_character {
                    assert!(hit.is_none());
                }
                reached |= hit
                    .as_ref()
                    .is_some_and(|hit| hit.cleared_map == Some(goal));
                if hit.is_some_and(|hit| hit.cleared) {
                    clears += 1;
                    assert_eq!(map, room.final_map());
                }
            }
            *run = serde_json::from_slice(&serde_json::to_vec(run)?)?;
            run.validate_route(dungeon)?;
            if dungeon.harlem().is_some() {
                run.resume(dungeon, 1)?;
                assert!(run.confirm_loaded());
            }
        }
    }
    assert_eq!(clears, 1);
    assert!(reached);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn ordinary_actor_rooms_clear_with_hostiles_and_leave_friends_alive() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut items = ItemCatalog::default();
    let mut loader = resources::dungeons::DungeonLoader::new(&mut archive, None, None);
    for (id, town, area, map, expected) in [
        (24, 40, 4, 58682, 1),
        (42, 43, 1, 9008, 1),
        (43, 43, 1, 58895, 1),
        (141, 43, 1, 16018, 1),
        (80, 6, 1, 95142, 3),
        (81, 6, 1, 95135, 5),
        (82, 6, 1, 95122, 3),
        (89, 6, 1, 21314, 1),
        (85, 6, 1, 21415, 1),
        (102, 14, 2, 42154, 1),
    ] {
        let source = resources::dungeons::PvfDungeon {
            id, town, area, maze: 0, selection: 0, drops: Default::default(), clear_experience: None,
        };
        let dungeon = loader.configured(&source, &mut items).with_context(|| format!("副本 {id} 装配"))?;
        let room = dungeon.rooms.iter().find(|r| r.map == map).unwrap();
        let npcs: Vec<_> = room.monsters.iter().filter(|m| m.ai_character).collect();
        if id == 80 {
            let terminal = dungeon.rooms.last().unwrap();
            assert_eq!(terminal.map, 95148);
            let child = terminal.monsters.iter().find(|m| m.deferred_parent == Some(0)).unwrap();
            assert_eq!((child.template, child.level, child.ordinal), (56713, 58, 0));
        }
        assert_eq!(npcs.len(), expected, "副本 {id}");
        assert!(npcs.iter().all(|m| m.nonblocking == matches!(id, 85 | 102)));
        assert!(npcs.iter().all(|m| m.boss == (id == 89)));
        replay(&dungeon, dungeon.rooms.last().unwrap().map).with_context(|| format!("副本 {id} 清场"))?;
    }
    Ok(())
}
