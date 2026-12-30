use super::*;

fn field_token(text: &str) -> Token {
    Token { kind: 3, value: 0, text: Some(text.into()) }
}

fn word_token(text: &str) -> Token {
    Token { kind: 6, value: 0, text: Some(text.into()) }
}

fn int(value: i32) -> Token {
    Token { kind: 0, value, text: None }
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 Q5945 原生首领影片及错误联动拒绝"]
fn v50_story_5945_requires_the_native_cast_and_movie() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let d = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
        id: 291100293, maze: 1, town: 54, area: 2, selection: 0,
        drops: Default::default(), clear_experience: None,
    }, &mut ItemCatalog::default(), None, None)?;
    assert_eq!(d.story_quest(), Some(5945));
    let room = d.rooms.last().unwrap();
    assert_eq!(room.boss_retirements, (0..7).collect::<Vec<_>>());
    assert!(room.boss_collection_retirements.is_empty() && room.scripted_retirements.is_empty());
    let maps = archive.shared_list("list/map.lst")?;
    let path = crate::towns::map_path(&maps[&(room.map as i32)]);
    let mut scene = maps::SceneScripts { archive: &mut archive, cache: &mut Default::default() };
    let tokens = scene.read(&path)?;
    assert!(actions::quest_5945_retirements(&mut scene, &path, &tokens, room));
    let mut wrong = room.as_ref().clone();
    wrong.monsters[0].template = wrong.monsters[7].template;
    assert!(!actions::quest_5945_retirements(&mut scene, &path, &tokens, &wrong));
    let mut wrong = room.as_ref().clone();
    wrong.monsters.pop();
    assert!(!actions::quest_5945_retirements(&mut scene, &path, &tokens, &wrong));
    let mut wrong_map = tokens.to_vec();
    let team = wrong_map.iter().position(|t| word(t) == Some("[monster team]"))
        .or_else(|| wrong_map.iter().position(|t| t.text.as_deref() == Some("[monster team]")))
        .context("缺少原生阵营字段")?;
    wrong_map[team + 1] = int(0);
    assert!(!actions::quest_5945_retirements(&mut scene, &path, &wrong_map, room));
    let movie = cinematic::read_movie(&mut scene, &int(14836))?;
    assert!(actions::quest_5945_movie_matches(room, &movie));
    let mut wrong_movie = movie.to_vec();
    let reward = wrong_movie.windows(2).position(|t| t[0].text.as_deref() == Some("[IS REWARD]")
        && t[1].value == 1).context("缺少原生随从奖励标志")?;
    wrong_movie[reward + 1] = int(0);
    assert!(!actions::quest_5945_movie_matches(room, &wrong_movie));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 Q22572 原生中途房的首领触发与两次切图"]
