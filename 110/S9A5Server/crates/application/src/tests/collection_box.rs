use crate::{App, ClientSession, Config, tests::parties::{connect, local_config}};
use anyhow::Result;
use game::Repository;
use resources::{collection_box::Catalog, pvf::Archive};
use wire::Packet;

const CHOICE: u16 = wire::CmdPacketType::SELECT_COLLECTBOX as u16;
const END: u64 = 2_082_722_400;

fn accounts(config: &Config, catalog: &Catalog) -> Result<(App, App)> {
    let (mut left, right) = App::local_accounts(config, &mut |_| {})?;
    let mut right = right.unwrap();
    // 测试的两个账号仍绑定同一实例及存档。目录和模板独立，以便注入单侧构包失败。
    let donor = App::local_accounts(&local_config(), &mut |_| {})?.0;
    right.resources = donor.resources;
    right.wire = donor.wire;
    left.resources.collection_boxes = Some(catalog.clone());
    right.resources.collection_boxes = Some(catalog.clone());
    Ok((left, right))
}

fn list(packets: &[Packet], active: u8, now: u64) -> Result<()> {
    let rows: Vec<_> = packets.iter().filter(|p| p.kind == 0 && p.id == 1018).collect();
    let order: Vec<_> = (1..=17).rev().filter(|&id| id != active).chain([active]).collect();
    assert_eq!(rows.len(), 17);
    for (row, id) in rows.iter().zip(order) {
        assert_eq!(row.body.len(), 8);
        assert_eq!(&row.body[..2], &[id, u8::from(id == active)]);
        assert_eq!(wire::u32at(&row.body, 2)?, END.saturating_sub(now) as u32);
        assert_eq!(&row.body[6..], &[0, 0]);
    }
    Ok(())
}

fn reselect(app: &App, client: &mut ClientSession, slot: u16, seq: u16, now: u64, active: u8) -> Result<()> {
    client.dispatch(app, 7, seq, &[], now)?;
    let selected = client.dispatch(app, 4, seq + 1, &slot.to_le_bytes(), now)?;
    assert!(!selected.iter().any(|p| p.kind == 0 && p.id == 1018));
    let entered = client.dispatch(app, 666, seq + 2, &[], now)?;
    list(&entered, active, now)?;
    let loc = entered.iter().position(|p| p.kind == 0 && p.id == 23).unwrap();
    let first = entered.iter().position(|p| p.kind == 0 && p.id == 1018).unwrap();
    assert!(loc < first);
    assert!(!entered.iter().any(|p| p.kind == 1 && p.id == CHOICE));
    assert!(!client.dispatch(app, 666, seq + 3, &[], now)?.iter().any(|p| p.kind == 0 && p.id == 1018));
    Ok(())
}

