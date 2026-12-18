use crate::{checked, inventory, u16at};
use anyhow::{Result, ensure};
use game::inventory::{BAG_EQUIPMENT_PAGE, Container, Position};

pub struct Request {
    pub list: u8,
    pub slot: u16,
    pub target: Position,
}

impl Request {
    pub fn parse(body: &[u8]) -> Result<Self> {
        // The native sender writes the packed request after its separate packet header.
        let body = checked(body, 16)?;
        let list = body[13];
        let slot = u16at(body, 14)?;
        ensure!(
            list == 0 || list == 3 && (12..=25).contains(&slot),
            "神装备升级目标背包无效"
        );
        let target = inventory::position(list, slot)?;
        ensure!(
            matches!(target.container, Container::Worn)
                || target.container == Container::Bag && target.slot < BAG_EQUIPMENT_PAGE,
            "神装备升级目标槽无效"
        );
        Ok(Self { list, slot, target })
    }
}
