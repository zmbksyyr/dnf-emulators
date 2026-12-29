use super::super::parties::{connect, local_config, travel};
use crate::{
    App, ChatInbox,
    ChatScope::{Area, Private},
    ClientSession, ContactAction,
    parties::Peer,
};
use anyhow::Result;

fn players() -> Result<(App, App, ClientSession, ClientSession)> {
    let config = local_config();
    let (a, b) = App::local_accounts(&config, &mut |_| {})?;
    let b = b.unwrap();
    let alice = connect(&a, config.ordinary, Some("Cloud"))?;
    let bob = connect(&b, config.secondary.unwrap().ordinary, Some("Flame"))?;
    Ok((a, b, alice, bob))
}

fn peer<'a>(app: &'a App, session: &'a ClientSession) -> Peer<'a> {
    Peer {
        app,
        session,
        connection: u64::from(app.db.account_id().0),
        active: &|id, session| {
            session
                .account_id()
                .is_some_and(|account| u64::from(account.0) == id)
        },
    }
}

#[test]
fn chat_preserves_plain_text_and_order_without_overwriting_a_full_inbox() -> Result<()> {
    let (a, b, alice, bob) = players()?;
    let (from, to) = (peer(&a, &alice), peer(&b, &bob));
    let long = format!("  早安🍵 {}  ", "私聊".repeat(160));
    let mut inbox = ChatInbox::new(to, 2, long.len() + 3)?;
    for text in ["", "  ", "Hi\0", "\u{7f}[item]\u{7f}"] {
        assert!(inbox.send(from, to, Private, text).is_err());
    }
    inbox.send(from, to, Private, &long)?;
    assert!(inbox.send(from, to, Private, "🍵").is_err());
    inbox.send(from, to, Area, "中")?;
    let first = inbox.receive(to, from)?.unwrap();
    assert_eq!(first.scope, Private);
    assert_eq!(first.speaker, from.member()?.character);
    assert_eq!(first.name, "Cloud");
    assert_eq!(first.text, long);
    inbox.send(from, to, Area, "中")?;
    assert!(inbox.send(from, to, Area, "x").is_err());
    for _ in 0..2 {
        let message = inbox.receive(to, from)?.unwrap();
        assert_eq!((message.scope, message.text.as_str()), (Area, "中"));
    }
    assert!(inbox.receive(to, from)?.is_none());
    Ok(())
}

#[test]
fn chat_drops_old_area_even_if_both_move_and_keeps_private_messages() -> Result<()> {
    let (a, b, mut alice, mut bob) = players()?;
    let (from, to) = (peer(&a, &alice), peer(&b, &bob));
    let mut inbox = ChatInbox::new(to, 2, 6)?;
    inbox.send(from, to, Area, "old")?;
    inbox.send(from, to, Private, "one")?;
    travel(&a, &mut alice, 40)?;
    travel(&b, &mut bob, 40)?;
    let (from, to) = (peer(&a, &alice), peer(&b, &bob));
    inbox.send(from, to, Area, "new")?;
    assert_eq!(inbox.receive(to, from)?.unwrap().text, "one");
    assert_eq!(inbox.receive(to, from)?.unwrap().text, "new");
    inbox.send(from, to, Area, "old")?;
    inbox.send(from, to, Private, "two")?;
    travel(&b, &mut bob, 38)?;
    let to = peer(&b, &bob);
    assert_eq!(inbox.receive(to, from)?.unwrap().text, "two");
    assert!(inbox.send(from, to, Area, "x").is_err());
    inbox.send(from, to, Private, "yes")?;
    assert_eq!(inbox.receive(to, from)?.unwrap().text, "yes");
    Ok(())
}

#[test]
fn chat_rechecks_incoming_blocks_and_never_forwards_to_foreign_namesakes() -> Result<()> {
    let (a, b, alice, bob) = players()?;
    let (from, to) = (peer(&a, &alice), peer(&b, &bob));
    let (other_a, other_b, x, y) = players()?;
    let (foreign_sender, foreign_receiver) = (peer(&other_a, &x), peer(&other_b, &y));
    let mut inbox = ChatInbox::new(to, 1, 32)?;
    assert!(inbox.send(foreign_sender, to, Private, "x").is_err());
    inbox.send(from, to, Private, "safe")?;
    assert!(inbox.receive(foreign_receiver, foreign_sender).is_err());
    assert!(inbox.receive(to, foreign_sender).is_err());
    assert_eq!(inbox.receive(to, from)?.unwrap().text, "safe");
    inbox.send(from, to, Area, "old")?;
    let id = from.member()?.character;
    bob.change_contact(&b, &a, id, ContactAction::Block)?;
    assert!(inbox.receive(to, from).is_err());
    assert!(inbox.send(from, to, Private, "blocked").is_err());
    let mut reverse = ChatInbox::new(from, 1, 32)?;
    reverse.send(to, from, Private, "back")?;
    assert_eq!(reverse.receive(from, to)?.unwrap().text, "back");
    bob.change_contact(&b, &a, id, ContactAction::Unblock)?;
    assert!(inbox.receive(to, from)?.is_none());
    Ok(())
}

#[test]
fn chat_rejects_retired_connections_and_reselection_of_the_same_character() -> Result<()> {
    let (a, b, mut alice, mut bob) = players()?;
    let (from, to) = (peer(&a, &alice), peer(&b, &bob));
    let mut inbox = ChatInbox::new(to, 1, 32)?;
    inbox.send(from, to, Private, "old")?;
    let retired = Peer {
        active: &|_, _| false,
        ..to
    };
    assert!(inbox.receive(retired, from).is_err());
    let retired = Peer {
        active: &|_, _| false,
        ..from
    };
    assert!(inbox.send(retired, to, Area, "stale").is_err());
    alice.dispatch(&a, 7, 10, &[], 10)?;
    alice.dispatch(&a, 4, 11, &[0, 0], 11)?;
    alice.dispatch(&a, 666, 12, &[], 12)?;
    let from = peer(&a, &alice);
    assert!(inbox.receive(to, from)?.is_none());
    inbox.send(from, to, Private, "again")?;
    bob.dispatch(&b, 7, 10, &[], 10)?;
    bob.dispatch(&b, 4, 11, &[0, 0], 11)?;
    bob.dispatch(&b, 666, 12, &[], 12)?;
    let to = peer(&b, &bob);
    assert!(inbox.receive(to, from).is_err());
    let mut current = ChatInbox::new(to, 1, 32)?;
    current.send(from, to, Private, "fresh")?;
    assert_eq!(current.receive(to, from)?.unwrap().text, "fresh");
    Ok(())
}
