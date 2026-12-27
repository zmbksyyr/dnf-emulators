use super::*;
use crate::session::Session;
use game::Repository;
use game::inventory::{Assets, BAG_MATERIAL_SLOTS, Item, Position};
use serde_json::{Value, json};

fn with_drop(template: u32, test: impl FnOnce(&mut Config)) {
    let base = std::env::temp_dir().join(format!("pickup-{template}-{}", std::process::id()));
    let items = base.with_extension("items.json");
    let dungeon = base.with_extension("dungeon.json");
    std::fs::write(
        &items,
        br#"[
            {"template":101,"name":"Packet","max_stack":10,"client_material":810101,
             "bag_page":"consumables","consumable":true,
             "use_recipe":{"reward":{"template":3033,"quantity":1},"cooldown_group":9,"cooldown_seconds":10,"scene":"town"}},
            {"template":3033,"name":"Crystal","max_stack":10,"client_material":3033,"bag_page":"materials"}
        ]"#,
    )
    .unwrap();
    let route = json!({"id":990,"town":39,"area":0,"rooms":[
        {"cell":[0,0],"map":991,"monsters":[{"ordinal":1,"template":993,"level":12,
            "boss":true,"drops":[{"template":template,"quantity":3}]}]}
    ]});
    std::fs::write(&dungeon, route.to_string()).unwrap();
    let mut config = Config {
        database: base.with_extension("sqlite"),
        items: Some(items.clone()),
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        shared_materials: true,
        ..Config::default()
    };
    test(&mut config);
    for path in [config.database, items, dungeon] {
        std::fs::remove_file(path).unwrap();
    }
}

fn shortcut_move(slot: u16, template: u32, quantity: u32) -> [u8; 28] {
    let mut body = [0; 28];
    body[1..3].copy_from_slice(&slot.to_le_bytes());
    body[3..7].copy_from_slice(&template.to_le_bytes());
    body[7..11].copy_from_slice(&quantity.to_le_bytes());
    body[12] = 3;
    body[22..26].fill(255);
    body
}

fn enter(app: &App, session: &mut Session) {
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&990u32.to_le_bytes());
    app.dispatch(session, 15, &[0; 4], 1).unwrap();
    app.dispatch(session, 16, &entry, 2).unwrap();
    app.dispatch(session, 37, &[], 3).unwrap();
}

fn drop_request(app: &App, session: &mut Session) -> [u8; 20] {
    enter(app, session);
    let key = session.solo.as_ref().unwrap().keys()[0];
    let mut death = u32::from(key).to_le_bytes().to_vec();
    death.extend(2u16.to_le_bytes());
    let killed = app.dispatch(session, 39, &death, 4).unwrap();
    let drops = &killed[1];
    assert_eq!((drops.kind, drops.id), (0, 38));
    assert_eq!(u16at(&drops.body, 2).unwrap(), 1);
    assert_eq!(u32at(&drops.body, 14).unwrap(), 3);
    let mut request = [0; 20];
    request[..4].copy_from_slice(&drops.body[4..8]);
    request
}

fn inventory_rows(body: &[u8], header: usize) -> Vec<(u16, u32, u32)> {
    assert_eq!(body[0], 0);
    let count = usize::from(u16at(body, header - 2).unwrap());
    assert_eq!(body.len(), header + count * 203);
    body[header..]
        .chunks_exact(203)
        .map(|row| {
            (
                u16at(row, 0).unwrap(),
                u32at(row, 2).unwrap(),
                u32at(row, 6).unwrap(),
            )
        })
        .collect()
}