fn choose(app: &App, client: &mut ClientSession, index: u8, seq: u16, now: u64) -> Result<()> {
    let who = client.session.selected.unwrap();
    let assets = app.assets(who)?;
    let current = app.db.get(who)?;
    let mut expected = current.clone();
    expected.selected_collection_box = Some(index);
    let replies = client.dispatch(app, CHOICE, seq, &[index], now)?;
    assert_eq!(replies.len(), 21);
    list(&replies[..17], index, now)?;
    assert_eq!(replies[17], wire::a(CHOICE, [1, index]));
    assert_eq!(&replies[18..], &app.equipment_actors(&client.session, &assets, app.quest_fame(&current, &assets))?);
    assert_eq!(serde_json::to_vec(&app.db.get(who)?)?, serde_json::to_vec(&expected)?);
    assert_eq!(client.session.role.as_ref().unwrap().selected_collection_box, Some(index));
    assert_eq!(app.assets(who)?, assets);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
fn v50_collection_box_empty_choice_is_character_owned_and_atomic() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let catalog = Catalog::load(&mut archive)?.unwrap();
    let mut config = local_config();
    config.database = std::env::temp_dir().join(format!(
        "s9a5-collection-box-{}.sqlite", std::process::id()));
    let (mut left, right) = accounts(&config, &catalog)?;
    let port = config.secondary.unwrap().ordinary;
    let mut alice = connect(&left, config.ordinary, Some("Cloud"))?;
    let mut bob = connect(&right, port, Some("Flame"))?;
    let a = alice.session.selected.unwrap();
    let b = bob.session.selected.unwrap();
    let now = 2_000_000_000;
    let same_id_ack = wire::a(1018, [7]);
    let template = &mut left.wire.characters[0];
    for packets in [&mut template.select, &mut template.town] {
        packets.extend([
            wire::n(1018, [99; 8]), wire::n(1018, [98; 8]), same_id_ack.clone(),
        ]);
    }
    reselect(&left, &mut alice, 0, 10, now, 17)?;
    reselect(&right, &mut bob, 0, 10, now, 17)?;
    assert!(alice.dispatch(&right, CHOICE, 14, &[16], now).is_err());
    assert_eq!(left.db.get(a)?.selected_collection_box, None);
    assert_eq!(right.db.get(b)?.selected_collection_box, None);
    choose(&left, &mut alice, 16, 14, now)?;
    choose(&left, &mut alice, 15, 15, now + 1)?;
    assert_eq!(right.db.get(b)?.selected_collection_box, None);

    // 非普通频道仍可进入城镇，但不能读回模板里的旧收集箱或执行选择。
    let mut island = ClientSession::new(91, config.island);
    let account = left.db.account_id().0.to_string();
    let mut login = (account.len() as u32).to_le_bytes().to_vec();
    login.extend(account.as_bytes());
    island.dispatch(&left, 1, 1, &login, now + 1)?;
    let selected = island.dispatch(&left, 4, 2, &0u16.to_le_bytes(), now + 1)?;
    assert_eq!(island.session.selected, Some(a));
    assert!(!selected.iter().any(|p| p.kind == 0 && p.id == 1018));
    assert!(selected.contains(&same_id_ack));
    let entered = island.dispatch(&left, 666, 3, &[], now + 1)?;
    assert!(entered.iter().any(|p| p.kind == 0 && p.id == 23));
    assert!(!entered.iter().any(|p| p.kind == 0 && p.id == 1018));
    assert!(entered.contains(&same_id_ack));
    assert!(island.dispatch(&left, CHOICE, 4, &[16], now + 1)?.is_empty());
    assert_eq!(left.db.get(a)?.selected_collection_box, Some(15));
    assert_eq!(island.session.role.as_ref().unwrap().selected_collection_box, Some(15));
    drop(island);

    let db = rusqlite::Connection::open(&config.database)?;
    let revision = || db.query_row("SELECT revision FROM characters WHERE id=?", [a], |r| r.get::<_, i64>(0));
    let before_revision = revision()?;
    choose(&left, &mut alice, 15, 15, now + 2)?;
    assert_eq!(revision()?, before_revision);
    let before = serde_json::to_vec(&left.db.get(a)?)?;
    let assets = left.assets(a)?;
    for invalid in [&[][..], &[0][..], &[18][..], &[15, 0][..]] {
        assert!(alice.dispatch(&left, CHOICE, 17, invalid, now + 3).is_err());
    }
    db.execute_batch("CREATE TRIGGER reject_collection_choice BEFORE UPDATE ON characters
        BEGIN SELECT RAISE(ABORT,'test'); END;")?;
    assert!(alice.dispatch(&left, CHOICE, 18, &[16], now + 3).is_err());
    db.execute_batch("DROP TRIGGER reject_collection_choice")?;
    // 缺少外观投影时，同一请求不得留下已经改变的选择。
    let template = left.wire.characters[0].town.clone();
    left.wire.characters[0].town.retain(|p| !(p.kind == 0 && p.id == 2 && p.body.first() == Some(&1)));
    assert!(alice.dispatch(&left, CHOICE, 18, &[16], now + 3).is_err());
    left.wire.characters[0].town = template;
    assert_eq!(revision()?, before_revision);
    assert_eq!(serde_json::to_vec(&left.db.get(a)?)?, before);
    assert_eq!(alice.session.role.as_ref().unwrap().selected_collection_box, Some(15));
    assert_eq!(left.assets(a)?, assets);
    choose(&left, &mut alice, 16, 18, now + 4)?;
    choose(&left, &mut alice, 15, 19, now + 5)?;
    choose(&right, &mut bob, 14, 14, now + 5)?;
    assert_eq!(left.db.get(a)?.selected_collection_box, Some(15));

    // 同账号第二角色使用自己的选择，且目录箱号的可选范围不依赖原始旧期限。
    alice.dispatch(&left, 7, 20, &[], now + 6)?;
    assert!(alice.dispatch(&left, CHOICE, 21, &[17], now + 6)?.is_empty());
    let mut create = b"\x10\x04\0\0\0Side".to_vec();
    create.extend([0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0]);
    let created = alice.dispatch(&left, wire::character::CREATE, 22, &create, now + 6)?;
    let slot = wire::u16at(&created[0].body, 1)?;
    let side = left.db.role_at_slot(slot)?.id;
    reselect(&left, &mut alice, slot, 23, now + 6, 17)?;
    choose(&left, &mut alice, 1, 27, END + 1)?;
    assert_eq!(left.db.get(a)?.selected_collection_box, Some(15));
    assert_eq!(right.db.get(b)?.selected_collection_box, Some(14));
    reselect(&left, &mut alice, 0, 28, END + 2, 15)?;
    reselect(&left, &mut alice, slot, 32, END + 2, 1)?;
    assert_eq!(left.assets(a)?, assets);
    drop((alice, bob, left, right, db));

    let (left, right) = accounts(&config, &catalog)?;
    let mut alice = connect(&left, config.ordinary, None)?;
    let mut bob = connect(&right, port, None)?;
    reselect(&left, &mut alice, 0, 10, END + 3, 15)?;
    reselect(&left, &mut alice, slot, 14, END + 3, 1)?;
    reselect(&right, &mut bob, 0, 10, END + 3, 14)?;
    assert_eq!(left.db.get(side)?.selected_collection_box, Some(1));
    drop((alice, bob, left, right));
    std::fs::remove_file(config.database)?;
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源和隔离存档"]
fn collection_box_same_account_roles_exchange_native_items_without_changing_choice() -> Result<()> {
    use game::{collection_box::Slot, inventory::AssetRepository};
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let catalog = Catalog::load(&mut archive)?.unwrap();
    let mut config = local_config();
    config.database = std::env::temp_dir().join(format!(
        "s9-collection-accounts-{}.sqlite", std::process::id()));
    let open = |archive: &mut Archive| -> Result<(App, App)> {
        let (mut left, mut right) = accounts(&config, &catalog)?;
        for app in [&mut left, &mut right] {
            app.resources.items.prepare_collection_box_items(archive, &catalog)?;
        }
        Ok((left, right))
    };
    let now = 2_000_000_000;
    let (left, right) = open(&mut archive)?;
    let mut alice = connect(&left, config.ordinary, Some("Cloud"))?;
    let foreign = connect(&right, config.secondary.unwrap().ordinary, Some("Flame"))?;
    let a = alice.session.selected.unwrap();
    let b = foreign.session.selected.unwrap();
    choose(&left, &mut alice, 16, 10, now)?;
    alice.dispatch(&left, 7, 11, &[], now)?;
    assert!(alice.collection_box(&left).is_err());
    let mut create = b"\x10\x04\0\0\0Side".to_vec();
    create.extend([0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0]);
    let created = alice.dispatch(&left, wire::character::CREATE, 12, &create, now)?;
    let side = wire::u16at(&created[0].body, 1)?;
    let c = left.db.role_at_slot(side)?.id;
    reselect(&left, &mut alice, side, 13, now, 17)?;
    choose(&left, &mut alice, 12, 17, now)?;
    reselect(&left, &mut alice, 0, 18, now, 16)?;

    let free = Slot { box_id: 1, position: 0, template: 10007322 };
    let account = Slot { box_id: 9, position: 0, template: 490705984 };
    let source = |character, slot: Slot, amount| -> Result<_> {
        let items = &left.resources.items;
        let assets = left.db.edit_assets(character, left.assets(character)?.revision, |bag, _| {
            bag.grant(items.get(slot.template)?, amount, serde_json::Value::Null)
        })?;
        let row = assets.items.iter().find(|row| row.template == slot.template).unwrap();
        assets.offer_collection_item(items, slot, row.position.slot, now)
    };
    let x = source(a, free, 2)?;
    let y = source(c, account, 1)?;
    let original = left.assets(a)?;
    let other = right.assets(b)?;
    assert!(alice.deposit_collection_item(&left, 9, 0, 0, y, now).is_err());
    assert!(alice.deposit_collection_item(&left, 9, 5, 0, x, now).is_err());
    assert!(alice.deposit_collection_item(&left, 9, 0, 0, x, now).is_err());
    assert!(alice.deposit_collection_item(&right, 1, 0, 0, x, now).is_err());
    assert_eq!(left.assets(a)?, original);
    let one = alice.deposit_collection_item(&left, 1, 0, 0, x, now)?;
    assert_eq!((one.revision, one.items.len()), (1, 1));
    assert_eq!(one.items[0].slot, free);
    let split = one.items[0].item.clone();
    assert_ne!(split.identity(), (x.origin_character, x.id));
    assert!(alice.deposit_collection_item(&left, 1, 0, 0, x, now).is_err());
    assert!(foreign.collection_box(&right)?.items.is_empty());
    assert!(foreign.withdraw_collection_item(&right, 1, 0, 0, other.revision, now).is_err());
    assert!(foreign.withdraw_collection_item(&left, 1, 0, 1, other.revision, now).is_err());
    assert_eq!(right.assets(b)?, other);
    drop((alice, foreign, left, right));

    let (left, right) = open(&mut archive)?;
    let mut alice = connect(&left, config.ordinary, None)?;
    assert_eq!(alice.collection_box(&left)?, one);
    alice.dispatch(&left, 7, 10, &[], now)?;
    alice.dispatch(&left, 4, 11, &side.to_le_bytes(), now)?;
    let enter = alice.dispatch(&left, 666, 12, &[], now)?;
    assert!(!enter.iter().any(|p| (p.kind, p.id) == (0, 1018)));
    let change = alice.dispatch(&left, CHOICE, 13, &[14], now)?;
    assert!(change.contains(&wire::a(CHOICE, [1, 14])));
    assert!(!change.iter().any(|p| (p.kind, p.id) == (0, 1018)));
    assert_eq!(alice.collection_box(&left)?, one);
    assert!(alice.deposit_collection_item(&left, 9, 0, 0, y, now).is_err());
    let two = alice.deposit_collection_item(&left, 9, 0, 1, y, now)?;
    assert_eq!((two.revision, two.items.len()), (2, 2));
    let rev = left.assets(c)?.revision;
    assert!(alice.withdraw_collection_item(&left, 1, 0, 2, y.revision, now).is_err());
    let only = alice.withdraw_collection_item(&left, 1, 0, 2, rev, now)?;
    assert_eq!((only.revision, only.items.len()), (3, 1));
    assert_eq!(only.items[0].slot, account);
    let after = left.assets(c)?;
    assert!(after.items.iter().any(|x| x.identity() == split.identity() && x.quantity == 1));
    assert!(alice.withdraw_collection_item(&left, 1, 0, 2, rev, now).is_err());
    assert_eq!(left.assets(c)?, after);
    alice.dispatch(&left, 7, 14, &[], now)?;
    alice.dispatch(&left, 4, 15, &[0, 0], now)?;
    alice.dispatch(&left, 666, 16, &[], now)?;
    let rev = left.assets(a)?.revision;
    let empty = alice.withdraw_collection_item(&left, 9, 0, 3, rev, now)?;
    assert_eq!(empty.revision, 4);
    assert!(empty.items.is_empty());
    let after = left.assets(a)?;
    assert!(after.items.iter().any(|i| i.identity() == (y.origin_character, y.id) && i.quantity == 1));
    assert!(after.items.iter().any(|i| i.identity() == (x.origin_character, x.id) && i.quantity == 1));
    assert_eq!(left.db.get(a)?.selected_collection_box, Some(16));
    assert_eq!(left.db.get(c)?.selected_collection_box, Some(14));
    reselect(&left, &mut alice, side, 17, now, 14)?;
    reselect(&left, &mut alice, 0, 21, now, 16)?;
    drop((alice, left, right));
    let (left, right) = open(&mut archive)?;
    let alice = connect(&left, config.ordinary, None)?;
    assert_eq!(alice.collection_box(&left)?, empty);
    for (template, count) in [(free.template, 2), (account.template, 1)] {
        let total: u32 = [left.assets(a)?, left.assets(c)?].iter()
            .flat_map(|bag| &bag.items).filter(|i| i.template == template).map(|i| i.quantity).sum();
        assert_eq!(total, count);
    }
    assert_eq!(right.assets(b)?, other);
    drop((alice, left, right));
    std::fs::remove_file(config.database)?;
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源和隔离存档"]
fn collection_box_default_bead_stays_account_owned_after_reopen() -> Result<()> {
    use anyhow::Context;
    use game::{collection_box::Slot, inventory::AssetRepository};
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let catalog = Catalog::load(&mut archive)?.unwrap();
    let mut config = local_config();
    config.database = std::env::temp_dir().join(format!(
        "s9-collection-default-bead-{}.sqlite", std::process::id()));
    let open = |archive: &mut Archive| -> Result<(App, App)> {
        let (mut left, mut right) = accounts(&config, &catalog)?;
        for app in [&mut left, &mut right] {
            app.resources.items.prepare_collection_box_items(archive, &catalog)?;
        }
        Ok((left, right))
    };
    let (left, right) = open(&mut archive)?;
    let now = 2_000_000_000;
    let mut owner = connect(&left, config.ordinary, Some("Cloud"))?;
    let foreign = connect(&right, config.secondary.unwrap().ordinary, Some("Flame"))?;
    let a = owner.session.selected.unwrap();
    let b = foreign.session.selected.unwrap();
    choose(&left, &mut owner, 16, 10, now)?;
    owner.dispatch(&left, 7, 11, &[], now)?;
    let mut create = b"\x10\x04\0\0\0Side".to_vec();
    create.extend([0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0]);
    let created = owner.dispatch(&left, wire::character::CREATE, 12, &create, now)?;
    let side = wire::u16at(&created[0].body, 1)?;
    let c = left.db.role_at_slot(side)?.id;
    reselect(&left, &mut owner, side, 13, now, 17)?;
    choose(&left, &mut owner, 12, 17, now)?;
    reselect(&left, &mut owner, 0, 18, now, 16)?;

    let bead = Slot { box_id: 17, position: 6, template: 490715316 };
    let items = &left.resources.items;
    assert_eq!(catalog.template(bead.box_id, bead.position), Some(bead.template));
    assert_eq!(catalog.item_rule(bead.template).unwrap().stack_limit, None);
    assert_eq!(items.get(bead.template)?.max_stack, 9_999_999);
    let definition = catalog.storage_definition(bead.box_id, bead.position, items)
        .context("缺省堆叠宝珠未通过原生格位预检")?;
    assert_eq!(definition.max_stack, 9_999_999);
    let bag = left.db.edit_assets(a, left.assets(a)?.revision, |bag, _| {
        bag.grant(definition, 2, serde_json::Value::Null)
    })?;
    let row = bag.items.iter().find(|row| row.template == bead.template).unwrap();
    let offered = bag.offer_collection_item(items, bead, row.position.slot, now)?;
    let stored = owner.deposit_collection_item(&left, bead.box_id, bead.position, 0, offered, now)?;
    assert_eq!((stored.revision, stored.items.len()), (1, 1));
    assert_eq!(stored.items[0].slot, bead);
    let identity = stored.items[0].item.identity();
    assert_ne!(identity, (offered.origin_character, offered.id));
    let other = right.assets(b)?;
    assert!(foreign.collection_box(&right)?.items.is_empty());
    assert!(foreign.withdraw_collection_item(&right, bead.box_id, bead.position, 0, other.revision, now).is_err());
    drop((owner, foreign, left, right));

    let (left, right) = open(&mut archive)?;
    let mut owner = connect(&left, config.ordinary, None)?;
    assert_eq!(owner.collection_box(&left)?, stored);
    owner.dispatch(&left, 7, 10, &[], now)?;
    owner.dispatch(&left, 4, 11, &side.to_le_bytes(), now)?;
    let entered = owner.dispatch(&left, 666, 12, &[], now)?;
    assert!(!entered.iter().any(|p| (p.kind, p.id) == (0, 1018)));
    let withdrawn = owner.withdraw_collection_item(&left, bead.box_id, bead.position,
        stored.revision, left.assets(c)?.revision, now)?;
    assert_eq!(withdrawn.revision, 2);
    assert!(withdrawn.items.is_empty());
    let received = left.assets(c)?;
    assert!(received.items.iter().any(|row| row.identity() == identity && row.quantity == 1));
    assert_eq!(left.assets(a)?.items.iter().filter(|row| row.template == bead.template)
        .map(|row| row.quantity).sum::<u32>(), 1);
    assert_eq!(left.db.get(a)?.selected_collection_box, Some(16));
    assert_eq!(left.db.get(c)?.selected_collection_box, Some(12));
    assert_eq!(right.assets(b)?, other);
    drop((owner, left, right));
    std::fs::remove_file(config.database)?;
    Ok(())
}
