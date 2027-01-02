mod mixed;
mod scenes;

use crate::{App, Config, MailAttachment, MailDraft, MailGift, tests::login};
use anyhow::Result;
use game::inventory::{AssetRepository, BAG_EQUIPMENT_PAGE};
use serde_json::Value;
use std::{
    path::Path,
    time::{SystemTime, UNIX_EPOCH},
};
use wire::{
    mailbox::{self, EXTRACT, OPEN, REMOVE},
    u16at, u32at,
};

const NOW: u64 = 1_800_000_000;
const INK: MailGift = MailGift {
    template: 201,
    quantity: 7,
};
const COAT: MailGift = MailGift {
    template: 202,
    quantity: 1,
};

fn draft(source: &str) -> Result<MailDraft> {
    Ok(MailDraft {
        source: source.into(),
        sender: 0,
        recipient: 2,
        sender_code: 0,
        sender_name: mailbox::encode_text("系统")?,
        recipient_name: vec![],
        message: mailbox::encode_text("冒险奖励")?,
        display_time: 123,
        expires_at: NOW + 60,
        postage: 0,
        gold: 0,
    })
}

fn inbox(config: &Config) -> Result<App> {
    let mut app = App::fixture_from_config(config)?;
    app.resources.items.append_debug_items(br#"[
        {"template":201,"name":"Ink","max_stack":10,"client_material":810201,"bag_page":"materials"},
        {"template":202,"name":"Coat","max_stack":1,"equipment_slot":2,
         "client_equipment":{"template":810202,"durability":48,"fixed_growth":[1,2,3,4],"initial_growth_exp":100}},
        {"template":203,"name":"Quest","max_stack":99,"client_material":810203,"bag_page":"quest"}
    ]"#)?;
    Ok(app)
}

fn request(op: u16, keys: &[u64]) -> Vec<u8> {
    let mut body = vec![];
    if op == EXTRACT {
        body.push(0);
    }
    body.extend((keys.len() as u32).to_le_bytes());
    for key in keys {
        body.extend(key.to_le_bytes());
    }
    if op == REMOVE {
        body.extend([0, 0]);
    }
    body
}

fn scratch() -> Result<Config> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    Ok(Config {
        database: std::env::temp_dir().join(format!("s9a5-letters-{nonce}.sqlite")),
        ..Config::default()
    })
}

#[test]
fn mailbox_grouped_system_rewards_survive_partial_claim_reopen_and_remove() -> Result<()> {
    let cfg = scratch()?;
    let app = inbox(&cfg)?;
    let d = draft("group")?;
    let gifts = [INK, COAT];
    let before = app.assets(2)?;
    assert!(app.deliver_system_letter(&d, &gifts, NOW)?);
    assert!(!app.deliver_system_letter(&d, &gifts, NOW + 1)?);
    assert!(
        app.deliver_system_letter(
            &MailDraft {
                message: b"changed".to_vec(),
                ..d.clone()
            },
            &gifts,
            NOW
        )
        .is_err()
    );
    assert!(app.deliver_system_letter(&d, &[INK], NOW).is_err());
    let letters = app.db.mailbox(2, NOW)?;
    let l = &letters[0];
    assert_eq!((letters.len(), l.attachments.len()), (1, 2));
    let (first, second) = (l.attachments[0].key, l.attachments[1].key);
    assert_eq!(l.key, first);
    assert_ne!(first, second);
    let (mut s, login_packets) = login(&app, 11, 1);
    assert_eq!(s.selected, Some(2));
    assert!(login_packets.contains(&mailbox::alarm(1)?));
    let open = app.dispatch(&mut s, OPEN, &[0], NOW)?;
    assert_eq!(open.len(), 2);
    assert_eq!(open[0], mailbox::open_ack());
    assert_eq!(open[1].id, mailbox::LIST);
    assert_eq!(open[1].body[..2], [2, 0]);
    let remove = request(REMOVE, &[l.key]);
    assert!(app.dispatch(&mut s, REMOVE, &remove, NOW).is_err());
    assert_eq!(app.assets(2)?, before);
    let claim = request(EXTRACT, &[second]);
    let packets = app.dispatch(&mut s, EXTRACT, &claim, NOW)?;
    assert_eq!(
        packets.iter().map(|p| p.id).collect::<Vec<_>>(),
        [95, 14, 97, 99]
    );
    assert_eq!(packets[0], mailbox::extract_ack(&[(first, second)])?);
    assert_eq!(packets[2].body[0], 1);
    assert_eq!(packets[3], mailbox::alarm(1)?);
    let half = app.assets(2)?;
    assert_eq!(half.revision, before.revision + 1);
    assert_eq!(
        half.items
            .iter()
            .find(|i| i.template == 202)
            .unwrap()
            .growth_exp(),
        100
    );
    drop(app);

    let app = inbox(&cfg)?;
    let (mut s, _) = login(&app, 11, 1);
    let remaining = app.db.mailbox(2, NOW + 1)?;
    assert_eq!(remaining[0].key, l.key);
    assert_eq!(remaining[0].attachments, l.attachments[..1]);
    assert!(app.dispatch(&mut s, EXTRACT, &claim, NOW + 1).is_err());
    assert_eq!(app.assets(2)?, half);
    let packets = app.dispatch(&mut s, EXTRACT, &request(EXTRACT, &[first]), NOW + 1)?;
    assert_eq!(packets[0], mailbox::extract_ack(&[(first, first)])?);
    assert_eq!(packets[3], mailbox::alarm(0)?);
    let detail = &packets[2].body;
    assert_eq!(detail[..6], [0, 0, 0, 0, 1, 0]);
    assert_eq!(detail[6..14], first.to_le_bytes());
    assert_eq!(u16at(detail, detail.len() - 3)?, 2);
    let after = app.assets(2)?;
    assert_eq!(after.revision, before.revision + 2);
    assert_eq!(
        after
            .items
            .iter()
            .find(|i| i.template == 201)
            .unwrap()
            .quantity,
        7
    );
    let removed = app.dispatch(&mut s, REMOVE, &remove, NOW + 2)?;
    assert_eq!(removed[0], mailbox::remove_ack(&[first])?);
    assert_eq!(removed[1].body, [0; 6]);
    assert_eq!(removed[2], mailbox::alarm(0)?);
    drop(app);

    let app = inbox(&cfg)?;
    assert!(!app.deliver_system_letter(&d, &gifts, NOW + 3)?);
    assert!(app.db.mailbox(2, NOW + 3)?.is_empty());
    assert_eq!(app.assets(2)?, after);
    let (_, packets) = login(&app, 11, 1);
    assert!(packets.iter().all(|p| p.id != mailbox::ALARM));
    Ok(())
}

