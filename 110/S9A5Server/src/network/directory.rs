use anyhow::Result;
use std::net::TcpStream;

#[derive(Clone, Copy)]
pub(super) struct Directory {
    pub(super) ordinary: u16,
    pub(super) island: u16,
}

impl Directory {
    pub(super) fn respond(self, mut io: &TcpStream) -> Result<()> {
        wire::directory::directory(&mut io, "127.0.0.2", self.ordinary, self.island)
    }
}
