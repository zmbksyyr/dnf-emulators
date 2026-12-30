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
