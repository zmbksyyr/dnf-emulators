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
    assert!(q.fixed_story_accessories);
    assert_eq!(catalog.gold(q, 105), Some(0));
    let [lo, hi] = 12945u16.to_le_bytes();
    let claim = [34, 0, lo, hi, 255, 255, 1, 0, 255, 255];
    s.loc = Location::new(38, 1, 1, 1);
    assert!(app.dispatch(&mut s, 34, &claim, 100).is_err());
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
    let error = quest_client(s.clone()).dispatch(&app, 34, 1, &claim, 106).unwrap_err();
    assert!(error.is::<game::inventory::BagFull>());
    assert_eq!(wire::rejected(34, &claim), [wire::a(34, [0, 19, 0])]);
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
    let reply = app.dispatch(&mut s, 34, &claim, 107)?;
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
    let replay = app.dispatch(&mut s, 34, &claim, 108)?;
    assert_eq!(replay[0], quests::ordinary_claim(12945, 0));
    assert_eq!(replay[1].id, 13);
    assert!(!replay.iter().any(|p| matches!(p.id, 14 | 37)));
    assert_eq!(app.db.assets(hero)?, paid);
    assert_eq!(json!(app.db.get(hero)?), json!(grown));
    command(&app, &mut s, 31, 13111, &[])?;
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

fn reject_scripted_actor(app: &App, s: &mut Session, d: &SoloDungeon, ordinal: u32) -> Result<()> {
    let hero = s.selected.unwrap();
    let run = s.solo.as_ref().unwrap();
    let (key, actor) = run.keys().iter().copied().zip(run.current_monsters(&d.rooms[run.room]))
        .find(|(_, actor)| actor.ordinal == ordinal && !actor.ai_character)
        .context("当前地图缺少指定演出对象")?;
    assert!(actor.cinematic_retirement && actor.nonblocking);
    assert_eq!(actor.boss, run.current_map() == 100004593 && ordinal == 1);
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