fn v50_story_22572_middle_layer_binds_the_native_return() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let list = archive.shared_list("list/map.lst")?;
    let original = crate::towns::map_path(&list[&100011616]);
    let child = crate::towns::map_path(&list[&100012321]);
    let mut scene = maps::SceneScripts { archive: &mut archive, cache: &mut Default::default() };
    let original_map = scene.read(&original)?;
    let child_map = scene.read(&child)?;
    let action = cinematic::map_action(&mut scene, &original, &original_map)?;
    let fields: Vec<_> = sections(&action).collect();
    let blocks: Vec<_> = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    let [_, _, intro, trigger, outro, ..] = blocks.as_slice() else { bail!("原图动作段不齐") };
    assert_eq!(actions::movie(intro).and_then(positive), Some(17824));
    let [
        ("[TRIGGER]", []), ("[LIMIT]", [limit]), ("[WHICH MONSTER]", []),
        ("[CHECKUP]", []), ("[IS INDEX]", [boss]), ("[/IS INDEX]", []),
        ("[/CHECKUP]", []), ("[CHECKED NO]", []), ("[<=]", [remaining]),
        ("[DO BEHAVIOR]", [owner, behavior]), ("[/TRIGGER]", []),
    ] = *trigger else { bail!("原图首领清零触发格式改变") };
    assert_eq!((limit.value, positive(boss), remaining.value, word(owner), behavior.value),
        (1, Some(109016290), 0, Some("ME"), 2));
    let [("[BEHAVIOR]", []), ("[CINEMATIC]", [to_child]), ("[SET TRIGGER ENABLE]", _), ("[/BEHAVIOR]", [])] = *outro
        else { bail!("原图切层动作改变") };
    assert_eq!(positive(to_child), Some(17825));
    let action = cinematic::map_action(&mut scene, &child, &child_map)?;
    let fields: Vec<_> = sections(&action).collect();
    let blocks: Vec<_> = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    let [start, return_movie] = blocks.as_slice() else { bail!("演出子图进入动作改变") };
    assert!(actions::startup(start));
    let to_original = actions::movie(return_movie).context("缺少回访影片")?;
    assert_eq!(positive(to_original), Some(748));
    let exit = cinematic::read_movie(&mut scene, to_child)?;
    let back = cinematic::read_movie(&mut scene, to_original)?;
    for (movie, map, visible) in [(&exit, 100011616, 0), (&back, 100012321, 1)] {
        let fields: Vec<_> = sections(movie).collect();
        assert!(matches!(field(&fields, "[MAP]"), [id] if positive(id) == Some(map)));
        assert_eq!(fields.iter().filter(|(tag, _)| *tag == "[CHANGE MAP]").count(), 1);
        assert!(matches!(field(&fields, "[CHARACTER VIEW]"), [v] if v.value == visible));
        assert!(cinematic::unrewarded_movie(movie));
    }
    assert!(!sections(&back).any(|(tag, _)| tag == "[DESTROY]"));
    drop(scene);

    // 单独装配原难度0，以便与选图缺少难度3的差异分开复现。
    let dungeon = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
        id: 100003885, maze: 0, town: 184, area: 1, selection: 0,
        drops: Default::default(), clear_experience: None,
    }, &mut ItemCatalog::default(), None, None).context("Q22572 原生难度0路线装配失败")?;
    assert_eq!(dungeon.story_quest(), Some(22572));
    let room = dungeon.rooms.iter().find(|r| r.map == 100011616).context("缺少原图")?;
    assert_eq!((room.cell, room.monsters.len()), ([3, 0], 5));
    let [layer] = room.layers.as_slice() else { bail!("演出子图数量不符") };
    assert_eq!((layer.map, layer.monsters.len(), layer.monsters[0].template), (100012321, 1, 109016724));
    assert!(room.monsters[1].boss && !room.monsters[1].nonblocking);
    assert!(room.monsters.iter().enumerate().all(|(i, m)| i == 1 || m.nonblocking));
    assert_eq!((room.return_to_original, room.return_gate, layer.monsters[0].nonblocking),
        (true, Some(1), true), "原生双向切图的返回标记、首领门槛与无战斗子图不符");
    assert_eq!(room.final_map(), room.map);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对定时自毁物件的唯一摆放"]
fn v50_quest_scene_dummy_requires_one_valid_placement() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut scene = maps::SceneScripts { archive: &mut archive, cache: &mut Default::default() };
    let read = |scene: &mut maps::SceneScripts<'_>, map: &[Token]| objects::quest_scene_dummy(scene, map);
    let mut map = vec![field_token("[passive object]"), int(10599), int(10), int(20), int(0)];
    assert_eq!(read(&mut scene, &map), None);
    map.extend([int(13099), int(20), int(40), int(0)]);
    assert_eq!(read(&mut scene, &map), Some(13099));
    map[6] = word_token("20");
    assert_eq!(read(&mut scene, &map), None);
    map[6] = int(20);
    map.push(int(13099));
    assert_eq!(read(&mut scene, &map), None);
    map.extend([int(21), int(42), int(0)]);
    assert_eq!(read(&mut scene, &map), None);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对首格开场回访与同一迷宫的其他分层"]
