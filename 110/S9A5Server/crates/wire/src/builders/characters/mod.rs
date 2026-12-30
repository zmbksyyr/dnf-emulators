use crate::{
    Packet, Templates, a,
    character::{CREATE, DELETE, name_bytes},
    n, u16at, u32at,
};
use anyhow::{Context, Result, ensure};
use game::Role;
use resources::Catalog;

pub fn roster<'a>(
    t: &Templates,
    roles: impl ExactSizeIterator<Item = (u16, &'a Role, u32, u8)>,
) -> Result<Packet> {
    let source = &t.roster;
    let mut known = std::collections::BTreeMap::new();
    let mut pos = 15;
    for _ in 0..u16at(source, 13)? {
        let end = pos + 6 + u32at(source, pos + 2)? as usize;
        let id = u16::try_from(u32at(source, end + 8)?)?;
        let row = source.get(pos..end + 99).context("角色资料行不完整")?;
        ensure!(
            known.insert(id, (row, end - pos)).is_none(),
            "角色资料编号重复"
        );
        pos = end + 99;
    }
    let mut b = source[..15].to_vec();
    let count = u16::try_from(roles.len())?.to_le_bytes();
    b[7..9].copy_from_slice(&count);
    b[13..15].copy_from_slice(&count);
    for (slot, role, fame, showcase) in roles {
        b.extend(slot.to_le_bytes());
        let name = name_bytes(&role.name)?;
        b.extend((name.len() as u32).to_le_bytes());
        b.extend(name);
        let detail = b.len();
        if role.created {
            b.extend([0; 99]);
        } else {
            let &(row, header_len) = known.get(&role.id).context("缺少角色名册投影资料")?;
            b.extend_from_slice(&row[header_len..]);
        }
        b[detail + 2] = role.job;
        b[detail + 3] = role.grow | (role.stage << 4);
        b[detail + 4] = role.level;
        b[detail + 8..detail + 12].copy_from_slice(&u32::from(role.id).to_le_bytes());
        b[detail + 83] = showcase;
        b[detail + 86..detail + 90].copy_from_slice(&fame.to_le_bytes());
    }
    b.extend_from_slice(&source[pos..]);
    Ok(n(2, b))
}
pub fn created(slot: u16, role: &Role) -> Result<Packet> {
    let name = name_bytes(&role.name)?;
    let mut body = vec![1];
    body.extend(slot.to_le_bytes());
    body.extend((name.len() as u32).to_le_bytes());
    body.extend(name);
    Ok(a(CREATE, body))
}

pub fn deleted(slot: u16) -> Packet {
    let [lo, hi] = slot.to_le_bytes();
    a(DELETE, [1, 0, lo, hi])
}

pub fn selection(packet: &mut Packet, role: &Role) -> Result<()> {
    packet
        .body
        .get_mut(9..13)
        .context("角色选择回执长度不符")?
        .copy_from_slice(&u32::from(role.id).to_le_bytes());
    if role.pending_tutorial.is_some() {
        // ACK4 carries the template's one completed guide flag at this offset.
        ensure!(
            packet.body.get(227..229) == Some(&[1, 31]),
            "角色选择回执缺少教程完成表"
        );
        packet.body[227] = 0;
        packet.body.remove(228);
    }

    Ok(())
}
pub fn story_digest(level: u8) -> Packet {
    n(crate::NotiPacketType::STORY_DIGEST_INFO as u16, u32::from(level).to_le_bytes())
}

pub fn experience(role: &Role, catalog: &Catalog) -> Result<Packet> {
    let mut body = [0; 91];
    let (sp, tp) = role.points(catalog)?;
    body[0] = role.level;
    body[1..9].copy_from_slice(&role.cumulative_experience(catalog)?.to_le_bytes());
    let total_sp = role.total_sp(catalog)?.clamp(0, i32::from(u16::MAX)) as u16;
    for (offset, value) in [(13, sp), (15, total_sp), (17, tp), (19, tp)] {
        body[offset..offset + 2].copy_from_slice(&value.to_le_bytes());
    }

    Ok(n(37, body))
}
pub use crate::builders::skills::book as skill_book;

pub fn fame(character: u16, value: u32) -> Packet {
    let mut body = u32::from(character).to_le_bytes().to_vec();
    body.extend(value.to_le_bytes());
    body.extend(value.to_le_bytes());
    n(2265, body)
}

pub fn project_fame(packet: &mut Packet, value: u32) -> Result<()> {
    let body = &mut packet.body;
    let offset = match (packet.kind, packet.id, body.first()) {
        (0, 2, Some(0)) => 151,
        (0, 2, Some(1)) => 26,
        _ => return Ok(()),
    };
    body.get_mut(offset..offset + 4)
        .context("缺少角色名望字段")?
        .copy_from_slice(&value.to_le_bytes());
    Ok(())
}
