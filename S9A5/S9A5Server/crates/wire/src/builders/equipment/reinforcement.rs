use crate::protocol::reinforcement::{Request, USE_TICKET};
use crate::{Packet, a};
use game::equipment::EnhancementResult;

impl Request {
    pub fn applied(&self, result: EnhancementResult, ticket: bool) -> Packet {
        let mut body = vec![0; 37 + usize::from(result.destroyed)];
        body[0] = 1;
        body[1] = u8::from(self.amplify);
        body[2..4].copy_from_slice(&self.source_slot.to_le_bytes());
        body[4..8].copy_from_slice(&result.remaining.to_le_bytes());
        let guard = result
            .protection
            .map_or(u16::MAX, |position| position.slot + 1);
        body[8..10].copy_from_slice(&guard.to_le_bytes());
        body[10] = u8::from(ticket);
        body[11] = result.previous;
        body[12] = if result.destroyed {
            3
        } else if result.level < result.previous {
            2
        } else {
            u8::from(result.level == result.previous)
        };
        body[13] = result.level;
        body[14] = self.target_list;
        body[15..17].copy_from_slice(&self.target_slot.to_le_bytes());
        body[17..19].fill(255);
        let tail_slot = if result.destroyed { 20 } else { 19 };
        body[tail_slot..tail_slot + 2].fill(255);
        a(USE_TICKET, body)
    }
}
