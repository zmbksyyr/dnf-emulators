use crate::protocol::fusion::{Endpoint, FUSE, FusionRequest, SEPARATE, SeparationRequest};
use crate::{Packet, a, inventory};
use anyhow::{Context, Result};
use game::inventory::{Assets, Position};
use resources::items::ItemCatalog;

impl Endpoint {
    fn append(&self, body: &mut Vec<u8>) {
        body.extend(self.slot.to_le_bytes());
        body.extend(self.template.to_le_bytes());
        body.push(self.list);
    }

    pub fn slot_update(&self, assets: &Assets, items: &ItemCatalog) -> Result<Packet> {
        inventory::slot_update(self.list, self.slot, self.position, assets, items)
    }
}

impl FusionRequest {
    pub fn applied(&self) -> Packet {
        let mut body = vec![1];
        self.target.append(&mut body);
        body.push(0);
        a(FUSE, body)
    }
}

impl SeparationRequest {
    pub fn returned(position: Position, assets: &Assets, items: &ItemCatalog) -> Result<Endpoint> {
        let item = assets
            .items
            .iter()
            .find(|item| item.position == position)
            .context("缺少装备分离返物")?;
        let slot = inventory::client_bag_slot(item).context("装备分离返物槽不可投影")?;
        let template = items
            .get(item.template)?
            .client_equipment
            .context("分离装备缺少客户端模板")?
            .template;
        Ok(Endpoint {
            list: 0,
            slot,
            position,
            template,
        })
    }

    pub fn applied(&self, returned: &Endpoint) -> Packet {
        let mut body = vec![1];
        self.target.append(&mut body);
        body.extend(returned.slot.to_le_bytes());
        body.extend(returned.template.to_le_bytes());
        body.push(0);
        a(SEPARATE, body)
    }
}

pub fn failed(command: u16, error: u16) -> Packet {
    let [low, high] = error.to_le_bytes();
    a(command, [0, low, high, 0])
}
