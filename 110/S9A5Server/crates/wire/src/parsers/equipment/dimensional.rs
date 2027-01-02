use crate::{inventory, u16at, u32at};
use anyhow::{Result, ensure};
use game::equipment::{DimensionalInvest, DimensionalMode};

pub struct Request {
    pub invest: DimensionalInvest,
    pub source_slot: u16,
    pub target_slot: u16,
    pub target_list: u8,
}

impl Request {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(body.len() == 18, "异次元属性请求长度无效");
        let (list, mode) = match (u32at(body, 0)?, body[4]) {
            (0, 0) => (0, DimensionalMode::Invest),
            (0, 1) => (0, DimensionalMode::Change),
            (3, 2) => (3, DimensionalMode::RandomUpgrade),
            _ => anyhow::bail!("异次元属性请求模式无效"),
        };
        let target_slot = u16at(body, 5)?;
        let source_slot = u16at(body, 11)?;
        ensure!(list != 3 || (12..=25).contains(&target_slot), "随机增幅需普通穿戴栏");
        Ok(Self {
            invest: DimensionalInvest {
                source: inventory::position(0, source_slot)?,
                source_template: u32at(body, 13)?,
                target: inventory::position(list, target_slot)?,
                target_template: u32at(body, 7)?,
                attribute: body[17],
                mode,
            },
            source_slot,
            target_slot,
            target_list: list,
        })
    }
}

#[test]
fn random_dimension_request_accepts_only_mode_two_worn_equipment() {
    let mut request = [0; 18];
    request[0] = 3;
    request[4] = 2;
    request[5..7].copy_from_slice(&17u16.to_le_bytes());
    request[11..13].copy_from_slice(&112u16.to_le_bytes());
    let parsed = Request::parse(&request).unwrap();
    assert!(matches!(parsed.invest.mode, DimensionalMode::RandomUpgrade));
    assert_eq!(parsed.target_list, 3);
    for (list, mode, slot) in [(0u8, 2u8, 9u16), (3, 0, 17), (3, 1, 17), (3, 2, 11), (3, 2, 26), (12, 2, 17)] {
        let mut wrong = request;
        wrong[0] = list;
        wrong[4] = mode;
        wrong[5..7].copy_from_slice(&slot.to_le_bytes());
        assert!(Request::parse(&wrong).is_err());
    }
    for mode in [0, 1] {
        let mut ordinary = request;
        ordinary[0] = 0;
        ordinary[4] = mode;
        ordinary[5] = 9;
        assert_eq!(Request::parse(&ordinary).unwrap().target_list, 0);
    }
    assert!(Request::parse(&request[..17]).is_err());
}
