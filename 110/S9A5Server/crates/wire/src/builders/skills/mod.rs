use crate::{
    Packet, a, n,
    protocol::{message, var},
};
use anyhow::{Context, Result};
use game::Role;
use resources::Catalog;

pub fn switch_selection(selected: Option<u16>) -> Vec<Packet> {
    let mut list = Vec::with_capacity(191);
    list.push(38);
    for part in 0..38 {
        list.extend([0, part, 50, 255, 255]);
    }
    let mut selection = vec![0, 0];
    selection.extend_from_slice(&list);
    let mut packets = vec![
        a(crate::CmdPacketType::SKILL_SWITCH_INVENTORY as u16,
            if selected.is_some() { vec![1] } else { vec![0, 0, 0] }),
        n(crate::NotiPacketType::SKILL_SWITCH_INVENTORY_ALLDATA as u16, selection.clone()),
    ];
    if let Some(skill) = selected {
        selection[..2].copy_from_slice(&skill.to_le_bytes());
        packets.push(n(crate::NotiPacketType::SKILL_SWITCH_INVENTORY_ALLDATA as u16, selection));
    }
    packets.push(n(crate::NotiPacketType::SKILL_SWITCH_INVENTORY as u16, list));
    packets
}

pub fn book(r: &Role, c: &Catalog) -> Result<Packet> {
    let (sp, tp) = r.points(c)?;
    let mut page = vec![8];
    var(&mut page, sp.into());
    page.push(16);
    var(&mut page, tp.into());
    let mut passive_page = page.clone();
    let career = r.career(c)?;
    for s in &r.skills {
        let mut row = vec![8];
        var(&mut row, s.slot.into());
        row.push(16);
        var(&mut row, s.id.into());
        row.push(24);
        var(&mut row, s.level.into());
        message(&mut passive_page, 26, &row);
        let definition = career
            .skills
            .get(&s.id)
            .context("missing skill definition")?;
        let keys = r.custom_skill_command(definition).unwrap_or(&definition.command);
        if !keys.is_empty() {
            message(&mut row, 34, keys)
        }
        message(&mut page, 26, &row)
    }
    let mut pages = vec![];
    message(&mut pages, 18, &page);
    message(&mut pages, 18, &passive_page);
    let mut b = (pages.len() as u32).to_le_bytes().to_vec();
    b.extend(pages);
    Ok(n(19, b))
}

/// 确认当前完整的稀疏指令覆盖，顺序按技能编号。
pub fn command_ack(r: &Role, c: &Catalog) -> Result<Packet> {
    let career = r.career(c)?;
    let mut body = vec![1, 0];
    let mut count = 0usize;
    for id in r.skill_commands.keys() {
        let Some(keys) = career.skills.get(id).and_then(|definition| r.custom_skill_command(definition)) else {
            continue;
        };
        body.extend(id.to_le_bytes());
        body.push(keys.len().try_into()?);
        body.extend(keys);
        count += 1;
    }
    body[1] = count.try_into()?;
    Ok(a(crate::CmdPacketType::SKILL_COMMAND_CUSTOMIZING as u16, body))
}

pub fn moved(from: u8, to: u8) -> Packet {
    a(28, [1, 0, from, to])
}

pub fn reset_done() -> Packet {
    a(crate::character::SKILL_INIT, [1, 0, 1])
}

pub fn shortcut_refreshed() -> Packet {
    a(crate::character::SKILL_QUICK_SLOT_SORT, [1, 0, 0, 0, 0])
}

pub fn learned(r: &Role, c: &Catalog, changes: &[(u16, i16)], batch: bool) -> Result<Packet> {
    let (sp, tp) = r.points(c)?;
    let mut ack = vec![1, 0];
    ack.extend(sp.to_le_bytes());
    ack.extend(tp.to_le_bytes());
    ack.push(changes.len().try_into()?);
    for &(id, _) in changes {
        let row = r
            .skills
            .iter()
            .find(|s| s.id == id)
            .context("missing skill")?;
        ack.push(row.slot.try_into()?);
        ack.extend(id.to_le_bytes());
        ack.extend([row.level, 0])
    }
    ack.push(u8::from(batch));
    Ok(a(29, ack))
}
