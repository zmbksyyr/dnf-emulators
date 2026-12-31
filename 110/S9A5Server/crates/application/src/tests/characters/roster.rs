use super::*;
use crate::{ClientSession, SecondaryAccount};
use wire::{Packet, character::CHANGE_SLOT};

fn begin(app: &App, port: u16) -> anyhow::Result<(ClientSession, Packet)> {
    let mut client = ClientSession::new(11, port);
    let name = app.db.account_id().0.to_string();
    let mut login = (name.len() as u32).to_le_bytes().to_vec();
    login.extend(name.as_bytes());
    client.dispatch(app, 1, 1, &login, 1)?;
    let mut roster = client.dispatch(app, 8, 2, &[], 2)?;
    Ok((client, roster.remove(0)))
}

fn drag(mode: u8, direction: u8, from: (u8, u32), to: (u8, u32)) -> Vec<u8> {
    let mut body = vec![mode];
    if mode == 0 {
        body.push(direction);
    }
    body.push(from.0);
    body.extend(from.1.to_le_bytes());
    body.push(to.0);
    body.extend(to.1.to_le_bytes());
    body
}

fn rows(packet: &Packet) -> anyhow::Result<Vec<(u16, u16, u8, u32)>> {
    assert_eq!((packet.kind, packet.id), (0, 2));
    let mut pos = 15;
    let mut rows = Vec::new();
    for _ in 0..u16at(&packet.body, 13)? {
        let detail = pos + 6 + u32at(&packet.body, pos + 2)? as usize;
        rows.push((
            u16at(&packet.body, pos)?,
            u16::try_from(u32at(&packet.body, detail + 8)?)?,
            packet.body[detail + 83],
            u32at(&packet.body, detail + 86)?,
        ));
        pos = detail + 99;
    }
    Ok(rows)
}

fn create(
    app: &App,
    client: &mut ClientSession,
    seq: u16,
    name: &str,
) -> anyhow::Result<Vec<Packet>> {
    let mut body = vec![0];
    body.extend((name.len() as u32).to_le_bytes());
    body.extend(name.as_bytes());
    body.extend([0, 0, 0, 0, 255, 0, 0, 0, 0]);
    client.dispatch(app, CREATE, seq, &body, 1)
}

