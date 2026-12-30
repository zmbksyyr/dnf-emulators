use super::*;
use game::inventory::{Assets, BAG_EQUIPMENT_PAGE, Item};
use resources::quests::quest_progress_id;
use wire::Packet;

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对各职业首次转职与建角直接选职的授予技能"]
fn v50_first_job_grants_match_all_pvf_branches() -> Result<()> {
    let path = PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?);
    let catalog = resources::prepare_pvf(&mut Archive::open(&path)?)?;
    let grants = |role: &game::Role| {
        role.skills
            .iter()
            .map(|s| (s.id, (s.floor, s.level)))
            .collect::<BTreeMap<_, _>>()
    };
    let mut checked = 0;
    for (&job, career) in &catalog.jobs {
        let base = game::Role::new_character(&catalog, "First".into(), job, 0)?;
        for &grow in career.branches.iter().filter(|&&g| g != 0) {
            let direct = game::Role::new_character(&catalog, "Direct".into(), job, grow)?;
            let mut selected = base.clone();
            selected.choose_first_job(&catalog, grow)?;
            assert_eq!(grants(&selected), grants(&direct), "职业 {job}/{grow}");
            assert_eq!(selected.points(&catalog)?, direct.points(&catalog)?);
            checked += 1;
        }
    }
    assert_eq!(checked, 65);
    Ok(())
}

fn archer(grow: u8) -> Result<(App, u16, game::Role)> {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    })?;
    let mut s = Session::new(11, 33102);
    app.dispatch(&mut s, 1, b"\x05\0\0\x0010001", 1)?;
    let mut body = vec![16];
    body.extend(b"\x07\0\0\0NewArco");
    body.extend([0, 0, 0, 0, 255, 0, grow, 0, 0, 0, 0]);
    let created = app.dispatch(&mut s, wire::character::CREATE, &body, 2)?;
    let slot = wire::u16at(&created[0].body, 1)?;
    let role = app.db.role_at_slot(slot)?;
    assert_eq!(
        (role.job, role.grow, role.stage, role.level),
        (16, grow, 0, 1)
    );
    app.db.change(role.id, |r| {
        r.pending_tutorial = None;
        Ok(())
    })?;
    Ok((app, slot, role))
}

