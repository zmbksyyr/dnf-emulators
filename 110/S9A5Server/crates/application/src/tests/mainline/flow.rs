//! 按脚本选择入口和任务目标位置，发送正式请求。城镇位置为离线预置，不验证客户端寻路。
use super::*;
use crate::{session::Session, tests::login};
use game::inventory::{AssetRepository, Container};
use game::{Repository, quests::ProgressRepository};
use wire::{quests, town::Location};

fn command(app: &App, s: &mut Session, op: u16, id: u16, tail: &[u8]) -> Result<()> {
    let mut body = op.to_le_bytes().to_vec();
    body.extend(id.to_le_bytes());
    body.extend(tail);
    let packets = app.dispatch(s, op, &body, 100)?;
    if op == 33 && tail == [0; 5]
        && app.resources.quests.native_quests.get(id).is_some_and(|q| q.is_plain_epic_meeting())
    {
        assert_eq!(packets, [quests::acknowledgment(33, id, 0)]);
    }
    ensure!(
        packets
            .iter()
            .any(|p| p.kind == 1 && p.id == op && p.body.first() == Some(&1)),
        "C{op} 未确认"
    );
    Ok(())
}

fn battle(app: &App, s: &mut Session, id: u16, dungeon: u32) -> Result<()> {
    battle_with_rejoin(app, s, id, dungeon, None)
}

fn enter_battle<'a>(
    app: &'a App,
    s: &mut Session,
    id: u16,
    dungeon: u32,
) -> Result<(&'a SoloDungeon, [u8; 25], Vec<wire::Packet>)> {
    let character = s.selected.context("未选角")?;
    let (completed, active) = app.entry_quest_states(character)?;
    let level = app.db.get(character)?.level;
    let d = app.resources.solo_dungeons[&dungeon]
        .iter()
        .find(|d| d.story_quest() == Some(id.into()) && d.allows_entry(level, &completed, &active))
        .context("缺少符合当前阶段的任务迷宫")?;
    s.loc = Location::new(d.town, d.area, 1, 1);
    app.dispatch(s, 15, &d.selection.to_le_bytes(), 100)
        .context("C15")?;
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&d.id.to_le_bytes());
    entry[16..20].copy_from_slice(&u32::from(id).to_le_bytes());
    let packets = app.dispatch(s, 16, &entry, 100).context("C16")?;
    ensure!(
        s.solo.as_ref().and_then(Run::maze) == Some(d.maze),
        "未进入目标迷宫"
    );
    Ok((d, entry, packets))
}

fn defeat_actor(
    app: &App,
    s: &mut Session,
    key: u16,
    actor: &resources::dungeons::Monster,
) -> Result<Vec<wire::Packet>> {
    let mut body = u32::from(key).to_le_bytes().to_vec();
    if actor.cinematic_retirement {
        body.extend([255, 255]);
        body.resize(70, 0);
        body[68] = 7;
    } else {
        body.extend(s.selected.context("未选角")?.to_le_bytes());
    }
    app.dispatch(s, 39, &body, 102)
}

