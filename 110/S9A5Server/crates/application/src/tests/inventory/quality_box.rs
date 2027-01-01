use super::*;
use crate::{Config, replay::RecentRequests, tests::login};
use anyhow::{Context, Result};
use game::{equipment::GOLDEN_WEAPON_QUALITY_SEED, inventory::{Container, Position}};
use wire::{Packet, quality_box::USE, u32at};

fn adjustment(target_slot: u16, template: u32, list: u8, source_slot: u16) -> Vec<u8> {
    let mut body = target_slot.to_le_bytes().to_vec();
    body.extend(template.to_le_bytes());
    body.push(list);
    body.extend(source_slot.to_le_bytes());
    body.extend([0, 0]);
    body
}

fn check_quality(packets: &[Packet], remaining: u32) -> Result<()> {
    assert_eq!(packets.iter().map(|p| (p.kind, p.id)).collect::<Vec<_>>(), [(0, 14), (1, 81), (0, 14)]);
    assert_eq!(u32at(&packets[0].body, 9)?, GOLDEN_WEAPON_QUALITY_SEED);
    assert_eq!(&packets[1].body[..3], &[1, 65, 0]);
    assert_eq!(u32at(&packets[1].body, 3)?, remaining);
    assert_eq!(&packets[1].body[7..], &[2, 0]);
    assert_eq!(u32at(&packets[2].body, 9)?, remaining);
    Ok(())
}

