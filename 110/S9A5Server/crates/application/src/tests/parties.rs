mod rooms;

use crate::{App, ClientSession, Config, SecondaryAccount, parties::{Directory, Peer}};
use anyhow::Result;
use std::{cell::Cell, time::{Duration, Instant}};

pub(super) fn connect(app: &App, port: u16, name: Option<&str>) -> Result<ClientSession> {
    let mut client = ClientSession::new(11, port);
    let account = app.db.account_id().0.to_string();
    let mut login = (account.len() as u32).to_le_bytes().to_vec();
    login.extend(account.as_bytes());
    client.dispatch(app, 1, 1, &login, 1)?;
    client.dispatch(app, 8, 2, &[], 2)?;
    if let Some(name) = name {
        let mut body = vec![16];
        body.extend((name.len() as u32).to_le_bytes());
        body.extend(name.as_bytes());
        body.extend([0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0]);
        client.dispatch(app, wire::character::CREATE, 3, &body, 3)?;
    }
    enter(app, &mut client)?;
    Ok(client)
}

fn enter(app: &App, client: &mut ClientSession) -> Result<()> {
    client.dispatch(app, 4, 4, &[0, 0], 4)?;
    client.dispatch(app, 666, 5, &[], 5)?;
    travel(app, client, 38)
}

pub(super) fn travel(app: &App, client: &mut ClientSession, town: u8) -> Result<()> {
    let mut body = [0; 13];
    body[0] = town;
    client.dispatch(app, 36, 6, &body, 6)?;
    assert_eq!(client.town_presence(app).unwrap().location.town, u32::from(town));
    Ok(())
}

pub(super) fn local_config() -> Config {
    Config {
        database: ":memory:".into(), directory: 33101, ordinary: 33102, island: 33104, gm: 33103,
        secondary: Some(SecondaryAccount { account_id: 10002, directory: 33201, ordinary: 33202, island: 33204 }),
        ..Config::default()
    }
}

#[test]
fn party_invites_reject_identical_roles_from_another_database() -> Result<()> {
    let config = local_config();
    let port = config.secondary.unwrap().ordinary;
    let (app, local) = App::local_accounts(&config, &mut |_| {})?;
    let (other, foreign) = App::local_accounts(&config, &mut |_| {})?;
    let (local, foreign) = (local.unwrap(), foreign.unwrap());
    let alice = connect(&app, config.ordinary, Some("Cloud"))?;
    let _other_alice = connect(&other, config.ordinary, Some("Cloud"))?;
    let bob = connect(&local, port, Some("Flame"))?;
    let mut other_bob = connect(&foreign, port, Some("Flame"))?;
    assert_eq!(bob.account_id(), other_bob.account_id());
    assert_eq!(bob.town_presence(&local), other_bob.town_presence(&foreign));
    let active = |id, c: &ClientSession| {
        (id == 11 && c.account_id() == alice.account_id()) || (id == 22 && c.account_id() == bob.account_id())
    };
    let a = Peer { app: &app, session: &alice, connection: 11, active: &active };
    let b = Peer { app: &local, session: &bob, connection: 22, active: &active };
    // 保留另一实例的已选角色，只替换同编号的应用句柄，不能读取或写入本地角色。
    let target = a.member()?.character;
    assert!(other_bob.town_presence(&local).is_none());
    assert!(other_bob.change_contact(&local, &app, target, crate::ContactAction::Block).is_err());
    assert!(!bob.contact(&local, &app, target)?.blocked);
    assert!(other_bob.dispatch(&local, 7, 7, &[], 7).is_err());
    assert!(other_bob.expire(&local, 7).is_err());
    assert!(Peer { session: &other_bob, ..b }.binding().is_none());
    assert!(other_bob.town_presence(&foreign).is_some());
    let wrong = Peer { app: &foreign, session: &other_bob, ..b };
    let mut parties = Directory::new(4, Duration::from_secs(15))?;
    let now = Instant::now();
    assert!(parties.invite(a, wrong, None, now).is_err());
    let x = a.member()?.character;
    bob.change_contact(&local, &app, x, crate::ContactAction::Block)?;
    assert!(parties.invite(a, b, None, now).is_err());
    let outgoing = parties.invite(b, a, None, now)?;
    parties.cancel(b, outgoing.id, now)?;
    bob.change_contact(&local, &app, x, crate::ContactAction::Unblock)?;
    let pending = parties.invite(a, b, None, now)?;
    bob.change_contact(&local, &app, x, crate::ContactAction::Block)?;
    assert!(parties.accept(b, a, pending.id, now).is_err());
    assert!(parties.roster(a)?.is_none());
    parties.cancel(b, pending.id, now)?;
    bob.change_contact(&local, &app, x, crate::ContactAction::Unblock)?;
    let offer = parties.invite(a, b, None, now)?;
    assert!(parties.accept(wrong, a, offer.id, now).is_err());
    parties.accept(b, a, offer.id, now)?;
    assert!(parties.roster(wrong)?.is_none());
    Ok(())
}

