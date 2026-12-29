use super::*;
use crate::{
    SoloConfig,
    parties::{RoomChoice, RoomProgress},
};
use game::Repository;

fn reach_route_level(app: &App, player: &mut ClientSession) -> Result<()> {
    let character = player.session.selected.unwrap();
    player
        .session
        .refresh_role(app.db.change(character, |role| {
            role.level = 2;
            role.experience = None;
            Ok(role.clone())
        })?);
    Ok(())
}

#[test]
fn party_room_loads_a_catalog_route_for_current_connections_only() -> Result<()> {
    let mut config = local_config();
    let port = config.secondary.unwrap().ordinary;
    let path = std::env::temp_dir().join(format!("party-room-{}.json", std::process::id()));
    std::fs::write(
        &path,
        br#"{"id":997,"maze":2,"town":38,"area":0,"minimum_level":2,"difficulty_level_bonus":[2],
        "rooms":[{"cell":[0,0],"map":1101,"monsters":[
            {"ordinal":1,"template":7301,"level":8,"boss":true}]}]}"#,
    )?;
    config.solo_dungeon = Some(SoloConfig::File(path.clone()));
    let accounts = App::local_accounts(&config, &mut |_| {});
    std::fs::remove_file(path)?;
    let (app, other) = accounts?;
    let other = other.unwrap();
    let mut alice = connect(&app, config.ordinary, Some("Cloud"))?;
    let mut bob = connect(&other, port, Some("Flame"))?;
    reach_route_level(&app, &mut alice)?;
    let owner = Cell::new(22);
    let active = |id, c: &ClientSession| match c.account_id() {
        Some(a) if a == app.db.account_id() => id == 11,
        Some(b) if b == other.db.account_id() => id == owner.get(),
        _ => false,
    };
    let a = Peer {
        app: &app,
        session: &alice,
        connection: 11,
        active: &active,
    };
    let b = Peer {
        app: &other,
        session: &bob,
        connection: 22,
        active: &active,
    };
    let ttl = Duration::from_secs(12);
    let now = Instant::now();
    let mut parties = Directory::new(4, ttl)?;
    let offer = parties.invite(a, b, None, now)?;
    let version = parties.accept(b, a, offer.id, now)?;
    let choice = RoomChoice {
        dungeon: 997,
        maze: 2,
        difficulty: 1,
    };
    // 同场邀请可以成功，但队长已达标不能代替另一人的副本资格。
    assert_eq!(bob.session.level(), Some(1));
    assert!(
        parties
            .begin_room(a, &[b], version, choice, now, ttl)
            .is_err()
    );
    assert!(parties.room_ticket(a, now).is_err());
    let before = b.binding().unwrap();
    reach_route_level(&other, &mut bob)?;
    let b = Peer {
        app: &other,
        session: &bob,
        connection: 22,
        active: &active,
    };
    parties.changed(before, b.binding())?;
    for bad in [
        RoomChoice { maze: 3, ..choice },
        RoomChoice {
            difficulty: 2,
            ..choice
        },
    ] {
        assert!(parties.begin_room(a, &[b], version, bad, now, ttl).is_err());
    }
    assert!(
        parties
            .begin_room(a, &[], version, choice, now, ttl)
            .is_err()
    );
    assert!(
        parties
            .begin_room(a, &[a], version, choice, now, ttl)
            .is_err()
    );
    assert!(
        parties
            .begin_room(b, &[a], version, choice, now, ttl)
            .is_err()
    );
    let load = parties.begin_room(a, &[b], version, choice, now, ttl)?;
    assert_eq!(load.map, 1101);
    let ta = parties.room_ticket(a, now)?;
    let tb = parties.room_ticket(b, now)?;
    assert!(parties.room_loaded(b, &[a], ta, now).is_err());
    assert_eq!(
        parties.room_loaded(b, &[a], tb, now)?,
        RoomProgress::Waiting {
            loaded: 1,
            total: 2
        }
    );
    assert_eq!(
        parties.room_loaded(b, &[a], tb, now)?,
        RoomProgress::Duplicate
    );

    // 已确认的角色被接管，另一成员的最后一次确认也不得放行。
    let retired = b.binding().unwrap();
    owner.set(33);
    assert!(parties.room_loaded(a, &[b], ta, now).is_err());
    let mut replacement = connect(&other, port, None)?;
    let b = Peer {
        app: &other,
        session: &replacement,
        connection: 33,
        active: &active,
    };
    assert!(parties.room_loaded(a, &[b], ta, now).is_err());
    parties.changed(retired, None)?;
    let version = parties.roster(a)?.unwrap().version;
    let offer = parties.invite(a, b, Some(version), now)?;
    let version = parties.accept(b, a, offer.id, now)?;
    parties.begin_room(a, &[b], version, choice, now, ttl)?;
    assert!(parties.room_loaded(b, &[a], tb, now).is_err());
    let old = parties.room_ticket(a, now)?;
    let before = b.binding().unwrap();
    travel(&other, &mut replacement, 40)?;
    let b = Peer {
        app: &other,
        session: &replacement,
        connection: 33,
        active: &active,
    };
    parties.changed(before, b.binding())?;
    assert!(parties.room_ticket(a, now).is_err());
    assert!(
        parties
            .begin_room(a, &[b], version, choice, now, ttl)
            .is_err()
    );
    travel(&other, &mut replacement, 38)?;
    let b = Peer {
        app: &other,
        session: &replacement,
        connection: 33,
        active: &active,
    };
    parties.begin_room(a, &[b], version, choice, now, ttl)?;
    assert!(parties.room_loaded(a, &[b], old, now).is_err());
    let ticket = parties.room_ticket(b, now)?;
    parties.exit_room(b, ticket, now)?;
    let load = parties.begin_room(a, &[b], version, choice, now, ttl)?;
    assert!(parties.room_loaded(b, &[a], ticket, now).is_err());
    let ta = parties.room_ticket(a, now)?;
    let tb = parties.room_ticket(b, now)?;
    assert_eq!(
        parties.room_loaded(a, &[b], ta, now)?,
        RoomProgress::Waiting {
            loaded: 1,
            total: 2
        }
    );
    let members = vec![a.member()?, b.member()?];
    assert_eq!(
        parties.room_loaded(b, &[a], tb, now)?,
        RoomProgress::Ready { load, members }
    );
    assert!(parties.room_loaded(b, &[a], tb, now).is_err());
    assert!(alice.town_presence(&app).is_some() && replacement.town_presence(&other).is_some());
    Ok(())
}
