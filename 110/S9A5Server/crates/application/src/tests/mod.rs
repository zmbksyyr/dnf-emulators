mod accounts;
mod auction;
mod characters;
mod collection_box;
mod consumables;
mod dungeons;
mod equipment;
mod gift_boxes;
mod exchange;
mod guilds;
mod inventory;
mod legions;
mod mail;
mod mainline;
mod parties;
mod player_mail;
mod settings;
mod shared_materials;
mod skills;
mod social;
mod support;
mod towns;
mod trade_locks;
mod workflows;

use crate::App;
use crate::session::Session;
use game::{Repository, legions::Stage};
pub(crate) use legions::enter_dusky_island_on_highest_tier;
use std::io::Cursor;
use std::path::Path;
use wire::Packet;
fn app() -> App {
    App::fixture(Path::new(":memory:"), None).unwrap()
}
fn dispatch(app: &App, s: &mut Session, op: u16, b: &[u8]) -> Vec<Packet> {
    app.dispatch(s, op, b, 1_800_000_000)
        .unwrap_or_else(|e| panic!("C{op}: {e}"))
}
pub(crate) fn login(app: &App, ch: u8, slot: u16) -> (Session, Vec<Packet>) {
    let mut s = Session::new(ch, if ch == 91 { 33104 } else { 33102 });
    let v = dispatch(app, &mut s, 1, b"\x05\0\0\x0010001");
    assert_eq!(
        v.iter().map(|p| p.id).collect::<Vec<_>>(),
        [108, 1, 845, 1960]
    );
    assert_eq!(wire::u32at(&v[3].body, 1).unwrap(), 1_800_000_000);
    assert_eq!(wire::u32at(&v[1].body, 22).unwrap(), u32::from(s.port));
    dispatch(app, &mut s, 8, &[]);
    let selected = dispatch(app, &mut s, 4, &slot.to_le_bytes());
    assert_eq!(
        selected.iter().find(|p| p.id == 1370).unwrap().body,
        u32::from(s.role.as_ref().unwrap().story_digest_level.unwrap_or(0)).to_le_bytes()
    );
    let v = dispatch(app, &mut s, 666, &[]);
    (s, v)
}
fn request_frame(op: u16, seq: u16, body: &[u8]) -> Vec<u8> {
    let mut frame = vec![1];
    frame.extend(op.to_le_bytes());
    frame.extend((13 + body.len() as u32).to_le_bytes());
    frame.extend([0; 4]);
    frame.extend(seq.to_le_bytes());
    frame.extend(body);
    let checksum = wire::crc(&frame[11..]);
    frame[7..11].copy_from_slice(&checksum.to_le_bytes());
    frame
}
