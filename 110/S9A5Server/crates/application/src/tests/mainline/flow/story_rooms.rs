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
