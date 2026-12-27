use crate::{App, ClientSession, Config, SoloConfig, replay::RecentRequests, tests::login};
use game::inventory::{AssetRepository, Position};
use serde_json::Value;
use wire::{
    Packet, a, n,
    trade_locks::{CANCEL_UNLOCK, LOCK, REQUEST_UNLOCK},
    u32at,
};

fn lock_config(case: &str) -> Config {
    let base = std::env::temp_dir().join(format!("s9a5-trade-lock-{case}-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    std::fs::write(&items, br#"[
        {"template":120,"name":"Workshop blade","max_stack":1,"equipment_slot":0,
         "sell_price":8,"account_warehouse_allowed":true,"client_equipment":{"template":810120,"durability":20}}
    ]"#).unwrap();
    Config {
        database,
        items: Some(items),
        vendor: Some(
            serde_json::from_str(r#"{"town":39,"area":0,"npc":9001,"shop":9010}"#).unwrap(),
        ),
        ..Config::default()
    }
}

fn grant_blades(config: &Config, count: u32) -> App {
    let app = App::fixture_from_config(config).unwrap();
    app.db
        .edit_assets(2, 0, |assets, _| {
            assets.grant(app.resources.items.get(120)?, count, Value::Null)
        })
        .unwrap();
    app
}

#[test]
fn trade_lock_follows_equipment_and_persists_unlock_deadline() {
    let config = lock_config("move");
    let app = grant_blades(&config, 1);
    let before = app.db.assets(2).unwrap();
    let sql = rusqlite::Connection::open(&config.database).unwrap();
    let (mut session, _) = login(&app, 11, 1);
    let mut recent = RecentRequests::default();
    let bag = [0, 9, 0];
    let start = 1_799_999_000;
    sql.execute_batch(
        "CREATE TRIGGER reject_protection AFTER UPDATE ON character_assets
         BEGIN SELECT RAISE(ABORT,'trade lock rollback'); END;",
    )
    .unwrap();
    let failure = recent
        .dispatch(&app, &mut session, LOCK, 1, &bag, start)
        .unwrap_err();
    assert!(format!("{failure:#}").contains("trade lock rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER reject_protection").unwrap();
    assert_eq!(
        recent
            .dispatch(&app, &mut session, LOCK, 1, &bag, start)
            .unwrap(),
        [a(LOCK, [1, 0, 9, 0]), n(251, [1, 0, 0, 9, 0, 1])]
    );

    let mut sale = [9001u32, 9010]
        .into_iter()
        .flat_map(u32::to_le_bytes)
        .collect::<Vec<_>>();
    sale.extend([1, 0, 9, 0]);
    sale.extend(1u32.to_le_bytes());
    sale.extend(20u32.to_le_bytes());
    assert!(app.dispatch(&mut session, 22, &sale, start).is_err());
    let mut equip = [0; 28];
    equip[1] = 9;
    equip[3..7].copy_from_slice(&810120u32.to_le_bytes());
    equip[11] = 3;
    equip[12] = 12;
    equip[14..18].copy_from_slice(&app.resources.catalog.jobs[&16].weapons[1].to_le_bytes());
    equip[22..26].fill(255);
    let moved = recent
        .dispatch(&app, &mut session, 19, 5, &equip, start)
        .unwrap();
    assert_eq!(
        moved[moved.len() - 2..],
        [n(252, bag), n(251, [1, 0, 3, 12, 0, 1])]
    );
    let stored = app.db.assets(2).unwrap();
    let equipment = stored
        .items
        .iter()
        .find(|item| item.template == 120)
        .unwrap();
    assert_eq!(equipment.position, Position::worn(0).unwrap());
    assert_eq!(equipment.trade_lock_until, Some(0));
    let replay = recent
        .dispatch(&app, &mut session, 19, 5, &equip, start)
        .unwrap();
    assert_eq!(replay[0].body[0], 0);
    assert_eq!(replay[1..], moved[1..]);
    assert_eq!(app.db.assets(2).unwrap(), stored);

    let worn = [3, 12, 0];
    let reply = recent
        .dispatch(&app, &mut session, REQUEST_UNLOCK, 2, &worn, start)
        .unwrap();
    assert_eq!(u32at(&reply[0].body, 4).unwrap(), 259_200);
    assert_eq!(u32at(&reply[1].body, 6).unwrap(), 259_200);
    let next = recent
        .dispatch(&app, &mut session, REQUEST_UNLOCK, 3, &worn, start + 1)
        .unwrap();
    assert_eq!(u32at(&next[0].body, 4).unwrap(), 259_199);
    recent
        .dispatch(&app, &mut session, CANCEL_UNLOCK, 4, &worn, start + 1)
        .unwrap();
    let replay = recent
        .dispatch(&app, &mut session, REQUEST_UNLOCK, 3, &worn, start + 2)
        .unwrap();
    assert_eq!(
        replay,
        [
            a(REQUEST_UNLOCK, [0, 19, 0, 0, 0, 0, 0]),
            n(251, [1, 0, 3, 12, 0, 1])
        ]
    );
    app.dispatch(&mut session, REQUEST_UNLOCK, &worn, start + 2)
        .unwrap();

    let mut unequip = equip;
    unequip[1] = 10;
    unequip[3..7].fill(0);
    unequip[14..18].copy_from_slice(&810120u32.to_le_bytes());
    let removed = recent
        .dispatch(&app, &mut session, 19, 6, &unequip, start + 3)
        .unwrap();
    sale[10] = 10;
    sale[16] = 22;
    let locked = app.db.assets(2).unwrap();
    let entry = locked
        .items
        .iter()
        .find(|item| item.template == 120)
        .unwrap();
    assert_eq!(entry.trade_lock_until, Some(start + 2 + 259_200));
    let replay = recent
        .dispatch(&app, &mut session, 19, 6, &unequip, start + 4)
        .unwrap();
    let last = replay.len() - 1;
    assert_eq!(replay[1..last], removed[1..removed.len() - 1]);
    assert_eq!(replay[last - 1], n(252, worn));
    assert_eq!(replay[last].id, 251);
    assert_eq!(replay[last].body[..6], [1, 0, 0, 10, 0, 2]);
    assert_eq!(u32at(&replay[last].body, 6).unwrap(), 259_198);
    assert_eq!(app.db.assets(2).unwrap(), locked);
    let mut paused = locked.clone();
    paused.account_warehouse.capacity = 8;
    assert!(
        paused
            .transfer(
                &app.resources.items,
                entry.position,
                Position::account_warehouse(1).unwrap(),
                1
            )
            .is_err()
    );
    drop(app);

    let app = App::fixture_from_config(&config).unwrap();
    let (mut session, entered) = login(&app, 11, 1);
    assert_eq!(app.db.assets(2).unwrap(), locked);
    assert!(
        entered
            .iter()
            .any(|p| p.id == 251 && p.body[..6] == [1, 0, 0, 10, 0, 2])
    );
    let deadline = start + 2 + 259_200;
    assert!(app.dispatch(&mut session, 22, &sale, deadline - 1).is_err());
    let sold = app.dispatch(&mut session, 22, &sale, deadline).unwrap();
    assert!(sold.contains(&n(252, [0, 10, 0])));
    let after = app.db.assets(2).unwrap();
    assert_eq!(after.gold, before.gold + 8);
    assert!(after.items.iter().all(|item| item.template != 120));
    drop(app);
    drop(sql);
    std::fs::remove_file(config.database).unwrap();
    std::fs::remove_file(config.items.unwrap()).unwrap();
}

const START: u64 = 1_800_000_000;
const DEADLINE: u64 = START + 259_200;
const BAG: [u8; 3] = [0, 9, 0];

fn connect(app: &App, now: u64) -> anyhow::Result<(ClientSession, Vec<Packet>)> {
    let mut client = ClientSession::new(11, 33102);
    client.dispatch(app, 1, 1, b"\x05\0\0\x0010001", now)?;
    client.dispatch(app, 4, 2, &[1, 0], now)?;
    let entered = client.dispatch(app, 666, 3, &[], now)?;
    Ok((client, entered))
}

fn waiting_client(app: &App) -> anyhow::Result<ClientSession> {
    let (mut client, _) = connect(app, START)?;
    client.dispatch(app, LOCK, 4, &BAG, START)?;
    client.dispatch(app, REQUEST_UNLOCK, 5, &BAG, START)?;
    assert_eq!(client.deadline(), Some(DEADLINE));
    Ok(client)
}

#[test]
fn avatar_exchange_retry_restores_current_locks_on_both_slots() -> anyhow::Result<()> {
    let mut app = crate::tests::app();
    app.resources.items.append_debug_items(
        br#"[{"template":81,"name":"Avatar","max_stack":1,"equipment_slot":3,
          "client_equipment":{"template":812081,"avatar_ability":24}}]"#,
    )?;
    app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(app.resources.items.get(81)?, 2, Value::Null)
    })?;
    let (mut client, _) = connect(&app, START)?;
    let mut wear = [0; 28];
    wear[0] = 1;
    wear[3..7].copy_from_slice(&812081u32.to_le_bytes());
    wear[7] = 1;
    wear[11] = 3;
    wear[12] = 3;
    wear[22..26].fill(255);
    let first = client.dispatch(&app, 19, 4, &wear, START)?;
    let retry = client.dispatch(&app, 19, 4, &wear, START)?;
    assert_eq!(retry[1..], first[1..]);
    assert!(retry.iter().all(|p| !matches!(p.id, 251 | 252)));

    // 从穿戴栏反向换上背包里受保护的同模板装扮。
    let bag = [1, 1, 0];
    let worn = [3, 3, 0];
    client.dispatch(&app, LOCK, 5, &bag, START)?;
    wear[..3].copy_from_slice(&worn);
    wear[11..14].copy_from_slice(&bag);
    wear[14..18].copy_from_slice(&812081u32.to_le_bytes());
    let swapped = client.dispatch(&app, 19, 6, &wear, START)?;
    let saved = app.db.assets(2)?;
    let retry = client.dispatch(&app, 19, 6, &wear, START)?;
    assert_eq!(retry[1..], swapped[1..]);
    assert_eq!(
        retry[retry.len() - 2..],
        [n(252, bag), n(251, [1, 0, 3, 3, 0, 1])]
    );
    assert_eq!(app.db.assets(2)?, saved);

    client.dispatch(&app, LOCK, 7, &bag, START)?;
    let both = app.db.assets(2)?;
    let retry = client.dispatch(&app, 19, 6, &wear, START)?;
    assert!(retry.iter().all(|p| p.id != 252));
    assert!(retry.contains(&n(251, [2, 0, 1, 1, 0, 1, 3, 3, 0, 1])));
    assert_eq!(app.db.assets(2)?, both);

    client.dispatch(&app, REQUEST_UNLOCK, 8, &worn, START)?;
    let pending = app.db.assets(2)?;
    let due = client.dispatch(&app, 19, 6, &wear, DEADLINE)?;
    assert_eq!(due.iter().filter(|p| p.id == 252).count(), 1);
    assert_eq!(
        due[due.len() - 2..],
        [n(252, worn), n(251, [1, 0, 1, 1, 0, 1])]
    );
    assert_eq!(app.db.assets(2)?, pending);
    assert_eq!(client.expire(&app, DEADLINE)?, Some(vec![n(252, worn)]));
    Ok(())
}

