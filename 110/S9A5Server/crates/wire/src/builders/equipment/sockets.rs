use crate::protocol::sockets::{Inlay, Open};
use crate::{Packet, a};
use game::inventory::Assets;

impl Open {
    pub fn ack(&self) -> Packet {
        let mut reply = vec![1];
        reply.extend(self.target_slot.to_le_bytes());
        reply.extend(self.source_slot.to_le_bytes());
        a(self.opcode, reply)
    }
}

impl Inlay {
    pub fn applied(&self, assets: &Assets) -> Packet {
        let mut reply = vec![1, self.sources.len() as u8];
        for (&slot, position) in &self.sources {
            reply.extend(slot.to_le_bytes());
            let quantity = assets
                .items
                .iter()
                .find(|item| &item.position == position)
                .map_or(0, |item| item.quantity);
            reply.extend(quantity.to_le_bytes());
        }
        a(self.opcode, reply)
    }
}