#[test]
fn golden_weapon_box_preserves_original_attributes_rolls_back_and_reopens() -> Result<()> {
    let temp = std::env::var_os("S9A5_TEST_TEMP").map(std::path::PathBuf::from).unwrap_or_else(std::env::temp_dir);
    let database = temp.join(format!("s9-golden-quality-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(&items, br#"[
        {"template":400,"name":"Weapon","max_stack":1,"equipment_slot":0,
         "client_equipment":{"template":811400,"durability":48,"fixed_growth":[1,2,3,4]}},
        {"template":401,"name":"Golden weapon box","max_stack":5,"client_material":401,
         "bag_page":"consumables","golden_weapon_quality_box":true},
        {"template":402,"name":"Armor","max_stack":1,"equipment_slot":1,
         "client_equipment":{"template":811402,"durability":40}},
        {"template":403,"name":"Other box","max_stack":5,"client_material":403,"bag_page":"consumables"}
    ]"#)?;
    let config = Config { database: database.clone(), items: Some(items.clone()), ..Default::default() };
    let app = App::fixture_from_config(&config)?;
    let (mut session, _) = login(&app, 11, 0);
    let id = session.selected.unwrap();
    let catalog = &app.resources.items;
    let revision = app.db.assets(id)?.revision;
    app.db.edit_assets(id, revision, |assets, _| {
        for (template, quantity) in [(400, 1), (401, 2), (402, 1), (403, 1)] {
            assets.grant(catalog.get(template)?, quantity, Value::Null)?;
        }
        let gear = assets.items.iter_mut().find(|item| item.template == 400).unwrap();
        gear.durability = Some(17);
        gear.metadata["reinforcement"] = 4.into();
        gear.metadata["forging"] = 2.into();
        gear.metadata["enchant_card"] = 99.into();
        Ok(())
    })?;
    let before = app.db.assets(id)?;
    let old = before.items.iter().find(|item| item.template == 400).unwrap();
    assert_eq!(old.position, Position::bag(0)?);
    let mut expected = old.clone();
    expected.metadata["quality_seed"] = GOLDEN_WEAPON_QUALITY_SEED.into();

    let mut recent = RecentRequests::default();
    let valid = adjustment(9, 811400, 0, 65);
    for invalid in [adjustment(9, 811402, 0, 65), adjustment(10, 811402, 0, 65), adjustment(9, 811400, 0, 66)] {
        assert!(recent.dispatch(&app, &mut session, USE, 1, &invalid, 1).is_err());
        assert_eq!(app.db.assets(id)?, before);
    }
    let lock = |template, locked, until| {
        let revision = app.db.assets(id)?.revision;
        app.db.edit_assets(id, revision, |assets, _| {
            let item = assets.items.iter_mut().find(|item| item.template == template).unwrap();
            item.sort_locked = locked;
            item.trade_lock_until = until;
            Ok(())
        })
    };
    for (template, locked, until) in [(400, true, None), (401, true, None),
        (400, false, Some(0)), (400, false, Some(1_900_000_000)), (401, false, Some(1_900_000_000))] {
        lock(template, locked, until)?;
        let protected = app.db.assets(id)?;
        assert!(recent.dispatch(&app, &mut session, USE, 1, &valid, 1).is_err());
        assert_eq!(app.db.assets(id)?, protected);
        lock(template, false, None)?;
    }
    // 已完成领域扣除及品级更新后，任何构包错误也必须中止原事务。
    let rollback = app.db.assets(id)?;
    assert!(app.edit_player_assets(id, |_, assets, role| {
        assets.adjust_golden_weapon_quality(catalog, role, Position::bag(64)?, Position::bag(0)?, 811400)?;
        anyhow::bail!("quality projection rollback")
    }).is_err());
    assert_eq!(app.db.assets(id)?, rollback);

    // 在等待期届满前断线，重登录时不要依赖本次会话预约的解锁计时器。
    const EXPIRES: u64 = 1_800_000_000;
    lock(400, false, Some(EXPIRES))?;
    lock(402, false, Some(EXPIRES + 10))?;
    let waiting = app.db.assets(id)?;
    assert!(recent.dispatch(&app, &mut session, USE, 1, &valid, EXPIRES - 1).is_err());
    assert_eq!(app.db.assets(id)?, waiting);
    drop(app);

    let app = App::fixture_from_config(&config)?;
    let (mut session, _) = login(&app, 11, 0);
    assert_eq!(app.db.assets(id)?, waiting);
    let mut recent = RecentRequests::default();
    let catalog = &app.resources.items;
    let role = app.db.get(id)?;
    let before_fame = role.fame(&app.resources.catalog, catalog, waiting.fame_equipment());
    let invalid = adjustment(9, 811402, 0, 65);
    assert!(recent.dispatch(&app, &mut session, USE, 1, &invalid, EXPIRES).is_err());
    assert_eq!(app.db.assets(id)?, waiting);
    let sql = rusqlite::Connection::open(&database)?;
    sql.execute_batch("CREATE TRIGGER reject_quality AFTER UPDATE ON character_assets BEGIN SELECT RAISE(ABORT,'quality rollback'); END;")?;
    assert!(recent.dispatch(&app, &mut session, USE, 1, &valid, EXPIRES).is_err());
    assert_eq!(app.db.assets(id)?, waiting);
    sql.execute_batch("DROP TRIGGER reject_quality")?;
    drop(sql);
    check_quality(&recent.dispatch(&app, &mut session, USE, 1, &valid, EXPIRES)?, 1)?;
    let changed = app.db.assets(id)?;
    assert_eq!(changed.gold, before.gold);
    assert_eq!(changed.items.iter().find(|item| item.template == 400), Some(&expected));
    assert_eq!(changed.items.iter().find(|item| item.template == 402).unwrap().trade_lock_until, Some(EXPIRES + 10));
    assert_eq!(role.fame(&app.resources.catalog, catalog, changed.fame_equipment()), before_fame);
    let replay = recent.dispatch(&app, &mut session, USE, 1, &valid, EXPIRES + 1)?;
    assert_eq!(replay[0], wire::a(USE, [0, 19, 0]));
    assert_eq!(app.db.assets(id)?, changed);

    let mut wear = charm_move(9, 811400, 3, 12, 0);
    wear[7] = 1;
    app.dispatch(&mut session, 19, &wear, EXPIRES + 2)?;
    expected.position = Position::worn(0)?;
    let worn = app.db.assets(id)?;
    let role = app.db.get(id)?;
    let worn_fame = role.fame(&app.resources.catalog, catalog, worn.fame_equipment());
    assert_eq!(worn.items.iter().find(|item| item.template == 400), Some(&expected));
    let worn_request = adjustment(12, 811400, 3, 65);
    let sql = rusqlite::Connection::open(&database)?;
    sql.execute_batch("CREATE TRIGGER reject_quality AFTER UPDATE ON character_assets BEGIN SELECT RAISE(ABORT,'quality rollback'); END;")?;
    assert!(recent.dispatch(&app, &mut session, USE, 2, &worn_request, EXPIRES + 3).is_err());
    assert_eq!(app.db.assets(id)?, worn);
    sql.execute_batch("DROP TRIGGER reject_quality")?;
    drop(sql);
    check_quality(&recent.dispatch(&app, &mut session, USE, 2, &worn_request, EXPIRES + 4)?, 0)?;
    let saved = app.db.assets(id)?;
    assert!(!saved.items.iter().any(|item| item.template == 401));
    assert_eq!(saved.items.iter().find(|item| item.template == 400), Some(&expected));
    assert_eq!(role.fame(&app.resources.catalog, catalog, saved.fame_equipment()), worn_fame);
    drop(app);

    let app = App::fixture_from_config(&config)?;
    let (mut session, town) = login(&app, 11, 0);
    let actor = town.iter().find(|p| p.id == 2 && p.body[0] == 1).context("缺少穿戴投影")?;
    assert_eq!(actor.body[347], 12);
    assert_eq!(u32at(&actor.body, 352)?, GOLDEN_WEAPON_QUALITY_SEED);
    wear[3..7].fill(0);
    wear[14..18].copy_from_slice(&811400u32.to_le_bytes());
    app.dispatch(&mut session, 19, &wear, 7)?;
    expected.position = Position::bag(0)?;
    let (_, town) = login(&app, 11, 0);
    let bag = town.iter().find(|p| p.id == 13 && p.body[0] == 0).context("缺少背包投影")?;
    let row = bag.body[5..].chunks_exact(203).find(|r| u32at(r, 2).ok() == Some(811400)).context("缺少调整后的武器")?;
    assert_eq!(u32at(row, 6)?, GOLDEN_WEAPON_QUALITY_SEED);
    assert_eq!(app.db.assets(id)?.items.iter().find(|item| item.template == 400), Some(&expected));
    drop(app);
    std::fs::remove_file(database)?;
    std::fs::remove_file(items)?;
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_golden_weapon_quality_box_reads_native_permanent_resource() -> Result<()> {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into() }),
        ..Default::default()
    })?;
    let items = &app.resources.items;
    assert!(items.get(2683895)?.golden_weapon_quality_box);
    for other in [490000155, 10150860, 10150861, 10150862, 10150863, 10150903, 490013009, 490013699,
        490709514, 15, 897, 10302434, 490017880] {
        assert!(!items.get(other).is_ok_and(|definition| definition.golden_weapon_quality_box));
    }
    let (mut session, _) = login(&app, 11, 1);
    let id = session.selected.unwrap();
    let before = app.db.assets(id)?;
    let weapon = before.items.iter().find(|item| item.position.container == Container::Worn && item.position.slot == 0)
        .context("缺少原生测试武器")?;
    let template = items.get(weapon.template)?.client_equipment.unwrap().template;
    app.db.edit_assets(id, before.revision, |assets, _| assets.grant(items.get(2683895)?, 1, Value::Null))?;
    check_quality(&app.dispatch(&mut session, USE, &adjustment(12, template, 3, 65), 1)?, 0)?;
    let mut expected = weapon.clone();
    expected.metadata["quality_seed"] = GOLDEN_WEAPON_QUALITY_SEED.into();
    assert_eq!(app.db.assets(id)?.items.iter().find(|item| item.identity() == weapon.identity()), Some(&expected));
    Ok(())
}