#[test]
fn online_trade_unlock_retries_and_only_clears_the_due_slot() -> anyhow::Result<()> {
    let config = lock_config("online");
    let app = grant_blades(&config, 2);
    let mut client = waiting_client(&app)?;
    let other = [0, 10, 0];
    client.dispatch(&app, LOCK, 6, &other, START)?;
    client.dispatch(&app, REQUEST_UNLOCK, 7, &other, START + 5)?;
    assert_eq!(client.deadline(), Some(DEADLINE));
    let pending = app.db.assets(2)?;
    assert_eq!(client.expire(&app, DEADLINE - 1)?, None);
    assert_eq!(app.db.assets(2)?, pending);

    let sql = rusqlite::Connection::open(&config.database)?;
    sql.execute_batch(
        "CREATE TRIGGER reject_expiry AFTER UPDATE ON character_assets
         BEGIN SELECT RAISE(ABORT,'expiry rollback'); END;",
    )?;
    let error = client.expire(&app, DEADLINE).unwrap_err();
    assert!(format!("{error:#}").contains("expiry rollback"));
    assert_eq!(client.deadline(), Some(DEADLINE));
    assert_eq!(app.db.assets(2)?, pending);
    sql.execute_batch("DROP TRIGGER reject_expiry")?;
    drop(sql);
    assert_eq!(client.expire(&app, DEADLINE)?, Some(vec![n(252, BAG)]));
    assert_eq!(client.expire(&app, DEADLINE)?, None);
    assert_eq!(client.deadline(), Some(DEADLINE + 5));
    let mut expected = pending.items;
    expected
        .iter_mut()
        .find(|i| i.trade_lock_until == Some(DEADLINE))
        .unwrap()
        .trade_lock_until = None;
    assert_eq!(app.db.assets(2)?.items, expected);
    drop(app);

    let app = App::fixture_from_config(&config)?;
    assert_eq!(app.db.assets(2)?.items, expected);
    let (mut client, entered) = connect(&app, DEADLINE + 1)?;
    assert!(entered.contains(&n(251, [1, 0, 0, 10, 0, 2, 4, 0, 0, 0])));
    assert_eq!(client.deadline(), Some(DEADLINE + 5));
    assert_eq!(client.expire(&app, DEADLINE + 5)?, Some(vec![n(252, other)]));
    assert_eq!(client.deadline(), None);
    drop(app);
    std::fs::remove_file(config.database)?;
    std::fs::remove_file(config.items.unwrap())?;
    Ok(())
}