fn v50_opening_returns_only_from_a_matching_cinematic_layer() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let dungeon = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
        id: 100002726, maze: 0, town: 143, area: 2, selection: 0,
        drops: Default::default(), clear_experience: None,
    }, &mut ItemCatalog::default(), None, None)?;
    assert_eq!(dungeon.story_quest(), Some(12898));
    let layered = dungeon.rooms.iter().filter(|r| !r.layers.is_empty())
        .map(|r| (r.map, r.layers[0].map, r.return_to_original)).collect::<Vec<_>>();
    assert_eq!(layered, [
        (100004362, 100004553, true),
        (100004364, 100007422, false),
        (100004367, 100007423, false),
    ]);
    let direct: Vec<_> = dungeon.rooms.iter().filter(|r| r.immediate_origin).collect();
    assert_eq!(direct.iter().map(|r| (r.map, r.enemies().count())).collect::<Vec<_>>(),
        [(100004364, 10), (100004367, 9)]);
    for r in &direct {
        assert_eq!(r.final_map(), r.layers[0].map);
        assert!(r.allows_exit_from(r.map) && r.allows_exit_from(r.final_map()));
        assert!(!r.allows_exit_from(dungeon.rooms[0].map));
    }
    let mut room = dungeon.rooms[0].as_ref().clone();
    assert_eq!(room.final_map(), room.map);
    assert_eq!(room.enemies().count(), 6);
    assert_eq!((room.layers[0].map, room.layers[0].monsters.len()), (100004553, 3));
    assert!(room.return_gate.is_none());

    let maps = archive.shared_list("list/map.lst")?;
    let original = crate::towns::map_path(&maps[&(room.map as i32)]);
    let child = crate::towns::map_path(&maps[&(room.layers[0].map as i32)]);
    let mut scene = maps::SceneScripts { archive: &mut archive, cache: &mut Default::default() };
    let a = scene.read(&original)?;
    let b = scene.read(&child)?;
    let mut check = |r: &Room| cinematic::opening_return(&mut scene, &mut r.clone(), (&original, &a), (&child, &b));
    assert!(check(&room));
    room.layers[0].map = dungeon.rooms[1].map;
    assert!(!check(&room));
    room.layers[0].map = 100004553;
    room.layers[0].monsters[0].nonblocking = false;
    assert!(!check(&room));

    let mut middle = direct[0].as_ref().clone();
    let original = crate::towns::map_path(&maps[&(middle.map as i32)]);
    let child = crate::towns::map_path(&maps[&(middle.layers[0].map as i32)]);
    let a = scene.read(&original)?;
    let b = scene.read(&child)?;
    let finish = dungeon.rooms.last().unwrap().map;
    let mut check = |r: &Room| cinematic::immediate_origin(&mut scene, r, (&original, &a), (&child, &b), finish);
    assert!(check(&middle));
    middle.layers[0].monsters.push(middle.monsters[0].clone());
    assert!(!check(&middle));
    middle.layers[0].monsters.clear();
    middle.layers[0].object_rewards.push(crate::dungeons::ObjectReward {
        association: 1, attempts: 1, pool: vec![(1, 1)],
    });
    assert!(!check(&middle));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12909 首格回访对演出对象和物件奖励的限制"]
fn v50_opening_script_requires_a_single_unrewarded_actor() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let d = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
        id: 100002737, maze: 0, town: 143, area: 2, selection: 0,
        drops: Default::default(), clear_experience: None,
    }, &mut ItemCatalog::default(), None, None)?;
    let room = &d.rooms[0];
    assert!(room.return_to_original && room.return_gate.is_none());
    assert_eq!(&*room.scripted_retirements, &[(100004550, 1)]);
    let maps = archive.shared_list("list/map.lst")?;
    let original = crate::towns::map_path(&maps[&(room.map as i32)]);
    let child = crate::towns::map_path(&maps[&(room.layers[0].map as i32)]);
    let mut scene = maps::SceneScripts { archive: &mut archive, cache: &mut Default::default() };
    let a = scene.read(&original)?;
    let b = scene.read(&child)?;
    let mut check = |r: &mut Room| {
        r.scripted_retirements = Box::new([]);
        cinematic::opening_return(&mut scene, r, (&original, &a), (&child, &b))
    };
    let mut changed = room.as_ref().clone();
    assert!(check(&mut changed));
    assert_eq!(changed.scripted_retirements, room.scripted_retirements);
    changed.layers[0].monsters[2].cinematic_retirement = false;
    assert!(!check(&mut changed));
    changed.layers[0].monsters[2].cinematic_retirement = true;
    changed.layers[0].monsters.swap(1, 2);
    assert!(check(&mut changed));
    assert_eq!(changed.scripted_retirements, room.scripted_retirements);
    changed.layers[0].monsters[2].nonblocking = false;
    changed.layers[0].monsters[1].nonblocking = true;
    assert!(!check(&mut changed));
    let mut rewarded = room.as_ref().clone();
    rewarded.layers[0].object_rewards.push(crate::dungeons::ObjectReward {
        association: 1, attempts: 1, pool: vec![(1, 1)],
    });
    assert!(!check(&mut rewarded));
    Ok(())
}

#[test]
fn immediate_origin_requires_the_bound_layer_and_exact_action() {
    let f = field_token;
    let w = word_token;
    let mut map = [f("[map index]"), int(2), f("[monster lock]"), w("false")];
    let mut action = vec![
        f("[TRIGGER]"), f("[ON START MAP]"), f("[DO BEHAVIOR]"), w("ME"), int(0), f("[/TRIGGER]"),
        f("[BEHAVIOR]"), f("[CHANGE MAP]"), f("[TO ORIGIN]"), f("[IMMEDIATELY]"),
        f("[/CHANGE MAP]"), f("[/BEHAVIOR]"),
    ];
    let check = cinematic::bound_origin_action;
    assert!(check(&map, 2, &action));
    assert!(!check(&map, 3, &action));
    map[3] = w("true");
    assert!(!check(&map, 2, &action));
    map[3] = w("false");
    action.push(f("[TRIGGER]"));
    assert!(!check(&map, 2, &action));
    action.pop();
    action.remove(9);
    assert!(!check(&map, 2, &action));

    let mut movie = vec![
        f("[MAP]"), int(3), f("[BEHAVIOR]"), f("[ACTOR]"), f("[TYPE]"), f("[MONSTER]"),
        f("[INDEX]"), int(1), f("[POS]"), int(0), int(0), f("[/ACTOR]"), f("[DESTROY]"),
        f("[IS SHOW DIE]"), int(1), f("[IS REWARD]"), int(0), f("[/DESTROY]"), f("[/BEHAVIOR]"),
    ];
    assert!(cinematic::origin_movie(&movie, 3));
    assert!(!cinematic::origin_movie(&movie, 4));
    movie[16] = int(1);
    assert!(!cinematic::origin_movie(&movie, 3));
    movie.drain(15..17);
    assert!(!cinematic::origin_movie(&movie, 3));
}

