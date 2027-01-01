use super::*;
use crate::{Config, replay::RecentRequests, tests::login};
use anyhow::{Context, Result};
use game::inventory::{Assets, Container, Position};
use wire::{dimensional::{INVEST, Request}, u16at, u32at};

fn random_request(slot: u16, gear: u32, source: u16, book: u32, attribute: u8) -> [u8; 18] {
    let mut body = [0; 18];
    body[0] = 3;
    body[4] = 2;
    body[5..7].copy_from_slice(&slot.to_le_bytes());
    body[7..11].copy_from_slice(&gear.to_le_bytes());
    body[11..13].copy_from_slice(&source.to_le_bytes());
    body[13..17].copy_from_slice(&book.to_le_bytes());
    body[17] = attribute;
    body
}

fn check_amplification_reply(packets: &[wire::Packet], source: u16, target: u16, gear: u32, quantity: u32) -> Result<u8> {
    let ack = &packets[0];
    assert_eq!((ack.kind, ack.id, ack.body.len()), (1, INVEST, 18));
    assert_eq!(&ack.body[..2], &[1, 2]);
    assert_eq!((u16at(&ack.body, 2)?, u32at(&ack.body, 4)?, u16at(&ack.body, 12)?), (source, quantity, target));
    assert_eq!(u32at(&ack.body, 8)?, 3);
    let level = ack.body[15];
    assert!((3..=6).contains(&level));
    assert_eq!(&ack.body[14..], &[2, level, 0, level]);
    assert_eq!((packets[1].id, packets[1].body[0], u16at(&packets[1].body, 3)?, u32at(&packets[1].body, 9)?), (14, 0, source, quantity));
    assert_eq!((packets[2].id, packets[2].body[0], u16at(&packets[2].body, 3)?, u32at(&packets[2].body, 5)?), (14, 3, target, gear));
    assert_eq!((packets[2].body[13], packets[2].body[22]), (level, 2));
    Ok(level)
}