#[test]
fn online_trade_unlock_cancel_and_reselection_clear_the_timer() -> anyhow::Result<()> {
    let config = lock_config("reselect");
    let app = grant_blades(&config, 1);
    let mut client = waiting_client(&app)?;
    let cancel = client.dispatch(&app, CANCEL_UNLOCK, 6, &BAG, START + 1)?;
    assert!(cancel.contains(&n(251, [1, 0, 0, 9, 0, 1])));
    assert_eq!(client.deadline(), None);
    assert_eq!(client.expire(&app, DEADLINE)?, None);
    client.dispatch(&app, REQUEST_UNLOCK, 7, &BAG, DEADLINE)?;
    let next = DEADLINE + 259_200;
    assert_eq!(client.deadline(), Some(next));
    let pending = app.db.assets(2)?;
    let other = app.db.assets(3)?;
    client.dispatch(&app, 7, 8, &[], DEADLINE)?;
    assert_eq!(client.deadline(), None);
    client.dispatch(&app, 4, 9, &[2, 0], DEADLINE)?;
    let entered = client.dispatch(&app, 666, 10, &[], DEADLINE)?;
    assert!(entered.iter().all(|p| p.id != 251));
    assert_eq!(client.deadline(), None);
    assert_eq!(client.expire(&app, next)?, None);
    assert_eq!(app.db.assets(2)?, pending);
    assert_eq!(app.db.assets(3)?, other);
    drop(app);
    std::fs::remove_file(config.database)?;
    std::fs::remove_file(config.items.unwrap())?;
    Ok(())
}

