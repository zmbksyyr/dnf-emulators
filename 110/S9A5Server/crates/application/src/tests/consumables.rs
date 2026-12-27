use crate::{App, Config, SoloConfig, replay::RecentRequests, tests::login};
use game::inventory::AssetRepository;
use serde_json::Value;
use wire::{a, consumables::USE, u32at};

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_shop_recovery_items_from_bag_and_shortcut() {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })
    .unwrap();
    let (mut session, _) = login(&app, 11, 3);
    let mut destination = [0; 13];
    destination[0] = 2;
    destination[4] = 5;
    app.dispatch(&mut session, 36, &destination, 90).unwrap();
    let assets = || app.db.assets(4).unwrap();
    app.db
        .edit_assets(4, assets().revision, |wallet, _| wallet.credit(1000))
        .unwrap();
    let balance = assets().gold;
    let mut buy = |template: u32| {
        let mut body = template.to_le_bytes().to_vec();
        for value in [2u32, 94, 144] {
            body.extend(value.to_le_bytes());
        }
        body.push(0);
        let packets = app.dispatch(&mut session, 21, &body, 91).unwrap();
        assert_eq!(u32at(&packets[0].body, 23).unwrap(), template);
        wire::u16at(&packets[0].body, 21).unwrap()
    };
    let hp = buy(1106);
    let mp = buy(1112);
    assert_eq!(assets().gold, balance - 400);
    let mut movement = [0; 28];
    movement[1..3].copy_from_slice(&mp.to_le_bytes());
    movement[3..7].copy_from_slice(&1112u32.to_le_bytes());
    movement[12..14].copy_from_slice(&3u16.to_le_bytes());
    movement[22..26].fill(255);
    app.dispatch(&mut session, 19, &movement, 92).unwrap();
    for (slot, template) in [(hp, 1106u32), (3, 1112)] {
        let mut body = [0; 15];
        body[..2].copy_from_slice(&slot.to_le_bytes());
        body[7..11].copy_from_slice(&template.to_le_bytes());
        let used = app.dispatch(&mut session, USE, &body, 100).unwrap();
        assert_eq!((used[0].id, used[0].body[0]), (USE, 1));
        assert_eq!((used[1].id, u32at(&used[1].body, 9).unwrap()), (14, 1));
        assert_eq!(used.len(), 2);
    }
    let saved = assets();
    assert_eq!(saved.cooldowns.get(&0), Some(&110));
    assert_eq!(saved.cooldowns.get(&1), Some(&110));
    for template in [1106, 1112] {
        assert_eq!(
            saved
                .items
                .iter()
                .find(|i| i.template == template)
                .unwrap()
                .quantity,
            1
        );
    }
}