#[test]
fn only_matching_unrewarded_epilogues_move_the_wait_to_the_original_room() -> Result<()> {
    let f = field_token;
    let movie = |map, index, reward| [
        f("[MAP]"), int(map), f("[BEHAVIOR]"), f("[ACTOR]"), f("[TYPE]"),
        f("[MONSTER]"), f("[INDEX]"), int(index), f("[POS]"), int(0), int(0),
        f("[/ACTOR]"), f("[DESTROY]"), f("[IS SHOW DIE]"), int(1),
        f("[IS REWARD]"), int(reward), f("[/DESTROY]"), f("[/BEHAVIOR]"),
    ];
    for (template, reward, extra, expected) in [
        (20, 0, false, true), (21, 0, false, false),
        (20, 1, false, false), (20, 0, true, false),
    ] {
        let mut actors: Vec<Monster> = serde_json::from_str(r#"[
            {"ordinal":0,"template":10,"level":1,"boss":true},
            {"ordinal":2,"template":20,"level":1,"boss":true,"nonblocking":true}
        ]"#)?;
        let mut tail = actors[1].clone();
        tail.ordinal = 0;
        tail.template = template;
        tail.nonblocking = false;
        tail.cinematic_retirement = true;
        let mut layer = Layer { map: 2, monsters: vec![tail], key_offset: 2, object_rewards: vec![] };
        if extra {
            layer.monsters.push(actors[0].clone());
        }
        let retired = cinematic::bind_epilogue(1, &mut actors, &movie(1, 2, 0), &mut layer, &movie(2, 0, reward));
        assert_eq!(retired, expected.then_some(2));
        assert_eq!(actors[1].cinematic_retirement, expected);
        assert_eq!(!actors[1].nonblocking, expected);
        assert_eq!(layer.monsters[0].nonblocking, expected);
        assert!(!actors[0].nonblocking && !actors[0].cinematic_retirement);
    }
    Ok(())
}

#[test]
#[ignore = "需要原生任务资源，核对 13128 切层前退场的演员与末层重用模板"]
fn v50_layer_retirement_requires_matching_actors_and_movies() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let dungeon = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
        id: 100002781, maze: 0, town: 137, area: 1, selection: 0,
        drops: Default::default(), clear_experience: None,
    }, &mut ItemCatalog::default(), None, None)?;
    let mut room = dungeon.rooms.last().unwrap().as_ref().clone();
    assert_eq!(&*room.scripted_retirements, &[(100004785, 2)]);
    assert!(!room.monsters[0].cinematic_retirement);
    room.monsters[0].cinematic_retirement = true;
    room.scripted_retirements = Box::new([]);
    let maps = archive.shared_list("list/map.lst")?;
    let original = crate::towns::map_path(&maps[&(room.map as i32)]);
    let child = crate::towns::map_path(&maps[&(room.layers[0].map as i32)]);
    let mut scene = maps::SceneScripts { archive: &mut archive, cache: &mut Default::default() };
    let a = scene.read(&original)?;
    let b = scene.read(&child)?;
    let mut check = |id, r: &Room| cinematic::retiring_before_switch(
        &mut scene, id, r, (&original, &a), (&child, &b),
    );
    assert_eq!(check(dungeon.id, &room), Some((0, 2)));
    assert_eq!(check(dungeon.id + 1, &room), None);
    let mut changed = room.clone();
    changed.monsters[1].nonblocking = false;
    assert_eq!(check(dungeon.id, &changed), None);
    let mut changed = room.clone();
    changed.layers[0].monsters[0].template += 1;
    assert_eq!(check(dungeon.id, &changed), None);
    let mut changed = room;
    changed.layers[0].monsters[2].cinematic_retirement = true;
    assert_eq!(check(dungeon.id, &changed), None);
    Ok(())
}