fn battle_with_rejoin(
    app: &App,
    s: &mut Session,
    id: u16,
    dungeon: u32,
    mirror_slot: Option<u16>,
) -> Result<()> {
    let character = s.selected.context("未选角")?;
    let quest = app
        .resources
        .quests
        .native_quests
        .get(id)
        .context("缺少副本任务")?;
    let (d, entry, mut packets) = enter_battle(app, s, id, dungeon)?;
    if d.rooms[0].tournament.is_some() {
        tournament::rounds(app, s, id, d, &packets)?;
        return command(app, s, 33, id, &[0; 5]);
    }
    let mut replayed = false;
    for i in path(d)? {
        let room = &d.rooms[i];
        let mut original = None;
        for layer in 0..=room.battle_layers().len() + usize::from(room.return_to_original) {
            if i != 0 || layer != 0 {
                let mut movement = [0; 11];
                movement[..2].copy_from_slice(&room.cell);
                movement[10] = u8::from(layer != 0);
                packets = app.dispatch(s, 45, &movement, 101).context("C45")?;
            }
            let loaded = app.dispatch(s, 37, &[], 101).context("C37")?;
            if let Some(slot) = mirror_slot.filter(|_| room.return_to_original) {
                let run = s.solo.as_ref().context("镜像战局中断")?;
                if layer == 0 {
                    let gate = room
                        .monsters
                        .iter()
                        .position(|a| room.awaits_before_return(a))
                        .context("缺少切层目标")?;
                    original = Some((run.keys().to_vec(), run.keys()[gate]));
                } else if layer == 1 {
                    // 切层加载完毕后丢弃会话，重走选角、选图和入场。
                    let before = run.clone();
                    let assets = app.db.assets(character)?;
                    let xp = app.db.get(character)?.experience;
                    *s = login(app, 11, slot).0;
                    assert_eq!(s.selected, Some(character));
                    s.loc = Location::new(d.town, d.area, 1, 1);
                    app.dispatch(s, 15, &d.selection.to_le_bytes(), 101)?;
                    packets = app.dispatch(s, 16, &entry, 101)?;
                    let map = &packets
                        .iter()
                        .find(|p| p.kind == 0 && p.id == 29)
                        .context("续局缺少 N29")?
                        .body;
                    assert_eq!(
                        (map[2], map[31], wire::u32at(map, 32)?),
                        (0, 1, before.current_map())
                    );
                    assert!(s.solo_rebuild_original);
                    assert!(!s.solo.as_ref().context("镜像未恢复")?.loaded);
                    app.dispatch(s, 37, &[], 101)?;
                    assert_eq!(s.solo.as_ref(), Some(&before));
                    assert_eq!(app.db.assets(character)?, assets);
                    assert_eq!(app.db.get(character)?.experience, xp);
                }
            }
            let run = s.solo.as_ref().context("战局中断")?;
            ensure!(run.room == i, "未到目标房间");
            let restored = layer != 0 && room.return_to_original && run.current_map() == room.map;
            if restored {
                let body = &packets
                    .iter()
                    .find(|p| p.kind == 0 && p.id == 29)
                    .context("回访缺少 N29")?
                    .body;
                if let Some((keys, gate)) = &original {
                    assert_eq!(
                        (body[2], body[31], wire::u32at(body, 32)?),
                        (2, 1, room.map)
                    );
                    assert_eq!(usize::from(body[36]), keys.len());
                    assert_eq!(run.keys(), keys);
                    assert!(run.defeated_actor(*gate) && !s.solo_rebuild_original);
                    assert!(loaded.iter().any(|p| p.kind == 0
                        && p.id == 38
                        && wire::u16at(&p.body, 0).ok() == Some(*gate)));
                } else if room.monsters.iter().any(|m| room.is_return_boss(m)) {
                    assert_eq!((body[2], body[31], wire::u32at(body, 32)?), (2, 1, room.map));
                    assert_eq!(usize::from(body[36]), run.keys().len());
                } else {
                    ensure!(
                        body.len() == 34 && body[2] == 2 && body[31..] == [0, 0, 0xff],
                        "回访不应重建原房"
                    );
                }
            }
            if quest.dungeon_movie.is_some()
                && matches!(quest.objective, Objective::Battle(SoloObjective::ClearMap {map, ..}) if map == run.current_map())
            {
                command(app, s, 33, id, &[0; 5])?;
            }
            let run = s.solo.as_ref().context("战局中断")?;
            let actors = run.current_monsters(room);
            let map_id = run.current_map();
            for (key, actor) in run.keys().to_vec().into_iter().zip(actors) {
                if actor.nonblocking
                    || s.solo.as_ref().is_some_and(|r| r.defeated_actor(key))
                    || layer == 0 && !room.awaits_before_return(actor)
                {
                    continue;
                }
                // 敌对 APC 也占用战斗对象键。用实际下发的 N29 核对阵营和首领标记。
                if !restored && actor.ai_character && !actor.cinematic_retirement {
                    let map = &packets
                        .iter()
                        .find(|p| p.kind == 0 && p.id == 29)
                        .context("敌对 APC 缺少地图包")?
                        .body;
                    ensure!(wire::u32at(map, 32)? == map_id);
                    let row = map[37..]
                        .chunks_exact(22)
                        .take(usize::from(map[36]))
                        .find(|row| wire::u16at(row, 6).ok() == Some(key))
                        .context("敌对 APC 未分配对象键")?;
                    ensure!(wire::u32at(row, 2)? == actor.ordinal);
                    ensure!(wire::u32at(row, 8)? == actor.template && row[21] == 0);
                    ensure!(row[13] == if actor.boss { 8 } else { 5 });
                }
                let killed = defeat_actor(app, s, key, actor)
                    .with_context(|| format!("C39 地图 {} 对象 {}", room.map, actor.template))?;
                if restored && original.is_some() && killed.contains(&wire::n(31, [0])) {
                    let cleared = app.db.solo_run(character, dungeon)?.context("清场未保存")?;
                    assert!(cleared.defeated_actor(key) && cleared.cleared.is_some());
                    let xp = app.db.get(character)?.experience;
                    let progress = app.db.progress(character, quest.progress.id)?;
                    let duplicate = defeat_actor(app, s, key, actor)?;
                    assert_eq!(duplicate.len(), 2);
                    assert_eq!(duplicate[0], wire::a(39, [1]));
                    assert_eq!(duplicate[1].id, 38);
                    assert_eq!(
                        (
                            wire::u16at(&duplicate[1].body, 0)?,
                            wire::u16at(&duplicate[1].body, 2)?
                        ),
                        (key, 0)
                    );
                    assert_eq!(app.db.solo_run(character, dungeon)?, Some(cleared));
                    assert_eq!(app.db.get(character)?.experience, xp);
                    assert_eq!(app.db.progress(character, quest.progress.id)?, progress);
                    replayed = true;
                }
            }
        }
    }
    ensure!(
        mirror_slot.is_none() || replayed,
        "未核对镜像续局的重复清场"
    );
    ensure!(
        s.solo.as_ref().is_some_and(|r| r.cleared.is_some()),
        "未清场"
    );
    if quest.delivery_dungeon.is_some() {
        command(app, s, 33, id, &[32, 0, 0, 0, 0, 0])?;
    } else if matches!(
        quest.objective,
        Objective::Battle(SoloObjective::ClearMap { .. })
    ) && quest.dungeon_movie.is_none()
    {
        command(app, s, 33, id, &[0; 5])?;
    }
    app.dispatch(s, 46, &[], 103).context("C46")?;
    Ok(())
}