#[test]
fn mailbox_full_bag_rejects_the_batch_then_retries_exact_keys() -> Result<()> {
    let app = inbox(&scratch()?)?;
    let before = app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(
            app.resources.items.get(202)?,
            BAG_EQUIPMENT_PAGE.into(),
            Value::Null,
        )
    })?;
    let (mut s, _) = login(&app, 11, 1);
    assert!(app.deliver_system_letter(&draft("full")?, &[INK, COAT], NOW)?);
    let initial = app.db.mailbox(2, NOW)?;
    let l = &initial[0];
    let keys = l
        .attachments
        .iter()
        .map(|item| item.key)
        .collect::<Vec<_>>();
    let body = request(EXTRACT, &keys);
    let result = app.dispatch(&mut s, EXTRACT, &body, NOW)?;
    assert_eq!(result, [mailbox::extract_full_bag()]);
    assert_eq!(app.assets(2)?, before);
    assert_eq!(app.db.mailbox(2, NOW)?, initial);
    s.scene = crate::session::Scene::Solo;
    let result = app.dispatch(&mut s, EXTRACT, &body, NOW)?;
    assert_eq!(result, [mailbox::extract_full_bag()]);
    assert_eq!(app.assets(2)?, before);
    assert_eq!(app.db.mailbox(2, NOW)?, initial);
    let freed = app.db.edit_assets(2, before.revision, |assets, _| {
        let slot = assets
            .items
            .iter()
            .position(|item| item.template == 202)
            .unwrap();
        assets.take(slot, 1)
    })?;
    let result = app.dispatch(&mut s, EXTRACT, &body, NOW + 1)?;
    assert_eq!(
        result[0],
        mailbox::extract_ack(&[(l.key, keys[0]), (l.key, keys[1])])?
    );
    assert_eq!(result[1].id, 14);
    assert_eq!(u16at(&result[1].body, 1)?, 2);
    assert_eq!(result[3], mailbox::alarm(0)?);
    let saved = app.assets(2)?;
    assert_eq!(saved.revision, freed.revision + 1);
    assert!(app.dispatch(&mut s, EXTRACT, &body, NOW + 1).is_err());
    assert_eq!(app.assets(2)?, saved);
    assert_eq!(s.scene, crate::session::Scene::Solo);
    Ok(())
}

#[test]
fn mailbox_system_attachment_capacity_guards_only_new_delivery() -> Result<()> {
    use game::inventory::{BAG_MATERIAL_SLOTS, Container};

    let mut cfg = scratch()?;
    cfg.mail_policy = Some(crate::MailPolicy {
        server: 7,
        group: 9,
        lifetime_seconds: 60,
        base_fee: 1,
        fee_per_item: 2,
        gold_percent: 0,
        gold_fee_cap: 0,
    });
    let app = inbox(&cfg)?;
    let capacity = BAG_MATERIAL_SLOTS.len() as u32 * 10;
    let too_large = MailGift {
        quantity: capacity + 1,
        ..INK
    };
    let full = app
        .db
        .edit_assets(2, app.db.asset_revision(2)?, |assets, _| {
            assets.grant(
                app.resources.items.get(INK.template)?,
                capacity,
                Value::Null,
            )
        })?;

    // 保存旧记录仍允许查询和同源幂等重试，不因新投递校验而改变历史单据。
    let old = draft("before-capacity-guard")?;
    assert!(app.db.deliver_letter(&old, &[too_large], NOW)?);
    let history = app.db.mailbox(2, NOW)?;
    assert!(!app.deliver_system_letter(&old, &[too_large], NOW + 1)?);
    assert_eq!(app.db.mailbox(2, NOW + 1)?, history);

    let new = draft("capacity-guard")?;
    assert!(
        app.deliver_system_letter(&new, &[too_large], NOW + 1)
            .is_err()
    );
    assert_eq!(app.db.mailbox(2, NOW + 1)?, history);
    assert_eq!(app.assets(2)?, full);
    let valid = MailGift {
        quantity: capacity,
        ..INK
    };
    // 目前背包全满，理论上可以腾出空间，仍允许新信投递。
    assert!(app.deliver_system_letter(&new, &[valid], NOW + 1)?);
    let letters = app.db.mailbox(2, NOW + 1)?;
    assert_eq!(letters.len(), 2);
    let key = letters[0].attachments[0].key;
    drop(app);

    // 关闭寄件开关后重新打开同一数据库，历史邮件和合法新附件均保留。
    cfg.mail_policy = None;
    let app = inbox(&cfg)?;
    assert_eq!(app.db.mailbox(2, NOW + 2)?, letters);
    assert!(!app.deliver_system_letter(&new, &[valid], NOW + 2)?);
    let (mut session, _) = login(&app, 11, 1);
    let open = app.dispatch(&mut session, OPEN, &[0], NOW + 2)?;
    assert_eq!(open[1].body[0], 2);
    let extract = request(EXTRACT, &[key]);
    assert_eq!(
        app.dispatch(&mut session, EXTRACT, &extract, NOW + 2)?,
        [mailbox::extract_full_bag()]
    );
    assert_eq!(app.assets(2)?, full);
    assert_eq!(app.db.mailbox(2, NOW + 2)?, letters);
    let empty = app.db.edit_assets(2, full.revision, |assets, _| {
        assets.items.retain(|item| {
            item.position.container != Container::Bag
                || !BAG_MATERIAL_SLOTS.contains(&item.position.slot)
        });
        Ok(())
    })?;
    let claimed = app.dispatch(&mut session, EXTRACT, &extract, NOW + 3)?;
    assert_eq!(claimed[0], mailbox::extract_ack(&[(letters[0].key, key)])?);
    let saved = app.assets(2)?;
    assert_eq!(saved.revision, empty.revision + 1);
    assert_eq!(
        saved
            .items
            .iter()
            .filter(|item| item.template == INK.template)
            .map(|item| item.quantity)
            .sum::<u32>(),
        capacity
    );
    assert_eq!(app.db.mailbox(2, NOW + 3)?[1], history[0]);
    drop(app);
    std::fs::remove_file(cfg.database)?;
    Ok(())
}