#[test]
#[ignore = "需要原生任务资源，核对 13124 两类首领和独立演出的撤场范围"]
fn v50_staged_boss_requires_an_independent_display_group() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let dungeon = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
        id: 100002777, maze: 0, town: 137, area: 1, selection: 0,
        drops: Default::default(), clear_experience: None,
    }, &mut ItemCatalog::default(), None, None)?;
    let mut room = dungeon.rooms.last().unwrap().as_ref().clone();
    assert_eq!((room.map, room.boss_retirements.as_slice()), (100004753, &[1, 4, 5][..]));
    assert!(room.boss_display_retirement.is_none());
    let maps = archive.shared_list("list/map.lst")?;
    let path = crate::towns::map_path(&maps[&(room.map as i32)]);
    let mut scene = maps::SceneScripts { archive: &mut archive, cache: &mut Default::default() };
    let tokens = scene.read(&path)?;
    let action = cinematic::map_action(&mut scene, &path, &tokens)?;
    let (_, _, ending) = actions::frame_movies(&action).context("缺少演出触发器")?;
    let movie = cinematic::read_movie(&mut scene, ending)?;
    assert!(cinematic::unrewarded_movie(&movie));
    // 同一演员先有奖励、后无奖励，按序号合并会掩盖第一条动作。
    let f = field_token;
    let mut repeated = vec![f("[MAP]"), int(room.map as i32)];
    for reward in [1, 0] {
        repeated.extend([
            f("[BEHAVIOR]"), f("[ACTOR]"), f("[TYPE]"), f("[MONSTER]"), f("[INDEX]"), int(2),
            f("[POS]"), int(0), int(0), f("[/ACTOR]"), f("[DESTROY]"), f("[IS SHOW DIE]"), int(reward),
            f("[IS REWARD]"), int(reward), f("[/DESTROY]"), f("[/BEHAVIOR]"),
        ]);
    }
    let retired = cinematic::validate_movie(&repeated, room.map, &room.monsters, false, true)?;
    assert_eq!(retired.get(&2), Some(&false));
    assert!(!cinematic::unrewarded_movie(&repeated));
    assert!(cinematic::escort_ending(&repeated, &room, 0, false).is_err());
    let mut matches = |r: &Room| death::staged_boss_room(&mut scene, dungeon.id, &path, &tokens, r);
    assert!(matches(&room)?);
    room.monsters[4].boss = true;
    assert!(!matches(&room)?);
    room.monsters[4].boss = false;
    room.monsters[2].template = room.monsters[0].template;
    assert!(!matches(&room)?);
    Ok(())
}

