use crate::{App, session::Session};
use anyhow::{Context, Result};
use game::inventory::Assets;
use wire::{Packet, character, equipment};

impl App {
    pub(crate) fn equipment_actors(
        &self,
        session: &Session,
        assets: &Assets,
        fame: u32,
    ) -> Result<Vec<Packet>> {
        let character = session.selected.context("缺少装备角色")?;
        let fame = fame.max(session.epic_fame_floor);
        let mut actors = session.town_actors(&self.resources.catalog, &self.wire)?;
        for actor in &mut actors {
            equipment::project_actor(actor, character, assets, &self.resources.items)?;
            character::project_fame(actor, fame)?;
        }
        actors.push(character::fame(character, fame));
        Ok(actors)
    }

    pub(crate) fn main_bag_packet(&self, role: &game::Role, assets: &Assets) -> Result<Packet> {
        wire::inventory::main_inventory(
            self.main_bag_template_for(role)?,
            assets,
            &self.resources.items,
        )
    }

    pub(crate) fn main_bag_template_for(&self, role: &game::Role) -> Result<&[u8]> {
        self.wire
            .role_template(role)?
            .town
            .iter()
            .find(|p| p.id == 13 && p.body.first() == Some(&0))
            .map(|packet| packet.body.as_slice())
            .context("缺少主背包基础包")
    }
}
