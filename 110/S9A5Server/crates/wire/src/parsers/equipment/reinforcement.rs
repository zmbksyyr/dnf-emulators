use crate::{inventory, u16at, u32at};
use anyhow::{Result, ensure};
use game::inventory::{Container, Position};

pub struct Request {
    pub amplify: bool,
    pub source: Position,
    pub target: Position,
    pub template: u32,
    pub(crate) source_slot: u16,
    pub(crate) target_list: u8,
    pub(crate) target_slot: u16,
}

impl Request {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(
            body.len() >= 21 && matches!(body[0], 0 | 1) && matches!(body[1], 0 | 3),
            "装备打造请求类型无效"
        );
        let name_length = u32at(body, 12)? as usize;
        ensure!(
            body.len() - 21 == name_length && u16at(body, 10)? == u16::MAX,
            "强化请求字段无效"
        );
        let tail = &body[16 + name_length..];
        ensure!(
            tail == [255, 255, 255, 255, 0],
            "普通打造请求不允许附加材料"
        );
        let source_slot = u16at(body, 8)?;
        let source = inventory::position(0, source_slot)?;
        let target_list = body[1];
        let target_slot = u16at(body, 2)?;
        let target = inventory::position(target_list, target_slot)?;
        ensure!(
            source.container == Container::Bag && source != target,
            "强化券来源槽无效"
        );
        Ok(Self {
            amplify: body[0] == 1,
            source,
            target,
            template: u32at(body, 4)?,
            source_slot,
            target_list,
            target_slot,
        })
    }
}
