use crate::{App, Config, replay::RecentRequests, tests::login};
use game::inventory::{AssetRepository, Position};
use serde_json::Value;
use wire::{
    a, n,
    trade_locks::{CANCEL_UNLOCK, LOCK, REQUEST_UNLOCK},
    u32at,
};

#[test]
fn trade_lock_follows_equipment_and_persists_unlock_deadline() {
    let base = std::env::temp_dir().join(format!("s9a5-trade-lock-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    std::fs::write(&items, br#"[
        {"template":120,"name":"Workshop blade","max_stack":1,"equipment_slot":0,
         "sell_price":8,"account_warehouse_allowed":true,"client_equipment":{"template":810120,"durability":20}}
    ]"#).unwrap();
    let config = Config {
        database: database.clone(),
        items: Some(items.clone()),
        vendor: Some(
            serde_json::from_str(r#"{"town":39,"area":0,"npc":9001,"shop":9010}"#).unwrap(),
        ),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    app.db
        .edit_assets(2, 0, |assets, _| {
            assets.grant(app.resources.items.get(120)?, 1, Value::Null)
        })
        .unwrap();
    let before = app.db.assets(2).unwrap();
    let sql = rusqlite::Connection::open(&database).unwrap();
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
    let moved = app.dispatch(&mut session, 19, &equip, start).unwrap();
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
    app.dispatch(&mut session, 19, &unequip, start + 3).unwrap();
    sale[10] = 10;
    sale[16] = 22;
    let locked = app.db.assets(2).unwrap();
    let entry = locked
        .items
        .iter()
        .find(|item| item.template == 120)
        .unwrap();
    assert_eq!(entry.trade_lock_until, Some(start + 2 + 259_200));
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
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}