#[test]
#[ignore = "需要原生任务资源，核对战斗首领、演员和影片的撤场条件"]
fn v50_escort_room_requires_matching_combat_and_cinematic_groups() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let maps = archive.shared_list("list/map.lst")?;
    for (id, town, group) in [
        (100002785, 137, &[0, 1, 2, 3, 4, 5, 7][..]), (100002786, 137, &[4, 5, 6]), (100002787, 137, &[2, 3, 4]),
        (100002797, 137, &[4, 5, 6, 7, 8, 9]), (100002887, 140, &[8, 9, 10, 11, 12]),
        (100002798, 137, &[0, 1, 2, 3]), (100002804, 137, &[0, 1, 2, 3]),
        (100002886, 140, &[2, 3, 4]), (100002889, 140, &[9, 10, 11, 12, 13, 14, 15, 16, 17]),
        (100002907, 140, &[3, 4, 15, 16, 17]), (100002925, 140, &[5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18]),
        (100002918, 140, &[17]), (100002928, 140, &[13, 14, 15, 16, 17, 18]),
    ] {
        let d = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
            id, maze: 0, town, area: 1, selection: 0,
            drops: Default::default(), clear_experience: None,
        }, &mut ItemCatalog::default(), None, None)?;
        let mut room = d.rooms.last().unwrap().as_ref().clone();
        assert_eq!(room.boss_retirements, group);
        let path = crate::towns::map_path(&maps[&(room.map as i32)]);
        let mut scene = maps::SceneScripts { archive: &mut archive, cache: &mut Default::default() };
        let tokens = scene.read(&path)?;
        let result_actors: &[u32] = match id {
            100002786 => &[3],
            100002918 => &[8, 9, 10, 11],
            100002928 => &[6],
            _ => &[],
        };
        assert!(room.scripted_retirements.iter().copied().eq(result_actors.iter().map(|&i| (room.map, i))));
        if matches!(id, 100002797 | 100002887 | 100002918 | 100002928) {
            let action = cinematic::map_action(&mut scene, &path, &tokens)?;
            assert!(actions::frame_movies(&action).is_none());
            let fields = sections(&action).collect::<Vec<_>>();
            let mut parts = fields.split_inclusive(|(tag, _)| *tag == "[/TRIGGER]");
            assert!(actions::frame_trigger(parts.next().unwrap(), 1).is_none());
            let movie = cinematic::read_movie(&mut scene, actions::movie(parts.next().unwrap()).unwrap())?;
            let boss = room.enemies().find(|m| m.boss).unwrap().ordinal;
            assert!(cinematic::escort_ending(&movie, &room, boss, false).is_err());
            if matches!(id, 100002918 | 100002928) {
                check_airship_retirements(&room, &movie, boss)?;
            }
        }
        let mut matches = |r: &Room| death::escort_room(&mut scene, id, &path, &tokens, r, &mut Vec::new());
        assert!(matches(&room)?);
        let mut extra = room.monsters[group[0] as usize].clone();
        extra.ordinal = room.monsters.len() as u32;
        room.monsters.push(extra);
        assert!(!matches(&room)?);
        room.monsters.pop();
        let follower = &mut room.monsters[group[0] as usize];
        follower.champion = true;
        assert!(!matches(&room)?);
        if id == 100002787 { continue; }
        room.monsters[group[0] as usize].champion = false;
        let boss = room.enemies().find(|m| m.boss).unwrap().ordinal;
        if matches!(id, 100002907 | 100002925 | 100002918 | 100002928) {
            let mut changed = room.clone();
            let index = if matches!(id, 100002918 | 100002928) { group[0] as usize } else { 1 };
            changed.monsters[index].template += 1;
            assert!(!matches(&changed)?);
            let mut changed = room.clone();
            changed.monsters.iter_mut().find(|m| m.nonblocking && m.boss).unwrap().template += 1;
            assert!(!matches(&changed)?);
        }
        if matches!(id, 100002886 | 100002889) {
            let mut changed = room.clone();
            changed.monsters[group[0] as usize].template += 1;
            assert!(!matches(&changed)?);
            let mut changed = room.clone();
            changed.monsters.iter_mut().find(|m| m.nonblocking && m.boss).unwrap().template += 1;
            assert!(!matches(&changed)?);
            let mut extra = room.clone();
            extra.monsters[0].template = 109013623;
            assert!(!matches(&extra)?);
            if id == 100002889 {
                extra.monsters[0].template = 109013616;
                assert!(!matches(&extra)?);
            }
        }
        if matches!(id, 100002798 | 100002804) {
            let mut changed = room.clone();
            changed.monsters[6].template = if id == 100002798 { room.monsters[0].template } else { room.monsters[4].template };
            assert!(!matches(&changed)?);
        }
        if matches!(id, 100002797 | 100002887) {
            let mut duplicate = room.clone();
            duplicate.monsters[group[0] as usize].template = room.monsters[boss as usize].template;
            assert!(!matches(&duplicate)?);
        }
        room.monsters[boss as usize].template += 1;
        assert!(!matches(&room)?);
    }
    Ok(())
}

fn check_airship_retirements(room: &Room, movie: &[Token], boss: u32) -> Result<()> {
    assert!(death::airship_ending(room, movie)?);
    // 不可用普通随从名单代替含重复动作与替身的战后影片。
    assert!(cinematic::escort_ending(movie, room, boss, true).is_err());
    let mut changed = movie.to_vec();
    let flag = changed.iter().position(|v| v.kind == 3 && v.text.as_deref() == Some("[IS REWARD]")).unwrap();
    changed[flag + 1] = int(0);
    assert!(!death::airship_ending(room, &changed)?);
    let mut swapped = movie.to_vec();
    let mut start = 0;
    let mut monsters = Vec::new();
    let mut object = None;
    for (i, token) in movie.iter().enumerate() {
        match token.text.as_deref() {
            Some("[BEHAVIOR]") => start = i,
            Some("[DESTROY]") => {
                for (j, row) in movie[start..i].windows(3).enumerate() {
                    if row[1].text.as_deref() != Some("[INDEX]") { continue; }
                    match row[0].text.as_deref() {
                        Some("[MONSTER]") => monsters.push(start + j + 2),
                        Some("[PASSIVE OBJECT INDEX]") => object = Some(start + j),
                        _ => {}
                    }
                }
            }
            _ => {}
        }
    }
    swapped.swap(monsters[0], monsters[1]);
    assert!(!death::airship_ending(room, &swapped)?);
    if room.map == 100005825 {
        // 4 第二次退场时不发奖。被动对象 0 与怪物 0 使用不同的序号空间。
        let mut repeated = movie.to_vec();
        assert_eq!(repeated[monsters[11]].value, 4);
        repeated[monsters[11]] = int(6);
        assert!(!death::airship_ending(room, &repeated)?);
        let mut passive = movie.to_vec();
        passive[object.unwrap()] = field_token("[MONSTER]");
        assert!(!death::airship_ending(room, &passive).unwrap_or(false));
    }
    Ok(())
}

