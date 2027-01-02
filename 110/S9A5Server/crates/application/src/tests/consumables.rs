use crate::{App, Config, SoloConfig, replay::RecentRequests, tests::login};
use game::inventory::AssetRepository;
use serde_json::Value;
use wire::{a, consumables::USE, u32at};

#[test]
#[ignore = "需要本版 S9A5_PVF_INPUT"]
fn native_town_potion_consumes_one_and_keeps_role_cooldown_across_slots() -> anyhow::Result<()> {
    use anyhow::Context;
    use game::{Repository, inventory::Container};
    const POTION: u32 = 490711260;
    const DUNGEON: u32 = 990;
    let base = std::env::temp_dir().join(format!("s9-town-potion-{}", std::process::id()));
    let dungeon = base.with_extension("json");
    let database = base.with_extension("sqlite");
    std::fs::write(&dungeon, br#"{"id":990,"town":39,"area":0,"rooms":[
        {"cell":[0,0],"map":991,"monsters":[{"ordinal":1,"template":995,"level":12,"boss":true}]}]}"#)?;
    let config = Config {
        database: database.clone(),
        pvf: Some(crate::PvfConfig { path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into() }),
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config)?;
    let potion = app.resources.items.get(POTION)?;
    let recipe = potion.use_recipe.as_ref().context("缺少城镇药剂配方")?;
    assert!(matches!(recipe.scene, resources::items::UseScene::Town));
    assert_eq!((recipe.cooldown_group, recipe.cooldown_seconds), (POTION, 1));
    assert!(recipe.reward.is_none() && recipe.clear_boost.is_none());
    assert!(app.resources.items.get(490711262).ok().is_none_or(|item| item.use_recipe.is_none()));
    let (mut session, _) = login(&app, 11, 1);
    let (mut other, _) = login(&app, 11, 2);
    let first = session.selected.unwrap();
    let second = other.selected.unwrap();
    let grant = |id, quantity| app.db.edit_assets(id, app.db.asset_revision(id)?, |assets, _| {
        assets.grant(potion, quantity, Value::Null)
    });
    let inventory = grant(first, 4)?;
    let other_inventory = grant(second, 1)?;
    let bag_slot = |assets: &game::inventory::Assets, minimum| {
        assets.items.iter().find(|item| item.template == POTION && item.position.container == Container::Bag
            && item.trade_lock_until.is_none() && item.quantity >= minimum)
            .and_then(wire::inventory::client_bag_slot).context("缺少城镇药剂槽")
    };
    let slot = bag_slot(&inventory, 4)?;
    let shortcut = (1..9).find(|&wire_slot| {
        wire::inventory::position(0, wire_slot).is_ok_and(|position| position.container == Container::Shortcut
            && !inventory.items.iter().any(|item| item.position == position))
    }).context("缺少空快捷槽")?;
    let body = |slot: u16| {
        let mut bytes = [0; 15];
        bytes[..2].copy_from_slice(&slot.to_le_bytes());
        bytes[7..11].copy_from_slice(&POTION.to_le_bytes());
        bytes
    };
    let bag = body(slot);
    let short = body(shortcut);
    let other_bag = body(bag_slot(&other_inventory, 1)?);
    let mut movement = [0; 28];
    movement[1..3].copy_from_slice(&slot.to_le_bytes());
    movement[3..7].copy_from_slice(&POTION.to_le_bytes());
    movement[7..11].copy_from_slice(&1u32.to_le_bytes());
    movement[12..14].copy_from_slice(&shortcut.to_le_bytes());
    movement[22..26].fill(255);
    app.dispatch(&mut session, 19, &movement, 99)?;
    let quantity = |assets: &game::inventory::Assets| assets.items.iter()
        .filter(|item| item.template == POTION).map(|item| item.quantity).sum::<u32>();
    let before = app.db.assets(first)?;
    let previous_potion = app.db.get(first)?.clear_potion;
    let mut recent = RecentRequests::default();
    let used = recent.dispatch(&app, &mut session, USE, 1, &bag, 100)?;
    assert_eq!((used[0].id, used[0].body[0], used[1].id), (USE, 1, 14));
    assert_eq!(used.len(), 2);
    let saved = app.db.assets(first)?;
    assert_eq!(quantity(&saved) + 1, quantity(&before));
    assert_eq!(saved.gold, before.gold);
    assert_eq!(app.db.get(first)?.clear_potion, previous_potion);
    assert_eq!(saved.cooldowns.get(&POTION), Some(&101));
    assert!(recent.dispatch(&app, &mut session, USE, 2, &short, 100).is_err());
    assert_eq!(app.db.assets(first)?, saved);

    app.dispatch(&mut other, USE, &other_bag, 100)?;
    assert_eq!(app.db.assets(second)?.cooldowns.get(&POTION), Some(&101));
    assert_eq!(app.db.assets(first)?, saved);
    recent.dispatch(&app, &mut session, USE, 2, &short, 101)?;
    let saved = app.db.assets(first)?;
    assert_eq!(quantity(&saved) + 2, quantity(&before));
    assert_eq!(saved.cooldowns.get(&POTION), Some(&102));
    recent.dispatch(&app, &mut session, USE, 1, &bag, 102)?;
    assert_eq!(app.db.assets(first)?, saved);

    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&DUNGEON.to_le_bytes());
    app.dispatch(&mut session, 15, &[0; 4], 102)?;
    app.dispatch(&mut session, 16, &entry, 102)?;
    app.dispatch(&mut session, 37, &[], 102)?;
    assert!(session.in_active_combat());
    assert!(app.dispatch(&mut session, USE, &bag, 102).is_err());
    assert_eq!(app.db.assets(first)?, saved);
    app.dispatch(&mut session, 42, &[], 102)?;
    app.dispatch(&mut session, USE, &bag, 102)?;
    let saved = app.db.assets(first)?;
    assert_eq!(saved.cooldowns.get(&POTION), Some(&103));
    assert_eq!(quantity(&saved) + 3, quantity(&before));
    drop(app);

    let app = App::fixture_from_config(&config)?;
    assert_eq!(app.db.assets(first)?, saved);
    let (mut session, _) = login(&app, 11, 1);
    assert!(app.dispatch(&mut session, USE, &bag, 102).is_err());
    assert_eq!(app.db.assets(first)?, saved);
    app.dispatch(&mut session, USE, &bag, 103)?;
    assert_eq!(quantity(&app.db.assets(first)?) + 4, quantity(&before));
    drop(app);
    std::fs::remove_file(dungeon)?;
    std::fs::remove_file(database)?;
    Ok(())
}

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
    let mut buy = |template: u32, extended: bool| {
        let mut body = template.to_le_bytes().to_vec();
        for value in [2u32, 94, 144] {
            body.extend(value.to_le_bytes());
        }
        body.resize(if extended { 21 } else { 17 }, 0);
        let packets = app.dispatch(&mut session, 21, &body, 91).unwrap();
        assert_eq!(u32at(&packets[0].body, 23).unwrap(), template);
        wire::u16at(&packets[0].body, 21).unwrap()
    };
    let hp = buy(1106, false);
    let mp = buy(1112, true);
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
fn recipe_retry_restores_live_rewards_with_empty_or_replaced_source() -> anyhow::Result<()> {
    use game::inventory::{BAG_MATERIAL_SLOTS, Position};

    let items = std::env::temp_dir().join(format!("s9a5-recipe-retry-{}.json", std::process::id()));
    std::fs::write(&items, br#"[
        {"template":101,"name":"Packet","max_stack":10,"client_material":810101,"bag_page":"consumables",
         "consumable":true,"use_recipe":{"reward":{"template":103,"quantity":3},"cooldown_group":9,"cooldown_seconds":10,"scene":"town"}},
        {"template":810101,"name":"Replacement","max_stack":10,"client_material":810102,"bag_page":"consumables"},
        {"template":103,"name":"Crystal","max_stack":10,"client_material":3033,"bag_page":"materials"},
        {"template":104,"name":"Filler","max_stack":1,"client_material":810104,"bag_page":"materials"}
    ]"#)?;
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        items: Some(items.clone()),
        shared_materials: true,
        ..Config::default()
    })?;
    std::fs::remove_file(items)?;
    let catalog = &app.resources.items;
    let full = app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(catalog.get(101)?, 1, Value::Null)?;
        assets.grant(catalog.get(103)?, 9, Value::Null)?;
        assets.grant(
            catalog.get(104)?,
            BAG_MATERIAL_SLOTS.len() as u32,
            Value::Null,
        )
    })?;
    let (mut session, _) = login(&app, 11, 1);
    let mut body = [0; 15];
    body[0] = 65;
    body[7..11].copy_from_slice(&810101u32.to_le_bytes());
    let mut recent = RecentRequests::default();
    let mut send = |at| recent.dispatch(&app, &mut session, USE, 1, &body, at);
    let error = send(100).unwrap_err();
    assert!(format!("{error:#}").contains("背包空间不足"));
    assert_eq!(app.db.assets(2)?, full);

    let private = Position::bag(120)?;
    app.db.edit_assets(2, full.revision, |assets, _| {
        assets.transfer(catalog, private, Position::warehouse(0)?, 0)
    })?;
    let read = |packet: &wire::Packet, slot: u16| {
        let header = match packet.id {
            13 => 5,
            14 => 3,
            _ => panic!("缺少背包回执"),
        };
        packet.body[header..]
            .chunks_exact(203)
            .find(|row| wire::u16at(row, 0).unwrap() == slot)
            .map(|row| (u32at(row, 2).unwrap(), u32at(row, 6).unwrap()))
    };
    let paid = send(100)?;
    assert_eq!((paid[0].body[0], paid[1].id, paid[2].id), (1, 14, 14));
    assert_eq!(read(&paid[1], 65), Some((u32::MAX, 0)));
    assert_eq!(read(&paid[2], 363), Some((3033, 10)));
    assert_eq!(read(&paid[2], 121), Some((3033, 2)));
    let saved = app.db.assets(2)?;
    assert_eq!(saved.cooldowns.get(&9), Some(&110));
    let empty = send(110)?;
    assert_eq!(&empty[0].body[..3], &[0, 123, 0]);
    assert_eq!(empty[1], paid[1]);
    assert_eq!(empty[2].id, 13);
    assert_eq!(read(&empty[2], 363), Some((3033, 10)));
    assert_eq!(read(&empty[2], 121), Some((3033, 2)));
    assert_eq!(app.db.assets(2)?, saved);

    let changed = app.db.edit_assets(2, saved.revision, |assets, _| {
        // 替补物品的内部编号恰好等于原请求中的客户端编号。
        assets.grant(catalog.get(810101)?, 4, Value::Null)?;
        assets.transfer(catalog, Position::shared_material(363)?, private, 2)?;
        assets.credit(17)
    })?;
    let replay = send(120)?;
    assert_eq!(replay[0], empty[0]);
    assert_eq!((replay[1].id, replay[2].id), (14, 13));
    assert_eq!(read(&replay[1], 65), Some((810102, 4)));
    assert_eq!(read(&replay[2], 65), Some((810102, 4)));
    assert_eq!(read(&replay[2], 363), Some((3033, 8)));
    assert_eq!(read(&replay[2], 121), Some((3033, 4)));
    assert_eq!(read(&replay[2], 0), Some((0, u32::try_from(changed.gold)?)));
    assert_eq!(app.db.assets(2)?, changed);

    // 成交后的回执读取不要求原消费场景。选图时重发仍只读取当前背包。
    session.scene = crate::session::Scene::SoloSelection;
    assert!(app.dispatch(&mut session, USE, &body, 120).is_err());
    let (readback, writes) = store::observe_writes(|| recent.dispatch(&app, &mut session, USE, 1, &body, 120));
    assert_eq!(readback?, replay);
    assert_eq!((writes.commits, writes.rollbacks, writes.failures), (0, 0, 0));
    assert_eq!(app.db.assets(2)?, changed);
    session.scene = crate::session::Scene::Selection;
    assert_eq!(recent.dispatch(&app, &mut session, USE, 1, &body, 120)?, [replay[0].clone()]);

    let (mut other, _) = login(&app, 11, 2);
    let other_id = other.selected.unwrap();
    let other_assets = app.db.edit_assets(other_id, app.db.asset_revision(other_id)?, |assets, _| {
        assets.grant(catalog.get(101)?, 1, Value::Null)
    })?;
    let slot = other_assets.items.iter().find(|i| i.template == 101)
        .and_then(wire::inventory::client_bag_slot).unwrap();
    let mut other_body = body;
    other_body[..2].copy_from_slice(&slot.to_le_bytes());
    let first_assets = app.db.assets(2)?;
    session.scene = crate::session::Scene::Town;
    session.selected = Some(other_id);
    assert!(app.dispatch(&mut session, USE, &other_body, 120).is_err());
    assert_eq!(recent.dispatch(&app, &mut session, USE, 1, &body, 120)?, [replay[0].clone()]);
    assert_eq!(app.db.assets(other_id)?, other_assets);
    assert_eq!(app.db.assets(2)?, first_assets);
    assert_eq!(app.dispatch(&mut other, USE, &other_body, 120)?[0].body[0], 1);
    Ok(())
}

