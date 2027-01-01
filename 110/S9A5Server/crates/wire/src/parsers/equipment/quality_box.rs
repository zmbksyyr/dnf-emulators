use crate::{inventory, u16at, u32at};
use anyhow::{Result, ensure};
use game::inventory::{Container, Position, BAG_CONSUMABLE_SLOTS, BAG_EQUIPMENT_PAGE};

pub struct Request {
    pub source: Position,
    pub target: Position,
    pub template: u32,
    pub source_slot: u16,
    pub target_slot: u16,
    pub target_list: u8,
}

impl Request {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(body.len() == 11 && matches!(body[6], 0 | 3) && u16at(body, 9)? == 0,
            "品级调整只支持已确认的兼容 mode0 主体");
        let target_slot = u16at(body, 0)?;
        let template = u32at(body, 2)?;
        let target_list = body[6];
        let source_slot = u16at(body, 7)?;
        let source = inventory::position(0, source_slot)?;
        let target = inventory::position(target_list, target_slot)?;
        ensure!(template != 0 && source != target && source.container == Container::Bag
            && BAG_CONSUMABLE_SLOTS.contains(&source.slot)
            && ((target.container == Container::Bag && target.slot < BAG_EQUIPMENT_PAGE)
                || (target.container == Container::Worn && target.slot == 0)), "品级调整箱或武器槽无效");
        Ok(Self { source, target, template, source_slot, target_slot, target_list })
    }
}

#[test]
fn golden_weapon_quality_request_requires_mode_zero_and_exact_slots() {
    let body = [9, 0, 1, 2, 0, 0, 0, 65, 0, 0, 0];
    let request = Request::parse(&body).unwrap();
    assert_eq!(request.target, Position::bag(0).unwrap());
    assert_eq!(request.source, Position::bag(64).unwrap());
    let mut worn = body;
    worn[6] = 3;
    worn[0] = 12;
    assert_eq!(Request::parse(&worn).unwrap().target, Position::worn(0).unwrap());
    worn[0] = 13;
    assert!(Request::parse(&worn).is_err());
    for (index, value) in [(0, 65), (6, 2), (7, 9), (9, 1), (10, 1)] {
        let mut invalid = body;
        invalid[index] = value;
        assert!(Request::parse(&invalid).is_err());
    }
    assert!(Request::parse(&body[..10]).is_err());
    let mut padded = body.to_vec();
    padded.push(0);
    assert!(Request::parse(&padded).is_err());
}