#[test]
fn solo_death_returns_to_town_before_simultaneous_trade_unlock() -> anyhow::Result<()> {
    let mut config = lock_config("death");
    let dungeon = config.database.with_extension("dungeon.json");
    std::fs::write(
        &dungeon,
        br#"{"id":990,"town":39,"area":0,"rooms":[{"cell":[0,0],"map":991,
            "monsters":[{"ordinal":1,"template":995,"level":12,"boss":true}]}]}"#,
    )?;
    config.solo_dungeon = Some(SoloConfig::File(dungeon.clone()));
    let app = grant_blades(&config, 1);
    let mut client = waiting_client(&app)?;
    let now = DEADLINE - 11;
    let mut enter = [0; 25];
    enter[..4].copy_from_slice(&990u32.to_le_bytes());
    client.dispatch(&app, 15, 6, &[0; 4], now)?;
    client.dispatch(&app, 16, 7, &enter, now)?;
    client.dispatch(&app, 37, 8, &[], now)?;
    client.dispatch(&app, 40, 9, &[], now)?;
    assert_eq!(client.session.solo_death_deadline(), Some(DEADLINE));
    let returned = client.expire(&app, DEADLINE)?.unwrap();
    assert!(returned.iter().any(|p| p.kind == 0 && p.id == 3));
    assert!(returned.iter().all(|p| p.id != 252));
    assert_eq!(client.deadline(), Some(DEADLINE));
    assert_eq!(client.expire(&app, DEADLINE)?, Some(vec![n(252, BAG)]));
    assert_eq!(client.deadline(), None);
    assert_eq!(client.expire(&app, DEADLINE)?, None);
    drop(app);
    std::fs::remove_file(config.database)?;
    std::fs::remove_file(config.items.unwrap())?;
    std::fs::remove_file(dungeon)?;
    Ok(())
}
