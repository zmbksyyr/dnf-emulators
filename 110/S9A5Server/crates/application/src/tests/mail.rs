mod inbox;
mod notify;
mod send;

use crate::{App, Config, MailAttachment, tests::login};
use anyhow::Result;
use game::inventory::{AssetRepository, BAG_MATERIAL_SLOTS, Container};
use serde_json::Value;
use std::{
    fs,
    time::{SystemTime, UNIX_EPOCH},
};

#[test]
fn mail_attachment_retries_after_capacity_failure_and_reopens_once() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let base = std::env::temp_dir().join(format!("s9a5-mail-{nonce}"));
    let items = base.with_extension("json");
    let config = Config {
        database: base.with_extension("sqlite"),
        items: Some(items.clone()),
        shared_materials: true,
        ..Config::default()
    };
    fs::write(&items, br#"[
        {"template":3033,"name":"Crystal","max_stack":10,"client_material":3033,"bag_page":"materials"},
        {"template":202,"name":"Ink","max_stack":5,"client_material":810202,"bag_page":"materials"},
        {"template":203,"name":"Quest","max_stack":10,"client_material":810203,"bag_page":"quest"}
    ]"#)?;
    let parcel = MailAttachment {
        template: 3033,
        quantity: 3,
        expires_at: 100,
    };
    let app = App::fixture_from_config(&config)?;
    let before = app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(app.resources.items.get(3033)?, 9, Value::Null)?;
        assets.grant(
            app.resources.items.get(202)?,
            BAG_MATERIAL_SLOTS.len() as u32 * 5,
            Value::Null,
        )
    })?;
    for template in [203, 999999] {
        assert!(
            app.deliver_system_mail(2, "reward", MailAttachment { template, ..parcel }, 1)
                .is_err()
        );
    }
    assert!(app.pending_system_mail(2, 1)?.is_empty());
    assert!(app.deliver_system_mail(2, "reward", parcel, 1)?);
    assert!(!app.deliver_system_mail(2, "reward", parcel, 2)?);
    assert!(app.pending_system_mail(3, 2)?.is_empty());
    assert!(app.claim_system_mail(3, "reward", 2).is_err());
    assert!(app.claim_system_mail(2, "reward", 2).is_err());
    assert_eq!(app.assets(2)?, before);
    assert_eq!(
        app.pending_system_mail(2, 2)?,
        [("reward".to_owned(), parcel)]
    );
    let free = app.db.edit_assets(2, before.revision, |assets, _| {
        let index = assets
            .items
            .iter()
            .position(|item| item.template == 202)
            .unwrap();
        assets.take(index, 5)
    })?;
    drop(app);
    let app = App::fixture_from_config(&config)?;
    let saved = app.claim_system_mail(2, "reward", 3)?;
    assert_eq!(saved.revision, free.revision + 1);
    let amount = |items: &game::inventory::Assets, container| {
        items
            .items
            .iter()
            .filter(|item| item.template == 3033 && item.position.container == container)
            .map(|item| item.quantity)
            .sum::<u32>()
    };
    assert_eq!(amount(&saved, Container::SharedMaterial), 10);
    assert_eq!(amount(&saved, Container::Bag), 2);
    assert_eq!(amount(&app.assets(3)?, Container::SharedMaterial), 10);
    assert_eq!(amount(&app.assets(3)?, Container::Bag), 0);
    drop(app);
    let app = App::fixture_from_config(&config)?;
    assert!(app.pending_system_mail(2, 4)?.is_empty());
    assert!(!app.deliver_system_mail(2, "reward", parcel, 4)?);
    assert!(app.claim_system_mail(2, "reward", 4).is_err());
    assert_eq!(app.assets(2)?, saved);
    let (_, packets) = login(&app, 11, 1);
    let main = packets
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 0)
        .unwrap();
    let mut quantities = main.body[5..]
        .chunks_exact(203)
        .filter(|row| wire::u32at(row, 2).unwrap() == 3033)
        .map(|row| wire::u32at(row, 6).unwrap())
        .collect::<Vec<_>>();
    quantities.sort_unstable();
    assert_eq!(quantities, [2, 10]);
    drop(app);
    fs::remove_file(config.database)?;
    fs::remove_file(items)?;
    Ok(())
}

#[test]
fn mail_accepts_multiple_stacks_and_revalidates_the_catalog_at_claim() -> Result<()> {
    let mut app = super::app();
    let catalog = br#"[{"template":201,"name":"Tea","max_stack":3,"client_material":810201,"bag_page":"consumables"}]"#;
    app.resources.items = resources::items::ItemCatalog::parse(catalog)?;
    let parcel = MailAttachment {
        template: 201,
        quantity: 7,
        expires_at: 10,
    };
    let before = app.assets(2)?;
    app.deliver_system_mail(2, "stacks", parcel, 1)?;
    app.resources.items = resources::items::ItemCatalog::parse(b"[]")?;
    assert!(app.claim_system_mail(2, "stacks", 2).is_err());
    assert_eq!(app.assets(2)?, before);
    assert_eq!(app.pending_system_mail(2, 2)?.len(), 1);
    app.resources.items = resources::items::ItemCatalog::parse(catalog)?;
    let saved = app.claim_system_mail(2, "stacks", 3)?;
    let mut quantities = saved
        .items
        .iter()
        .filter(|item| item.template == 201)
        .map(|item| item.quantity)
        .collect::<Vec<_>>();
    quantities.sort_unstable();
    assert_eq!(quantities, [1, 3, 3]);
    assert!(app.deliver_system_mail(2, "expired", parcel, 9)?);
    assert!(app.pending_system_mail(2, 10)?.is_empty());
    assert!(app.pending_system_mail(2, 9)?.is_empty());
    assert!(app.claim_system_mail(2, "expired", 9).is_err());
    assert!(app.claim_system_mail(2, "expired", 10).is_err());
    assert!(app.deliver_system_mail(2, "late", parcel, 9)?);
    assert!(app.claim_system_mail(2, "late", 10).is_err());
    assert!(app.claim_system_mail(2, "late", 9).is_err());
    assert_eq!(app.assets(2)?, saved);
    Ok(())
}
