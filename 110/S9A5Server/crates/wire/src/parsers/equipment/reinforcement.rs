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
            source != target
                && (source.container == Container::Bag
                    || body[0] == 0 && source.container == Container::SharedMaterial),
            "强化材料来源槽无效"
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

#[test]
fn shared_reinforcement_source_keeps_the_wire_slot_and_excludes_amplification() -> Result<()> {
    let mut body = [0; 21];
    body[2..4].copy_from_slice(&9u16.to_le_bytes());
    body[4..8].copy_from_slice(&117020001u32.to_le_bytes());
    body[8..10].copy_from_slice(&367u16.to_le_bytes());
    body[10..12].fill(255);
    body[16..20].fill(255);
    let request = Request::parse(&body)?;
    assert_eq!(request.source, Position::shared_material(367)?);
    assert_eq!(request.target, Position::bag(0)?);
    assert_eq!(request.source_slot, 367);
    body[0] = 1;
    assert!(Request::parse(&body).is_err());
    body[8..10].copy_from_slice(&65u16.to_le_bytes());
    assert_eq!(Request::parse(&body)?.source, Position::bag(64)?);
    body[0] = 0;
    for slot in [2u16, 9, 375] {
        body[8..10].copy_from_slice(&slot.to_le_bytes());
        assert!(Request::parse(&body).is_err());
    }
    Ok(())
}