#[test]
fn mailbox_system_attachment_capacity_counts_enabled_shared_slot() -> Result<()> {
    use game::inventory::{BAG_CONSUMABLE_SLOTS, BAG_MATERIAL_SLOTS, Container};

    for shared in [false, true] {
        let mut cfg = scratch()?;
        cfg.shared_materials = shared;
        let mut app = inbox(&cfg)?;
        app.resources.items.append_debug_items(br#"[
            {"template":3033,"name":"Crystal","max_stack":10,"client_material":3033,"bag_page":"materials"},
            {"template":204,"name":"Potion","max_stack":10,"client_material":810204,"bag_page":"consumables"}
        ]"#)?;
        let capacity = (BAG_MATERIAL_SLOTS.len() as u32 + u32::from(shared)) * 10;
        let letter = draft("shared-capacity-guard")?;
        let gift = MailGift {
            template: 3033,
            quantity: capacity,
        };
        let too_large = MailGift {
            quantity: capacity + 1,
            ..gift
        };
        assert!(
            app.deliver_system_letter(&letter, &[too_large], NOW)
                .is_err()
        );
        assert!(app.db.mailbox(2, NOW)?.is_empty());
        assert!(app.deliver_system_letter(&letter, &[gift], NOW)?);
        let (mut session, _) = login(&app, 11, 1);
        let incoming = app.db.mailbox(2, NOW)?;
        let key = incoming[0].attachments[0].key;
        let claimed = app.dispatch(&mut session, EXTRACT, &request(EXTRACT, &[key]), NOW + 1)?;
        assert_eq!(claimed[0], mailbox::extract_ack(&[(incoming[0].key, key)])?);
        let saved = app.assets(2)?;
        let total = |container| {
            saved
                .items
                .iter()
                .filter(|item| {
                    item.template == gift.template && item.position.container == container
                })
                .map(|item| item.quantity)
                .sum::<u32>()
        };
        assert_eq!(total(Container::Bag), BAG_MATERIAL_SLOTS.len() as u32 * 10);
        assert_eq!(total(Container::SharedMaterial), u32::from(shared) * 10);

        let consumable = MailGift {
            template: 204,
            quantity: BAG_CONSUMABLE_SLOTS.len() as u32 * 10,
        };
        let too_large = MailGift {
            quantity: consumable.quantity + 1,
            ..consumable
        };
        let letter = draft("consumable-capacity-guard")?;
        assert!(
            app.deliver_system_letter(&letter, &[too_large], NOW + 1)
                .is_err()
        );
        assert!(app.deliver_system_letter(&letter, &[consumable], NOW + 1)?);
        let incoming = app.db.mailbox(2, NOW + 1)?;
        let key = incoming[0].attachments[0].key;
        let claimed = app.dispatch(&mut session, EXTRACT, &request(EXTRACT, &[key]), NOW + 2)?;
        assert_eq!(claimed[0], mailbox::extract_ack(&[(incoming[0].key, key)])?);
        assert_eq!(
            app.assets(2)?
                .items
                .iter()
                .filter(|item| item.template == consumable.template
                    && item.position.container == Container::Bag)
                .map(|item| item.quantity)
                .sum::<u32>(),
            consumable.quantity
        );
        drop(app);
        std::fs::remove_file(cfg.database)?;
    }
    Ok(())
}

