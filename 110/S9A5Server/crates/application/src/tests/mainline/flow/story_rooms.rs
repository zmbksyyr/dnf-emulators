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
        role.stage = 2;
        role.experience = None;
        role.skills.clear();
        Ok(())
    })?;
    let history: Vec<_> =
        sweep::prior(&app.resources.quests.native_quests, id, role.job, role.grow)
            .into_iter()
            .map(u32::from)
            .collect();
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
