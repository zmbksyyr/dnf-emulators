use crate::{inventory, u16at, u32at};
use anyhow::{Result, ensure};
use game::equipment::DimensionalInvest;

pub struct Request {
    pub invest: DimensionalInvest,
    pub(crate) source_slot: u16,
    pub(crate) target_slot: u16,
}

impl Request {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(
            body.len() == 18 && u32at(body, 0)? == 0 && matches!(body[4], 0 | 1),
            "背包异次元属性请求无效"
        );
        let target_slot = u16at(body, 5)?;
        let source_slot = u16at(body, 11)?;
        Ok(Self {
            invest: DimensionalInvest {
                source: inventory::position(0, source_slot)?,
                source_template: u32at(body, 13)?,
                target: inventory::position(0, target_slot)?,
                target_template: u32at(body, 7)?,
                attribute: body[17],
                change: body[4] == 1,
            },
            source_slot,
            target_slot,
        })
    }
}
