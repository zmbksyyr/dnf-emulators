use crate::{
    App, ClientSession, ContactAction,
    exchange::Exchange,
    parties::Peer,
    tests::parties::{connect, local_config, travel},
};
use anyhow::Result;
use game::inventory::{AssetRepository, Assets};
use serde_json::Value;
use std::{
    cell::Cell,
    fs,
    time::{SystemTime, UNIX_EPOCH},
};

pub(super) fn traders() -> Result<(App, App, ClientSession, ClientSession)> {
    let mut config = local_config();
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let items = std::env::temp_dir().join(format!("traders-{nonce}.json"));
    fs::write(&items, br#"[
        {"template":901,"name":"Ore","max_stack":10,"bag_page":"materials","client_material":810901,"free_transfer":true},
        {"template":902,"name":"Wood","max_stack":10,"bag_page":"materials","client_material":810902,"free_transfer":true},
        {"template":903,"name":"Bound","max_stack":10,"bag_page":"materials","client_material":810903}
    ]"#)?;
    config.items = Some(items.clone());
    let loaded = App::local_accounts(&config, &mut |_| {});
    fs::remove_file(items)?;
    let (a, b) = loaded?;
    let b = b.unwrap();
    let alice = connect(&a, config.ordinary, Some("Cloud"))?;
    let bob = connect(&b, config.secondary.unwrap().ordinary, Some("Flame"))?;
    Ok((a, b, alice, bob))
}

pub(super) fn give(peer: Peer<'_>, template: u32, quantity: u32) -> Result<Assets> {
    let character = peer.member()?.character;
    let current = peer.app.assets(character)?;
    peer.app
        .db
        .edit_assets(character, current.revision, |bag, _| {
            bag.grant(
                peer.app.resources.items.get(template)?,
                quantity,
                Value::Null,
            )
        })
}

fn inventory(peer: Peer<'_>) -> Result<wire::Packet> {
    let role = peer.session.session.role.as_ref().unwrap();
    wire::inventory::main_inventory(
        peer.app.main_bag_template_for(role)?,
        &peer.app.assets(role.id)?,
        &peer.app.resources.items,
    )
}

#[test]
fn exchange_requires_both_current_quotes_and_replays_the_current_bags() -> Result<()> {
    let (left, right, alice, bob) = traders()?;
    let active = |id, c: &ClientSession| {
        (id == 11 && c.account_id() == alice.account_id())
            || (id == 22 && c.account_id() == bob.account_id())
    };
    let a = Peer {
        app: &left,
        session: &alice,
        connection: 11,
        active: &active,
    };
    let b = Peer {
        app: &right,
        session: &bob,
        connection: 22,
        active: &active,
    };
    let x = a.member()?.character;
    let y = b.member()?.character;
    let now = SystemTime::now().duration_since(UNIX_EPOCH)?.as_secs();
    let before_a = give(a, 901, 8)?;
    give(b, 902, 4)?;
    let before_b = give(b, 903, 1)?;
    let mut t = Exchange::open(a, b, "swap".into(), now, now + 600)?;
    let v = t.offer(a, b, 0, 120, 3, now)?;
    assert!(t.confirm(a, b, v, now).is_err());
    assert!(t.offer(b, a, v, 121, 1, now).is_err());
    let old = t.offer(b, a, v, 120, 1, now)?;
    assert!(t.confirm(a, b, old, now)?.is_none());
    assert!(t.confirm(a, b, old, now)?.is_none());
    let v = t.offer(b, a, old, 120, 4, now)?;
    assert_ne!(v, old);
    assert_eq!(t.offer(b, a, v, 120, 4, now)?, v);
    assert!(t.confirm(a, b, old, now).is_err());
    assert!(t.confirm(b, a, v, now)?.is_none());
    bob.change_contact(&right, &left, x, ContactAction::Block)?;
    assert!(t.confirm(a, b, v, now).is_err());
    assert_eq!(left.assets(x)?, before_a);
    assert_eq!(right.assets(y)?, before_b);
    bob.change_contact(&right, &left, x, ContactAction::Unblock)?;
    let settled = t.confirm(a, b, v, now)?.unwrap();
    assert!(settled.committed);
    assert_eq!(settled.inventory, [inventory(a)?, inventory(b)?]);
    let after_a = left.assets(x)?;
    let after_b = right.assets(y)?;
    let item = |assets: &Assets, template| {
        let i = assets
            .items
            .iter()
            .find(|i| i.template == template)
            .unwrap();
        (i.quantity, i.identity())
    };
    assert_eq!(item(&after_a, 901), (5, item(&before_a, 901).1));
    assert_eq!(item(&after_a, 902), item(&before_b, 902));
    assert_eq!(item(&after_b, 901).0, 3);
    assert_eq!(item(&after_b, 901).1.0, y);
    assert_eq!(item(&after_b, 903), item(&before_b, 903));
    assert!(t.cancel(a).is_err());
    assert!(t.offer(b, a, v, 120, 1, now).is_err());
    let changed = give(b, 901, 2)?;
    let replay = t.confirm(b, a, v, now)?.unwrap();
    assert!(!replay.committed);
    assert_ne!(replay.inventory[1], settled.inventory[1]);
    assert_eq!(replay.inventory, [inventory(a)?, inventory(b)?]);
    assert_eq!(left.assets(x)?, after_a);
    assert_eq!(right.assets(y)?, changed);
    Ok(())
}

