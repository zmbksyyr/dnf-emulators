use crate::protocol::dimensional::{INVEST, Request};
use crate::{Packet, a};

impl Request {
    pub fn applied(&self, attribute: u8, remaining: u32) -> Packet {
        let mut body = [0; 17];
        body[0] = 1;
        body[1] = u8::from(self.invest.change);
        body[2..4].copy_from_slice(&self.source_slot.to_le_bytes());
        body[4..8].copy_from_slice(&remaining.to_le_bytes());
        body[12..14].copy_from_slice(&self.target_slot.to_le_bytes());
        body[14] = attribute;
        a(INVEST, body)
    }
}
