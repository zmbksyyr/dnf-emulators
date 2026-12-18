use crate::protocol::discard::DiscardRequest;
use crate::protocol::{message, var};
use crate::{Packet, a};

impl DiscardRequest {
    pub fn ack(&self) -> Packet {
        let mut payload = vec![8, 0];
        for row in &self.0 {
            let mut entry = vec![8];
            var(&mut entry, u32::from(row.slot));
            entry.push(16);
            var(&mut entry, row.quantity);
            entry.push(24);
            var(&mut entry, row.action);
            message(&mut payload, 18, &entry);
        }
        payload.extend([24, 0]);
        let mut body = vec![1];
        body.extend((payload.len() as u32).to_le_bytes());
        body.extend(payload);
        a(18, body)
    }
}