#[test]
fn party_invites_use_committed_towns_and_retire_only_the_old_binding() -> Result<()> {
    let config = local_config();
    let second = config.secondary.unwrap();
    let (app, other) = App::local_accounts(&config, &mut |_| {})?;
    let other = other.unwrap();
    let alice = connect(&app, config.ordinary, Some("Cloud"))?;
    let mut bob = connect(&other, second.ordinary, Some("Flame"))?;
    let owner = Cell::new(22u64);
    let active = |id, client: &ClientSession| match client.account_id() {
        Some(a) if a == app.db.account_id() => id == 11,
        Some(b) if b == other.db.account_id() => id == owner.get(),
        _ => false,
    };
    let a = Peer { app: &app, session: &alice, connection: 11, active: &active };
    let mut parties = Directory::new(4, Duration::from_secs(15))?;
    let now = Instant::now();
    assert!(parties.roster(a)?.is_none());
    let b = Peer { app: &other, session: &bob, connection: 22, active: &active };
    let first = parties.invite(a, b, None, now)?;
    let before = b.binding().unwrap();
    travel(&other, &mut bob, 40)?;
    let b = Peer { app: &other, session: &bob, connection: 22, active: &active };
    parties.changed(before, b.binding())?;
    assert!(parties.invite(a, b, None, now).is_err());
    travel(&other, &mut bob, 38)?;
    let b = Peer { app: &other, session: &bob, connection: 22, active: &active };
    assert!(parties.accept(b, a, first.id, now).is_err());

    let second_offer = parties.invite(a, b, None, now)?;
    let selected = b.binding().unwrap();
    bob.dispatch(&other, 7, 7, &[], 7)?;
    parties.changed(selected, None)?;
    enter(&other, &mut bob)?;
    let b = Peer { app: &other, session: &bob, connection: 22, active: &active };
    assert!(parties.accept(b, a, second_offer.id, now).is_err());
    let offer = parties.invite(a, b, None, now)?;
    let version = parties.accept(b, a, offer.id, now)?;
    parties.changed(selected, None)?;
    assert_eq!(parties.roster(b)?.unwrap().version, version);
    let before = b.binding().unwrap();
    travel(&other, &mut bob, 40)?;
    let b = Peer { app: &other, session: &bob, connection: 22, active: &active };
    parties.changed(before, b.binding())?;
    assert_eq!(parties.roster(b)?.unwrap().version, version);
    assert!(parties.kick(b, a, version).is_err());
    assert!(parties.transfer(b, a, version).is_err());
    let version = parties.transfer(a, b, version)?;
    let retired = b.binding().unwrap();
    owner.set(33);
    assert!(parties.kick(b, a, version).is_err());
    parties.changed(retired, None)?;
    let roster = parties.roster(a)?.unwrap();
    assert_eq!(roster.leader.character, alice.town_presence(&app).unwrap().character);
    let version = roster.version;
    let replacement = connect(&other, second.ordinary, None)?;
    let b = Peer { app: &other, session: &replacement, connection: 33, active: &active };
    let offer = parties.invite(a, b, Some(version), now)?;
    let version = parties.accept(b, a, offer.id, now)?;
    parties.changed(retired, None)?;
    assert_eq!(parties.roster(a)?.unwrap().members.len(), 2);
    parties.kick(a, b, version)?;
    assert!(parties.roster(b)?.is_none());
    let version = parties.roster(a)?.unwrap().version;
    parties.leave(a, version)?;
    assert!(parties.roster(a)?.is_none());
    Ok(())
}
