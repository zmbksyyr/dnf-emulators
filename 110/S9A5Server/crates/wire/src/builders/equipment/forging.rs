use crate::protocol::forging::{FORGE, Request};
use crate::{Packet, a};
use game::equipment::EnhancementResult;

impl Request {
    pub fn applied(&self, result: EnhancementResult) -> Packet {
        let mut body = [0; 13];
        body[0] = 1;
        body[1..3].copy_from_slice(&self.source_slot.to_le_bytes());
        body[3..7].copy_from_slice(&result.remaining.to_le_bytes());
        body[7] = result.previous;
        body[8] = u8::from(result.level == result.previous);
        body[9] = result.level;
        body[10] = self.target_list;
        body[11..13].copy_from_slice(&self.target_slot.to_le_bytes());
        a(FORGE, body)
    }
}