#[test]
fn recipe_grants_fixed_growth_gear_once_after_freeing_an_equipment_slot() -> anyhow::Result<()> {
    use game::inventory::{BAG_EQUIPMENT_PAGE, Position};
    use serde_json::json;

    let mut app = super::app();
    let mut items = json!([
        {"template":101,"name":"Packet","max_stack":10,"client_material":810101,"bag_page":"consumables",
         "consumable":true,"use_recipe":{"reward":{"template":104,"quantity":1},"cooldown_group":9,"cooldown_seconds":10,"scene":"town"}},
        {"template":102,"name":"Shoes","max_stack":1,"equipment_slot":5,"client_equipment":{"template":810102,"durability":30}},
        {"template":103,"name":"Coat","max_stack":1,"equipment_slot":2,
         "client_equipment":{"template":810103,"durability":48,"fixed_growth":[1,2,3,4],"initial_growth_exp":100}},
        {"template":104,"name":"Avatar","max_stack":1,"equipment_slot":2,"client_equipment":{"template":810104,"avatar_ability":0}}
    ]);
    let catalog = &mut app.resources.items;
    let avatar_recipe = serde_json::to_vec(&items)?;
    assert!(catalog.append_debug_items(&avatar_recipe).is_err());
    items[0]["use_recipe"]["reward"]["template"] = json!(103);
    catalog.append_debug_items(&serde_json::to_vec(&items)?)?;
    let full = app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(catalog.get(101)?, 2, Value::Null)?;
        assets.grant(catalog.get(102)?, BAG_EQUIPMENT_PAGE.into(), Value::Null)
    })?;
    let (mut session, _) = login(&app, 11, 1);
    let mut body = [0; 15];
    body[0] = 65;
    body[7..11].copy_from_slice(&810101u32.to_le_bytes());
    let mut recent = RecentRequests::default();
    let error = recent
        .dispatch(&app, &mut session, USE, 1, &body, 100)
        .unwrap_err();
    assert!(format!("{error:#}").contains("背包空间不足"));
    assert_eq!(app.db.assets(2)?, full);

    let wear = |template: u32, slot| {
        let mut movement = [0; 28];
        movement[1] = 64;
        movement[3..7].copy_from_slice(&template.to_le_bytes());
        movement[7] = 1;
        movement[11] = 3;
        movement[12] = slot;
        movement[22..26].fill(255);
        movement
    };
    app.dispatch(&mut session, 19, &wear(810102, 17), 100)?;
    let paid = recent.dispatch(&app, &mut session, USE, 1, &body, 100)?;
    assert_eq!((paid[0].body[0], paid[1].id, paid[2].id), (1, 14, 14));
    assert_eq!(u32at(&paid[1].body, 9)?, 1);
    assert_eq!(&paid[2].body[..5], &[0, 1, 0, 64, 0]);
    let row = &paid[2].body[3..];
    assert_eq!((u32at(row, 2)?, wire::u16at(row, 11)?), (810103, 48));
    assert_eq!(&row[0x9a..0xa2], &[1, 0, 2, 0, 3, 0, 4, 0]);
    assert_eq!(&row[0xa7..0xaf], &100u64.to_le_bytes());
    let mut expected = app.db.assets(2)?;
    assert_eq!(expected.cooldowns.get(&9), Some(&110));
    let coat = expected
        .items
        .iter_mut()
        .find(|i| i.template == 103)
        .unwrap();
    assert_eq!(coat.identity(), (2, full.next_item_id));
    assert_eq!(coat.position, Position::bag(55)?);
    assert_eq!(coat.fixed_growth(), Some([1, 2, 3, 4]));
    assert_eq!(coat.growth_exp(), 100);
    let worn = app.dispatch(&mut session, 19, &wear(810103, 14), 101)?;
    coat.position = Position::worn(2)?;
    expected.items.sort_by_key(|i| i.position);
    expected.revision += 1;
    assert_eq!(app.db.assets(2)?, expected);

    // 冷却已过、仍有一份配方且装备页又有空位，重发只恢复当前背包。
    let replay = recent.dispatch(&app, &mut session, USE, 1, &body, 120)?;
    assert_eq!(&replay[0].body[..3], &[0, 123, 0]);
    assert_eq!(replay[1], paid[1]);
    assert_eq!(replay[2].id, 13);
    assert_eq!(replay[2], worn[1]);
    assert_eq!(app.db.assets(2)?, expected);
    Ok(())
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
fn consumable_growth_and_quest_level_survive_reselection() -> anyhow::Result<()> {
    use game::Repository;
    use resources::quests::milestones::MilestoneCatalog;

    let mut app = super::app();
    app.resources.catalog.experience = (0..110).map(|step| step * 100).collect();
    app.resources.items.append_debug_items(br#"[
        {"template":101,"name":"Training","max_stack":20,"client_material":810101,
         "bag_page":"consumables","consumable":true}
    ]"#)?;
    app.resources.milestones = MilestoneCatalog::parse(
        br#"[{"id":33,"name":"Practice","target":1,"track_practice":true,"client_quest":35020,"gold":1}]"#,
        &app.resources.items,
    )?;
    app.resources.quests.client_quests = vec![33];
    let before = app.db.edit_assets(1, 0, |assets, _| {
        assets.grant(app.resources.items.get(101)?, 1, Value::Null)
    })?;
    let (mut session, initial) = login(&app, 11, 0);
    assert!(initial.contains(&wire::quests::available(1, &[35020])?));

    // 只注入单级成长效果，不假定升级券的请求或经验结转规则。
    let consume = |reject: bool| {
        app.db.use_consumable(1, before.revision, |assets, role| {
            let index = assets.items.iter().position(|i| i.template == 101).unwrap();
            assets.take(index, 1)?;
            role.gain_experience(&app.resources.catalog, 100)?;
            anyhow::ensure!(!reject, "拒绝提交成长");
            Ok(())
        })
    };
    assert!(consume(true).is_err());
    assert_eq!(app.db.assets(1)?, before);
    assert_eq!(app.db.get(1)?.level, 1);
    let (role, ()) = consume(false)?;
    let experience = wire::character::experience(&role, &app.resources.catalog)?;
    session.refresh_role(role);
    assert_eq!(session.level(), Some(2));
    assert_eq!(app.db.get(1)?.experience, Some(100));
    assert!(!app.db.assets(1)?.items.iter().any(|item| item.template == 101));
    let available = wire::quests::available(2, &[35020])?;
    assert_eq!(app.quest_snapshots(1)?[2], available);
    let (restored, town) = login(&app, 11, 0);
    assert_eq!(restored.level(), session.level());
    assert!(town.contains(&experience));
    assert!(town.contains(&available));
    Ok(())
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