#[test]
fn escort_frame_distinguishes_two_templates_from_a_single_trigger() {
    let f = field_token;
    let mut action = [
        f("[TRIGGER]"), f("[FRAME]"), int(0), int(0), f("[WHICH MONSTER]"), f("[CHECKUP]"),
        f("[IS INDEX]"), int(11), int(22), f("[/IS INDEX]"), f("[/CHECKUP]"), f("[CHECKED NO]"),
        f("[==]"), int(0), f("[DO BEHAVIOR]"), word_token("ME"), int(1), f("[/TRIGGER]"),
    ];
    let check = |a: &[Token]| {
        let fields = sections(a).collect::<Vec<_>>();
        assert!(actions::frame_trigger(&fields, 1).is_none());
        matches!(actions::frame_condition(&fields, 1), Some(([a, b], 0))
            if positive(a) == Some(11) && positive(b) == Some(22))
    };
    assert!(check(&action));
    action[13] = int(1);
    assert!(!check(&action));
    action[13] = int(0);
    action[16] = int(0);
    assert!(!check(&action));
}

#[test]
fn escort_trigger_requires_the_last_combat_boss() {
    let f = field_token;
    let mut rule = [
        f("[TRIGGER]"), f("[LIMIT]"), int(1), f("[WHICH MONSTER]"), f("[CHECKUP]"),
        f("[IS INDEX]"), int(11), f("[/IS INDEX]"), f("[CHECKED NO]"), f("[==]"), int(0),
        f("[/CHECKUP]"), f("[DO BEHAVIOR]"), word_token("ME"), int(1), f("[/TRIGGER]"),
    ];
    let trigger = |r: &[Token]| actions::escort_trigger(&sections(r).collect::<Vec<_>>());
    assert_eq!(trigger(&rule), Some(11));
    rule[10] = int(1);
    assert_eq!(trigger(&rule), None);
    rule[9] = f("[<]");
    assert_eq!(trigger(&rule), Some(11));
    rule[14] = int(0);
    assert_eq!(trigger(&rule), None);
}

#[test]
fn route_clear_requires_matching_dungeon_mode_and_room_count() {
    let f = field_token;
    let goal = [
        f("[type]"), word_token("[condition under clear]"), f("[sub type]"), int(11),
        f("[dungeon info]"), int(10), int(-1), f("[int data]"), int(10), int(-1), int(7),
    ];
    assert!(route_clear_goal(&goal, 10, 8));
    assert!(!route_clear_goal(&goal, 12, 8));
    assert!(!route_clear_goal(&goal, 10, 7));
    assert!(!route_clear_goal(&goal, 10, 9));
    assert!(!route_clear_goal(&goal[..7], 10, 8));
    let mut conflict = goal.to_vec();
    conflict.extend([f("[int data]"), int(12), int(-1), int(7)]);
    assert!(!route_clear_goal(&conflict, 10, 8));
    for (i, other) in [(1, word_token("[clear map]")), (3, int(12)), (5, int(12)),
        (6, int(0)), (8, int(12)), (9, int(0)), (10, int(6))] {
        let mut changed = goal.clone();
        changed[i] = other;
        assert!(!route_clear_goal(&changed, 10, 8));
    }
    let mut with_drop = goal.to_vec();
    with_drop.extend([f("[monster reward item]"), int(12)]);
    assert!(!route_clear_goal(&with_drop, 10, 8));
}

#[test]
#[ignore = "需要原生任务资源，核对 21172 只有固定位置的场景对象可略过"]
fn v50_story_21172_requires_the_exact_dummy_and_surrounding_enemies() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let d = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
        id: 100003343, maze: 0, town: 177, area: 1, selection: 0,
        drops: Default::default(), clear_experience: None,
    }, &mut ItemCatalog::default(), None, None)?;
    let room = d.rooms.last().unwrap();
    let maps = archive.shared_list("list/map.lst")?;
    let tokens = archive.read_tokens(&crate::towns::map_path(&maps[&(room.map as i32)]))?;
    let check = |r: &Room| death::fixed_followers(21172, d.id, &tokens, r);
    assert_eq!(check(room), Some(1));
    assert_eq!(death::fixed_followers(21173, d.id, &tokens, room), None);
    assert!(!death::plain_boss_room(d.id, &tokens, &room.monsters));
    let mut changed = room.as_ref().clone();
    changed.monsters[3].nonblocking = false;
    assert_eq!(check(&changed), None);
    for i in [2, 3, 4] {
        let mut changed = room.as_ref().clone();
        changed.monsters[i].template += 1;
        assert_eq!(check(&changed), None);
    }
    let mut changed = tokens.to_vec();
    let tag = changed.iter_mut().find(|t| word(t) == Some("[cinematic]")).unwrap();
    *tag = word_token("[displayhuntdummy]");
    assert_eq!(death::fixed_followers(21172, d.id, &changed, room), None);
    Ok(())
}

