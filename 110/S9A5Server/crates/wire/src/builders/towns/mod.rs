use crate::{
    Packet, a, character, n,
    parsers::towns,
    protocol::{message, var},
    town::Location,
    u32at,
};
use anyhow::{Result, ensure};
use game::Role;
use resources::Catalog;

impl Location {
    fn area(self, id: u16) -> Vec<u8> {
        let mut area = id.to_le_bytes().to_vec();
        area.extend(self.town.to_le_bytes());
        area.extend(self.area.to_le_bytes());
        area.extend(self.x.to_le_bytes());
        area.extend(self.y.to_le_bytes());
        area.extend([self.movement, 1]);
        area
    }

    pub fn area_update(self, id: u16) -> Packet {
        n(23, self.area(id))
    }

    pub fn users(self, id: u16) -> Packet {
        let area = self.area(id);
        let mut users = area[2..10].to_vec();
        users.extend([1, 0]);
        users.extend(id.to_le_bytes());
        users.extend(&area[10..]);
        users.push(1);
        n(24, users)
    }
}

pub fn travel(op: u16, body: &[u8]) -> Result<(Location, Packet)> {
    let loc = towns::destination(op, body)?;
    let ack = match op {
        36 => a(op, [1]),
        _ => a(op, [1, 0, 0, 0, 0, 0, 0, if op == 237 { 4 } else { 0 }]),
    };
    Ok((loc, ack))
}

fn stackable_action_ack(request: &[u8], mut body: Vec<u8>) -> Packet {
    body.extend_from_slice(request.get(..3).unwrap_or(&[0; 3]));
    body.extend_from_slice(request.get(7..11).unwrap_or(&[0; 4]));
    a(507, body)
}

pub fn stackable_action_success(request: &[u8]) -> Packet {
    stackable_action_ack(request, vec![1])
}

pub fn stackable_action_failure(request: &[u8], error: u16) -> Packet {
    let [lo, hi] = error.to_le_bytes();
    stackable_action_ack(request, vec![0, lo, hi])
}

pub use crate::builders::accounts::{event, server_time};

pub fn permission(c: &Catalog, island: bool) -> Packet {
    let mut b = vec![1, 0];
    b.extend(5000u32.to_le_bytes());
    b.push(0);
    if island {
        for d in &c.dungeons {
            b[0] += 1;
            b.extend(d.id.to_le_bytes());
            b.push(4)
        }
    }
    n(5, b)
}
pub fn scene(id: u16, state: u8) -> Packet {
    n(3, [1, id as u8, (id >> 8) as u8, state])
}

pub fn begin_loading() -> Packet {
    n(26, [0])
}
pub fn end_loading() -> Packet {
    n(27, [0; 45])
}

pub fn actor(packet: &mut Packet, r: &Role, c: &Catalog, channel: u8) -> Result<()> {
    character::project_fame(packet, r.fame_floor(c))?;
    let b = &mut packet.body;
    b[4] = channel;
    let job = r.career(c)?;
    match b[0] {
        0 => {
            let end = 221 + u32at(b, 217)? as usize;
            ensure!(end + 3 <= b.len(), "角色名称或职业字段不完整");
            let name = character::name_bytes(&r.name)?;
            // Only legacy rows carried a second, fixed-width copy of the name.
            b[44..61].fill(0);
            if !r.created && name.len() <= 16 {
                b[44..44 + name.len()].copy_from_slice(&name);
            }
            b[215..217].copy_from_slice(&r.id.to_le_bytes());
            b[217..221].copy_from_slice(&(name.len() as u32).to_le_bytes());
            let at = 221 + name.len();
            b.splice(221..end, name);
            b[at] = r.job;
            b[at + 1] = r.grow | (r.stage << 4);
            b[at + 2] = r.level;
        }
        1 => {
            if r.created {
                b[242..244].copy_from_slice(&r.id.to_le_bytes());
            }
            b[324..328].copy_from_slice(&(job.speeds[0] as u32).to_le_bytes());
            for (offset, i) in [(328, 1), (330, 2), (334, 3)] {
                b[offset..offset + 2].copy_from_slice(&(job.speeds[i] as u16).to_le_bytes());
            }
        }
        _ => (),
    }
    Ok(())
}

pub fn spawn(packet: &mut Packet, id: u16, loc: Location) -> Result<()> {
    ensure!(packet.body.len() >= 6, "城镇落点长度无效");
    packet.body[..2].copy_from_slice(&id.to_le_bytes());
    packet.body[2..4].copy_from_slice(&loc.x.to_le_bytes());
    packet.body[4..6].copy_from_slice(&loc.y.to_le_bytes());
    Ok(())
}
pub fn map(room: u32, cell: [u8; 2], seed: u32, boss: Option<(u16, u32, u8)>) -> Packet {
    let mut b = vec![0; 41 + usize::from(boss.is_some()) * 22];
    b[..2].copy_from_slice(&cell);
    b[3..7].copy_from_slice(&seed.to_le_bytes());
    b[17..25].fill(255);
    b[31] = 1;
    b[32..36].copy_from_slice(&room.to_le_bytes());
    if let Some((key, m, l)) = boss {
        b[36] = 1;
        b[43..45].copy_from_slice(&key.to_le_bytes());
        b[45..49].copy_from_slice(&m.to_le_bytes());
        b[49] = l;
        b[50] = 3;
        b[53] = 255
    }
    *b.last_mut().unwrap() = 255;
    n(29, b)
}
pub fn dungeon(id: u32, cell: [u8; 2], difficulty: u8) -> Packet {
    let mut b = [0; 41];
    b[..4].copy_from_slice(&id.to_le_bytes());
    b[4] = difficulty;
    b[8..10].copy_from_slice(&cell);
    b[10..12].fill(255);
    b[19..23].fill(255);
    b[30] = difficulty;
    n(28, b)
}

pub fn crystals(b: &[u8]) -> Result<Packet> {
    let mut payload = vec![8, 0];
    for (slot, ty) in towns::crystal_rows(b)? {
        let mut ack = vec![8];
        var(&mut ack, slot);
        ack.extend([16, 0, 24, ty]);
        message(&mut payload, 18, &ack);
    }
    payload.extend([24, 0]);
    let mut out = vec![1];
    out.extend((payload.len() as u32).to_le_bytes());
    out.extend(payload);
    Ok(a(18, out))
}
