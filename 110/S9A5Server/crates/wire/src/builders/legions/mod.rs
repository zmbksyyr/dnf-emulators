use crate::{Packet, a, n, parsers::legions::validate_party, town::map};
use anyhow::{Context, Result};
use game::legions::{Island, Recruitment, Stage};
use resources::{Card, Catalog};

fn write_card(b: &mut [u8], offset: usize, c: Card) {
    b[offset..offset + 2].copy_from_slice(&c.id.to_le_bytes());
    b[offset + 4..offset + 6].copy_from_slice(&c.value.to_le_bytes());
    b[offset + 8] = u8::from(c.tier == 3)
}
pub fn status(i: &Island, c: &Catalog) -> Packet {
    let mut b = [0; 133];
    let state: i32 = match i.stage {
        Stage::Recruiting | Stage::Waiting => 0,
        Stage::Picking => 6,
        Stage::Finished => 5,
        Stage::Cleared if i.phase == 2 => 5,
        _ => 2,
    };
    b[2] = i.selected[i.phase].map_or(255, |v| v.tier);
    b[3..7].copy_from_slice(&state.to_le_bytes());
    b[7] = u8::from(matches!(state, 2 | 6));
    b[11] = i.phase as u8;
    b[15..19].copy_from_slice(&(if state == 2 { i.phase as i32 } else { -1 }).to_le_bytes());
    b[19..23].fill(255);
    for (j, d) in c.dungeons.iter().enumerate() {
        let p = 23 + 12 * j;
        b[p] = j as u8;
        b[p + 4] = if j < i.cleared {
            2
        } else {
            u8::from(j == i.phase && state != 0)
        };
        b[p + 8..p + 12].copy_from_slice(&d.id.to_le_bytes());
        if let Some(card) = i.selected[j] {
            write_card(&mut b, 59 + 10 * j, card)
        }
    }
    for (j, card) in i.choices.iter().enumerate() {
        write_card(&mut b, 89 + 10 * j, *card)
    }
    b[131..133].copy_from_slice(&i.rerolls.to_le_bytes());
    n(2474, b)
}
pub fn card_ack(i: &Island, action: u32, deadline: u64) -> Packet {
    let mut b = [0; 20];
    b[0] = 1;
    b[1..5].copy_from_slice(&action.to_le_bytes());
    b[5..7].copy_from_slice(&i.selected[i.phase].map_or(u16::MAX, |v| v.id).to_le_bytes());
    b[7] = u8::from(i.selected[i.phase].is_some());
    if b[7] == 0 {
        b[12..16].copy_from_slice(&(deadline as u32).to_le_bytes())
    }
    b[16] = u8::from(action == 4);
    b[18..20].copy_from_slice(&i.rerolls.to_le_bytes());
    a(2143, b)
}
pub fn party_header(actor: u16, kind: u8) -> Vec<u8> {
    vec![
        1,
        0,
        15,
        39,
        actor as u8,
        (actor >> 8) as u8,
        1,
        91,
        0,
        kind,
        0,
        0,
    ]
}
pub fn party(actor: u16, saved: Option<&Recruitment>) -> Result<Packet> {
    // 只有未保存招募信息的旧队伍沿用原先的默认显示。
    static LEGACY: Recruitment = Recruitment {
        flags: [1, 1],
        name: Vec::new(),
        settings: [1, 0, 0, 0, 0, 0, 0, 0, 0, 16, 1, 0],
        extra: [0; 8],
    };
    let fields = saved.unwrap_or(&LEGACY);
    validate_party(fields)?;
    let mut out = party_header(actor, 0);
    out.extend(fields.flags);
    if fields.flags[1] == 0 {
        out.extend((fields.name.len() as u32).to_le_bytes());
        out.extend(&fields.name);
    }
    out.push(0);
    out.extend(fields.settings);
    out.extend([0; 14]);
    out.extend(fields.extra);
    out.extend([0; 9]);
    out.extend([1, 0]);
    out.extend(actor.to_le_bytes());
    out.extend([0; 12]);
    out.extend([0; 6]);
    out.push(fields.settings[9]);
    out.extend([0; 8]);
    Ok(n(9, out))
}
pub fn vitals(actor: u16) -> Packet {
    n(153, [1, actor as u8, (actor >> 8) as u8, 100, 0, 0, 0])
}
pub fn room(i: &Island, c: &Catalog) -> Result<Packet> {
    let d = i.dungeon(c);
    let id = d
        .maps
        .iter()
        .find(|m| [m.0, m.1] == i.cell)
        .context("missing map")?
        .2;
    Ok(map(
        id,
        i.cell,
        i.seed,
        (i.cell == d.boss).then_some((i.object, d.monster, d.level)),
    ))
}

pub fn primary(i: &Island) -> Packet {
    let mut primary = vec![0; 4172];
    primary[4160..4168].copy_from_slice(&i.elapsed.saturating_mul(1000).to_le_bytes());
    primary[4168..].fill(1);
    n(2260, primary)
}

pub fn additional() -> Packet {
    let mut additional = vec![0; 2405];
    additional[2401..].fill(1);
    n(2261, additional)
}