#[test]
fn permanent_random_dimension_preserves_worn_instance_and_rolls_back() -> Result<()> {
    let path = std::env::temp_dir().join(format!("s9a5-random-dimension-{}.sqlite", std::process::id()));
    let items = path.with_extension("json");
    std::fs::write(&items, br#"[
        {"template":400,"name":"Coat","max_stack":1,"equipment_slot":2,"minimum_level":55,"fame":400,
         "enhancement_fame_rarity":4,"client_equipment":{"template":811400,"durability":48,"fixed_growth":[1,2,3,4]}},
        {"template":401,"name":"Random book","max_stack":5,"client_material":811401,"bag_page":"consumables",
         "dimensional_book":{"count":1,"fixed_attribute":0,"equipment_levels":[55,255],"amplification_random":[[3,50],[4,30],[5,15],[6,5]]}},
        {"template":402,"name":"Ordinary book","max_stack":5,"client_material":811402,"bag_page":"consumables",
         "dimensional_book":{"count":1,"fixed_attribute":0}}
    ]"#)?;
    let config = Config { database: path.clone(), items: Some(items.clone()), ..Default::default() };
    let app = App::fixture_from_config(&config)?;
    let (mut session, _) = login(&app, 11, 1);
    let id = session.selected.unwrap();
    let catalog = &app.resources.items;
    app.db.edit_assets(id, app.db.asset_revision(id)?, |assets, _| {
        assets.grant(catalog.get(400)?, 1, Value::Null)?;
        assets.grant(catalog.get(401)?, 2, Value::Null)?;
        assets.grant(catalog.get(402)?, 1, Value::Null)?;
        let gear = assets.items.iter_mut().find(|item| item.template == 400).unwrap();
        gear.durability = Some(17);
        gear.metadata["enchant_card"] = 99.into();
        Ok(())
    })?;
    let before_wear = app.db.assets(id)?;
    let bag_slot = |assets: &Assets, template| assets.items.iter().find(|item| item.template == template)
        .and_then(wire::inventory::client_bag_slot).context("缺少实际槽位");
    let mut wear = charm_move(u8::try_from(bag_slot(&before_wear, 400)?)?, 811400, 3, 14, 0);
    wear[7] = 1;
    app.dispatch(&mut session, 19, &wear, 1)?;
    let before = app.db.assets(id)?;
    let source = bag_slot(&before, 401)?;
    let ordinary = bag_slot(&before, 402)?;
    let body = random_request(14, 811400, source, 811401, 2);
    let original = before.items.iter().find(|item| item.position == Position::worn(2).unwrap()).unwrap();
    let role = app.db.get(id)?;
    let request = Request::parse(&body)?;
    for (roll, rank) in [(0, 3), (50, 4), (80, 5), (95, 6)] {
        let mut candidate = before.clone();
        assert_eq!(candidate.invest_dimension(catalog, &role, &request.invest, 2, |upper| {
            assert_eq!(upper, 100); Ok(roll)
        })?, (2, 1, Some(rank)));
        let mut expected = original.clone();
        expected.metadata["dimensional"] = 2.into();
        expected.metadata["reinforcement"] = rank.into();
        assert_eq!(candidate.items.iter().find(|item| item.identity() == original.identity()), Some(&expected));
    }
    let mut candidate = before.clone();
    assert!(candidate.invest_dimension(catalog, &role, &request.invest, 2, |_| Ok(100)).is_err());
    assert_eq!(candidate, before);
    let mut ineligible = role.clone();
    ineligible.level = 54;
    assert!(candidate.invest_dimension(catalog, &ineligible, &request.invest, 2, |_| panic!("等级不符不应抽取")).is_err());
    assert_eq!(candidate, before);
    for (field, value) in [("reinforcement", 1), ("dimensional", 1)] {
        let mut changed = before.clone();
        changed.items.iter_mut().find(|item| item.identity() == original.identity()).unwrap().metadata[field] = value.into();
        let snapshot = changed.clone();
        assert!(changed.invest_dimension(catalog, &role, &request.invest, 2, |_| panic!("未通过预检不允许抽取")).is_err());
        assert_eq!(changed, snapshot);
    }

    let mut recent = RecentRequests::default();
    for invalid in [random_request(14, 811402, source, 811401, 2), random_request(14, 811400, ordinary, 811402, 2),
        random_request(14, 811400, source, 811401, 0), random_request(0, 811400, source, 811401, 2)] {
        assert!(recent.dispatch(&app, &mut session, INVEST, 2, &invalid, 2).is_err());
        assert_eq!(app.db.assets(id)?, before);
    }
    let trade_lock = |template, until| app.db.edit_assets(id, app.db.asset_revision(id)?, |assets, _| {
        assets.items.iter_mut().find(|item| item.template == template).unwrap().trade_lock_until = until;
        Ok(())
    });
    for (template, until) in [(400, Some(0)), (401, Some(1_900_000_000))] {
        let protected = trade_lock(template, until)?;
        assert!(recent.dispatch(&app, &mut session, INVEST, 2, &body, 2).is_err());
        assert_eq!(app.db.assets(id)?, protected);
        trade_lock(template, None)?;
    }
    let before = app.db.assets(id)?;
    let sql = rusqlite::Connection::open(&path)?;
    sql.execute_batch("CREATE TRIGGER reject_random_book AFTER UPDATE ON character_assets BEGIN SELECT RAISE(ABORT,'random book rollback'); END;")?;
    assert!(recent.dispatch(&app, &mut session, INVEST, 2, &body, 2).is_err());
    assert_eq!(app.db.assets(id)?, before);
    sql.execute_batch("DROP TRIGGER reject_random_book")?;
    drop(sql);
    let applied = recent.dispatch(&app, &mut session, INVEST, 2, &body, 3)?;
    let rank = check_amplification_reply(&applied, source, 14, 811400, 1)?;
    let saved = app.db.assets(id)?;
    let mut expected = before.clone();
    expected.revision += 1;
    let gear = expected.items.iter_mut().find(|item| item.template == 400).unwrap();
    gear.metadata["dimensional"] = 2.into();
    gear.metadata["reinforcement"] = rank.into();
    expected.items.iter_mut().find(|item| item.template == 401).unwrap().quantity -= 1;
    assert_eq!(saved, expected);
    let fame = role.fame(&app.resources.catalog, catalog, saved.fame_equipment());
    assert!(applied.contains(&wire::character::fame(id, fame.max(session.epic_fame_floor))));
    let retry = recent.dispatch(&app, &mut session, INVEST, 2, &body, 4)?;
    assert_eq!(&retry[..1], &wire::rejected(INVEST, &body)[..]);
    assert_eq!(&retry[1..3], &applied[1..3]);
    assert!(recent.dispatch(&app, &mut session, INVEST, 3, &body, 5).is_err());
    assert_eq!(app.db.assets(id)?, saved);
    recent.dispatch(&app, &mut session, 7, 4, &[], 6)?;
    app.dispatch(&mut session, 4, &2u16.to_le_bytes(), 7)?;
    app.dispatch(&mut session, 666, &[], 8)?;
    let other = session.selected.unwrap();
    assert_ne!(other, id);
    let other_before = app.db.assets(other)?;
    recent.dispatch(&app, &mut session, INVEST, 2, &body, 9)?;
    assert_eq!(app.db.assets(other)?, other_before);
    assert_eq!(app.db.assets(id)?, saved);
    drop(app);
    let reopened = App::fixture_from_config(&config)?;
    assert_eq!(reopened.db.assets(id)?, saved);
    let (_, town) = login(&reopened, 11, 1);
    let actor = town.iter().find(|packet| packet.id == 2 && packet.body[0] == 1).context("缺少穿戴投影")?;
    let row = actor.body[347..].chunks_exact(131).find(|row| row[0] == 14).context("缺少原件投影")?;
    assert_eq!((u32at(row, 1)?, row[9], row[37]), (811400, rank, 2));
    drop(reopened);
    std::fs::remove_file(path)?;
    std::fs::remove_file(items)?;
    Ok(())
}

