use crate::{inventory, u16at, u32at};
use anyhow::{Result, ensure};
use game::inventory::{Container, Position};

pub struct Request {
    pub source: Position,
    pub target: Position,
    pub source_template: u32,
    pub target_template: u32,
    pub currency: u32,
    pub source_slot: u16,
    pub target_slot: u16,
    pub source_list: u8,
    pub target_list: u8,
}

impl Request {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(
            body.len() == 23
                && body[22] == 0
                && u32at(body, 12)? == u32::MAX
                && matches!(body[20], 0 | 3)
                && matches!(body[21], 0 | 3),
            "NPC 继承请求参数无效"
        );
        let source_slot = u16at(body, 0)?;
        let target_slot = u16at(body, 6)?;
        let source_list = body[20];
        let target_list = body[21];
        let source = inventory::position(source_list, source_slot)?;
        let target = inventory::position(target_list, target_slot)?;
        let source_template = u32at(body, 2)?;
        let target_template = u32at(body, 8)?;
        let currency = u32at(body, 16)?;
        ensure!(
            source != target
                && matches!(source.container, Container::Bag | Container::Worn)
                && matches!(target.container, Container::Bag | Container::Worn)
                && (1..=i32::MAX as u32).contains(&source_template)
                && (1..=i32::MAX as u32).contains(&target_template)
                && currency <= i32::MAX as u32,
            "NPC 继承装备或材料位置无效"
        );
        Ok(Self {
            source,
            target,
            source_template,
            target_template,
            currency,
            source_slot,
            target_slot,
            source_list,
            target_list,
        })
    }
}
