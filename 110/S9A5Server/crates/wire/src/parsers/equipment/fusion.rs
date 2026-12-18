use crate::{inventory, u16at, u32at};
use anyhow::{Result, ensure};
use game::equipment::Fusion;
use game::inventory::{BAG_EQUIPMENT_PAGE, Container, Position};

pub struct Endpoint {
    pub list: u8,
    pub slot: u16,
    pub position: Position,
    pub template: u32,
}

impl Endpoint {
    fn parse(body: &[u8]) -> Result<Self> {
        let slot = u16at(body, 0)?;
        let template = u32at(body, 2)?;
        let list = body[6];
        let position = inventory::position(list, slot)?;
        ensure!(
            template > 1
                && match position.container {
                    Container::Bag => position.slot < BAG_EQUIPMENT_PAGE,
                    Container::Worn => (12..=25).contains(&slot),
                    _ => false,
                },
            "装备融合槽位或模板无效"
        );
        Ok(Self {
            list,
            slot,
            position,
            template,
        })
    }
}

pub struct FusionRequest {
    pub target: Endpoint,
    pub source: Endpoint,
}

impl FusionRequest {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(
            body.len() == 19 && body[14..] == [255, 255, 255, 255, 0],
            "当前仅支持普通装备融合"
        );
        let target = Endpoint::parse(&body[..7])?;
        let source = Endpoint::parse(&body[7..14])?;
        ensure!(
            source.position.container == Container::Bag && source.position != target.position,
            "装备融合来源位置无效"
        );
        Ok(Self { target, source })
    }

    pub fn operation(&self) -> Fusion {
        Fusion {
            source: self.source.position,
            target: self.target.position,
            source_template: self.source.template,
            target_template: self.target.template,
        }
    }
}

pub struct SeparationRequest {
    pub target: Endpoint,
}

impl SeparationRequest {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(body.len() == 8 && body[7] == 0, "当前仅支持普通装备分离");
        Ok(Self {
            target: Endpoint::parse(&body[..7])?,
        })
    }
}
