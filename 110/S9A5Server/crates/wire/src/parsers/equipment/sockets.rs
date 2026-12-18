use crate::protocol::sockets::{AVATAR_INLAY, AVATAR_OPEN};
use crate::{inventory, u16at, u32at};
use anyhow::{Context, Result, ensure};
use game::equipment::Emblem;
use game::inventory::Position;
use std::collections::BTreeMap;

pub struct Open {
    pub target: Position,
    pub template: u32,
    pub source: Position,
    pub target_slot: u16,
    pub source_slot: u16,
    pub target_list: u8,
    pub opcode: u16,
}

impl Open {
    pub fn parse(opcode: u16, body: &[u8]) -> Result<Self> {
        ensure!(body.len() == 8, "打孔请求长度无效");
        let target_slot = u16at(body, 0)?;
        let source_slot = u16at(body, 6)?;
        let target_list = u8::from(opcode == AVATAR_OPEN);
        Ok(Self {
            target: inventory::position(target_list, target_slot)?,
            template: u32at(body, 2)?,
            source: inventory::position(0, source_slot)?,
            target_slot,
            source_slot,
            target_list,
            opcode,
        })
    }
}

pub struct Inlay {
    pub target: Position,
    pub template: u32,
    pub emblems: Vec<Emblem>,
    pub target_list: u8,
    pub target_slot: u16,
    pub sources: BTreeMap<u16, Position>,
    pub opcode: u16,
}

impl Inlay {
    pub fn parse(opcode: u16, body: &[u8]) -> Result<Self> {
        let avatar = opcode == AVATAR_INLAY;
        let offset = usize::from(avatar);
        let count = usize::from(*body.get(6 + offset).context("缺少徽章数量")?);
        ensure!(
            (1..=if avatar { 5 } else { 2 }).contains(&count),
            "徽章数量无效"
        );
        let records_end = 7 + offset + 7 * count;
        ensure!(
            body.len() == records_end + 1 || avatar && body.len() == records_end,
            "徽章请求长度无效"
        );
        let flag = body.get(records_end).copied();
        let target_list = if avatar {
            let list = body[0];
            ensure!(
                matches!(list, 1 | 3) && flag.is_none_or(|flag| flag == u8::from(list == 1)),
                "装扮徽章目标容器无效"
            );
            list
        } else {
            match flag {
                Some(0) => 3,
                Some(1) => 0,
                _ => anyhow::bail!("徽章目标容器无效"),
            }
        };
        let target_slot = u16at(body, offset)?;
        let mut emblems = Vec::new();
        let mut sources = BTreeMap::new();
        for row in body[7 + offset..records_end].chunks_exact(7) {
            let slot = u16at(row, 0)?;
            let position = inventory::position(0, slot)?;
            sources.insert(slot, position);
            emblems.push(Emblem {
                source: position,
                template: u32at(row, 2)?,
                socket: usize::from(row[6]),
            });
        }
        Ok(Self {
            target: inventory::position(target_list, target_slot)?,
            template: u32at(body, 2 + offset)?,
            emblems,
            target_list,
            target_slot,
            sources,
            opcode,
        })
    }
}