#[test]
fn plain_boss_room_requires_a_fixed_group_without_scripted_actors() -> Result<()> {
    let f = field_token;
    let w = word_token;
    let catalog = (11..=12).map(|id| (id, String::new())).collect();
    let mut map = vec![
        f("[dungeon]"), int(10), f("[type]"), w("[boss]"), f("[monster]"),
        int(11), int(1), int(0), int(1), int(1), int(0), int(1), int(1), w("[fixed]"), w("[normal]"),
        int(12), int(1), int(0), int(1), int(1), int(0), int(1), int(1), w("[fixed]"), w("[boss]"),
    ];
    let group = |map: &[Token]| -> Result<_> {
        let actors = read_monsters(map, None, 1, &catalog, None)?;
        Ok(death::plain_boss_room(10, map, &actors))
    };
    assert!(group(&map)?);
    let actors = read_monsters(&map, None, 1, &catalog, None)?;
    assert!(!death::fixed_boss_group(10, &map, &actors, "[normal]"));
    let mut ordinary = map.clone();
    ordinary[3] = w("[normal]");
    assert!(death::fixed_boss_group(10, &ordinary, &actors, "[normal]"));
    assert!(!death::fixed_boss_group(11, &ordinary, &actors, "[normal]"));
    for (pos, other) in [(1, int(9)), (3, w("[normal]")), (14, w("[named]")),
        (14, w("[boss]")), (24, w("[normal]"))]
    {
        let mut changed = map.clone();
        changed[pos] = other;
        assert!(!group(&changed)?);
    }
    for extra in ["[basic action]", "[ai character]"] {
        map.push(f(extra));
        assert!(!group(&map)?);
        map.pop();
    }
    map.extend([f("[monster team]"), int(100), int(0)]);
    assert!(!group(&map)?);
    Ok(())
}

#[test]
fn intermediate_display_boss_needs_a_matching_hostile_sweep() -> Result<()> {
    let f = field_token;
    let w = word_token;
    let action = [
        f("[TRIGGER]"), f("[ON START MAP]"), f("[DO BEHAVIOR]"), w("ME"), int(0), f("[/TRIGGER]"),
        f("[BEHAVIOR]"), f("[CINEMATIC]"), int(21), f("[/BEHAVIOR]"),
        f("[TRIGGER]"), f("[LIMIT]"), int(1), f("[WHICH MONSTER]"),
        f("[IS INDEX]"), int(12), f("[/IS INDEX]"), f("[CHECKED NO]"), f("[<]"), int(1),
        f("[DO BEHAVIOR]"), w("ME"), int(1), f("[/TRIGGER]"),
        f("[BEHAVIOR]"), f("[SET TRIGGER ENABLE]"), int(2), w("ON"),
        f("[CINEMATIC]"), int(22), f("[/BEHAVIOR]"),
        f("[TRIGGER]"), f("[LIMIT]"), int(1), f("[ENABLE]"), w("OFF"),
        f("[WHICH MONSTER]"), f("[CHECKUP]"), f("[IS INDEX]"), int(11),
        f("[/IS INDEX]"), f("[/CHECKUP]"), f("[DO BEHAVIOR]"), w("CHECKUP OBJECT"),
        int(2), f("[/TRIGGER]"), f("[BEHAVIOR]"), f("[DESTROY]"), f("[/BEHAVIOR]"),
    ];
    let fields: Vec<_> = sections(&action).collect();
    let blocks: Vec<_> = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    let catalog = (11..=13).map(|id| (id, String::new())).collect();
    for (team, other, expected) in [(1, 11, true), (0, 11, false), (1, 13, false)] {
        let map = [
            f("[dungeon]"), int(10), f("[monster]"),
            int(other), int(1), int(0), int(1), int(1), int(0), int(1), int(1), w("[fixed]"), w("[normal]"),
            int(12), int(1), int(0), int(1), int(1), int(0), int(1), int(1), w("[fixed]"),
            w("[cinematic]"), w("[displayhuntdummy]"), w("[boss]"),
            f("[monster team]"), int(1), int(team),
        ];
        let mut actors = read_monsters(&map, None, 5, &catalog, None)?;
        assert!(actors[1].nonblocking);
        actors[0].experience = 80;
        actions::encounter_sweep(&map, &blocks, &mut actors);
        assert_eq!(!actors[1].nonblocking, expected);
        assert_eq!(actors[0].experience, if expected { 0 } else { 80 });
        assert!(!actors[0].nonblocking && !actors[1].cinematic_retirement);
    }
    Ok(())
}
