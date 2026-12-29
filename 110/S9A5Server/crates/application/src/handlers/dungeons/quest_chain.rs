use super::*;
use crate::{Config, tests::login};
use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
use resources::quests::{Objective, quest_progress_id};
use wire::quests;

fn lotus_fixture() -> Result<(App, usize)> {
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    })?;
    let variants = app.resources.solo_dungeons.get_mut(&26).unwrap();
    let index = variants
        .iter()
        .position(|d| d.story_quest() == Some(3215))
        .context("缺少 3215 迷宫")?;
    let route = &mut variants[index];
    route.rooms = vec![route.rooms.last().unwrap().clone()];
    Ok((app, index))
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，复现 3215 双撤场、镜像与原房首领"]
fn v50_lotus_opening_and_mirror_wait_for_the_actual_gates() -> Result<()> {
    let (app, index) = lotus_fixture()?;
    let route = &app.resources.solo_dungeons[&26][index];
    let room = &route.rooms[0];
    let (mut s, _) = login(&app, 11, 1);
    let hero = s.selected.unwrap();
    s.scene = Scene::Solo;
    s.solo = Some(Run::new(1, 1, route));
    let send = |s: &mut Session, op, body: &[u8]| -> Result<_> {
        let mut facts = BattleProgress::default();
        let packets = app
            .solo_combat(s, op, body, route, 2, &mut facts)?
            .context("未处理战斗请求")?;
        Ok((packets, facts))
    };
    send(&mut s, 37, &[])?;
    let keys = s.solo.as_ref().unwrap().keys().to_vec();
    let [x, y] = room.cell;
    let change = [x, y, 0, 0, 0, 0, 0, 0, 0, 0, 1];
    let retire = |s: &mut Session, apc, ordinal| -> Result<()> {
        let i = room
            .monsters
            .iter()
            .position(|m| m.ai_character == apc && m.ordinal == ordinal)
            .unwrap();
        assert!(room.monsters[i].nonblocking && room.monsters[i].cinematic_retirement);
        let mut receipt = [0; 74];
        receipt[..4].copy_from_slice(&u32::from(keys[i]).to_le_bytes());
        receipt[4..6].copy_from_slice(&u16::MAX.to_le_bytes());
        receipt[68] = 7;
        let (reply, facts) = send(s, 39, &receipt)?;
        assert!(reply.contains(&a(39, [1])));
        let notice = reply.iter().find(|p| p.kind == 0 && p.id == 38).unwrap();
        assert_eq!(wire::u16at(&notice.body, 2)?, 0);
        assert!(facts.killed.is_none() && facts.experience == 0 && !facts.cleared);
        Ok(())
    };
    // 226 依次移除 APC 0 和怪物 1。均不占用怪物 0 的击杀进度。
    retire(&mut s, true, 0)?;
    retire(&mut s, false, 1)?;
    let hit = |key: u16| [u32::from(key).to_le_bytes().as_slice(), &hero.to_le_bytes()].concat();
    for (map, template, destination) in [(53543, 107004987, 100008786), (100008697, 70160, 53543)] {
        let run = s.solo.as_ref().unwrap();
        assert_eq!(run.current_map(), map);
        let actor = &run.current_monsters(room)[0];
        assert_eq!(actor.template, template);
        assert!(!actor.nonblocking && !actor.cinematic_retirement);
        let key = run.keys()[0];
        assert!(!run.defeated_actor(key));
        assert!(!send(&mut s, 45, &change)?.0.iter().any(|p| p.id == 29));
        let (reply, facts) = send(&mut s, 39, &hit(key))?;
        assert!(!facts.cleared);
        assert_eq!(s.solo.as_ref().unwrap().current_map(), destination);
        let mut maps = reply.iter().filter(|p| p.kind == 0 && p.id == 29);
        let body = &maps.next().context("切层缺少 N29")?.body;
        assert!(maps.next().is_none());
        if destination == room.map {
            assert_eq!(&body[..3], &[x, y, 2]);
            assert_eq!((body[31], wire::u32at(body, 32)?), (1, room.map));
            assert_eq!(usize::from(body[36]), room.monsters.len());
        } else {
            assert_eq!(
                (body[2], body[31], wire::u32at(body, 32)?),
                (1, 1, destination)
            );
        }
        send(&mut s, 37, &[])?;
        if destination == 100008786 {
            send(&mut s, 45, &change)?;
            send(&mut s, 37, &[])?;
        }
    }
    let run = s.solo.as_ref().unwrap();
    assert_eq!(run.keys(), keys.as_slice());
    assert!(run.defeated_actor(keys[0]) && run.cleared.is_none());
    let mut resumed = run.clone();
    resumed.resume(route, 5)?;
    let restart = wire::solo::map_packet(&resumed, route, &app.resources.items)?;
    assert_eq!((restart.body[2], restart.body[31]), (0, 1));
    assert_eq!(wire::u32at(&restart.body, 32)?, room.map);
    let movie = room.return_movie.as_ref().context("回访缺少被动对象触发的过场")?;
    assert_eq!(movie.id, 14950);
    assert_eq!(movie.monsters, [(2, false), (5, false), (6, true)].into());
    retire(&mut s, false, 2)?;
    retire(&mut s, false, 5)?;
    assert!(!room.monsters[6].cinematic_retirement);
    let (_, boss) = send(&mut s, 39, &hit(keys[6]))?;
    assert_eq!(boss.killed, Some((keys[6], 109015886)));
    assert!(boss.boss && boss.cleared);
    let (_, duplicate) = send(&mut s, 39, &hit(keys[6]))?;
    assert!(duplicate.killed.is_none() && duplicate.experience == 0 && !duplicate.cleared);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对子层续局后重建原图并恢复已击杀目标"]
fn v50_lotus_resume_rebuilds_the_missing_original_room() -> Result<()> {
    let (app, index) = lotus_fixture()?;
    let route = &app.resources.solo_dungeons[&26][index];
    let room = &route.rooms[0];
    let [x, y] = room.cell;
    let change = [x, y, 0, 0, 0, 0, 0, 0, 0, 0, 1];
    for (slot, start) in [(1, 100008786), (2, 100008697)] {
        let (mut s, _) = login(&app, 11, slot);
        let hero = s.selected.unwrap();
        s.refresh_role(app.db.change(hero, |r| {
            r.level = app
                .resources
                .quests
                .native_quests
                .get(3215)
                .unwrap()
                .level
                .0;
            r.experience = None;
            r.skills.clear();
            Ok(r.clone())
        })?);
        // 3195 解锁 40/4，3214 是任务前置。
        for id in [3195, 3214, 3215] {
            app.db.record_progress(hero, quest_progress_id(id), |p| {
                p.accepted = true;
                p.claimed = id != 3215;
                Ok(())
            })?;
        }
        let mut saved = Run::new(u64::from(hero), 1, route);
        let original = saved.keys().to_vec();
        saved.confirm_loaded();
        saved.kill(route, original[0], 2, true, false)?;
        while saved.current_map() != start {
            assert!(saved.switch_layer(route, room.cell)?);
            saved.confirm_loaded();
        }
        if start == 100008786 {
            // 未记录迷宫号的旧档仍可由当前地图和对象唯一识别。
            let mut legacy = serde_json::to_value(&saved)?;
            legacy.as_object_mut().unwrap().remove("maze");
            saved = serde_json::from_value(legacy)?;
        }
        app.db.checkpoint_solo(hero, None, Some(&saved))?;
        s.loc = Location::new(route.town, route.area, 1, 1);
        app.dispatch(&mut s, 15, &route.selection.to_le_bytes(), 3)?;
        let mut entry = [0; 25];
        entry[..4].copy_from_slice(&route.id.to_le_bytes());
        entry[16..20].copy_from_slice(&3215u32.to_le_bytes());
        let reject = |s: &mut Session, state| -> Result<()> {
            let damaged: Run = serde_json::from_value(state)?;
            let valid = app.db.solo_run(hero, route.id)?;
            app.db.checkpoint_solo(hero, valid.as_ref(), Some(&damaged))?;
            assert!(app.dispatch(s, 16, &entry, 4).is_err());
            assert_eq!(s.scene, Scene::SoloSelection);
            assert!(s.solo.is_none());
            assert_eq!(app.db.solo_run(hero, route.id)?.as_ref(), Some(&damaged));
            app.db.checkpoint_solo(hero, Some(&damaged), valid.as_ref())
        };
        let mut missing = serde_json::to_value(&saved)?;
        missing.as_object_mut().unwrap().remove("suspended");
        reject(&mut s, missing)?;
        for killed in [vec![], vec![original[0], 0]] {
            let mut damaged = serde_json::to_value(&saved)?;
            damaged["suspended"]["killed"] = serde_json::json!(killed);
            reject(&mut s, damaged)?;
        }
        let entered = app.dispatch(&mut s, 16, &entry, 4)?;
        assert_eq!(s.solo.as_ref().unwrap().maze(), Some(route.maze));
        let map = &entered.iter().find(|p| p.id == 29).unwrap().body;
        assert_eq!((map[2], map[31], wire::u32at(map, 32)?), (0, 1, start));
        app.dispatch(&mut s, 37, &[], 5)?;
        if start == 100008786 {
            app.dispatch(&mut s, 45, &change, 6)?;
            app.dispatch(&mut s, 37, &[], 7)?;
        }
        let key = s.solo.as_ref().unwrap().keys()[0];
        let mut death = u32::from(key).to_le_bytes().to_vec();
        death.extend(hero.to_le_bytes());
        let (first, second) = if start == 100008786 {
            (39, 45)
        } else {
            (45, 39)
        };
        let body = |op| if op == 45 { &change[..] } else { &death[..] };
        let early = app.dispatch(&mut s, first, body(first), 8)?;
        assert!(!early.iter().any(|p| p.id == 29));
        let reply = app.dispatch(&mut s, second, body(second), 9)?;
        let map = &reply.iter().find(|p| p.id == 29).context("缺回访包")?.body;
        assert_eq!((map[2], map[31], wire::u32at(map, 32)?), (2, 1, room.map));
        assert_eq!(usize::from(map[36]), original.len());
        let loaded = app.dispatch(&mut s, 37, &[], 10)?;
        assert!(
            loaded
                .iter()
                .any(|p| p.id == 38 && wire::u16at(&p.body, 0).ok() == Some(original[0]))
        );
        // 重建原图后客户端会再次报告首访的死亡，回应空掉落且不重复计奖。
        death[..4].copy_from_slice(&u32::from(original[0]).to_le_bytes());
        let repeated = app.dispatch(&mut s, 39, &death, 11)?;
        assert!(repeated.contains(&a(39, [1])));
        let notice = repeated.iter().find(|p| p.kind == 0 && p.id == 38).unwrap();
        assert_eq!(wire::u16at(&notice.body, 0)?, original[0]);
        assert_eq!(wire::u16at(&notice.body, 2)?, 0);
        let run = s.solo.as_ref().unwrap();
        assert_eq!(run.keys(), original);
        assert!(run.defeated_actor(original[0]) && !run.defeated_actor(original[6]));
        assert!(!s.solo_rebuild_original);

        // 回到原图后再次断线。冷重连直接创建当前地图，不推断客户端的过场状态。
        let mut missing_gate = serde_json::to_value(run)?;
        missing_gate["killed"] = serde_json::json!([]);
        let (mut cold, _) = login(&app, 11, slot);
        cold.loc = Location::new(route.town, route.area, 1, 1);
        app.dispatch(&mut cold, 15, &route.selection.to_le_bytes(), 12)?;
        reject(&mut cold, missing_gate)?;
        let entered = app.dispatch(&mut cold, 16, &entry, 13)?;
        let map = &entered.iter().find(|p| p.id == 29).unwrap().body;
        assert_eq!((map[2], map[31], wire::u32at(map, 32)?), (0, 1, room.map));
        let loaded = app.dispatch(&mut cold, 37, &[], 14)?;
        assert!(loaded.iter().any(|p| p.id == 38 && wire::u16at(&p.body, 0).ok() == Some(original[0])));
        assert_eq!(cold.solo.as_ref().unwrap().keys(), original);
        assert!(!app.dispatch(&mut cold, 45, &change, 15)?.iter().any(|p| p.id == 29));
        for ordinal in [2, 5] {
            let index = room.monsters.iter()
                .position(|actor| !actor.ai_character && actor.ordinal == ordinal).unwrap();
            let mut retire = [0; 74];
            retire[..4].copy_from_slice(&u32::from(original[index]).to_le_bytes());
            retire[4..6].copy_from_slice(&u16::MAX.to_le_bytes());
            retire[68] = 7;
            app.dispatch(&mut cold, 39, &retire, 16)?;
        }
        death[..4].copy_from_slice(&u32::from(original[6]).to_le_bytes());
        let boss = app.dispatch(&mut cold, 39, &death, 17)?;
        assert!(boss.contains(&wire::n(31, [0])));
        let cleared = app.db.solo_run(hero, route.id)?.unwrap();
        assert!(cleared.defeated_actor(original[6]) && cleared.cleared.is_some());
        let experience = app.db.get(hero)?.experience;
        let progress = app.db.progress(hero, quest_progress_id(3215))?;
        let duplicate = app.dispatch(&mut cold, 39, &death, 18)?;
        assert_eq!(duplicate.len(), 2);
        assert_eq!(wire::u16at(&duplicate[1].body, 2)?, 0);
        assert_eq!(app.db.solo_run(hero, route.id)?, Some(cleared));
        assert_eq!(app.db.get(hero)?.experience, experience);
        assert_eq!(app.db.progress(hero, quest_progress_id(3215))?, progress);
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT"]
fn v50_hunt_6210_retirement_counts_only_the_quest_target_without_rewards() -> Result<()> {
    use resources::quests::milestones::SoloObjective;

    let path = std::env::var_os("S9A5_PVF_INPUT")
        .context("缺少 PVF")?
        .into();
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path }),
        ..Config::default()
    })?;
    let quest = app
        .resources
        .quests
        .native_quests
        .get(6210)
        .context("缺少 6210")?;
    let Objective::Battle(SoloObjective::Kill { dungeon, monster }) = quest.objective else {
        anyhow::bail!("6210 不是指定击杀目标");
    };
    let mut route = app.resources.solo_dungeons[&dungeon]
        .iter()
        .find(|route| route.story_quest() == Some(6210))
        .context("缺少 6210 迷宫")?
        .clone();
    // 单独加载原始终房，观察 C39 本身，避免混入此前房间的普通击杀奖励。
    route.rooms = vec![route.rooms.last().unwrap().clone()];
    let (mut session, _) = login(&app, 11, 1);
    let mut run = Run::new(1, 1, &route);
    assert!(run.confirm_loaded());
    let ordinal = route.rooms[0]
        .monsters
        .iter()
        .position(|m| m.template == monster && m.cinematic_retirement)
        .context("缺少剧情撤场目标")?;
    let key = run.keys()[ordinal];
    let unrelated = BattleProgress {
        retired_actor: Some(monster + 1),
        ..Default::default()
    };
    assert!(app.solo_quest_advances(&run, &unrelated).is_empty());
    session.solo = Some(run);
    session.scene = Scene::Solo;
    let mut receipt = [0u8; 70];
    receipt[..4].copy_from_slice(&u32::from(key).to_le_bytes());
    receipt[4..6].copy_from_slice(&u16::MAX.to_le_bytes());
    receipt[68] = 7;
    let mut progress = BattleProgress::default();
    let packets = app
        .solo_combat(&mut session, 39, &receipt, &route, 2, &mut progress)?
        .unwrap();
    let drops = packets
        .iter()
        .find(|p| p.kind == 0 && p.id == 38)
        .context("缺少掉落通知")?;
    assert_eq!(wire::u16at(&drops.body, 2)?, 0);
    assert_eq!(progress.experience, 0);
    assert_eq!(progress.killed, None);
    assert_eq!(progress.retired_actor, Some(monster));
    let task = (quest.progress.id, quest.progress.target, true);
    let advances = app.solo_quest_advances(session.solo.as_ref().unwrap(), &progress);
    assert_eq!(advances.iter().filter(|&&entry| entry == task).count(), 1);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地原始 PVF"]
