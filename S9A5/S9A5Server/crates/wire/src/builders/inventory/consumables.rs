use crate::protocol::consumables::{USE, UseItem};
use crate::{Packet, a};

impl UseItem {
    pub fn ack(&self, accepted: bool) -> Packet {
        let mut body = vec![u8::from(accepted)];
        body.extend(if accepted { self.slot } else { 123 }.to_le_bytes());
        body.push(self.list);
        body.extend(self.opaque.to_le_bytes());
        body.extend(self.template.to_le_bytes());
        a(USE, body)
    }
}
