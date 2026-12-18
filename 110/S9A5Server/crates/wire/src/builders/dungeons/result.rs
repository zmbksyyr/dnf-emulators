use crate::{Packet, a, n};

pub fn elapsed(started: u64, cleared: u64) -> Packet {
    let mut info = [0; 9];
    let elapsed = cleared.saturating_sub(started).saturating_mul(1000);
    info[1..5].copy_from_slice(&(elapsed.min(i32::MAX as u64) as u32).to_le_bytes());
    n(34, info)
}

pub fn accepted() -> Packet {
    a(46, [1])
}

pub fn rewards() -> Packet {
    // The client reads 257 bytes with every item, monster experience and card list empty.
    n(35, [0; 257])
}

pub fn card_ack(op: u16, success: bool) -> Packet {
    let mut body = if success { vec![1] } else { vec![0, 19, 0] };
    // Both ACK handlers consume their result rows on failure too.
    match op {
        70 => body.extend([u8::MAX; 16]),
        71 => {
            for _ in 0..8 {
                body.extend([u8::MAX, u8::MAX, 0, 0]);
            }
        }
        _ => unreachable!(),
    }
    a(op, body)
}
