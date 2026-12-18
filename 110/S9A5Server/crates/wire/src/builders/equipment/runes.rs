use crate::protocol::runes::{MOUNT, REMOVE, RuneRequest};
use crate::{Packet, a};

impl RuneRequest {
    pub fn ack(&self) -> Packet {
        let mut body = vec![1];
        body.extend(self.wire_socket.to_le_bytes());
        if let Some((_, template)) = self.source {
            body.extend(template.to_le_bytes());
            a(MOUNT, body)
        } else {
            a(REMOVE, body)
        }
    }
}