#[test]
fn mailbox_shared_material_claim_projects_both_real_slots_and_never_reissues() -> Result<()> {
    use game::{
        Repository,
        inventory::{BAG_MATERIAL_SLOTS, Container},
    };

    let mut cfg = scratch()?;
    let item_file = cfg.database.with_extension("json");
    std::fs::write(&item_file, br#"[
        {"template":3033,"name":"Crystal","max_stack":10,"client_material":3033,"bag_page":"materials"},
        {"template":201,"name":"Ink","max_stack":10,"client_material":810201,"bag_page":"materials"}
    ]"#)?;
    cfg.items = Some(item_file.clone());
    cfg.shared_materials = true;
    let app = App::fixture_from_config(&cfg)?;
    let before = app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(app.resources.items.get(3033)?, 9, Value::Null)?;
        assets.grant(
            app.resources.items.get(201)?,
            BAG_MATERIAL_SLOTS.len() as u32 * 10,
            Value::Null,
        )
    })?;
    let other_before = app.assets(3)?;
    let freed_item = before
        .items
        .iter()
        .find(|item| item.template == 201)
        .unwrap();
    let freed_position = freed_item.position;
    let freed_slot = wire::inventory::client_bag_slot(freed_item).unwrap();
    let gift = MailGift {
        template: 3033,
        quantity: 3,
    };
    let letter = draft("shared-material-reward")?;
    assert!(app.deliver_system_letter(&letter, &[gift], NOW)?);
    let pending = app.db.mailbox(2, NOW)?;
    assert_eq!(pending.len(), 1);
    assert_eq!(pending[0].attachments.len(), 1);
    let key = pending[0].claims().next().unwrap().0.key;
    let body = request(EXTRACT, &[key]);
    let (mut s, _) = login(&app, 11, 1);
    assert!(
        app.dispatch(&mut s, OPEN, &[0], NOW)?
            .contains(&mailbox::open_ack())
    );

    // 共享槽还能增加1件，但个人材料背包没有余格。整个附件必须留在原信中。
    let result = app.dispatch(&mut s, EXTRACT, &body, NOW)?;
    assert_eq!(result, [mailbox::extract_full_bag()]);
    assert_eq!(app.assets(2)?, before);
    assert_eq!(app.assets(3)?, other_before);
    assert_eq!(app.db.mailbox(2, NOW)?, pending);
    let freed = app.db.edit_assets(2, before.revision, |assets, _| {
        let index = assets
            .items
            .iter()
            .position(|item| item.position == freed_position)
            .unwrap();
        assets.take(index, 10)
    })?;

    let claimed = app.dispatch(&mut s, EXTRACT, &body, NOW + 1)?;
    assert_eq!(claimed[0], mailbox::extract_ack(&[(pending[0].key, key)])?);
    let update = claimed.iter().find(|p| p.kind == 0 && p.id == 14).unwrap();
    assert_eq!(update.body[0], 0);
    assert_eq!(u16at(&update.body, 1)?, 2);
    let crystal_rows = |body: &[u8], start: usize| -> Result<Vec<(u16, u32, u32)>> {
        let (rows, tail) = body[start..].as_chunks::<203>();
        assert!(tail.is_empty());
        let mut crystals = Vec::new();
        for row in rows {
            let template = u32at(row, 2)?;
            if template == 3033 {
                crystals.push((u16at(row, 0)?, template, u32at(row, 6)?));
            }
        }
        crystals.sort_unstable();
        Ok(crystals)
    };
    let expected = [(freed_slot, 3033, 2), (363, 3033, 10)];
    assert_eq!(crystal_rows(&update.body, 3)?, expected);
    let saved = app.assets(2)?;
    assert_eq!(saved.revision, freed.revision + 1);
    let amount = |assets: &game::inventory::Assets, container| {
        assets
            .items
            .iter()
            .filter(|item| item.template == 3033 && item.position.container == container)
            .map(|item| item.quantity)
            .sum::<u32>()
    };
    assert_eq!(amount(&saved, Container::SharedMaterial), 10);
    assert_eq!(amount(&saved, Container::Bag), 2);
    assert_eq!(
        saved
            .items
            .iter()
            .find(|item| item.position == freed_position)
            .unwrap()
            .template,
        3033
    );
    let full = app.main_bag_packet(&app.db.get(2)?, &saved)?;
    assert_eq!(crystal_rows(&full.body, 5)?, expected);
    let other = app.assets(3)?;
    assert_eq!(amount(&other, Container::SharedMaterial), 10);
    assert_eq!(amount(&other, Container::Bag), 0);
    assert_eq!(
        other
            .items
            .iter()
            .filter(|item| item.position.container != Container::SharedMaterial)
            .collect::<Vec<_>>(),
        other_before
            .items
            .iter()
            .filter(|item| item.position.container != Container::SharedMaterial)
            .collect::<Vec<_>>()
    );

    assert!(app.dispatch(&mut s, EXTRACT, &body, NOW + 1).is_err());
    assert_eq!(app.assets(2)?, saved);
    app.dispatch(&mut s, 7, &[], NOW + 2)?;
    app.dispatch(&mut s, 4, &2u16.to_le_bytes(), NOW + 2)?;
    let entered = app.dispatch(&mut s, 666, &[], NOW + 2)?;
    let main = entered
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 0)
        .unwrap();
    assert_eq!(crystal_rows(&main.body, 5)?, [(363, 3033, 10)]);
    assert!(app.dispatch(&mut s, EXTRACT, &body, NOW + 2).is_err());
    assert_eq!(app.assets(3)?, other);
    app.dispatch(&mut s, 7, &[], NOW + 3)?;
    app.dispatch(&mut s, 4, &1u16.to_le_bytes(), NOW + 3)?;
    let entered = app.dispatch(&mut s, 666, &[], NOW + 3)?;
    let main = entered
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 0)
        .unwrap();
    assert_eq!(crystal_rows(&main.body, 5)?, expected);
    assert!(app.dispatch(&mut s, EXTRACT, &body, NOW + 3).is_err());
    drop(app);

    let app = App::fixture_from_config(&cfg)?;
    assert!(!app.deliver_system_letter(&letter, &[gift], NOW + 4)?);
    assert!(app.db.mailbox(2, NOW + 4)?[0].attachments.is_empty());
    assert_eq!(app.assets(2)?, saved);
    assert_eq!(app.assets(3)?, other);
    drop(app);
    std::fs::remove_file(&cfg.database)?;
    std::fs::remove_file(&item_file)?;
    Ok(())
}

