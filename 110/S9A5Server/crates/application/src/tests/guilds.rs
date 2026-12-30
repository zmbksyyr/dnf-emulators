mod gold;

use super::parties::{connect, local_config};
use crate::{
    App, ClientSession, Config, ContactAction,
    guilds::{Action, change, create, invitations, roster},
    parties::Peer,
};
use anyhow::{Result, ensure};
use std::time::{SystemTime, UNIX_EPOCH};

fn with_pair<T>(
    config: &Config,
    first: bool,
    run: impl FnOnce(Peer<'_>, Peer<'_>) -> Result<T>,
) -> Result<T> {
    let (one, two) = App::local_accounts(config, &mut |_| {})?;
    let two = two.unwrap();
    let alice = connect(&one, config.ordinary, first.then_some("Cloud"))?;
    let bob = connect(
        &two,
        config.secondary.unwrap().ordinary,
        first.then_some("Flame"),
    )?;
    let active = |id, client: &ClientSession| {
        (id == 11 && std::ptr::eq(client, &alice)) || (id == 22 && std::ptr::eq(client, &bob))
    };
    let a = Peer {
        app: &one,
        session: &alice,
        connection: 11,
        active: &active,
    };
    let b = Peer {
        app: &two,
        session: &bob,
        connection: 22,
        active: &active,
    };
    run(a, b)
}

fn invite(target: Peer<'_>) -> Action<'_> {
    Action::Invite {
        target,
        now: 100,
        lifetime: 30,
        capacity: 2,
    }
}

#[test]
fn guild_requires_live_bindings_and_same_store_for_invitations() -> Result<()> {
    let config = local_config();
    with_pair(&config, true, |a, b| {
        let stale = Peer {
            connection: 99,
            ..b
        };
        let wrong = Peer { app: a.app, ..b };
        assert!(roster(stale).is_err());
        assert!(invitations(wrong, 100).is_err());
        assert!(create(stale, "Clouds", |_, _| Ok(())).is_err());
        assert!(create(a, "Clouds", |_, _| anyhow::bail!("未满足建会条件")).is_err());
        assert!(roster(a)?.is_none());
        let guild = create(a, "Clouds", |role, name| {
            ensure!(role.name == "Cloud" && name == "Clouds", "建会资格对象错误");
            Ok(())
        })?;
        let id = guild.state().id;
        let version = guild.state().revision;
        assert!(change(a, id, version, invite(stale)).is_err());
        assert!(change(a, id, version, invite(wrong)).is_err());
        with_pair(&config, true, |_, foreign| {
            assert_eq!(foreign.member()?.character, b.member()?.character);
            assert!(change(a, id, version, invite(foreign)).is_err());
            Ok(())
        })?;
        assert_eq!(roster(a)?, Some(guild));
        let (v, ticket) = change(a, id, version, invite(b))?;
        let cancel = || Action::Cancel {
            invite: ticket.unwrap(),
            now: 101,
        };
        assert!(change(stale, id, v, cancel()).is_err());
        let (v, _) = change(b, id, v, cancel())?;
        let (v, ticket) = change(a, id, v, invite(b))?;
        assert!(change(b, id, v, cancel()).is_err());
        let (v, _) = change(
            a,
            id,
            v,
            Action::Cancel {
                invite: ticket.unwrap(),
                now: 102,
            },
        )?;
        assert!(invitations(b, 102)?.is_empty());
        change(a, id, v, Action::Disband)?;
        assert!(roster(a)?.is_none());
        Ok(())
    })
}

#[test]
fn guild_reopens_after_failed_accept_transfer_and_leave() -> Result<()> {
    let mut config = local_config();
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    config.database = std::env::temp_dir().join(format!("guild-{nonce}.sqlite"));
    let (id, v, ticket) = with_pair(&config, true, |a, b| {
        let guild = create(a, "Clouds", |_, _| Ok(()))?;
        let id = guild.state().id;
        let v = guild.state().revision;
        let sender = a.member()?.character;
        let contact = |action| b.session.change_contact(b.app, a.app, sender, action);
        contact(ContactAction::Block)?;
        assert!(change(a, id, v, invite(b)).is_err());
        assert!(invitations(b, 100)?.is_empty());
        contact(ContactAction::Unblock)?;
        let (v, ticket) = change(a, id, v, invite(b))?;
        let ticket = ticket.unwrap();
        let accept = || Action::Accept {
            invite: ticket,
            now: 102,
            capacity: 2,
        };
        contact(ContactAction::Block)?;
        assert!(invitations(b, 102)?.is_empty());
        assert!(change(b, id, v, accept()).is_err());
        contact(ContactAction::Unblock)?;
        assert_eq!(invitations(b, 102)?, [(ticket, v, "Clouds".to_owned())]);

        let sql = rusqlite::Connection::open(&config.database)?;
        sql.execute_batch(
            "CREATE TRIGGER reject_join AFTER INSERT ON guild_members
             BEGIN SELECT RAISE(ABORT, 'guild rollback'); END;",
        )?;
        let err = change(b, id, v, accept()).unwrap_err();
        assert!(format!("{err:#}").contains("guild rollback"));
        sql.execute_batch("DROP TRIGGER reject_join")?;
        assert!(roster(b)?.is_none());
        Ok((id, v, ticket))
    })?;

    let v = with_pair(&config, false, |a, b| {
        assert_eq!(invitations(b, 103)?, [(ticket, v, "Clouds".to_owned())]);
        let accept = || Action::Accept {
            invite: ticket,
            now: 103,
            capacity: 2,
        };
        let (v, _) = change(b, id, v, accept())?;
        assert!(change(b, id, v, accept()).is_err());
        assert!(invitations(b, 103)?.is_empty());
        assert!(change(a, id, v, Action::Disband).is_err());
        assert!(change(b, id, v, Action::Remove(ticket.inviter)).is_err());
        let (v, _) = change(a, id, v, Action::Transfer(ticket.target))?;
        Ok(v)
    })?;

    let v = with_pair(&config, false, |a, b| {
        let guild = roster(a)?.unwrap();
        assert_eq!(guild.state().master, ticket.target);
        assert_eq!(roster(b)?, Some(guild));
        assert!(change(a, id, v, Action::Remove(ticket.target)).is_err());
        assert!(change(b, id, v, Action::Leave).is_err());
        let (v, _) = change(a, id, v, Action::Leave)?;
        Ok(v)
    })?;
    with_pair(&config, false, |a, b| {
        assert!(roster(a)?.is_none());
        let guild = roster(b)?.unwrap();
        assert_eq!(guild.state().revision, v);
        assert_eq!(guild.state().members.len(), 1);
        assert_eq!(guild.state().master, ticket.target);
        Ok(())
    })?;
    std::fs::remove_file(config.database)?;
    Ok(())
}
