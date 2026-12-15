use crate::{inventory, u16at, u32at};
use anyhow::{Result, ensure};
use game::inventory::Position;

pub struct Request {
    pub source: Position,
    pub target: Position,
    pub source_slot: u16,
    pub target_list: u8,
    pub target_slot: u16,
}

impl Request {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(
            body.len() == 10 && body[0] == 0 && matches!(body[3], 0 | 3) && u32at(body, 6)? == 0,
            "普通宝珠附魔请求无效"
        );
        let source_slot = u16at(body, 1)?;
        let target_slot = u16at(body, 4)?;
        Ok(Self {
            source: inventory::position(0, source_slot)?,
            target: inventory::position(body[3], target_slot)?,
            source_slot,
            target_list: body[3],
            target_slot,
        })
    }
}