#[test]
fn mailbox_legacy_and_invalid_sources_expiry_and_other_roles_are_isolated() -> Result<()> {
    let cfg = scratch()?;
    let app = inbox(&cfg)?;
    let mut d = draft("new")?;
    let legacy = MailAttachment {
        template: 201,
        quantity: 2,
        expires_at: d.expires_at,
    };
    assert!(app.deliver_system_mail(2, "legacy", legacy, NOW)?);
    assert!(
        app.deliver_system_letter(&draft("legacy")?, &[INK], NOW)
            .is_err()
    );
    for gift in [
        MailGift {
            template: 203,
            quantity: 1,
        },
        MailGift {
            template: 202,
            quantity: 2,
        },
        MailGift {
            template: 201,
            quantity: 0,
        },
    ] {
        assert!(app.deliver_system_letter(&d, &[INK, gift], NOW).is_err());
    }
    d.sender_name = vec![0x81];
    assert!(app.deliver_system_letter(&d, &[INK], NOW).is_err());
    d = draft("new")?;
    assert!(app.db.mailbox(2, NOW)?.is_empty());
    assert!(app.deliver_system_letter(&d, &[INK], NOW)?);
    assert!(app.deliver_system_mail(2, "new", legacy, NOW).is_err());
    assert!(app.claim_system_mail(2, "new", NOW).is_err());
    assert_eq!(
        app.pending_system_mail(2, NOW)?,
        [("legacy".into(), legacy)]
    );
    let before = app.assets(2)?;
    let other = app.assets(3)?;
    let letters = app.db.mailbox(2, NOW)?;
    let key = letters[0].attachments[0].key;
    let (mut right, _) = login(&app, 11, 1);
    let (mut foreign, _) = login(&app, 11, 2);
    let body = request(EXTRACT, &[key]);
    assert!(app.dispatch(&mut foreign, EXTRACT, &body, NOW).is_err());
    assert_eq!(app.dispatch(&mut foreign, OPEN, &[0], NOW)?[1].body, [0; 6]);
    for keys in [&[key, key], &[key, key + 100], &[0, key]] {
        assert!(
            app.dispatch(&mut right, EXTRACT, &request(EXTRACT, keys), NOW)
                .is_err()
        );
    }
    assert!(app.dispatch(&mut right, OPEN, &[0, 0], NOW).is_err());
    assert_eq!(app.assets(2)?, before);
    assert_eq!(app.assets(3)?, other);
    assert_eq!(app.db.mailbox(2, NOW)?, letters);
    assert!(
        app.dispatch(&mut right, EXTRACT, &body, d.expires_at)
            .is_err()
    );
    drop(app);
    let app = inbox(&cfg)?;
    assert!(app.db.mailbox(2, NOW)?.is_empty());
    assert!(!app.deliver_system_letter(&d, &[INK], NOW)?);
    assert_eq!(app.assets(2)?, before);
    Ok(())
}

#[test]
fn mailbox_compat_page_permission_read_save_and_delete_leave_claim_rights_intact() -> Result<()> {
    let mut app = inbox(&scratch()?)?;
    app.mail_policy = Some(crate::MailPolicy {
        server: 7,
        group: 1,
        lifetime_seconds: 60,
        base_fee: 1,
        fee_per_item: 1,
        gold_percent: 0,
        gold_fee_cap: 0,
    });
    for i in 1..=22 {
        assert!(app.deliver_system_letter(&draft(&format!("on-page-{i}"))?, &[INK], NOW)?);
    }
    let (mut s, login) = login(&app, 11, 1);
    assert!(login.contains(&mailbox::alarm(22)?));
    let letters = app.db.mailbox(2, NOW)?;
    let all = letters.iter().rev().map(|l| l.key).collect::<Vec<_>>();
    let open = app.dispatch(&mut s, OPEN, &[0], NOW)?;
    assert_eq!(open[0], mailbox::compat_open_ack(2));
    assert_eq!(open[1].body[0], 20);
    let offset = 2 + 20 * (256 + letters[0].sender_name.len());
    assert_eq!(u16at(&open[1].body, offset)?, 2);
    assert_eq!(u16at(&open[1].body, offset + 2)?, 20);
    let change = |keys: &[u64], state: u16| {
        let mut b = request(REMOVE, keys);
        let n = b.len();
        b[n - 2..].copy_from_slice(&state.to_le_bytes());
        b
    };
    let before = app.assets(2)?;
    assert!(
        app.dispatch(&mut s, EXTRACT, &request(EXTRACT, &all[20..]), NOW)
            .is_err()
    );
    assert!(
        app.dispatch(&mut s, REMOVE, &change(&[all[1], all[21]], 3), NOW)
            .is_err()
    );
    assert!(
        app.dispatch(&mut s, REMOVE, &change(&all[..11], 3), NOW)
            .is_err()
    );
    assert_eq!(app.db.mailbox(2, NOW)?, letters);
    let read = app.dispatch(&mut s, REMOVE, &change(&all[..1], 2), NOW)?;
    assert_eq!(read[2], mailbox::alarm(21)?);
    assert!(
        app.dispatch(&mut s, REMOVE, &change(&all[..1], 0), NOW)
            .is_err()
    );
    let saved = app.dispatch(&mut s, REMOVE, &change(&all[..10], 3), NOW)?;
    assert_eq!(
        saved[0],
        mailbox::compat_change_ack(&all[..10], mailbox::LetterChange::Save)?
    );
    assert_eq!(saved[1].body[0], 22);
    assert_eq!(saved[2], mailbox::alarm(12)?);
    assert_eq!(app.db.mailbox_count(2, NOW, true)?, 12);
    assert_eq!(app.assets(2)?, before);
    assert!(
        app.dispatch(&mut s, REMOVE, &change(&all[10..11], 3), NOW)
            .is_err()
    );
    let claim = app.dispatch(&mut s, EXTRACT, &request(EXTRACT, &[all[21], all[0]]), NOW)?;
    assert_eq!(
        claim[0],
        mailbox::extract_ack(&[(all[21], all[21]), (all[0], all[0])])?
    );
    assert_eq!(claim.last(), Some(&mailbox::alarm(11)?));
    assert_eq!(app.assets(2)?.revision, before.revision + 1);
    let erased = app.dispatch(&mut s, REMOVE, &change(&[all[0]], 0), NOW)?;
    assert_eq!(erased[0], mailbox::remove_ack(&[all[0]])?);
    let after = app.db.mailbox(2, NOW)?;
    assert_eq!(after.len(), 21);
    assert_eq!(after.iter().filter(|l| l.saved).count(), 9);
    Ok(())
}