pub(in crate::tests) fn play(app: &App, s: &mut Session, id: u16, answer: u8) -> Result<()> {
    play_step(app, s, id, answer, None)
}

pub(in crate::tests) fn play_step(
    app: &App,
    s: &mut Session,
    id: u16,
    answer: u8,
    rejoin_slot: Option<u16>,
) -> Result<()> {
    let cat = &app.resources.quests.native_quests;
    let q = cat.get(id).context("未登记")?;
    let character = s.selected.context("未选角")?;
    command(app, s, 31, id, &[]).context("接取")?;
    let role = app.db.get(character)?;
    let state = app.character_quests(&role)?;
    let shops = &app.resources.town_shops;
    let visit = |npc| -> Result<Location> {
        let npc = q.npc(npc, &state.completed);
        let (town, area) = shops
            .quest_npc_regions(npc, role.level, &state.completed, &state.active)
            .next()
            .with_context(|| format!("当前阶段无 NPC {npc}"))?;
        let [x, y] = shops
            .quest_npc_positions(
                (town, area),
                npc,
                role.level,
                &state.completed,
                &state.active,
            )
            .next()
            .unwrap_or([1, 1]);
        Ok(Location::new(town, area, x.try_into()?, y.try_into()?))
    };
    if let Some((dungeon, _)) = app.resources.quests.story_room(q) {
        battle_with_rejoin(app, s, id, dungeon, rejoin_slot.filter(|_| id == 3215))?;
    } else {
        match &q.objective {
            Objective::Cinematic { town, area, .. } => {
                s.loc = Location::new(*town, *area, 1, 1);
                command(app, s, 33, id, &[0; 5])?;
            }
            Objective::Meet(npc) => {
                s.loc = if let Some((town, area, _)) = q.meeting_guide {
                    Location::new(town, area, 1, 1)
                } else {
                    visit(*npc)?
                };
                command(app, s, 33, id, &[0, 0, 0, 0, answer])?;
            }
            Objective::ReachTown(range) => {
                let data = &cat.scripts()[&id].objective;
                s.loc = Location::new(
                    range.town,
                    range.area,
                    data[2].max(0).try_into()?,
                    data[3].max(0).try_into()?,
                );
                command(app, s, 33, id, &[0; 5])?;
            }
            Objective::Deliver(_) => {
                s.loc = visit(q.complete_npc.context("缺少交付 NPC")?)?;
                command(app, s, 33, id, &[32, 0, 0, 0, 0, 0])?;
            }
            Objective::UseItem(template) => {
                ensure!(shops.airship_items.contains_key(template), "缺少道具动作");
                let assets = app.db.assets(character)?;
                let slot = assets
                    .items
                    .iter()
                    .filter(|item| item.template == *template)
                    .find_map(wire::inventory::client_bag_slot)
                    .context("缺少已领取的飞船通讯器")?;
                let mut body = [0; 19];
                body[..2].copy_from_slice(&slot.to_le_bytes());
                body[7..11].copy_from_slice(&wire::parsers::towns::MOVE_TO_AIRSHIP.to_le_bytes());
                app.dispatch(s, 507, &body, 100).context("C507")?;
                command(app, s, 33, id, &[0; 5])?;
            }
            _ => anyhow::bail!("需要独立的目标输入"),
        }
    }
    if s.solo.is_none()
        && q.npc_range.is_none()
        && q.meeting_guide.is_none()
        && !matches!(q.objective, Objective::ReachTown(_))
        && let Some(npc) = q.complete_npc
    {
        let target = visit(npc)?;
        if matches!(q.objective, Objective::UseItem(_)) {
            ensure!(
                s.in_town_region(target.town, target.area),
                "道具未送到交付区域"
            );
        }
        s.loc = target;
    }
    if rejoin_slot.is_some()
        && (q.awakening.is_some()
            || matches!(
                q.objective,
                Objective::Collect { .. } | Objective::Deliver(_)
            ))
    {
        claim_and_replay(app, s, id, q)?;
    } else {
        command(app, s, 34, id, &[255, 255, 1, 0, 255, 255]).context("交付")?;
    }
    ensure!(
        app.db.progress(character, q.progress.id)?.claimed,
        "未持久化"
    );
    if s.solo.is_some() {
        app.dispatch(s, 72, &[1, 2, 1], 104).context("返城")?;
    }
    Ok(())
}

