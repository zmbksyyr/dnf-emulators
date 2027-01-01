use crate::{Packet, a, protocol::quality_box::{USE, Request}};

impl Request {
    pub fn applied(&self, remaining: u32) -> Packet {
        let mut body = vec![1];
        body.extend(self.source_slot.to_le_bytes());
        body.extend(remaining.to_le_bytes());
        body.extend(2u16.to_le_bytes());
        a(USE, body)
    }
}