#[test]
fn roster_drag_preserves_slots_fame_and_replays_current_layout() -> anyhow::Result<()> {
    let path =
        std::env::temp_dir().join(format!("s9a5-roster-layout-{}.sqlite", std::process::id()));
    let app = App::fixture(&path, None)?;
    let sql = rusqlite::Connection::open(&path)?;
    sql.execute("UPDATE characters SET slot=9 WHERE id=2", [])?;
    let physical: Vec<_> = app
        .db
        .roster()?
        .into_iter()
        .map(|(slot, role)| (slot, role.id))
        .collect();
    let (mut client, initial) = begin(&app, 33102)?;
    let (mut stale, _) = begin(&app, 33102)?;
    let original = rows(&initial)?;
    assert_eq!(physical, [(0, 1), (2, 3), (3, 4), (4, 5), (9, 2)]);
    assert!(original.iter().all(|row| row.2 == 0));
    let reorder = drag(0, 0, (0, 4), (0, 0));
    sql.execute_batch(
        "CREATE TRIGGER fail_layout AFTER UPDATE OF roster_order ON characters
        WHEN NEW.roster_order=1 BEGIN SELECT RAISE(ABORT,'layout rollback'); END;",
    )?;
    assert!(client.dispatch(&app, CHANGE_SLOT, 3, &reorder, 3).is_err());
    assert_eq!(app.roster_packet(&app.db.roster_assets()?)?, initial);
    sql.execute_batch("DROP TRIGGER fail_layout;")?;
    let moved = client.dispatch(&app, CHANGE_SLOT, 3, &reorder, 3)?;
    assert_eq!(moved[0], a(CHANGE_SLOT, [1]));
    assert_eq!(
        rows(&moved[1])?.iter().map(|row| row.1).collect::<Vec<_>>(),
        [2, 1, 3, 4, 5]
    );
    assert_eq!(client.dispatch(&app, CHANGE_SLOT, 3, &reorder, 4)?, moved);
    let pin = drag(0, 0, (0, 0), (1, 3));
    let rejected = stale.dispatch(&app, CHANGE_SLOT, 3, &pin, 3)?;
    assert_eq!(rejected[0].body.first(), Some(&0));
    assert_eq!(rejected[1], moved[1]);
    assert_eq!(stale.dispatch(&app, CHANGE_SLOT, 3, &pin, 4)?, rejected);
    let pinned = client.dispatch(&app, CHANGE_SLOT, 4, &pin, 4)?;
    assert_eq!(
        rows(&pinned[1])?.last().map(|row| (row.1, row.2)),
        Some((2, 3))
    );
    assert!(client.dispatch(&app, CHANGE_SLOT, 5, &pin, 5).is_err());
    let swap = drag(1, 0, (0, 0), (1, 3));
    let swapped = client.dispatch(&app, CHANGE_SLOT, 6, &swap, 6)?;
    assert_eq!(
        rows(&swapped[1])?.last().map(|row| (row.1, row.2)),
        Some((1, 3))
    );
    let unpin = drag(0, 0, (1, 3), (0, 0));
    let restored = client.dispatch(&app, CHANGE_SLOT, 7, &unpin, 7)?;
    let mut by_identity = rows(&restored[1])?;
    by_identity.sort_unstable_by_key(|row| row.0);
    assert_eq!(by_identity, original);
    assert_eq!(
        app.db
            .roster()?
            .into_iter()
            .map(|(slot, role)| (slot, role.id))
            .collect::<Vec<_>>(),
        physical
    );
    client.dispatch(&app, 4, 8, &9u16.to_le_bytes(), 8)?;
    assert_eq!(client.session.selected, Some(2));
    assert_ne!(
        client.dispatch(&app, CHANGE_SLOT, 3, &reorder, 9)?[0]
            .body
            .first(),
        Some(&1)
    );
    client.dispatch(&app, 7, 9, &[], 9)?;
    client.dispatch(&app, 8, 10, &[], 10)?;
    client.dispatch(&app, CHANGE_SLOT, 11, &pin, 11)?;
    let mut delete = 0u16.to_le_bytes().to_vec();
    let name = app.db.get(1)?.name;
    delete.extend((name.len() as u32).to_le_bytes());
    delete.extend(name.as_bytes());
    let deleted = client.dispatch(&app, DELETE, 12, &delete, 12)?;
    assert!(
        rows(&deleted[1])?
            .iter()
            .all(|row| row.1 != 1 && row.2 == 0)
    );
    let created = create(&app, &mut client, 13, "RosterNew")?;
    let newcomer = app.db.role_at_slot(0)?;
    assert_ne!(newcomer.id, 1);
    assert_eq!(
        rows(&created[1])?.last().map(|row| (row.0, row.1, row.2)),
        Some((0, newcomer.id, 0))
    );
    let expected = created[1].clone();
    drop(sql);
    drop(client);
    drop(stale);
    drop(app);
    let reopened = App::fixture(&path, None)?;
    let (mut restored, packet) = begin(&reopened, 33102)?;
    assert_eq!(packet, expected);
    restored.dispatch(&reopened, 4, 3, &0u16.to_le_bytes(), 3)?;
    assert_eq!(restored.session.selected, Some(newcomer.id));
    drop(restored);
    drop(reopened);
    std::fs::remove_file(path)?;
    Ok(())
}

#[test]
fn roster_drag_isolates_accounts_and_empty_ordinary_list() -> anyhow::Result<()> {
    let config = Config {
        database: ":memory:".into(),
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
    let (left, right) = App::local_accounts(&config, &mut |_| {})?;
    let right = right.unwrap();
    let (mut first, empty) = begin(&left, 33102)?;
    let (mut second, _) = begin(&right, 33202)?;
    let pin = drag(0, 0, (0, 0), (1, 3));
    assert!(rows(&empty)?.is_empty());
    assert!(first.dispatch(&left, CHANGE_SLOT, 3, &pin, 3).is_err());
    create(&left, &mut first, 4, "RosterLeft")?;
    let ordinary = create(&right, &mut second, 3, "RosterRight")?;
    let left_id = left.db.role_at_slot(0)?.id;
    let right_id = right.db.role_at_slot(0)?.id;
    assert_ne!(left_id, right_id);
    assert!(first.dispatch(&right, CHANGE_SLOT, 5, &pin, 5).is_err());
    let pinned = first.dispatch(&left, CHANGE_SLOT, 5, &pin, 5)?;
    assert_eq!(rows(&pinned[1])?[0].2, 3);
    assert_eq!(second.dispatch(&right, 8, 4, &[], 4)?[0], ordinary[1]);
    let right_pinned = second.dispatch(&right, CHANGE_SLOT, 5, &pin, 5)?;
    assert_eq!(rows(&right_pinned[1])?[0].2, 3);
    let unpin = drag(0, 1, (1, 3), (0, 0));
    assert_eq!(
        rows(&first.dispatch(&left, CHANGE_SLOT, 6, &unpin, 6)?[1])?[0].2,
        0
    );
    assert_eq!(rows(&second.dispatch(&right, 8, 6, &[], 6)?[0])?[0].2, 3);
    assert_eq!(left.db.role_at_slot(0)?.id, left_id);
    assert_eq!(right.db.role_at_slot(0)?.id, right_id);
    Ok(())
}
