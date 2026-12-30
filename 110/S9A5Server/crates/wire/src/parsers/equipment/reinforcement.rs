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
        // 穿戴装备从快捷栏取增幅券时，材料槽前多一个零字节。普通背包沿用原布局。
        let shortcut = body[..2] == [1, 3] && body[8] == 0
            && (inventory::FIRST_SHORTCUT..inventory::FIRST_SLOT).contains(&u16at(body, 9)?);
        let fields = &body[8 + usize::from(shortcut)..];
        ensure!(
            fields.len() >= 13 && fields.len() - 13 == u32at(fields, 4)? as usize
                && u16at(fields, 2)? == u16::MAX,
            "强化请求字段无效"
        );
        let tail = &fields[fields.len() - 5..];
        ensure!(
            tail == [255, 255, 255, 255, 0],
            "普通打造请求不允许附加材料"
        );
        let source_slot = u16at(fields, 0)?;
        let source = inventory::position(0, source_slot)?;
        let target_list = body[1];
        let target_slot = u16at(body, 2)?;
        let target = inventory::position(target_list, target_slot)?;
        ensure!(
            source != target
                && (shortcut || source.container == Container::Bag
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
fn shortcut_amplification_requires_the_worn_ticket_layout() -> Result<()> {
    let mut body = [0; 25];
    body[..4].copy_from_slice(&[1, 3, 14, 0]);
    body[4..8].copy_from_slice(&811202u32.to_le_bytes());
    body[9] = 4;
    body[11..13].fill(255);
    body[13] = 3;
    body[17..20].copy_from_slice(b"abc");
    body[20..24].fill(255);
    let request = Request::parse(&body)?;
    assert_eq!(request.source, Position::shortcut(1)?);
    assert_eq!(request.target, Position::worn(2)?);
    assert_eq!(request.source_slot, 4);
    assert!(request.amplify);
    for (index, value) in [(0, 0), (1, 0), (8, 1), (9, 65), (11, 0), (13, 2), (24, 1)] {
        let mut invalid = body;
        invalid[index] = value;
        assert!(Request::parse(&invalid).is_err());
    }
    let mut old = body.to_vec();
    old.remove(8);
    assert!(Request::parse(&old).is_err());
    old[8] = 65;
    assert_eq!(Request::parse(&old)?.source, Position::bag(64)?);
    Ok(())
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