#[test]
#[ignore = "需要本版原生资源配置，按同版系统消耗品附件核对预览和入包行"]
fn mailbox_native_consumable_preview_and_absolute_inventory_row() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").expect("原生资源配置");
    let mut cfg = Config::load(Path::new(&path))?;
    cfg.database = scratch()?.database;
    let app = App::fixture_from_config(&cfg)?;
    let gift = MailGift {
        template: 10151463,
        quantity: 50,
    };
    let d = draft("native")?;
    assert!(app.deliver_system_letter(&d, &[gift], NOW)?);
    let (mut s, packets) = login(&app, 11, 1);
    assert!(packets.contains(&mailbox::alarm(1)?));
    let opened = app.dispatch(&mut s, OPEN, &[0], NOW)?;
    let body = &opened[1].body;
    assert_eq!(body[..2], [1, 0]);
    let key = u64::from_le_bytes(body[2..10].try_into()?);
    let core = 2 + 16 + d.sender_name.len() + 24;
    assert_eq!(u16at(body, core)?, 0);
    assert_eq!(u32at(body, core + 2)?, gift.template);
    assert_eq!(u32at(body, core + 6)?, gift.quantity);
    let answer = app.dispatch(&mut s, EXTRACT, &request(EXTRACT, &[key]), NOW)?;
    assert_eq!(answer[0], mailbox::extract_ack(&[(key, key)])?);
    assert_eq!(answer[1].id, 14);
    assert_eq!(u16at(&answer[1].body, 1)?, 1);
    assert_ne!(u16at(&answer[1].body, 3)?, 0);
    assert_eq!(&answer[1].body[5..206], &body[core + 2..core + 203]);
    assert_eq!(answer[3], mailbox::alarm(0)?);
    let saved = app.assets(2)?;
    assert_eq!(
        saved
            .items
            .iter()
            .find(|item| item.template == gift.template)
            .unwrap()
            .quantity,
        50
    );
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原生资源"]
fn mailbox_native_single_gifts_preview_batch_capacity_retry_and_deduplication() -> Result<()> {
    use anyhow::Context;
    use game::inventory::{BAG_CONSUMABLE_SLOTS, Container};
    use std::collections::{BTreeMap, BTreeSet};

    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into(),
        }),
        ..Default::default()
    })?;
    let catalog = &app.resources.items;
    let gifts = [10326646, 10325827, 10325826].map(|template| MailGift { template, quantity: 1 });
    for gift in gifts {
        let definition = catalog.get(gift.template)?;
        assert_eq!(definition.max_stack, 1);
        assert!(matches!(definition.bag_page, Some(resources::items::BagPage::Consumables)));
        assert!(definition.system_mail_stack(1));
        assert!(!definition.system_mail_stack(2));
        assert!(!definition.transferable_stack());
        assert!(!definition.mailable_equipment());
        assert!(!definition.is_shortcut_consumable());
        assert!(definition.use_recipe.is_none());
    }
    let filler = catalog.get(gifts[0].template)?;
    let almost_full = app.db.edit_assets(2, app.db.asset_revision(2)?, |assets, _| {
        let used = assets.items.iter().filter(|item| {
            item.position.container == Container::Bag
                && BAG_CONSUMABLE_SLOTS.contains(&item.position.slot)
        }).count();
        assets.grant(filler, u32::try_from(BAG_CONSUMABLE_SLOTS.len() - used - 1)?, Value::Null)
    })?;
    let d = draft("native-single-gifts")?;
    let invalid = MailGift { quantity: 2, ..gifts[0] };
    assert!(app.deliver_system_letter(&d, &[invalid], NOW).is_err());
    assert!(app.db.mailbox(2, NOW)?.is_empty());
    assert!(app.deliver_system_letter(&d, &gifts, NOW)?);
    assert!(!app.deliver_system_letter(&d, &gifts, NOW + 1)?);

    let (mut session, login_packets) = login(&app, 11, 1);
    assert!(login_packets.contains(&mailbox::alarm(1)?));
    let opened = app.dispatch(&mut session, OPEN, &[0], NOW)?;
    let list = &opened[1].body;
    assert_eq!(opened[1].id, mailbox::LIST);
    assert_eq!(list[..2], [3, 0]);
    let initial = app.db.mailbox(2, NOW)?;
    let letter = &initial[0];
    assert_eq!(initial.len(), 1);
    assert_eq!(letter.attachments.len(), 3);
    let keys: Vec<_> = letter.attachments.iter().map(|attachment| attachment.key).collect();
    let mut previews = BTreeMap::new();
    for i in 0..3 {
        let start = 2 + i * (256 + d.sender_name.len());
        let core_start = start + 16 + d.sender_name.len() + 24;
        let core = &list[core_start..core_start + 203];
        let key = u64::from_le_bytes(list[start..start + 8].try_into()?);
        assert!(keys.contains(&key));
        assert_eq!(u16at(core, 0)?, 0);
        let template = u32at(core, 2)?;
        assert!(gifts.iter().any(|gift| gift.template == template));
        assert_eq!(u32at(core, 6)?, 1);
        assert!(core[10..].iter().all(|&byte| byte == 0));
        assert!(previews.insert(template, core[2..].to_vec()).is_none());
    }
    let body = request(EXTRACT, &keys);
    assert_eq!(app.dispatch(&mut session, EXTRACT, &body, NOW)?, [mailbox::extract_full_bag()]);
    assert_eq!(app.assets(2)?, almost_full);
    assert_eq!(app.db.mailbox(2, NOW)?, initial);

    let freed = app.db.edit_assets(2, almost_full.revision, |assets, _| {
        for _ in 0..2 {
            let index = assets.items.iter().position(|item| item.template == filler.template).unwrap();
            assets.take(index, 1)?;
        }
        Ok(())
    })?;
    let result = app.dispatch(&mut session, EXTRACT, &body, NOW + 1)?;
    let pairs: Vec<_> = keys.iter().map(|&key| (letter.key, key)).collect();
    assert_eq!(result[0], mailbox::extract_ack(&pairs)?);
    assert_eq!(result[1].id, 14);
    assert_eq!(u16at(&result[1].body, 1)?, 3);
    assert_eq!(result[1].body.len(), 3 + 3 * 203);
    let mut slots = BTreeSet::new();
    for row in result[1].body[3..].chunks_exact(203) {
        let slot = u16at(row, 0)?;
        assert!((65..=120).contains(&slot));
        assert!(slots.insert(slot));
        let preview = previews.remove(&u32at(row, 2)?).unwrap();
        assert_eq!(preview.as_slice(), &row[2..]);
    }
    assert!(previews.is_empty());
    assert_eq!(result[3], mailbox::alarm(0)?);

    let after = app.assets(2)?;
    assert_eq!(after.revision, freed.revision + 1);
    assert_eq!(after.gold, freed.gold);
    let added: Vec<_> = after.items.iter().filter(|item| {
        !freed.items.iter().any(|old| old.identity() == item.identity())
    }).collect();
    assert_eq!(added.len(), 3);
    for gift in gifts {
        let item = added.iter().find(|item| item.template == gift.template).unwrap();
        assert_eq!(item.quantity, 1);
        assert!(item.metadata.is_null());
        assert_eq!(item.position.container, Container::Bag);
        assert!(BAG_CONSUMABLE_SLOTS.contains(&item.position.slot));
        assert!(after.offer_mail(catalog, item.position.slot, 1, NOW + 1).is_err());
        assert!(after.offer_stack(catalog, item.position.slot, 1, NOW + 1).is_err());
    }
    let claimed = app.db.mailbox(2, NOW + 1)?;
    assert!(claimed[0].attachments.is_empty());
    assert!(app.dispatch(&mut session, EXTRACT, &body, NOW + 2).is_err());
    assert!(!app.deliver_system_letter(&d, &gifts, NOW + 2)?);
    assert_eq!(app.assets(2)?, after);
    assert_eq!(app.db.mailbox(2, NOW + 2)?, claimed);

    // 旧的独立系统附件入口也只能发放单件，背包满时沿用同一来源重试。
    let legacy = MailAttachment { template: gifts[0].template, quantity: 1, expires_at: NOW + 60 };
    let legacy_source = "native-single-legacy";
    assert!(app.deliver_system_mail(2, legacy_source, MailAttachment { quantity: 2, ..legacy }, NOW + 3).is_err());
    assert!(app.deliver_system_mail(2, legacy_source, legacy, NOW + 3)?);
    assert!(!app.deliver_system_mail(2, legacy_source, legacy, NOW + 4)?);
    assert!(app.claim_system_mail(2, legacy_source, NOW + 4).is_err());
    assert_eq!(app.assets(2)?, after);
    assert_eq!(app.pending_system_mail(2, NOW + 4)?, vec![(legacy_source.to_owned(), legacy)]);
    let vacant = app.db.edit_assets(2, after.revision, |assets, _| {
        let index = assets.items.iter().position(|item| item.template == legacy.template).unwrap();
        assets.take(index, 1)
    })?;
    let received = app.claim_system_mail(2, legacy_source, NOW + 5)?;
    let item = received.items.iter().find(|item| !vacant.items.iter().any(|old| old.identity() == item.identity())).unwrap();
    assert_eq!((item.template, item.quantity), (legacy.template, 1));
    assert!(item.metadata.is_null() && BAG_CONSUMABLE_SLOTS.contains(&item.position.slot));
    assert!(app.pending_system_mail(2, NOW + 5)?.is_empty());
    assert!(app.claim_system_mail(2, legacy_source, NOW + 6).is_err());
    assert!(!app.deliver_system_mail(2, legacy_source, legacy, NOW + 6)?);
    assert_eq!(app.assets(2)?, received);
    Ok(())
}