// 清场和通关经验已在交付前入账。保留原场景重发，分别核对扣料和觉醒。
fn claim_and_replay(
    app: &App,
    s: &mut Session,
    id: u16,
    q: &resources::quests::Quest,
) -> Result<()> {
    let character = s.selected.context("未选角")?;
    let catalog = &app.resources.catalog;
    let ready = app.db.get(character)?;
    let mut before = app.db.assets(character)?;
    let mut claim = 34u16.to_le_bytes().to_vec();
    claim.extend(id.to_le_bytes());
    claim.extend([255, 255, 1, 0, 255, 255]);
    let in_town = s.scene == crate::session::Scene::Town;
    let reply = app.dispatch(s, 34, &claim, 104)?;
    let saved = app.db.get(character)?;
    let assets = app.db.assets(character)?;
    let progress = app.db.progress(character, q.progress.id)?;
    let credited = saved.cumulative_experience(catalog)? - ready.cumulative_experience(catalog)?;
    assert_eq!(
        credited,
        u64::from(
            app.resources
                .quests
                .native_quests
                .experience(q, ready.level)
                .unwrap_or(0)
        )
    );
    let repeated = if let Some(stage) = q.awakening {
        assert_eq!((ready.stage + 1, saved.stage), (stage, stage));
        assert_eq!(
            (saved.bonus_sp, saved.bonus_tp),
            (ready.bonus_sp, ready.bonus_tp)
        );
        let ack = quests::awakened(id, &saved, credited.try_into()?)?;
        let index = reply
            .iter()
            .position(|p| p == &ack)
            .context("缺少觉醒交付回执")?;
        assert!(reply[..index].contains(&wire::character::skill_book(&saved, catalog)?));
        eprintln!(
            "Q{id} 觉醒阶段 {stage}，任务实收经验 {credited}，可用点数 {:?}",
            saved.points(catalog)?
        );
        quests::awakened(id, &saved, 0)?
    } else {
        let (Objective::Collect { items, .. } | Objective::Deliver(items)) = &q.objective else {
            anyhow::bail!("Q{id} 非扣料或觉醒任务");
        };
        let receipt = |slots: &[(u16, u32)], experience: u32| match q.objective {
            Objective::Deliver(_) if q.epic && in_town => {
                quests::town_delivery_claim(id, slots, experience)
            }
            Objective::Deliver(_) => quests::delivery_claim(id, slots),
            _ => quests::collection_claim(id, slots),
        };
        let consumed = game::quests::consume_collection(&mut before, &app.resources.items, items)?;
        assert!(!consumed.is_empty());
        assert_eq!(reply[0], receipt(&consumed, credited.try_into()?)?);
        for cost in items {
            let item = app.resources.items.get(cost.template)?;
            assert_eq!(
                game::quests::collection_held(&assets, item),
                game::quests::collection_held(&before, item)
            );
        }
        eprintln!("Q{id} 交付实扣 {consumed:?}");
        receipt(&[], 0)?
    };
    let retry = app.dispatch(s, 34, &claim, 105)?;
    assert_eq!(retry[0], repeated);
    assert!(!retry.iter().any(|p| p.kind == 0 && matches!(p.id, 19 | 37)));
    assert_eq!(app.db.assets(character)?, assets);
    assert_eq!(app.db.progress(character, q.progress.id)?, progress);
    assert_eq!(json!(app.db.get(character)?), json!(saved));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT"]
fn v50_mainline_first_segments() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_INPUT")
        .context("缺少 PVF")?
        .into();
    let mut config = Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        ..Config::default()
    };
    config.features.debug_epic_level_top_up = true;
    let mut app = App::fixture_from_config(&config)?;
    for (slot, history, steps) in [
        (1, &[][..], &[3145u16, 4873, 3146][..]),
        (
            2,
            &[3156, 3160, 3191, 3192, 21029, 3193, 3194, 3195, 3196][..],
            &[
                3197, 3199, 3201, 3204, 3206, 3207, 3208, 3211, 3214, 3215, 3216,
            ][..],
        ),
    ] {
        let first = app
            .resources
            .quests
            .native_quests
            .get(steps[0])
            .context("缺少起点")?;
        *app.wire.characters[slot]
            .town
            .iter_mut()
            .find(|p| p.id == 342)
            .context("缺少任务历史")? = quests::completed(history)?;
        let (mut s, _) = login(&app, 11, slot as u16);
        let character = s.selected.unwrap();
        s.refresh_role(app.db.change(character, |role| {
            role.level = first.level.0;
            role.experience = None;
            role.stage = 0;
            role.skills.clear();
            Ok(role.clone())
        })?);
        for &id in steps {
            play(&app, &mut s, id, 0).with_context(|| format!("主线 {id}"))?;
            let saved = app.db.get(character)?;
            eprintln!("交付 {id} 等级 {} 经验 {:?}", saved.level, saved.experience);
            ensure!(app.completed_quests(character)?.contains(&u32::from(id)));
        }
    }
    Ok(())
}

