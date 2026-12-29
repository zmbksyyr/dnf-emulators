mod chat;

use crate::{App, ClientSession, Config, ContactAction, SecondaryAccount};
use anyhow::Result;
use std::time::{SystemTime, UNIX_EPOCH};

#[test]
fn contacts_follow_the_selected_role_and_filter_incoming_messages_only() -> Result<()> {
    use ContactAction::{Add, Block, Remove, Unblock};
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let config = Config {
        database: std::env::temp_dir().join(format!("contacts-{nonce}.sqlite")),
        directory: 33101,
        ordinary: 33102,
        gm: 33103,
        island: 33104,
        secondary: Some(SecondaryAccount {
            account_id: 10002,
            directory: 33201,
            ordinary: 33202,
            island: 33204,
        }),
        ..Config::default()
    };
    let open = || -> Result<(App, App)> {
        let (app, other) = App::local_accounts(&config, &mut |_| {})?;
        Ok((app, other.unwrap()))
    };
    let select = |app: &App, name: Option<&str>| -> Result<ClientSession> {
        let account = app.db.account_id().0;
        let port = if account == 10001 {
            config.ordinary
        } else {
            config.secondary.unwrap().ordinary
        };
        let mut session = ClientSession::new(11, port);
        let mut login = 5u32.to_le_bytes().to_vec();
        login.extend(account.to_string().bytes());
        session.dispatch(app, 1, 1, &login, 1)?;
        session.dispatch(app, 8, 2, &[], 2)?;
        if let Some(name) = name {
            let mut create = vec![16];
            create.extend((name.len() as u32).to_le_bytes());
            create.extend(name.as_bytes());
            create.extend([0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0]);
            session.dispatch(app, wire::character::CREATE, 3, &create, 3)?;
        }
        session.dispatch(app, 4, 4, &[0, 0], 4)?;
        Ok(session)
    };
    let (a, b) = open()?;
    let mut alice = select(&a, Some("Cloud"))?;
    let bob = select(&b, Some("Flame"))?;
    let x = alice.session.selected.unwrap();
    let y = bob.session.selected.unwrap();
    assert!(alice.change_contact(&b, &a, x, Add).is_err());
    assert!(alice.change_contact(&a, &a, y, Add).is_err());
    let old = alice.change_contact(&a, &b, y, Add)?.friendship.unwrap();
    assert_eq!(bob.contact(&b, &a, x)?.friendship, None);
    bob.change_contact(&b, &a, x, Block)?;
    assert!(!alice.contact(&a, &b, y)?.can_contact);
    assert!(bob.contact(&b, &a, x)?.can_contact);
    alice.dispatch(&a, 7, 5, &[], 5)?;
    assert!(alice.change_contact(&a, &b, y, Remove(old)).is_err());
    drop((alice, bob, a, b));
    let (a, b) = open()?;
    let alice = select(&a, None)?;
    let current = alice.contact(&a, &b, y)?;
    assert_eq!(current.friendship, Some(old));
    assert!(!current.can_contact);
    alice.change_contact(&a, &b, y, Remove(old))?;
    let new = alice.change_contact(&a, &b, y, Add)?;
    assert_ne!(new.friendship, Some(old));
    assert!(alice.change_contact(&a, &b, y, Remove(old)).is_err());
    let bob = select(&b, None)?;
    bob.change_contact(&b, &a, x, Unblock)?;
    let restored = alice.contact(&a, &b, y)?;
    assert!(restored.can_contact);
    assert_eq!(restored.friendship, new.friendship);
    drop((a, b));
    std::fs::remove_file(config.database)?;
    Ok(())
}
