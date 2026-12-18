use crate::protocol::sorting::{InventorySort, LOCK, SortLock, UNLOCK};
use crate::protocol::var;
use crate::{Packet, a, inventory};
use anyhow::Result;
use game::inventory::Assets;
use resources::items::ItemCatalog;

impl SortLock {
    pub fn acknowledgment(&self, locked: bool) -> Packet {
        let [lo, hi] = self.slot.to_le_bytes();
        a(if locked { LOCK } else { UNLOCK }, [1, self.list, lo, hi])
    }

    pub fn restore(&self, assets: &Assets) -> Option<Packet> {
        assets
            .items
            .iter()
            .find(|item| item.position == self.position)
            .map(|item| self.acknowledgment(item.sort_locked))
    }
}

impl InventorySort {
    pub fn snapshot(&self, base: &[u8], assets: &Assets, catalog: &ItemCatalog) -> Result<Packet> {
        match self.list {
            2 => Ok(inventory::warehouse(assets, catalog)),
            12 => inventory::account_warehouse(assets, catalog),
            _ => inventory::main_inventory(base, assets, catalog),
        }
    }

    pub fn acknowledgment(&self) -> Packet {
        acknowledgment(self.list, true)
    }
}

pub fn acknowledgment(list: u8, success: bool) -> Packet {
    let mut body = vec![u8::from(success)];
    if !success {
        body.extend(4u16.to_le_bytes());
    }
    let mut payload = vec![8];
    var(&mut payload, list.into());
    body.extend((payload.len() as u32).to_le_bytes());
    body.extend(payload);
    a(20, body)
}
