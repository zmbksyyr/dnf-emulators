use crate::{inventory, u16at, u32at};
use anyhow::{Result, ensure};
use game::inventory::{Container, Position};

pub struct Request {
    pub source: Position,
    pub target: Position,
    pub template: u32,
    pub using_ticket: bool,
    pub(crate) source_slot: u16,
    pub(crate) target_list: u8,
    pub(crate) target_slot: u16,
}

impl Request {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(
            body.len() >= 14 && matches!(body[0], 0 | 3),
            "锻造目标分区无效"
        );
        let length = u32at(body, 9)? as usize;
        let mode = body[body.len() - 1];
        ensure!(
            body.len() - 14 == length && mode <= 2,
            "锻造请求长度或方式无效"
        );
        let source_slot = u16at(body, 7)?;
        let source = inventory::position(0, source_slot)?;
        let target_list = body[0];
        let target_slot = u16at(body, 1)?;
        let target = inventory::position(target_list, target_slot)?;
        ensure!(
            source.container == Container::Bag && source != target,
            "锻造材料槽无效"
        );
        Ok(Self {
            source,
            target,
            template: u32at(body, 3)?,
            // 两个参考端使用不同的固定券标志，实际来源仍须为固定锻造券。
            using_ticket: mode != 0,
            source_slot,
            target_list,
            target_slot,
        })
    }
}