#[test]
#[ignore = "需要本版原始 PVF"]
fn v50_permanent_random_dimension_uses_native_registration_and_rejects_expired() -> Result<()> {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into() }),
        ..Default::default()
    })?;
    let catalog = &app.resources.items;
    for id in [8238, 10000902, 10000906, 10012501] {
        let book = catalog.get(id)?.dimensional_book.as_ref().context("缺少原生随机增幅书")?;
        assert_eq!(book.equipment_levels, Some([55, 255]));
        assert_eq!(book.amplification_random, [[3, 50], [4, 30], [5, 15], [6, 5]]);
    }
    for id in [490716012, 8381, 2683813, 10356325, 10357383, 490711111] {
        assert!(!catalog.get(id).is_ok_and(|item| item.dimensional_book.as_ref().is_some_and(|book| !book.amplification_random.is_empty())));
    }
    let (mut session, _) = login(&app, 11, 1);
    let id = session.selected.unwrap();
    let role = app.db.get(id)?;
    let gear = catalog.definitions().find(|gear| gear.equipment_slot == Some(2)
        && gear.ordinary_shop_equipment() && !gear.is_fusion_stone() && !gear.dimensional_blocked
        && gear.custom_options.is_none() && gear.minimum_level >= 55
        && gear.dimensional_role_levels.is_none_or(|[min, max]| (min..=max).contains(&role.level))
        && gear.can_wear_in_slot(2, role.level, role.job, role.grow, |skill| role.skills.iter().any(|row| row.id == skill && row.level > 0)))
        .context("缺少符合原生资格的首件普通防具")?;
    let template = gear.client_equipment.unwrap().template;
    let bag = app.db.edit_assets(id, app.db.asset_revision(id)?, |assets, _| {
        assets.grant(gear, 1, Value::Null)?;
        assets.grant(catalog.get(10000902)?, 1, Value::Null)
    })?;
    let raw = |item| bag.items.iter().find(|row| row.template == item && row.position.container == Container::Bag)
        .and_then(wire::inventory::client_bag_slot).context("缺少实际背包格");
    let mut wear = charm_move(u8::try_from(raw(gear.template)?)?, template, 3, 14, 0);
    wear[7] = 1;
    app.dispatch(&mut session, 19, &wear, 1)?;
    let before = app.db.assets(id)?;
    let previous = before.items.iter().find(|item| item.position == Position::worn(2).unwrap()).unwrap();
    let source = raw(10000902)?;
    let response = app.dispatch(&mut session, INVEST, &random_request(14, template, source, 10000902, 2), 2)?;
    let rank = check_amplification_reply(&response, source, 14, template, 0)?;
    let mut expected = previous.clone();
    expected.metadata["reinforcement"] = rank.into();
    expected.metadata["dimensional"] = 2.into();
    assert_eq!(app.db.assets(id)?.items.iter().find(|item| item.identity() == previous.identity()), Some(&expected));
    Ok(())
}