fn assert_pickup(
    packets: &[Packet],
    request: &[u8; 20],
    destination: (u16, u16),
    expected: &[(u16, u32, u32)],
) {
    let [ack, picked, update] = packets else {
        panic!("拾取包序错误")
    };
    assert_eq!(ack, &a(43, [1]));
    assert_eq!(
        (picked.kind, picked.id, update.kind, update.id),
        (0, 39, 0, 14)
    );
    assert_eq!(&picked.body[..4], &request[..4]);
    assert_eq!(u16at(&picked.body, 4).unwrap(), 2);
    assert_eq!(
        (
            u16at(&picked.body, 14).unwrap(),
            u16at(&picked.body, 16).unwrap()
        ),
        destination
    );
    assert_eq!(inventory_rows(&update.body, 3), expected);
}

fn at(assets: &Assets, position: Position) -> &Item {
    assets
        .items
        .iter()
        .find(|item| item.position == position)
        .unwrap()
}

#[test]
fn matching_consumable_keeps_the_shortcut_and_only_updates_the_bag_stack() {
    with_drop(101, |config| {
        let app = App::fixture_from_config(config).unwrap();
        app.db
            .edit_assets(2, 0, |assets, _| {
                assets.grant(app.resources.items.get(101)?, 8, Value::Null)
            })
            .unwrap();
        let (mut session, _) = login(&app, 11, 1);
        app.dispatch(&mut session, 19, &shortcut_move(65, 810101, 6), 0)
            .unwrap();
        let before = app.db.assets(2).unwrap();
        let shortcut = Position::shortcut(0).unwrap();
        let bag = Position::bag(64).unwrap();
        assert_eq!(at(&before, shortcut).quantity, 6);
        assert_eq!(at(&before, bag).quantity, 2);
        let request = drop_request(&app, &mut session);
        let packets = app.dispatch(&mut session, 43, &request, 5).unwrap();
        assert_pickup(&packets, &request, (2, 65), &[(65, 810101, 5)]);
        let after = app.db.assets(2).unwrap();
        assert_eq!(at(&after, shortcut), at(&before, shortcut));
        assert_eq!(at(&after, bag).identity(), at(&before, bag).identity());
        assert_eq!(at(&after, bag).quantity, 5);
        assert_eq!(after.items.len(), before.items.len());
    });
}