fn v50_quest_chain_on_growth_and_delivery() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").unwrap();
    let mut config = Config::load(std::path::Path::new(&path))?;
    config.database = ":memory:".into();
    config.solo_dungeon = None;
    let mut app = App::fixture_from_config(&config)?;
    let catalog = &app.resources.quests.native_quests;
    eprintln!(
        "任务目录 {}，可执行 {}，其中主线 {}",
        catalog.scripts().len(),
        catalog.definitions().len(),
        catalog.definitions().filter(|(_, q)| q.epic).count()
    );
    assert!(
        catalog
            .scripts()
            .values()
            .all(|q| !q.grade.is_empty() && !q.condition.is_empty() && q.level.is_some())
    );
    assert_eq!(catalog.scripts()[&21029].condition, "[look cinematic]");
    assert!(matches!(
        catalog.get(21029).unwrap().objective,
        Objective::Cinematic {
            movie: 122,
            town: 39,
            area: 1,
            npc: 148
        }
    ));
    for (&id, script) in catalog.scripts() {
        if script.grade == "[epic]" && script.level.is_some_and(|(min, _)| min < 19) {
            assert!(catalog.get(id).is_some(), "未载入早期主线 {id}");
        }
    }
    assert!(catalog.definitions().any(|(_, q)| q.minimum_fame > 0));
    assert!(
        catalog
            .get(3178)
            .unwrap()
            .progress
            .items
            .iter()
            .any(|item| item.template == 10165043)
    );
    assert!(
        matches!(&catalog.get(3181).unwrap().objective, Objective::Deliver(items)
        if items.iter().any(|item| item.template == 10165043))
    );
    let ending = app.resources.solo_dungeons[&14]
        .iter()
        .find(|route| route.story_quest() == Some(3179))
        .unwrap()
        .rooms
        .last()
        .unwrap();
    assert!(ending.can_clear_map(57951));
    assert_eq!(
        ending.boss_retirements.len(),
        ending.enemies().filter(|enemy| !enemy.boss).count()
    );
    assert!(catalog.successors(21094).contains(&3169));
    assert!(catalog.successors(3172).contains(&3173));
    let gate = catalog.get(3169).unwrap().level.0;
    let route = &app.resources.solo_dungeons[&11][0];
    let past = [3156, 3160, 3168, 21094, 3169, 3170, 3171, 3172];
    for slot in [0, 1, 2, 3] {
        let history = app.wire.characters[slot]
            .town
            .iter_mut()
            .find(|p| p.id == 342)
            .unwrap();
        *history = quests::completed(match slot {
            0 => &[3156, 3160, 3181, 3191],
            3 => &past,
            _ => &[21094],
        })?;
    }
    let command = |session: &mut Session, op: u16, id: u16, tail: &[u8]| {
        let mut body = op.to_le_bytes().to_vec();
        body.extend(id.to_le_bytes());
        body.extend(tail);
        app.dispatch(session, op, &body, 105)
    };
    for (slot, op) in [(1, 39), (2, 46)] {
        let (mut before, _) = login(&app, 11, slot);
        let character = before.selected.unwrap();
        before.refresh_role(app.db.change(character, |role| {
            role.level = gate - 1;
            role.experience = Some(app.resources.catalog.experience[usize::from(gate - 1)] - 1);
            role.skills.clear();
            Ok(role.clone())
        })?);
        assert!(command(&mut before, 31, 3169, &[]).is_err());
        let mut run = Run::new(7, 100, route);
        run.loaded = true;
        if op == 46 {
            run.cleared = Some(102);
        }
        app.db.checkpoint_solo(character, None, Some(&run))?;
        before.scene = Scene::Solo;
        before.solo = Some(run);
        let mut next = before.clone();
        let mut request = SoloRequest::default();
        let after = next.solo.as_mut().unwrap();
        if op == 46 {
            after.settle(route)?;
            request.clear_experience = 1;
        } else {
            after.mark_checkpoint(102);
            request.progress.experience = 1;
        }
        let mut packets = Vec::new();
        app.commit_solo(&before, &mut next, request, None, op, 102, &mut packets)?;
        assert_eq!(next.level(), Some(gate));
        let role = app.db.get(character)?;
        let state = app.character_quests(&role)?;
        let available = app.available_quests(&role, &state, None)?;
        assert!(available.contains(&3169) && !available.contains(&3170));
        assert_eq!(
            packets
                .iter()
                .filter(|p| p.kind == 0 && p.id == 21)
                .collect::<Vec<_>>(),
            [&quests::available(gate, &available)?]
        );
        next.exit_solo(&app.resources.catalog)?;
        command(&mut next, 31, 3169, &[])?;
        assert!(
            app.db
                .progress(character, quest_progress_id(3169))?
                .accepted
        );
    }

    let claim = [255, 255, 1, 0, 255, 255];
    let meet = [32, 0, 0, 0, 0, 0];
    for (slot, id, next, location, sources) in [
        (3, 3173, 3175, (2, 5), &[3169, 3171][..]),
        (0, 3193, 3194, (40, 2), &[3181][..]),
    ] {
        let (mut session, _) = login(&app, 11, slot);
        let character = session.selected.unwrap();
        let delivery = catalog.get(id).unwrap();
        let Objective::Deliver(items) = &delivery.objective else {
            panic!("任务 {id} 应为携带道具会面")
        };
        let level = if id == 3193 {
            catalog.get(3197).unwrap().level.0
        } else {
            delivery.level.0
        };
        session.refresh_role(app.db.change(character, |role| {
            role.level = level;
            role.experience = None;
            role.skills.clear();
            Ok(role.clone())
        })?);
        if id == 3193 {
            // 前置历史只到 3191，实际接交会面和城镇过场。
            for (prior, area) in [(3192, 0), (21029, 1)] {
                assert!(command(&mut session, 31, id, &[]).is_err());
                command(&mut session, 31, prior, &[])?;
                session.loc = Location::new(39, area, 1, 1);
                command(&mut session, 33, prior, &[0; 5])?;
                command(&mut session, 34, prior, &claim)?;
            }
        }
        let npc = delivery.complete_npc.unwrap();
        assert!(app.resources.town_shops.has_quest_npc(
            location,
            session.level().unwrap(),
            &app.completed_quests(character)?,
            &[u32::from(id)],
            npc
        ));
        let target = Location::new(location.0, location.1, 1, 1);
        session.loc = target;
        let accepted = command(&mut session, 31, id, &[])?;
        let total = items.iter().map(|item| item.quantity).sum();
        assert_eq!(
            accepted[0],
            quests::acknowledgment(31, id, quests::delivery_remaining(total, false))
        );
        assert!(command(&mut session, 33, id, &meet).is_err());
        // 只按前置任务的奖励定义预置材料，不写本次接取、会面及领取进度。
        app.db
            .edit_assets(character, app.db.asset_revision(character)?, |assets, _| {
                for &source in sources {
                    for item in &catalog.get(source).unwrap().progress.items {
                        assets.grant(
                            app.resources.items.get(item.template)?,
                            item.quantity,
                            serde_json::Value::Null,
                        )?;
                    }
                }
                Ok(())
            })?;
        assert_eq!(
            command(&mut session, 33, id, &[16, 0, 0, 0, 0, 0])?[0],
            quests::acknowledgment(33, id, 512)
        );
        assert!(command(&mut session, 34, id, &claim).is_err());
        assert_eq!(
            command(&mut session, 33, id, &meet)?[0],
            quests::acknowledgment(33, id, 0)
        );
        let met = app.db.progress(character, delivery.progress.id)?;
        assert!(met.accepted && !met.claimed && met.completed == delivery.progress.target);

        // 会面后移走末项。3173 还留有第一项，3193 只需一种材料。
        assert_eq!(items.len(), if id == 3173 { 2 } else { 1 });
        let missing = items.last().unwrap();
        let partial =
            app.db
                .edit_assets(character, app.db.asset_revision(character)?, |assets, _| {
                    let index = assets
                        .items
                        .iter()
                        .position(|item| item.template == missing.template)
                        .context("缺少待移走的交付材料")?;
                    assets.take(index, missing.quantity)
                })?;
        assert_eq!(
            game::quests::collection_remaining(&partial, &app.resources.items, items)?,
            1u32 << (items.len() - 1)
        );
        let before = app.db.get(character)?;
        let reject = |s: &mut Session| -> Result<()> {
            let error = command(s, 34, id, &claim).unwrap_err();
            assert!(format!("{error:#}").contains("任务道具数量不足"));
            assert!(command(s, 31, next, &[]).is_err());
            assert!(
                !app.db
                    .progress(character, quest_progress_id(next))?
                    .accepted
            );
            assert_eq!(app.db.assets(character)?, partial);
            assert_eq!(app.db.progress(character, delivery.progress.id)?, met);
            let unchanged = app.db.get(character)?;
            assert_eq!(
                serde_json::to_value(&unchanged)?,
                serde_json::to_value(&before)?
            );
            let state = app.character_quests(&unchanged)?;
            assert!(
                !app.available_quests(&unchanged, &state, Some(&partial))?
                    .contains(&next)
            );
            Ok(())
        };
        reject(&mut session)?;
        let (mut resumed, packets) = login(&app, 11, slot);
        assert_eq!(resumed.selected, Some(character));
        let remaining = quests::delivery_remaining(missing.quantity, true);
        assert!(packets.contains(&quests::active_progress(&[(id, remaining)])?));
        resumed.loc = target;
        reject(&mut resumed)?;

        // 只补回刚移走的材料，不再发会面请求。
        let restored = app
            .db
            .edit_assets(character, partial.revision, |assets, _| {
                assets.grant(
                    app.resources.items.get(missing.template)?,
                    missing.quantity,
                    serde_json::Value::Null,
                )
            })?;
        let mut consumed: Vec<_> = restored
            .items
            .iter()
            .filter_map(|stack| {
                let item = items.iter().find(|item| item.template == stack.template)?;
                Some((stack.position.slot, item.quantity))
            })
            .collect();
        consumed.sort_unstable();
        assert_eq!(consumed.len(), items.len());
        let response = command(&mut resumed, 34, id, &claim)?;
        let curve = &app.resources.catalog;
        let credit = app.db.get(character)?.cumulative_experience(curve)?
            - before.cumulative_experience(curve)?;
        assert_eq!(response[0], quests::town_delivery_claim(id, &consumed, credit.try_into()?)?);
        let saved = app.db.assets(character)?;
        assert_eq!(
            game::quests::collection_remaining(&saved, &app.resources.items, items)?,
            (1u32 << items.len()) - 1
        );
        let role = app.db.get(character)?;
        let state = app.character_quests(&role)?;
        assert!(state.completed.contains(&u32::from(id)));
        let available = app.available_quests(&role, &state, Some(&saved))?;
        assert!(available.contains(&next) && !available.contains(&id));
        assert!(response.contains(&quests::available(role.level, &available)?));
        let repeated = command(&mut resumed, 34, id, &claim)?;
        assert_eq!(repeated[0], quests::town_delivery_claim(id, &[], 0)?);
        assert!(!repeated.iter().any(|packet| packet.id == 14));
        assert_eq!(app.db.assets(character)?, saved);
        assert_eq!(
            serde_json::to_value(app.db.get(character)?)?,
            serde_json::to_value(&role)?
        );
        command(&mut resumed, 31, next, &[])?;
        let (_, packets) = login(&app, 11, slot);
        assert!(packets.contains(&quests::active_progress(&[(next, 1)])?));
        assert!(app.completed_quests(character)?.contains(&u32::from(id)));
        assert_eq!(app.db.assets(character)?, saved);
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地原始 PVF"]
fn v50_story_layers_helpers_and_town_movie() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").unwrap();
    let mut config = Config::load(std::path::Path::new(&path))?;
    config.database = ":memory:".into();
    config.solo_dungeon = None;
    let mut app = App::fixture_from_config(&config)?;
    let catalog = &app.resources.quests.native_quests;
    for pair in [
        3185, 3189, 3190, 3191, 3192, 21029, 3193, 3194, 3195, 3196, 3197, 3199, 3201,
    ]
    .windows(2)
    {
        assert!(
            catalog.get(pair[1]).is_some() && catalog.successors(pair[0]).contains(&pair[1]),
            "任务接续 {pair:?}"
        );
    }
    for (slot, previous) in [3192, 3184, 3185, 3189, 3190].into_iter().enumerate() {
        let history = app.wire.characters[slot]
            .town
            .iter_mut()
            .find(|p| p.id == 342)
            .unwrap();
        *history = quests::completed(&[3156, 3160, previous])?;
    }
    let quest = |s: &mut Session, op: u16, id: u16| {
        let mut body = op.to_le_bytes().to_vec();
        body.extend(id.to_le_bytes());
        match op {
            33 => body.extend([0; 5]),
            34 => body.extend([255, 255, 1, 0, 255, 255]),
            _ => {}
        }
        app.dispatch(s, op, &body, 105)
    };
    let prepare = |slot, id| -> Result<Session> {
        let (mut s, _) = login(&app, 11, slot);
        s.refresh_role(app.db.change(s.selected.unwrap(), |role| {
            role.level = catalog.get(id).unwrap().level.0;
            role.experience = None;
            role.skills.clear();
            Ok(role.clone())
        })?);
        quest(&mut s, 31, id).with_context(|| format!("接取 {id}"))?;
        Ok(s)
    };
    for (slot, id, path, stages) in [
        (
            1,
            3185,
            &[57955, 57954, 57957, 57958, 100008324][..],
            &[57962, 100008595][..],
        ),
        (2, 3189, &[57964, 57965, 57966, 57968, 57969, 57970], &[]),
        (3, 3190, &[57972, 57975, 57976, 57977, 57978, 57979], &[]),
        (
            4,
            3191,
            &[57981],
            &[100008695, 100008694, 100008684, 100008683],
        ),
    ] {
        let mut s = prepare(slot, id)?;
        let character = s.selected.unwrap();
        let (dungeon, objective) = app
            .resources
            .quests
            .story_room(catalog.get(id).unwrap())
            .with_context(|| format!("缺少任务 {id} 清图路线"))?;
        let d = app.resources.solo_dungeons[&dungeon]
            .iter()
            .find(|r| r.story_quest() == Some(u32::from(id)))
            .unwrap();
        let mut run = Run::new(u64::from(id), 100, d);
        if id == 3189 {
            assert_eq!(
                d.rooms[0]
                    .monsters
                    .iter()
                    .filter(|m| m.ai_character && m.nonblocking)
                    .map(|m| m.template)
                    .collect::<Vec<_>>(),
                [2013, 2014]
            );
        }
        for map in path {
            run.loaded = true;
            for (key, m) in run
                .keys()
                .to_vec()
                .into_iter()
                .zip(run.current_monsters(&d.rooms[run.room]))
            {
                if !m.nonblocking {
                    run.kill(d, key, 102, !m.cinematic_retirement, m.cinematic_retirement)?;
                }
            }
            run.walk(d, d.rooms.iter().find(|r| r.map == *map).unwrap().cell)?;
        }
        let room = &d.rooms[run.room];
        assert!(room.layers.iter().map(|l| l.map).eq(stages.iter().copied()));
        app.db.checkpoint_solo(character, None, Some(&run))?;
        s.solo = Some(run);
        s.scene = Scene::Solo;
        let mut used = std::collections::BTreeSet::new();
        for index in 0..=stages.len() {
            if index != 0 && s.solo.as_ref().unwrap().current_map() != stages[index - 1] {
                let [x, y] = room.cell;
                let change = [x, y, 0, 0, 0, 0, 0, 0, 0, 0, 1];
                assert!(
                    app.dispatch(&mut s, 45, &change, 103)?
                        .iter()
                        .any(|p| p.id == 29)
                );
                assert!(
                    !app.dispatch(&mut s, 45, &change, 103)?
                        .iter()
                        .any(|p| p.id == 29)
                );
            }
            if id == 3185 && index == stages.len() {
                // 目标层已清，下一层尚未确认加载。
                assert!(quest(&mut s, 33, id).is_err());
            }
            app.dispatch(&mut s, 37, &[], 103)?;
            let run = s.solo.as_ref().unwrap();
            run.validate_route(d)?;
            let map = run.current_map();
            let actors = run.current_monsters(room);
            let mut reports: Vec<_> = run.keys().to_vec().into_iter().zip(actors).collect();
            if id == 3185 && map == 100008595 {
                assert_eq!(objective, 57962);
                let saved = s.solo.clone();
                let before = app.db.progress(character, quest_progress_id(id))?;
                assert!(before.accepted && !before.claimed && before.completed == 1);
                assert!(saved.as_ref().unwrap().cleared.is_none());
                for _ in 0..2 {
                    assert_eq!(quest(&mut s, 33, id)?, [quests::acknowledgment(33, id, 0)]);
                }
                assert!(quest(&mut s, 34, id).is_err());
                assert!(quest(&mut s, 33, 3191).is_err());
                let mut invalid = s.clone();
                invalid.solo.as_mut().unwrap().dead = true;
                assert!(quest(&mut invalid, 33, id).is_err());
                let mut stale = s.clone();
                stale.solo.as_mut().unwrap().id += 1;
                assert!(quest(&mut stale, 33, id).is_err());
                assert_eq!(s.solo, saved);
                assert_eq!(app.db.solo_run(character, dungeon)?, saved);
                assert_eq!(app.db.progress(character, quest_progress_id(id))?, before);
            }
            if map == 100008324 {
                assert!(quest(&mut s, 33, id).is_err());
                reports.sort_by_key(|(_, m)| !m.cinematic_retirement);
            }
            for (key, m) in reports {
                assert!(used.insert(key));
                if m.nonblocking {
                    continue;
                }
                let mut body = u32::from(key).to_le_bytes().to_vec();
                if map == 100008324 && m.ordinal == 3 {
                    body.extend([255, 255]);
                    body.resize(88, 0);
                    body[30] = 1;
                } else if m.cinematic_retirement {
                    body.extend([255, 255]);
                    body.resize(70, 0);
                    body[68] = 7;
                } else {
                    body.extend(character.to_le_bytes());
                }
                if map == 100008324 && !m.cinematic_retirement {
                    let [x, y] = room.cell;
                    let change = [x, y, 0, 0, 0, 0, 0, 0, 0, 0, 1];
                    for _ in 0..2 {
                        assert!(
                            !app.dispatch(&mut s, 45, &change, 103)?
                                .iter()
                                .any(|p| p.id == 29)
                        );
                    }
                    assert_eq!(
                        app.db.solo_run(character, dungeon)?.unwrap().current_map(),
                        map
                    );
                }
                let before = s.solo.as_ref().unwrap().experience.kill;
                let replies = app
                    .dispatch(&mut s, 39, &body, 104)
                    .with_context(|| format!("任务 {id} 地图 {map} 对象 {key}"))?;
                if map == 100008324 && m.cinematic_retirement {
                    // 无归属的长报告可参与掉落，首次和重发均不增加个人经验。
                    if m.ordinal == 3 {
                        assert!(m.experience > 0);
                    }
                    assert!(!replies.iter().any(|p| p.id == 37));
                    assert_eq!(s.solo.as_ref().unwrap().experience.kill, before);
                    let repeat = app.dispatch(&mut s, 39, &body, 104)?;
                    assert!(!repeat.iter().any(|p| p.id == 37));
                    assert_eq!(s.solo.as_ref().unwrap().experience.kill, before);
                }
                if map == 100008324 && !m.cinematic_retirement {
                    assert_eq!(replies.iter().filter(|p| p.id == 29).count(), 1);
                    assert_eq!(s.solo.as_ref().unwrap().current_map(), 57962);
                }
            }
            let saved = app.db.solo_run(character, dungeon)?.unwrap();
            saved.validate_route(d)?;
            assert_eq!(saved.cleared.is_some(), index == stages.len(), "地图 {map}");
            if map == objective {
                assert_eq!(
                    app.db.progress(character, quest_progress_id(id))?.completed,
                    1
                );
                if index < stages.len() {
                    assert!(quest(&mut s, 33, id).is_err());
                    assert!(quest(&mut s, 34, id).is_err());
                    assert_eq!(app.db.solo_run(character, dungeon)?.as_ref(), Some(&saved));
                    assert_eq!(app.db.progress(character, quest_progress_id(id))?.completed, 1);
                } else {
                    quest(&mut s, 33, id)?;
                }
            }
        }
        app.dispatch(&mut s, 46, &[], 105)?;
        quest(&mut s, 34, id).with_context(|| format!("领奖 {id}"))?;
        assert!(app.completed_quests(character)?.contains(&u32::from(id)));
        if id == 3185 {
            assert!(quest(&mut s, 33, id).is_err());
        }
        if let Some(next) = match id {
            3185 => Some(3189),
            3189 => Some(3190),
            3190 => Some(3191),
            3191 => Some(3192),
            _ => None,
        } {
            s.refresh_role(app.db.change(character, |role| {
                role.level = catalog.get(next).unwrap().level.0;
                role.experience = None;
                Ok(role.clone())
            })?);
            quest(&mut s, 31, next).with_context(|| format!("副本内接续 {id} → {next}"))?;
            assert!(
                app.db
                    .progress(character, quest_progress_id(next))?
                    .accepted
            );
        }
        if id == 3191 {
            assert!(
                app.db
                    .assets(character)?
                    .items
                    .iter()
                    .any(|item| item.metadata["force_trade_attach"] == true)
            );
        }
    }
    let mut s = prepare(0, 21029)?;
    s.loc = Location::new(39, 1, 1, 1);
    quest(&mut s, 33, 21029)?;
    assert_eq!(quest(&mut s, 34, 21029)?[0], quests::cinematic_claim(21029));
    quest(&mut s, 31, 3193)?;
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地原始 PVF"]
fn v50_town_chain_after_skycastle() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").unwrap();
    let mut config = Config::load(std::path::Path::new(&path))?;
    config.database = ":memory:".into();
    config.solo_dungeon = None;
    let mut app = App::fixture_from_config(&config)?;
    let catalog = &app.resources.quests.native_quests;
    let history = app.wire.characters[0]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .unwrap();
    *history = quests::completed(&[3156, 3160, 3181, 3191])?;
    let (mut s, _) = login(&app, 11, 0);
    let character = s.selected.unwrap();
    s.refresh_role(app.db.change(character, |role| {
        role.level = catalog.get(3197).unwrap().level.0;
        role.skills.clear();
        role.experience = None;
        Ok(role.clone())
    })?);
    app.db
        .edit_assets(character, app.db.asset_revision(character)?, |assets, _| {
            for item in &catalog.get(3181).unwrap().progress.items {
                assets.grant(
                    app.resources.items.get(item.template)?,
                    item.quantity,
                    serde_json::Value::Null,
                )?;
            }
            Ok(())
        })?;
    let send = |session: &mut Session, op: u16, id: u16, tail: &[u8]| {
        let mut body = op.to_le_bytes().to_vec();
        body.extend(id.to_le_bytes());
        body.extend(tail);
        app.dispatch(session, op, &body, 105)
            .with_context(|| format!("任务 {id} C{op}"))
    };
    for (id, town, area) in [
        (3192, 39, 0),
        (21029, 39, 1),
        (3193, 40, 2),
        (3194, 40, 1),
        (3195, 40, 0),
        (3196, 40, 1),
    ] {
        send(&mut s, 31, id, &[])?;
        s.loc = Location::new(town, area, 1, 1);
        if let Objective::Deliver(cost) = &catalog.get(id).unwrap().objective {
            assert_eq!(
                game::quests::collection_remaining(
                    &app.db.assets(character)?,
                    &app.resources.items,
                    cost
                )?,
                0
            );
            send(&mut s, 33, id, &[32, 0, 0, 0, 0, 0])?;
        } else {
            send(&mut s, 33, id, &[0; 5])?;
        }
        send(&mut s, 34, id, &[255, 255, 1, 0, 255, 255])?;
        assert!(app.completed_quests(character)?.contains(&u32::from(id)));
    }
    let Objective::Deliver(cost) = &catalog.get(3193).unwrap().objective else {
        panic!()
    };
    assert_eq!(
        game::quests::collection_remaining(&app.db.assets(character)?, &app.resources.items, cost)?,
        cost.iter().map(|i| i.quantity).sum::<u32>()
    );
    send(&mut s, 31, 3197, &[])?;
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地原始 PVF"]
fn v50_behemoth_story_retirements() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").unwrap();
    let mut config = Config::load(std::path::Path::new(&path))?;
    config.database = ":memory:".into();
    config.solo_dungeon = None;
    let app = App::fixture_from_config(&config)?;
    for (id, maps) in [
        (3197, [53358, 53359, 53361, 53362, 53363, 53364]),
        (3199, [53365, 53366, 53367, 53368, 53370, 53371]),
        (
            3201,
            [
                100008777, 100008778, 100008779, 100008780, 100008781, 100008782,
            ],
        ),
    ] {
        let q = app.resources.quests.native_quests.get(id).unwrap();
        let (dungeon, target) = app.resources.quests.story_room(q).unwrap();
        let d = app.resources.solo_dungeons[&dungeon]
            .iter()
            .find(|r| r.story_quest() == Some(u32::from(id)))
            .unwrap();
        let mut run = Run::new(u64::from(id), 100, d);
        for map in maps {
            let room = d.rooms.iter().find(|r| r.map == map).unwrap();
            if map != run.current_map() {
                run.walk(d, room.cell)?;
            }
            run.loaded = true;
            if map == target && id == 3201 {
                assert_eq!(room.boss_retirement_threshold, 1);
                let mut first = run.clone();
                let key = run.keys()[room
                    .monsters
                    .iter()
                    .position(|m| m.boss && !m.nonblocking)
                    .unwrap()];
                first.kill(d, key, 101, true, false)?;
                for actor in &room.boss_retirements {
                    assert!(first.defeated_actor(run.keys()[*actor as usize]));
                }
            }
            for (key, m) in run.keys().to_vec().into_iter().zip(&room.monsters) {
                if m.nonblocking && !m.cinematic_retirement {
                    continue;
                }
                let death =
                    run.kill(d, key, 102, !m.cinematic_retirement, m.cinematic_retirement)?;
                if m.cinematic_retirement
                    && let Some(death) = death
                {
                    assert!(death.drops.is_empty() && death.experience == 0);
                }
            }
            run.validate_route(d)?;
            assert_eq!(run.cleared.is_some(), map == target, "任务 {id} 地图 {map}");
        }
    }
    Ok(())
}
