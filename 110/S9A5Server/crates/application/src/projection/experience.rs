use anyhow::{Context, Result};
use game::Role;
use resources::Catalog;
use wire::{Packet, Templates, character};

pub(crate) fn selected(templates: &Templates, role: &Role) -> Result<Vec<Packet>> {
    let mut packets = templates.role_template(role)?.select.clone();
    packets.retain(|packet| {
        packet.kind != 0
            || ![
                1370,
                wire::NotiPacketType::OFFER_SKILL_GUIDE as u16,
                wire::NotiPacketType::SYNOPSIS_TABLE_INFO as u16,
                wire::NotiPacketType::DUNGEON_AND_LIFE_NPC as u16,
            ].contains(&packet.id)
    });
    if role.created {
        let response = packets
            .iter_mut()
            .find(|packet| packet.kind == 1 && packet.id == 4)
            .context("缺少角色选择回执")?;
        character::selection(response, role)?;
    }
    packets.push(character::story_digest(role.story_digest_level.unwrap_or(0)));
    Ok(packets)
}

pub(crate) fn experience(role: &Role, catalog: &Catalog, leveled_up: bool) -> Result<Vec<Packet>> {
    let mut packets = vec![character::experience(role, catalog)?];
    if leveled_up {
        packets.push(character::skill_book(role, catalog)?);
    }
    Ok(packets)
}