#[test]
fn mailbox_saved_single_gift_without_current_permission_keeps_other_letters_usable() -> Result<()> {
    use store::mailbox::Contents;
    let mut app = inbox(&Config { database: ":memory:".into(), ..Default::default() })?;
    // 合成曾经已合法登记、当前仍有相同展示定义但失去新投递/领取许可的物品。
    app.resources.items.append_debug_items(br#"[{"template":10326646,"name":"Gift","max_stack":1,
        "client_material":10326646,"bag_page":"consumables"}]"#)?;
    let gift = MailGift { template: 10326646, quantity: 1 };
    let definition = app.resources.items.get(gift.template)?;
    assert!(definition.system_mail_single_gift_shape(1) && !definition.system_mail_stack(1));
    let old = draft("historic-single-gift")?;
    assert!(app.deliver_system_letter(&old, &[gift], NOW).is_err());
    assert!(app.db.mailbox(2, NOW)?.is_empty());
    assert!(app.db.deliver_letter(&old, &[gift], NOW)?);
    assert!(!app.deliver_system_letter(&old, &[gift], NOW)?);
    let ordinary = draft("ordinary-after-restriction")?;
    assert!(app.deliver_system_letter(&ordinary, &[INK], NOW)?);
    let (mut session, _) = login(&app, 11, 1);
    let opened = app.dispatch(&mut session, OPEN, &[0], NOW)?;
    let list = &opened[1].body;
    assert_eq!(opened[1].id, mailbox::LIST);
    assert_eq!(list[..2], [2, 0]);
    let initial = app.db.mailbox(2, NOW)?;
    let key_for = |gift: MailGift| initial.iter().flat_map(|letter| &letter.attachments)
        .find(|part| matches!(&part.contents, Contents::Grant(saved) if *saved == gift)).unwrap().key;
    let old_key = key_for(gift);
    let ordinary_key = key_for(INK);
    let row = (0..2).map(|index| 2 + index * (256 + old.sender_name.len()))
        .find(|&start| u64::from_le_bytes(list[start..start + 8].try_into().unwrap()) == old_key).unwrap();
    let start = row + 16 + old.sender_name.len() + 24;
    let core = &list[start..start + 203];
    assert_eq!((u32at(core, 2)?, u32at(core, 6)?), (gift.template, 1));
    assert!(core[10..].iter().all(|&byte| byte == 0));

    let before = app.assets(2)?;
    for keys in [vec![old_key], vec![ordinary_key, old_key]] {
        assert!(app.dispatch(&mut session, EXTRACT, &request(EXTRACT, &keys), NOW).is_err());
        assert_eq!(app.assets(2)?, before);
        assert_eq!(app.db.mailbox(2, NOW)?, initial);
    }
    let result = app.dispatch(&mut session, EXTRACT, &request(EXTRACT, &[ordinary_key]), NOW)?;
    let refreshed = result.iter().find(|p| p.id == mailbox::LIST).unwrap();
    assert_eq!(refreshed.body[..2], [1, 0]);
    assert_eq!(u64::from_le_bytes(refreshed.body[2..10].try_into()?), old_key);
    let after = app.assets(2)?;
    assert_eq!(after.items.iter().filter(|item| item.template == INK.template).map(|item| item.quantity).sum::<u32>(), INK.quantity);
    assert!(!after.items.iter().any(|item| item.template == gift.template));
    let saved = app.db.mailbox(2, NOW)?;
    assert_eq!(saved.iter().flat_map(|letter| &letter.attachments).map(|part| part.key).collect::<Vec<_>>(), vec![old_key]);
    assert!(app.dispatch(&mut session, EXTRACT, &request(EXTRACT, &[old_key]), NOW + 1).is_err());
    assert_eq!(app.assets(2)?, after);
    assert_eq!(app.db.mailbox(2, NOW + 1)?, saved);
    Ok(())
}