fn enter(app: &App, slot: u16) -> Result<(Session, Vec<Packet>)> {
    let mut s = Session::new(11, 33102);
    app.dispatch(&mut s, 1, b"\x05\0\0\x0010001", 1)?;
    app.dispatch(&mut s, 8, &[], 2)?;
    app.dispatch(&mut s, 4, &slot.to_le_bytes(), 3)?;
    let town = app.dispatch(&mut s, 666, &[], 4)?;
    Ok((s, town))
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，缪斯满包交付失败后出售旧装备，重试领取并核对重登"]
fn v50_creation_branch_sells_prior_gear_before_next_reward() -> Result<()> {
    let (app, slot, role) = archer(1)?;
    let cat = &app.resources.quests.native_quests;
    let quest = cat.get(3259).context("缺少后继主线")?;
    let history = sweep::prior(cat, 3259, role.job, role.grow);
    let id = role.id;
    app.db.change(id, |r| {
        r.level = quest.level.0;
        r.experience = None;
        r.refresh(&app.resources.catalog, false)
    })?;
    // 只还原前置主线的普通装备，不填充任意物品，也不替角色清包。
    for &prior in &history {
        app.db.record_progress(id, quest_progress_id(prior), |p| {
            p.claimed = true;
            Ok(())
        })?;
    }
    app.db
        .edit_assets(id, app.db.asset_revision(id)?, |assets, _| {
            for prior in history
                .iter()
                .filter_map(|&q| cat.get(q))
                .filter(|q| q.epic)
            {
                for reward in prior
                    .progress
                    .items
                    .iter()
                    .chain(prior.rewards_for_character(role.job, role.grow))
                {
                    let item = app.resources.items.get(reward.template)?;
                    if item.ordinary_shop_equipment() {
                        assets.grant(item, reward.quantity, serde_json::Value::Null)?;
                    }
                }
            }
            Ok(())
        })?;
    sell_for_3259(&app, slot, false)?;
    Ok(())
}

const SALE_TIME: u64 = 105;

pub(super) fn sell_gear(app: &App, s: &mut Session, batch: &[&Item]) -> Result<Assets> {
    let character = s.selected.context("未选角")?;
    let mut expected = app.db.assets(character)?;
    ensure!(
        batch.iter().all(|item| expected.items.contains(item)),
        "待售装备已变更"
    );
    expected.expire_trade_locks(SALE_TIME);
    let room = app
        .resources
        .catalog
        .starting_town
        .context("缺少赛丽亚房间")?;
    s.loc = Location::new(room.town, room.area, room.x, room.y);
    let mut sale = 2u32.to_le_bytes().to_vec();
    sale.extend(15u32.to_le_bytes());
    sale.push(batch.len().try_into()?);
    let mut rows = Vec::new();
    for item in batch {
        let index = wire::inventory::client_bag_slot(item).context("没有客户端装备格")?;
        expected.sell_bag_item(&app.resources.items, item.position.slot, 1)?;
        sale.push(0);
        sale.extend(index.to_le_bytes());
        sale.extend(1u32.to_le_bytes());
        sale.extend(((u32::from(index) + 1) * 2).to_le_bytes());
        rows.push((index, 1));
    }
    let sold = app
        .dispatch(s, 22, &sale, SALE_TIME)
        .context("C22 出售前置奖励")?;
    assert_eq!(sold[0], wire::shop::sold(expected.gold, &rows)?);
    assert_eq!((sold[1].kind, sold[1].id), (0, 13));
    expected.revision += 1;
    let after = app.db.assets(character)?;
    assert_eq!(after, expected);
    Ok(after)
}

// 3259 之后按实际奖励所缺的格数出售旧装备，不移除其他背包物品。
pub(in crate::tests) fn sell_for_reward(
    app: &App,
    s: &mut Session,
    quest: &resources::quests::Quest,
    assets: &mut Assets,
) -> Result<()> {
    let role = s.role.as_ref().context("未选角")?;
    let catalog = &app.resources.items;
    let in_page =
        |i: &&Item| i.position.container == Container::Bag && i.position.slot < BAG_EQUIPMENT_PAGE;
    let free = usize::from(BAG_EQUIPMENT_PAGE) - assets.items.iter().filter(in_page).count();
    let mut needed = 0;
    for reward in quest
        .progress
        .items
        .iter()
        .chain(quest.rewards_for_character(role.job, role.grow))
    {
        if catalog.get(reward.template)?.ordinary_shop_equipment() {
            needed += reward.quantity as usize;
        }
    }
    if needed <= free {
        return Ok(());
    }
    let mut gear: Vec<_> = assets
        .items
        .iter()
        .filter(in_page)
        .filter(|i| {
            !i.bound()
                && i.trade_lock(SALE_TIME) == game::inventory::TradeLockState::Unlocked
                && i.quantity == 1
                && wire::equipment::client_equipment(catalog, i).is_some()
                && catalog.get(i.template).is_ok_and(|item| {
                    item.ordinary_shop_equipment()
                        && (item.equipment_sale.is_some() || item.sell_price.is_some())
                })
        })
        .collect();
    gear.sort_by_key(|item| item.identity());
    let sell = gear.get(..needed - free).context("可出售的旧装备不足")?;
    eprintln!(
        "Q{} 需要 {needed} 格，空闲 {free} 格，出售 {} 件旧装备",
        quest.progress.client_quest.unwrap(),
        sell.len()
    );
    *assets = sell_gear(app, s, sell)?;
    Ok(())
}

pub(in crate::tests) fn sell_for_3259(app: &App, slot: u16, split_sale: bool) -> Result<Session> {
    let (mut s, _) = enter(app, slot)?;
    let id = s.selected.context("未选角")?;
    let cat = &app.resources.quests.native_quests;
    let quest = cat.get(3259).context("缺少后继主线")?;
    let story = app.resources.quests.story_room(quest);
    if let Some((dungeon, _)) = story {
        command(app, &mut s, 31, 3259, &[])?;
        battle(app, &mut s, 3259, dungeon)?;
    }
    // 若在剧情副本交付，清场与 C46 的收益已入账，只比较 C34 前后。
    let ready = app.db.get(id)?;
    let before = app.db.assets(id)?;
    let gear = |item: &&game::inventory::Item| {
        item.position.container == Container::Bag
            && app
                .resources
                .items
                .get(item.template)
                .is_ok_and(|d| d.ordinary_shop_equipment())
    };
    let capacity = usize::from(game::inventory::BAG_EQUIPMENT_PAGE);
    assert_eq!(before.items.iter().filter(gear).count(), capacity);
    let rewards: Vec<_> = quest
        .progress
        .items
        .iter()
        .chain(quest.rewards_for_character(ready.job, ready.grow))
        .filter(|r| {
            app.resources
                .items
                .get(r.template)
                .is_ok_and(|d| d.ordinary_shop_equipment())
        })
        .collect();
    assert_eq!(rewards.len(), 2);
    let claim = |s: &mut Session| command(app, s, 34, 3259, &[255, 255, 1, 0, 255, 255]);
    let error = if story.is_some() {
        claim(&mut s).unwrap_err()
    } else {
        let error = play(app, &mut s, 3259, 0).unwrap_err();
        assert_eq!(error.to_string(), "交付");
        error
    };
    assert_eq!(error.root_cause().to_string(), "背包空间不足", "{error:#}");
    let pending = app.db.progress(id, quest.progress.id)?;
    assert!(pending.accepted && !pending.claimed);
    assert_eq!(app.db.assets(id)?, before);
    assert_eq!(json!(app.db.get(id)?), json!(ready));

    // 仅预置城镇位置。副本内交付失败须先正常返城，再去赛丽亚处出售。
    let target = s.loc;
    let return_to_town = |s: &mut Session| -> Result<()> {
        if s.solo.is_some() {
            app.dispatch(s, 72, &[1, 2, 1], 104)?;
            assert!(s.solo.is_none());
        }
        Ok(())
    };
    return_to_town(&mut s)?;
    // 赛丽亚的物品商店。只卖出最早一批奖励中需要腾出的格数。
    let first = cat.get(3145).unwrap();
    let to_sell: Vec<_> = before
        .items
        .iter()
        .filter(gear)
        .filter(|item| {
            first
                .rewards_for_character(ready.job, ready.grow)
                .any(|r| r.template == item.template)
        })
        .take(rewards.len())
        .collect();
    assert_eq!(to_sell.len(), rewards.len());
    let mut sold_count = 0;
    let mut gold = before.gold;
    for batch in to_sell.chunks(if split_sale { 1 } else { to_sell.len() }) {
        let after = sell_gear(app, &mut s, batch)?;
        sold_count += batch.len();
        assert_eq!(after.items.len() + sold_count, before.items.len());
        assert!(after.gold > gold);
        gold = after.gold;
        assert_eq!(app.db.progress(id, quest.progress.id)?, pending);
        if let Some((dungeon, _)) = story {
            battle(app, &mut s, 3259, dungeon)?;
        } else {
            s.loc = target;
        }
        if sold_count < rewards.len() {
            // 只腾一格时第二件发放失败，第一件也不能留下。
            let partial = app.db.assets(id)?;
            let role = app.db.get(id)?;
            let error = claim(&mut s).unwrap_err();
            assert_eq!(error.root_cause().to_string(), "背包空间不足", "{error:#}");
            assert_eq!(app.db.assets(id)?, partial);
            assert_eq!(json!(app.db.get(id)?), json!(role));
            assert_eq!(app.db.progress(id, quest.progress.id)?, pending);
            return_to_town(&mut s)?;
            let (resumed, town) = enter(app, slot)?;
            assert_eq!(resumed.selected, Some(id));
            assert_eq!(app.db.assets(id)?, partial);
            assert_eq!(app.db.progress(id, quest.progress.id)?, pending);
            assert!(town.contains(&app.quest_snapshots(id)?[1]));
            let (completed, active) = app.entry_quest_states(id)?;
            assert!(!completed.contains(&3259) && active.contains(&3259));
            s = resumed;
        }
    }
    let after = app.db.assets(id)?;
    let retry = app.db.get(id)?;
    claim(&mut s)?;
    let saved = app.db.assets(id)?;
    let credited = app.db.get(id)?;
    assert!(app.db.progress(id, quest.progress.id)?.claimed);
    assert_eq!(
        credited.cumulative_experience(&app.resources.catalog)?,
        retry.cumulative_experience(&app.resources.catalog)?
            + u64::from(cat.experience(quest, retry.level).unwrap_or(0))
    );
    assert_eq!(saved.items.iter().filter(gear).count(), capacity);
    for old in before.items.iter().filter(gear) {
        assert_eq!(saved.items.contains(old), !to_sell.contains(&old));
    }
    let mut added: Vec<_> = saved
        .items
        .iter()
        .filter(gear)
        .filter(|item| !after.items.contains(item))
        .map(|item| (item.template, item.quantity))
        .collect();
    let mut expected: Vec<_> = rewards.iter().map(|r| (r.template, r.quantity)).collect();
    added.sort_unstable();
    expected.sort_unstable();
    assert_eq!(added, expected);

    claim(&mut s)?;
    assert_eq!(app.db.assets(id)?, saved);
    assert_eq!(json!(app.db.get(id)?), json!(credited));
    return_to_town(&mut s)?;
    let (resumed, packets) = enter(app, slot)?;
    assert_eq!(resumed.selected, Some(id));
    let completed = app.completed_quests(id)?;
    assert!(completed.contains(&3259));
    assert!(packets.contains(&quests::completed(&completed)?));
    let loaded = resumed.role.as_deref().context("重登未选角")?;
    assert_eq!(
        (loaded.level, loaded.experience),
        (credited.level, credited.experience)
    );
    assert_eq!(app.db.assets(id)?, saved);
    Ok(resumed)
}

fn check_actor(app: &App, role: &game::Role, packets: &[Packet]) -> Result<()> {
    let actor = packets
        .iter()
        .find(|p| p.kind == 0 && p.id == 2 && p.body.first() == Some(&0))
        .context("缺少转职后的 N2 模式 0")?;
    assert_eq!(wire::u16at(&actor.body, 215)?, role.id);
    let offset = 221 + role.name.len();
    assert_eq!(
        &actor.body[offset..offset + 3],
        &[role.job, role.grow, role.level]
    );
    assert!(packets.contains(&wire::builders::skills::book(role, &app.resources.catalog)?));
    Ok(())
}

fn choose(app: &App, s: &mut Session, grow: u8) -> Result<Vec<u16>> {
    let id = s.selected.context("未选角")?;
    let mut before = app.db.get(id)?;
    let assets = app.db.assets(id)?;
    let state = app.character_quests(&before)?;
    let mut body = [0xa5; 14];
    body[13] = grow;
    let packets = app.dispatch(s, 1881, &body, 10)?;
    assert_eq!(packets.last(), Some(&wire::a(1881, [1])));
    let saved = app.db.get(id)?;
    assert_eq!(json!(s.role.as_deref().unwrap()), json!(saved));
    assert_eq!(app.db.assets(id)?, assets);
    let career = saved.career(&app.resources.catalog)?;
    assert!(
        career
            .grants
            .iter()
            .any(|&(branch, stage, skill, rank, level)| {
                branch == grow
                    && stage == 0
                    && level <= saved.level
                    && rank > 0
                    && saved.skills.iter().any(|r| r.id == skill && r.floor > 0)
            })
    );
    // 除分支和技能外保留全部角色字段，包含经验、觉醒、城镇及额外技能点。
    before.grow = grow;
    before.skills.clone_from(&saved.skills);
    assert_eq!(json!(saved), json!(before));
    check_actor(app, &saved, &packets)?;
    assert!(packets.contains(&quests::completed(&state.completed)?));
    assert!(packets.contains(&quests::active_progress(&[])?));
    let offers = app.available_quests(&saved, &state, Some(&assets))?;
    assert!(packets.contains(&quests::available(saved.level, &offers)?));
    Ok(offers)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，建角后首次转职并按职业领取 Q3145"]
fn v50_first_job_before_starting_epic_reward() -> Result<()> {
    let (app, slot, role) = archer(0)?;
    let (mut s, _) = enter(&app, slot)?;
    assert!(choose(&app, &mut s, 1)?.contains(&3145));
    play(&app, &mut s, 3145, 0)?;
    let quest = app.resources.quests.native_quests.get(3145).unwrap();
    let rewards: Vec<_> = quest.rewards_for_character(16, 1).collect();
    assert!(!rewards.is_empty());
    let assets = app.db.assets(role.id)?;
    for reward in rewards {
        assert!(
            app.resources
                .items
                .get(reward.template)?
                .client_equipment
                .is_some()
        );
        let count: u32 = assets
            .items
            .iter()
            .filter(|item| {
                item.position.container == Container::Bag && item.template == reward.template
            })
            .map(|item| item.quantity)
            .sum();
        assert_eq!(count, reward.quantity, "Q3145 装备 {}", reward.template);
    }
    let saved = app.db.get(role.id)?;
    let (resumed, packets) = enter(&app, slot)?;
    let loaded = resumed.role.as_deref().unwrap();
    assert_eq!(
        (loaded.id, loaded.job, loaded.grow, loaded.stage),
        (role.id, 16, 1, 0)
    );
    assert_eq!(loaded.skills, saved.skills);
    check_actor(&app, loaded, &packets)?;
    assert_eq!(app.db.assets(role.id)?, assets);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，Q3355 后补转猎人并接取一觉"]
fn v50_first_job_unlocks_only_the_selected_awakening() -> Result<()> {
    let (app, slot, role) = archer(0)?;
    let id = role.id;
    let cat = &app.resources.quests.native_quests;
    let prior = cat.get(3355).context("缺少一觉前置")?;
    app.db.change(id, |r| {
        r.level = prior.level.0;
        r.experience = None;
        r.refresh(&app.resources.catalog, false)
    })?;
    for q in [3156, 3332, 3355] {
        app.db.record_progress(id, quest_progress_id(q), |p| {
            p.claimed = true;
            Ok(())
        })?;
    }
    app.db
        .edit_assets(id, app.db.asset_revision(id)?, |assets, _| {
            assets.gold += cat.gold(prior, prior.level.0).context("缺少前置金币")?;
            for reward in &prior.progress.items {
                assets.grant(
                    app.resources.items.get(reward.template)?,
                    reward.quantity,
                    json!(null),
                )?;
            }
            Ok(())
        })?;
    let assets = app.db.assets(id)?;
    assert!(!assets.items.is_empty());
    let (mut s, _) = enter(&app, slot)?;
    assert!(command(&app, &mut s, 31, 22606, &[]).is_err());
    let offers = choose(&app, &mut s, 3)?;
    assert!(offers.contains(&22606));
    assert!([21096, 21137, 22607].iter().all(|q| !offers.contains(q)));
    command(&app, &mut s, 31, 22606, &[])?;
    let saved = app.db.get(id)?;
    let history = app.entry_quest_states(id)?;
    assert!(history.1.contains(&22606));
    let mut again = [0; 14];
    again[13] = 3;
    let repeated = app.dispatch(&mut s, 1881, &again, 101)?;
    assert_eq!(repeated.last(), Some(&wire::a(1881, [1])));
    again[13] = 1;
    assert!(app.dispatch(&mut s, 1881, &again, 102).is_err());
    assert_eq!(app.db.assets(id)?, assets);
    assert_eq!(json!(app.db.get(id)?), json!(saved));
    assert_eq!(json!(s.role.as_deref().unwrap()), json!(saved));
    assert_eq!(app.entry_quest_states(id)?, history);
    Ok(())
}
