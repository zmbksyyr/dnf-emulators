use crate::{App, session::Session};
use anyhow::{Context, Result};
use game::inventory::Assets;
use wire::{Packet, character, equipment};

impl App {
    pub(crate) fn unique_avatar_shape(&self, session: &Session, assets: &Assets) -> [u8; 2] {
        let Some(set) = session
            .role
            .as_ref()
            .and_then(|role| assets.unique_avatar_set(&self.resources.items, role))
        else {
            return [0, 0];
        };
        let action = session
            .unique_avatar_action
            .filter(|&(active, _)| active == set)
            .map_or(1, |(_, action)| action);
        [action, set.type_id]
    }

    pub(crate) fn unique_avatar_actor(
        &self,
        session: &Session,
        assets: &Assets,
        fame: u32,
    ) -> Result<Packet> {
        self.equipment_actors(session, assets, fame)?
            .into_iter()
            .find(|packet| (packet.kind, packet.id, packet.body.first()) == (0, 2, Some(&0)))
            .context("缺少神器装扮外观投影")
    }

    pub(crate) fn equipment_actors(
        &self,
        session: &Session,
        assets: &Assets,
        fame: u32,
    ) -> Result<Vec<Packet>> {
        let character = session.selected.context("缺少装备角色")?;
        let fame = fame.max(session.epic_fame_floor);
        let mut actors = session.town_actors(&self.resources.catalog, &self.wire)?;
        let shape = self.unique_avatar_shape(session, assets);
        for actor in &mut actors {
            equipment::project_actor(actor, character, assets, &self.resources.items)?;
            equipment::project_unique_avatar(actor, shape)?;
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
