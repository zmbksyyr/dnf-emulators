use crate::{checked, inventory, u16at, u32at};
use anyhow::{Result, ensure};
use game::inventory::{Container, Position};

pub struct Request {
    pub list: u8,
    pub slot: u16,
    pub target: Position,
    pub template: u32,
    pub stones: [u32; 4],
}

impl Request {
    pub fn parse(body: &[u8]) -> Result<Self> {
        // The native writer appends the packed structure after its separate packet header.
        let body = checked(body, 36)?;
        ensure!(matches!(body[13], 0 | 3), "装备成长请求格式无效");
        let list = body[13];
        let slot = u16at(body, 14)?;
        let target = inventory::position(list, slot)?;
        let template = u32at(body, 16)?;
        let stones = [
            u32at(body, 20)?,
            u32at(body, 24)?,
            u32at(body, 28)?,
            u32at(body, 32)?,
        ];
        ensure!(
            matches!(target.container, Container::Bag | Container::Worn)
                && template != 0
                && stones != [0; 4],
            "装备成长目标或材料无效"
        );
        Ok(Self {
            list,
            slot,
            target,
            template,
            stones,
        })
    }
}