#[test]
fn use_from_bag_and_shortcut_persists_shared_cooldown_atomically() {
    let base = std::env::temp_dir().join(format!("s9a5-use-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    let dungeon = base.with_extension("dungeon.json");
    std::fs::write(&items, br#"[
        {"template":101,"name":"Chalk packet","max_stack":20,"client_material":810101,"bag_page":"consumables",
         "consumable":true,"use_recipe":{"reward":{"template":103,"quantity":2},"cooldown_group":9,"cooldown_seconds":10,"scene":"town"}},
        {"template":102,"name":"Ink packet","max_stack":20,"client_material":810102,"bag_page":"consumables",
         "consumable":true,"use_recipe":{"reward":{"template":103,"quantity":1},"cooldown_group":9,"cooldown_seconds":10,"scene":"either"}},
        {"template":103,"name":"Marking powder","max_stack":20,"client_material":810103,"bag_page":"materials"}
    ]"#).unwrap();
    std::fs::write(
        &dungeon,
        br#"{"id":990,"town":39,"area":0,"rooms":[
        {"cell":[0,0],"map":991,"monsters":[{"ordinal":1,"template":995,"level":12,"boss":true}]}
    ]}"#,
    )
    .unwrap();
    let config = Config {
        items: Some(items.clone()),
        database: database.clone(),
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    app.db
        .edit_assets(2, 0, |assets, _| {
            assets.grant(app.resources.items.get(101)?, 2, Value::Null)?;
            assets.grant(app.resources.items.get(102)?, 1, Value::Null)
        })
        .unwrap();
    let before = app.db.assets(2).unwrap();
    drop(app);
    let sql = rusqlite::Connection::open(&database).unwrap();
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), before);
    let (mut session, _) = login(&app, 11, 1);
    let use_body = |slot: u16, template: u32| {
        let mut bytes = [0; 15];
        bytes[..2].copy_from_slice(&slot.to_le_bytes());
        bytes[3..7].copy_from_slice(&0x4433_2211u32.to_le_bytes());
        bytes[7..11].copy_from_slice(&template.to_le_bytes());
        bytes
    };
    let send = |recent: &mut RecentRequests, session: &mut _, seq: u16, body: &[u8], at| {
        let mut checked = seq.to_le_bytes().to_vec();
        checked.extend(body);
        let mut frame = vec![1];
        frame.extend(USE.to_le_bytes());
        frame.extend((11 + checked.len() as u32).to_le_bytes());
        frame.extend(wire::crc(&checked).to_le_bytes());
        frame.extend(checked);
        let (op, seq, payload) = wire::read_request(&mut frame.as_slice())?;
        recent.dispatch(&app, session, op, seq, &payload, at)
    };
    let mut recent = RecentRequests::default();
    let chalk = use_body(65, 810101);
    let ink = use_body(66, 810102);
    sql.execute_batch(
        "CREATE TRIGGER reject_use AFTER UPDATE ON character_assets
         BEGIN SELECT RAISE(ABORT,'use rollback'); END;",
    )
    .unwrap();
    let error = send(&mut recent, &mut session, 1, &chalk, 100).unwrap_err();
    assert!(format!("{error:#}").contains("use rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER reject_use").unwrap();
    let reply = send(&mut recent, &mut session, 1, &chalk, 100).unwrap();
    assert_eq!(
        reply[0],
        a(USE, [1, 65, 0, 0, 0x11, 0x22, 0x33, 0x44, 117, 92, 12, 0])
    );
    assert_eq!((reply[1].id, u32at(&reply[1].body, 9).unwrap()), (14, 1));
    assert_eq!((reply[2].id, u32at(&reply[2].body, 9).unwrap()), (14, 2));
    let saved = app.db.assets(2).unwrap();
    assert_eq!(saved.cooldowns.get(&9), Some(&110));
    let replay = send(&mut recent, &mut session, 1, &chalk, 110).unwrap();
    assert_eq!(&replay[0].body[..3], &[0, 123, 0]);
    assert_eq!(&replay[1], &reply[1]);
    assert!(send(&mut recent, &mut session, 2, &ink, 109).is_err());
    assert_eq!(app.db.assets(2).unwrap(), saved);
    drop(app);

    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), saved);
    let (mut session, _) = login(&app, 11, 1);
    assert!(app.dispatch(&mut session, USE, &ink, 109).is_err());
    let mut movement = [0; 28];
    movement[1..3].copy_from_slice(&66u16.to_le_bytes());
    movement[3..7].copy_from_slice(&810102u32.to_le_bytes());
    movement[12..14].copy_from_slice(&3u16.to_le_bytes());
    movement[22..26].fill(255);
    app.dispatch(&mut session, 19, &movement, 109).unwrap();
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&990u32.to_le_bytes());
    app.dispatch(&mut session, 15, &[0; 4], 110).unwrap();
    app.dispatch(&mut session, 16, &entry, 110).unwrap();
    let shortcut = use_body(3, 810102);
    assert!(app.dispatch(&mut session, USE, &shortcut, 110).is_err());
    app.dispatch(&mut session, 37, &[], 110).unwrap();
    assert!(app.dispatch(&mut session, USE, &chalk, 110).is_err());
    let reply = app.dispatch(&mut session, USE, &shortcut, 110).unwrap();
    assert_eq!(&reply[0].body[..3], &[1, 3, 0]);
    assert_eq!(u32at(&reply[1].body, 5).unwrap(), u32::MAX);
    let after = app.db.assets(2).unwrap();
    assert_eq!(after.cooldowns.get(&9), Some(&120));
    assert_eq!(
        after
            .items
            .iter()
            .find(|item| item.template == 103)
            .unwrap()
            .quantity,
        3
    );
    assert!(after.items.iter().all(|item| item.template != 102));
    assert!(app.db.assets(3).unwrap().cooldowns.is_empty());
    drop(app);
    drop(sql);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
    std::fs::remove_file(dungeon).unwrap();
}

#[test]
fn use_respects_inclusive_recipe_level_limits_before_spending() -> anyhow::Result<()> {
    let mut app = super::app();
    app.resources.items.append_debug_items(br#"[
        {"template":101,"name":"Starter packet","max_stack":20,"client_material":810101,"bag_page":"consumables",
         "consumable":true,"use_recipe":{"maximum_level":1,"reward":{"template":103,"quantity":2},"cooldown_group":9,"cooldown_seconds":10,"scene":"town"}},
        {"template":102,"name":"Veteran packet","max_stack":20,"client_material":810102,"bag_page":"consumables",
         "minimum_level":110,"consumable":true,"use_recipe":{"reward":{"template":103,"quantity":2},"cooldown_group":9,"cooldown_seconds":10,"scene":"town"}},
        {"template":103,"name":"Powder","max_stack":20,"client_material":810103,"bag_page":"materials"}
    ]"#)?;
    let starter = (65, 810101);
    let veteran = (66, 810102);
    for (id, level, denied, allowed) in [(1, 1, veteran, starter), (2, 110, starter, veteran)] {
        let before = app.db.edit_assets(id, 0, |assets, _| {
            assets.grant(app.resources.items.get(101)?, 1, Value::Null)?;
            assets.grant(app.resources.items.get(102)?, 1, Value::Null)
        })?;
        let (mut session, _) = login(&app, 11, id - 1);
        assert_eq!(session.level(), Some(level));
        let mut use_at = |(slot, template): (u16, u32)| {
            let mut body = [0; 15];
            body[..2].copy_from_slice(&slot.to_le_bytes());
            body[7..11].copy_from_slice(&template.to_le_bytes());
            app.dispatch(&mut session, USE, &body, 100)
        };
        assert!(use_at(denied).is_err());
        assert_eq!(app.db.assets(id)?, before);
        let reply = use_at(allowed)?;
        assert_eq!((reply[0].id, reply[0].body[0]), (USE, 1));
        assert_eq!(u32at(&reply[1].body, 5)?, u32::MAX);
        assert_eq!(u32at(&reply[2].body, 5)?, 810103);
        let saved = app.db.assets(id)?;
        assert_eq!(saved.revision, before.revision + 1);
        assert_eq!(saved.cooldowns.get(&9), Some(&110));
        let powder = saved.items.iter().find(|i| i.template == 103).unwrap();
        assert_eq!(powder.quantity, 2);
    }
    Ok(())
}
