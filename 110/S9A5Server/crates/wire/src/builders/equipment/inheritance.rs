use crate::protocol::inheritance::{INHERIT, Request};
use crate::{Packet, a};

impl Request {
    pub fn applied(&self) -> Packet {
        let mut body = vec![1];
        for (list, slot, template) in [
            (self.source_list, self.source_slot, self.source_template),
            (self.target_list, self.target_slot, self.target_template),
        ] {
            body.extend(slot.to_le_bytes());
            body.extend(template.to_le_bytes());
            body.push(list);
        }
        a(INHERIT, body)
    }
}