#[test]
fn mailbox_known_single_gifts_cannot_fall_back_to_generic_stack_or_equipment() -> Result<()> {
    let mut app = inbox(&Config { database: ":memory:".into(), ..Default::default() })?;
    app.resources.items.append_debug_items(br#"[
        {"template":10325827,"name":"Changed stack","max_stack":10,"client_material":10325827,"bag_page":"consumables"},
        {"template":10325826,"name":"Changed equipment","max_stack":1,"equipment_slot":2,
         "client_equipment":{"template":10325826,"durability":20}}
    ]"#)?;
    let gifts = [10325827, 10325826].map(|template| MailGift { template, quantity: 1 });
    let draft = draft("historical-single-changed-shape")?;
    let before = app.assets(2)?;
    for gift in gifts {
        assert!(app.deliver_system_letter(&draft, &[gift], NOW).is_err());
        assert!(app.deliver_system_mail(2, "legacy-changed-shape", MailAttachment {
            template: gift.template, quantity: 1, expires_at: NOW + 60,
        }, NOW).is_err());
    }
    assert!(app.db.mailbox(2, NOW)?.is_empty());
    assert!(app.db.deliver_letter(&draft, &gifts, NOW)?);
    let (mut session, _) = login(&app, 11, 1);
    let saved = app.db.mailbox(2, NOW)?;
    let keys: Vec<_> = saved[0].attachments.iter().map(|part| part.key).collect();
    assert!(app.dispatch(&mut session, OPEN, &[0], NOW).is_err());
    assert!(app.dispatch(&mut session, EXTRACT, &request(EXTRACT, &keys), NOW).is_err());
    assert_eq!(app.assets(2)?, before);
    assert_eq!(app.db.mailbox(2, NOW)?, saved);
    Ok(())
}