#[test]
#[ignore = "使用原版 PVF，连续推进一条弓箭手路线"]
fn v50_archer_continuous_story() -> Result<()> {
    let dir = PathBuf::from(std::env::var_os("S9A5_MAINLINE_AUDIT").context("缺少输出目录")?);
    ensure!(dir.is_absolute());
    fs::create_dir_all(&dir)?;
    let mut config = Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    };
    config.features.debug_epic_level_top_up = true;
    let mut app = App::fixture_from_config(&config)?;
    *app.wire.characters[1]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .context("缺少任务历史")? = quests::completed(&[])?;
    let (mut s, _) = login(&app, 11, 1);
    let character = s.selected.unwrap();
    s.refresh_role(app.db.change(character, |role| {
        role.level = 1;
        role.experience = None;
        role.stage = 0;
        role.skills.clear();
        Ok(role.clone())
    })?);
    let cat = &app.resources.quests.native_quests;
    let mut rows = Vec::new();
    let mut seen = BTreeSet::new();
    let mut previous = None;
    loop {
        let role = app.db.get(character)?;
        let state = app.character_quests(&role)?;
        let assets = app.db.assets(character)?;
        let next = app
            .available_quests(&role, &state, Some(&assets))?
            .into_iter()
            .filter(|&id| cat.get(id).is_some_and(|q| q.epic))
            .min_by_key(|&id| (cat.get(id).unwrap().level.0, id));
        let Some(id) = next else {
            fs::write(dir.join("continuous.json"), serde_json::to_vec(&rows)?)?;
            let last = previous.context("没有可接的起始主线")?;
            ensure!(
                !cat.successors(last)
                    .iter()
                    .any(|id| cat.scripts().get(id).is_some_and(|q| q.grade == "[epic]")),
                "Q{last} 后主线中断，等级 {} 阶段 {}，候选 {:?}",
                role.level,
                role.stage,
                cat.successors(last)
            );
            eprintln!(
                "弓箭手连续接交 {} 条，末条 {last}，等级 {} 阶段 {}",
                rows.len(),
                role.level,
                role.stage
            );
            break;
        };
        ensure!(seen.insert(id), "重复接取 {id}");
        // 仅在内存测试库移除未穿戴的普通装备，保留材料、任务道具与消耗品。
        let spare = |item: &game::inventory::Item| {
            item.position.container == Container::Bag
                && app
                    .resources
                    .items
                    .get(item.template)
                    .is_ok_and(|d| d.ordinary_shop_equipment())
        };
        if assets.items.iter().any(spare) {
            app.db
                .edit_assets(character, app.db.asset_revision(character)?, |assets, _| {
                    assets.items.retain(|item| !spare(item));
                    Ok(())
                })?;
        }
        let result = play(&app, &mut s, id, 0);
        rows.push(json!({"id":id,"level":role.level,"stage":role.stage,"error":result.as_ref().err().map(|e|format!("{e:#}"))}));
        if result.is_err() || rows.len() % 50 == 0 {
            fs::write(dir.join("continuous.json"), serde_json::to_vec(&rows)?)?;
        }
        result.with_context(|| {
            format!(
                "连续接交第 {} 条 Q{id}，等级 {} 阶段 {}",
                rows.len(),
                role.level,
                role.stage
            )
        })?;
        previous = Some(id);
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对敌对 APC 开场撤场、同号对象和条件触发演出"]
fn v50_story_opening_apcs_wait_for_their_own_receipts() -> Result<()> {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    })?;
    for (quest, dungeon, map, retired, fighting) in [
        (3214, 26, 53536, &[][..], &[55424][..]),
        (3538, 89, 92334, &[10409], &[]),
        (13554, 5107, 35940, &[], &[25505, 25505, 25504]),
        (22078, 100003726, 100010841, &[33108, 33109, 33110], &[]),
        (22094, 100003730, 100010848, &[35012], &[]),
    ] {
        let room = app.resources.solo_dungeons[&dungeon]
            .iter()
            .find(|d| d.story_quest() == Some(quest))
            .and_then(|d| d.rooms.iter().find(|r| r.map == map))
            .with_context(|| format!("缺少 Q{quest} 地图 {map}"))?;
        let templates = |cinematic| {
            room.monsters
                .iter()
                .filter(|a| a.ai_character && !a.nonblocking && a.cinematic_retirement == cinematic)
                .map(|a| a.template)
                .collect::<Vec<_>>()
        };
        assert_eq!(templates(true), retired, "Q{quest} 开场撤场");
        assert_eq!(templates(false), fighting, "Q{quest} 可战斗 APC");
    }
    Ok(())
}

mod answers;
mod awakening;
mod fame;
pub(super) mod first_job;
mod materials;
mod side_quests;
mod story_rooms;
mod story_return;
mod tournament;
