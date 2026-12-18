use crate::protocol::runes::{MOUNT, REMOVE};
use crate::{u16at, u32at};
use anyhow::{Result, ensure};

pub struct RuneRequest {
    pub(crate) wire_socket: u16,
    pub(crate) source: Option<(u8, u32)>,
}

impl RuneRequest {
    pub fn parse(opcode: u16, body: &[u8]) -> Result<Self> {
        let socket = u16at(body, 0)?;
        ensure!((320..=328).contains(&socket), "符文装配槽无效");
        let source = match opcode {
            MOUNT if body.len() == 8 => {
                let slot = u16at(body, 2)?;
                ensure!((80..=319).contains(&slot), "符文背包槽无效");
                Some(((slot - 80) as u8, u32at(body, 4)?))
            }
            REMOVE if body.len() == 2 => None,
            _ => anyhow::bail!("符文操作长度错误"),
        };
        Ok(Self {
            wire_socket: socket,
            source,
        })
    }

    pub fn socket(&self) -> u8 {
        (self.wire_socket - 320) as u8
    }

    pub fn source(&self) -> Option<(u8, u32)> {
        self.source
    }
}
