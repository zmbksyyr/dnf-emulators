use super::*;

fn login_body(id: u16) -> Vec<u8> {
    let name = id.to_string();
    let mut bytes = (name.len() as u32).to_le_bytes().to_vec();
    bytes.extend(name.as_bytes());
    bytes
}

#[test]
fn auth_rejects_foreign_identity_and_preserves_binding_on_reselection() {
    let app = app();
    let mut connection = crate::ClientSession::new(11, 33102);
    let account = app.db.account_id();
    assert!(
        connection
            .dispatch(&app, 1, 1, &login_body(account.0 + 1), 1)
            .is_err()
    );
    assert_eq!(connection.account_id(), None);
    connection
        .dispatch(&app, 1, 2, &login_body(account.0), 2)
        .unwrap();
    assert_eq!(connection.account_id(), Some(account));
    connection.dispatch(&app, 4, 3, &[0, 0], 3).unwrap();
    connection.dispatch(&app, 7, 4, &[], 4).unwrap();
    assert_eq!(connection.account_id(), Some(account));
    assert!(connection.session.selected.is_none());
    connection.session.account = Some(crate::AccountId(account.0 + 1));
    assert!(connection.dispatch(&app, 8, 5, &[], 5).is_err());
    connection.session.account = Some(account);
    connection.dispatch(&app, 3, 6, &[], 6).unwrap();
    assert_eq!(connection.account_id(), None);
}

#[test]
fn login_uses_only_the_prebound_store_even_for_an_empty_roster() {
    let mut app = app();
    let original = app.db.account_id();
    let other = crate::AccountId(original.0 + 1);
    app.db = store::Store::open(std::path::Path::new(":memory:"), other, &[], false).unwrap();
    let mut connection = crate::ClientSession::new(11, 33102);
    let mut login =
        |account: crate::AccountId| connection.dispatch(&app, 1, 1, &login_body(account.0), 1);
    assert!(login(original).is_err());
    login(other).unwrap();
    assert_eq!(connection.account_id(), Some(other));
    assert!(app.db.roster().unwrap().is_empty());
}

#[test]
fn local_accounts_isolate_same_slot_roles_and_settings_on_reopen() -> anyhow::Result<()> {
    use crate::{AccountId, ClientSession, Config, SecondaryAccount};
    use game::inventory::AssetRepository;
    use game::quests::ProgressRepository;
    use std::time::{SystemTime, UNIX_EPOCH};

    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let mut config = Config {
        database: std::env::temp_dir().join(format!("two-accounts-{nonce}.sqlite")),
        directory: 33101,
        ordinary: 33102,
        island: 33104,
        gm: 33103,
        secondary: Some(SecondaryAccount {
            account_id: 10002,
            directory: 33201,
            ordinary: 33202,
            island: 33204,
        }),
        ..Config::default()
    };
    let open = |cfg: &Config| -> anyhow::Result<[App; 2]> {
        let (a, b) = App::local_accounts(cfg, &mut |_| {})?;
        Ok([a, b.expect("缺少第二账号")])
    };
    let ports = [config.ordinary, config.secondary.unwrap().ordinary];
    let names = ["Cloud", "Flame"];
    let accounts = [10001, 10002];
    let options = [0x11, 0x22].map(|value| {
        let mut body = 510u32.to_le_bytes().to_vec();
        body.extend([value; 510]);
        body
    });
    let apps = open(&config)?;
    assert!(std::ptr::eq(&*apps[0].resources, &*apps[1].resources));
    assert!(std::ptr::eq(&*apps[0].wire, &*apps[1].wire));
    let mut clients = ports.map(|port| ClientSession::new(11, port));
    for (i, (app, client)) in apps.iter().zip(&mut clients).enumerate() {
        for wrong in [accounts[1 - i], 10003] {
            assert!(client.dispatch(app, 1, 1, &login_body(wrong), 1).is_err());
            assert_eq!(client.account_id(), None);
        }
        let login = client.dispatch(app, 1, 2, &login_body(accounts[i]), 2)?;
        assert_eq!(wire::u32at(&login[1].body, 22)?, u32::from(ports[i]));
        let roster = client.dispatch(app, 8, 3, &[], 3)?;
        assert_eq!(wire::u16at(&roster[0].body, 13)?, 0);
        let mut create = vec![16];
        create.extend((names[i].len() as u32).to_le_bytes());
        create.extend(names[i].as_bytes());
        create.extend([0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0]);
        let created = client.dispatch(app, wire::character::CREATE, 4, &create, 4)?;
        assert_eq!(wire::u16at(&created[0].body, 1)?, 0);
        assert_eq!(wire::u16at(&created[1].body, 13)?, 1);
        client.dispatch(app, 4, 5, &[0, 0], 5)?;
        client.dispatch(app, 197, 6, &options[i], 6)?;
    }
    let ids = clients.each_ref().map(|c| c.session.selected.unwrap());
    assert_ne!(ids[0], ids[1]);
    for (i, (app, client)) in apps.iter().zip(&mut clients).enumerate() {
        assert!(client.dispatch(&apps[1 - i], 8, 7, &[], 7).is_err());
        assert!(app.db.get(ids[1 - i]).is_err());
        assert!(app.db.assets(ids[1 - i]).is_err());
        assert!(app.db.progress(ids[1 - i], 901).is_err());
        app.db.record_progress(ids[i], 901, |p| {
            p.completed = i as u32 + 1;
            Ok(())
        })?;
        assert!(!app.db.assets(ids[i])?.items.is_empty());
        client.dispatch(app, 7, 7, &[], 7)?;
        assert_eq!(client.account_id(), Some(AccountId(accounts[i])));
        assert_eq!(client.session.selected, None);
        client.dispatch(app, 4, 8, &[0, 0], 8)?;
        assert_eq!(client.session.selected, Some(ids[i]));
        client.dispatch(app, 3, 9, &[], 9)?;
        assert_eq!(client.account_id(), None);
    }
    let reconnect = |apps: &[App; 2]| -> anyhow::Result<()> {
        for (i, app) in apps.iter().enumerate() {
            let mut client = ClientSession::new(11, ports[i]);
            client.dispatch(app, 1, 1, &login_body(accounts[i]), 1)?;
            let roster = client.dispatch(app, 8, 2, &[], 2)?;
            assert_eq!(wire::u16at(&roster[0].body, 13)?, 1);
            let selected = client.dispatch(app, 4, 3, &[0, 0], 3)?;
            assert_eq!(client.session.selected, Some(ids[i]));
            assert_eq!(client.session.role.as_ref().unwrap().name, names[i]);
            assert_eq!(app.db.progress(ids[i], 901)?.completed, i as u32 + 1);
            let settings = selected
                .iter()
                .find(|p| p.kind == 0 && p.id == 173)
                .unwrap();
            assert_eq!(&settings.body[..514], options[i].as_slice());
        }
        Ok(())
    };
    reconnect(&apps)?;
    drop(apps);
    let secondary = config.secondary.take();
    {
        let (primary, other) = App::local_accounts(&config, &mut |_| {})?;
        assert!(other.is_none());
        assert_eq!(primary.db.role_at_slot(0)?.id, ids[0]);
        assert!(primary.db.get(ids[1]).is_err());
    }
    config.secondary = secondary;
    reconnect(&open(&config)?)?;
    std::fs::remove_file(config.database)?;
    Ok(())
}