#[test]
fn exchange_rechecks_slot_area_owner_and_new_selection() -> Result<()> {
    let (left, right, alice, mut bob) = traders()?;
    let current = Cell::new(22u64);
    let active = |id, c: &ClientSession| match c.account_id() {
        Some(x) if x == left.db.account_id() => id == 11,
        Some(y) if y == right.db.account_id() => id == current.get(),
        _ => false,
    };
    let a = Peer {
        app: &left,
        session: &alice,
        connection: 11,
        active: &active,
    };
    let b = Peer {
        app: &right,
        session: &bob,
        connection: 22,
        active: &active,
    };
    let x = a.member()?.character;
    let y = b.member()?.character;
    let now = SystemTime::now().duration_since(UNIX_EPOCH)?.as_secs();
    let a0 = give(a, 901, 6)?;
    give(b, 902, 5)?;
    bob.change_contact(&right, &left, x, ContactAction::Block)?;
    assert!(Exchange::open(a, b, "blocked".into(), now, now + 600).is_err());
    bob.change_contact(&right, &left, x, ContactAction::Unblock)?;
    let mut t = Exchange::open(a, b, "swap-2".into(), now, now + 600)?;
    let v = t.offer(a, b, 0, 120, 2, now)?;
    let v = t.offer(b, a, v, 120, 3, now)?;
    assert!(t.confirm(a, b, v, now)?.is_none());
    let b1 = give(b, 902, 1)?;
    assert!(t.confirm(b, a, v, now).is_err());
    let v = t.offer(b, a, v, 120, 3, now)?;
    assert!(t.confirm(b, a, v, now)?.is_none());
    current.set(33);
    assert!(t.confirm(a, b, v, now).is_err());
    current.set(22);
    travel(&right, &mut bob, 40)?;
    let b = Peer {
        app: &right,
        session: &bob,
        connection: 22,
        active: &active,
    };
    assert!(t.confirm(a, b, v, now).is_err());
    let replacement = connect(&right, local_config().secondary.unwrap().ordinary, None)?;
    let b = Peer {
        app: &right,
        session: &replacement,
        connection: 22,
        active: &active,
    };
    assert!(t.confirm(a, b, v, now).is_err());
    assert!(t.cancel(b).is_err());
    let mut other = Exchange::open(a, b, "expiry".into(), now, now + 1)?;
    assert!(other.offer(a, b, 0, 120, 1, now + 1).is_err());
    other.cancel(b)?;
    assert!(other.offer(a, b, 0, 120, 1, now).is_err());
    assert_eq!(left.assets(x)?, a0);
    assert_eq!(right.assets(y)?, b1);
    Ok(())
}