#[test]
fn shared_overflow_rolls_back_then_retries_once_and_reopens_across_characters() {
    with_drop(3033, |config| {
        config.directory = 33101;
        config.ordinary = 33102;
        config.gm = 33103;
        config.island = 33104;
        config.secondary = Some(crate::SecondaryAccount {
            account_id: 10002,
            directory: 33201,
            ordinary: 33202,
            island: 33204,
        });
        // 按原样初始化主账号的回归角色，再从同一实例取得两份绑定。
        drop(App::fixture_from_config(config).unwrap());
        let open = || {
            let (app, other) = App::local_accounts(config, &mut |_| {}).unwrap();
            (app, other.unwrap())
        };
        let (app, second) = open();
        let catalog = &app.resources.items;
        let crystal = catalog.get(3033).unwrap();
        let shared = Position::shared_material(363).unwrap();
        let private = Position::bag(120).unwrap();
        for slot in 0..2 {
            let mut role = app.db.role_at_slot(slot).unwrap();
            role.name = format!("Other{slot}");
            second
                .db
                .create_role(role, 2, None, |_, _, _| Ok(()))
                .unwrap();
        }
        let second_id = second.db.role_at_slot(1).unwrap().id;
        assert_ne!(second_id, 2);
        let isolated = second
            .db
            .edit_assets(second_id, 0, |assets, _| {
                assets.grant(crystal, 4, Value::Null)
            })
            .unwrap();
        assert_eq!(at(&isolated, shared).quantity, 4);
        app.db
            .edit_assets(3, 0, |assets, _| assets.grant(crystal, 9, Value::Null))
            .unwrap();
        // 先填满两侧，再从共享槽移走一件，保留不同来源的同号堆。
        let full = app
            .db
            .edit_assets(2, 0, |assets, _| {
                assets.grant(
                    crystal,
                    1 + BAG_MATERIAL_SLOTS.len() as u32 * crystal.max_stack,
                    Value::Null,
                )?;
                assets.transfer(catalog, shared, Position::warehouse(0)?, 1)
            })
            .unwrap();
        assert_eq!(at(&full, shared).identity(), (3, at(&full, private).id));
        assert_eq!(at(&full, shared).quantity, 9);
        let (mut session, _) = login(&app, 11, 1);
        assert!(
            app.dispatch(&mut session, 19, &shortcut_move(121, 3033, 0), 0)
                .is_err()
        );
        let request = drop_request(&app, &mut session);
        let checkpoint = session.solo.clone();
        let db = rusqlite::Connection::open(&config.database).unwrap();
        let receipts = || {
            db.query_row("SELECT count(*) FROM solo_drop_receipts", [], |row| {
                row.get::<_, u32>(0)
            })
            .unwrap()
        };
        let error = app.dispatch(&mut session, 43, &request, 5).unwrap_err();
        assert!(format!("{error:#}").contains("背包空间不足"));
        assert_eq!(receipts(), 0);
        assert_eq!(session.solo, checkpoint);
        assert_eq!(app.db.solo_run(2, 990).unwrap(), checkpoint);
        assert_eq!(app.db.assets(2).unwrap(), full);
        assert_eq!(second.db.assets(second_id).unwrap(), isolated);

        let free = Position::bag(121).unwrap();
        let before = app
            .db
            .edit_assets(2, full.revision, |assets, _| {
                assets.transfer(catalog, free, Position::warehouse(1)?, 0)
            })
            .unwrap();
        let packets = app.dispatch(&mut session, 43, &request, 6).unwrap();
        assert_pickup(
            &packets,
            &request,
            (u16::MAX, u16::MAX),
            &[(122, 3033, 2), (363, 3033, 10)],
        );
        let saved = app.db.assets(2).unwrap();
        assert_eq!(saved.revision, before.revision + 1);
        assert_eq!(
            saved.account_warehouse.revision,
            before.account_warehouse.revision + 1
        );
        assert_eq!(at(&saved, private), at(&full, private));
        assert_eq!(at(&saved, shared).identity(), at(&full, shared).identity());
        assert_eq!(at(&saved, shared).quantity, 10);
        assert_eq!(at(&saved, free).identity(), (2, before.next_item_id));
        assert_eq!(at(&saved, free).quantity, 2);
        assert!(app.dispatch(&mut session, 43, &request, 7).is_err());
        assert_eq!(receipts(), 1);
        assert_eq!(second.db.assets(second_id).unwrap(), isolated);
        drop(db);
        drop((app, second));

        let (app, second) = open();
        assert_eq!(second.db.assets(second_id).unwrap(), isolated);
        let other = app.db.assets(3).unwrap();
        assert_eq!(
            other
                .items
                .iter()
                .filter(|item| item.template == 3033)
                .collect::<Vec<_>>(),
            [at(&saved, shared)]
        );
        let crystals_in_town = |packets: &[Packet]| {
            let main = packets
                .iter()
                .find(|p| p.kind == 0 && p.id == 13 && p.body[0] == 0)
                .unwrap();
            let mut rows = inventory_rows(&main.body, 5);
            rows.retain(|&(_, template, _)| template == 3033);
            rows
        };
        let (_, other_town) = login(&app, 11, 2);
        assert_eq!(crystals_in_town(&other_town), [(363, 3033, 10)]);
        let (mut session, town) = login(&app, 11, 1);
        let rows = crystals_in_town(&town);
        assert!(rows.contains(&(122, 3033, 2)));
        assert!(rows.contains(&(363, 3033, 10)));
        enter(&app, &mut session);
        assert!(app.dispatch(&mut session, 43, &request, 8).is_err());
        assert_eq!(app.db.assets(2).unwrap(), saved);
        assert_eq!(second.db.assets(second_id).unwrap(), isolated);
    });
}
