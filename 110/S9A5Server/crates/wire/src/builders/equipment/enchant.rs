use crate::protocol::enchant::{APPLY_BEAD, Request};
use crate::{Packet, a};

impl Request {
    pub fn applied(&self) -> Packet {
        let [low, high] = self.target_slot.to_le_bytes();
        a(APPLY_BEAD, [1, self.target_list, low, high])
    }
}
