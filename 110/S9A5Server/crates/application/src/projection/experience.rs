use anyhow::{Context, Result};
use game::Role;
use resources::Catalog;
use wire::{Packet, Templates, character};

pub(crate) fn selected(templates: &Templates, role: &Role) -> Result<Vec<Packet>> {
    let mut packets = templates.role_template(role)?.select.clone();
    if role.created {
        let response = packets
            .iter_mut()
            .find(|packet| packet.kind == 1 && packet.id == 4)
            .context("缺少角色选择回执")?;
        character::selection(response, role)?;
        if let Some(story) = packets.iter_mut().find(|packet| packet.id == 1370) {
            character::reset_story(story);
        }
    }
    // 开场引导只由当前角色的持久步骤投影，不能沿用历史选角模板。
    packets.retain(|packet| {
        (packet.kind, packet.id) != (0, wire::NotiPacketType::DUNGEON_AND_LIFE_NPC as u16)
    });
    Ok(packets)
}

pub(crate) fn experience(role: &Role, catalog: &Catalog, leveled_up: bool) -> Result<Vec<Packet>> {
    let mut packets = vec![character::experience(role, catalog)?];
    if leveled_up {
        packets.push(character::skill_book(role, catalog)?);
    }
    Ok(packets)
}
