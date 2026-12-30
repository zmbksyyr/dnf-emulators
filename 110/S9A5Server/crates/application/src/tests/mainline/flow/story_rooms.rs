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
