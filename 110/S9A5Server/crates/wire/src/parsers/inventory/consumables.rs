use crate::{inventory, u16at, u32at};
use anyhow::{Result, ensure};
use game::inventory::Position;

pub struct UseItem {
    pub slot: u16,
    pub(crate) list: u8,
    pub(crate) opaque: u32,
    pub template: u32,
    pub source: Position,
}

impl UseItem {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(
            body.len() == 15 && body[2] == 0 && u32at(body, 11)? == 0,
            "无法识别道具使用请求"
        );
        let slot = u16at(body, 0)?;
        Ok(Self {
            slot,
            list: body[2],
            opaque: u32at(body, 3)?,
            template: u32at(body, 7)?,
            source: inventory::position(body[2], slot)?,
        })
    }
}
