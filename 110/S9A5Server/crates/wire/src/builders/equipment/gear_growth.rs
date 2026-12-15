use crate::protocol::gear_growth::{GROW, Request};
use crate::{Packet, a, inventory};
use anyhow::Result;
use game::inventory::Assets;
use resources::items::ItemCatalog;

impl Request {
    pub fn slot_update(&self, assets: &Assets, items: &ItemCatalog) -> Result<Packet> {
        inventory::slot_update(self.list, self.slot, self.target, assets, items)
    }
}

pub fn applied(animation: u32, super_success: bool) -> Packet {
    let mut body = vec![1];
    body.extend(animation.to_le_bytes());
    body.push(u8::from(super_success));
    a(GROW, body)
}
