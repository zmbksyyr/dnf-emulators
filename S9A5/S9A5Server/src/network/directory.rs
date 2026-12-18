use anyhow::Result;
use application::Config;
use std::net::TcpStream;

#[derive(Clone, Copy)]
pub(super) struct Directory {
    ordinary: u16,
    island: u16,
}

impl Directory {
    pub(super) fn new(config: &Config) -> Self {
        Self {
            ordinary: config.ordinary,
            island: config.island,
        }
    }

    pub(super) fn respond(self, mut io: &TcpStream) -> Result<()> {
        wire::directory::directory(&mut io, "127.0.0.2", self.ordinary, self.island)
    }
}
