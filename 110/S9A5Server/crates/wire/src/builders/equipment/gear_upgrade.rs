use crate::protocol::gear_upgrade::{Request, UPGRADE};
use crate::{Packet, a, inventory};
use anyhow::Result;
use game::inventory::Assets;
use resources::items::ItemCatalog;

impl Request {
    pub fn applied(&self, template: u32) -> Packet {
        let mut body = vec![1];
        body.extend(self.slot.to_le_bytes());
        body.extend(template.to_le_bytes());
        a(UPGRADE, body)
    }

    pub fn target_update(&self, assets: &Assets, items: &ItemCatalog) -> Result<Packet> {
        inventory::slot_update(self.list, self.slot, self.target, assets, items)
    }
}
