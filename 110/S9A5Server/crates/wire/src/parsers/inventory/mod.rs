pub mod consumables;
pub mod discard;
pub mod disassembly;
pub mod sorting;
pub mod trade_locks;

use crate::{
    inventory::{FIRST_SHORTCUT, FIRST_SLOT, LAST_SLOT},
    u16at, u32at,
};
use anyhow::{Result, ensure};
use game::inventory::{BAG_EMBLEM_SLOTS, BAG_QUEST_SLOTS, Position};
use resources::items::{MEDAL_WORN_SLOT, TALISMAN_WORN_START, shared_material_template};

pub struct GuardianGemMount {
    pub medal: u32,
    pub gem_slot: u16,
    pub gem: u32,
    pub socket: usize,
}

impl GuardianGemMount {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(
            body.len() == 11 || body.len() == 12 && body[11] == 0,
            "守护珠镶嵌请求长度无效"
        );
        Ok(Self {
            medal: u32at(body, 0)?,
            gem_slot: u16at(body, 4)?,
            gem: u32at(body, 6)?,
            socket: usize::from(body[10]),
        })
    }
}

pub struct RepairRequest {
    pub target: Option<Position>,
    pub(crate) list: u8,
    pub(crate) slot: u16,
}

impl RepairRequest {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(
            body.len() == 8 && body[3..] == [255, 255, 0, 0, 0] && matches!(body[0], 0 | 3),
            "修理请求须使用普通金币模式"
        );
        let list = body[0];
        let slot = u16at(body, 1)?;
        let target = if list == 0 && slot == u16::MAX {
            None
        } else {
            Some(position(list, slot)?)
        };
        Ok(Self { target, list, slot })
    }
}

pub fn warehouse_ticket_slot(body: &[u8]) -> Result<(u16, Position)> {
    ensure!(body.len() == 2, "个人金库扩容券请求长度无效");
    let slot = u16at(body, 0)?;
    Ok((slot, position(0, slot)?))
}

pub fn position(list: u8, slot: u16) -> Result<Position> {
    match list {
        0 if shared_material_template(slot).is_some() => Position::shared_material(slot),
        0 if (FIRST_SHORTCUT..FIRST_SLOT).contains(&slot) => {
            Position::shortcut(slot - FIRST_SHORTCUT)
        }
        0 if (FIRST_SLOT..=LAST_SLOT).contains(&slot) => Position::bag(slot - FIRST_SLOT),
        0 if (LAST_SLOT + 1..=BAG_QUEST_SLOTS.end).contains(&slot)
            || slot
                .checked_sub(1)
                .is_some_and(|slot| BAG_EMBLEM_SLOTS.contains(&slot)) =>
        {
            Position::bag(slot - 1)
        }
        1 => Position::avatar(slot),
        2 => Position::warehouse(slot),
        3 if slot <= 11 => Position::worn(slot + 16),
        3 if (12..=25).contains(&slot) => Position::worn(slot - 12),
        3 if (26..=29).contains(&slot) => Position::worn(slot + 2),
        3 if slot == 32 => Position::worn(u16::from(MEDAL_WORN_SLOT)),
        3 if (34..=36).contains(&slot) => {
            Position::worn(u16::from(TALISMAN_WORN_START) + slot - 34)
        }
        7 => Position::pet(slot),
        12 => Position::account_warehouse(slot),
        38 => Position::medal(slot),
        46 if slot < 80 => Position::talisman(slot),
        46 if slot < 320 => Position::rune(slot - 80),
        47 => Position::jade(slot),
        _ => anyhow::bail!("客户端背包或仓库位置无效"),
    }
}

pub struct BagMove {
    pub from_list: u8,
    pub to_list: u8,
    pub from: u16,
    pub to: u16,
    pub source: u32,
    pub target: u32,
    pub quantity: u32,
}

impl BagMove {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(
            body.len() == 28 && body[18..] == [0, 0, 0, 0, 255, 255, 255, 255, 0, 0],
            "无法识别物品移动请求"
        );
        let from = u16at(body, 1)?;
        let to = u16at(body, 12)?;
        if matches!((body[0], body[11]), (12, _) | (_, 12)) {
            ensure!(
                matches!((body[0], body[11]), (0, 12) | (12, 0) | (12, 12)),
                "账号金库移动的位置无效"
            );
        }
        position(body[0], from)?;
        position(body[11], to)?;
        Ok(Self {
            from_list: body[0],
            to_list: body[11],
            from,
            to,
            source: u32at(body, 3)?,
            target: u32at(body, 14)?,
            quantity: u32at(body, 7)?,
        })
    }

    pub fn changes_equipment(&self) -> bool {
        self.from_list == 3
            || self.to_list == 3
            || (self.from_list == 47 && self.from >= 200)
            || (self.to_list == 47 && self.to >= 200)
    }

    pub fn uses_account_warehouse(&self) -> bool {
        self.from_list == 12 || self.to_list == 12
    }

    pub fn uses_shared_materials(&self) -> bool {
        (self.from_list == 0 && shared_material_template(self.from).is_some())
            || (self.to_list == 0 && shared_material_template(self.to).is_some())
    }

    pub fn moves_shortcut(&self) -> bool {
        self.from_list == 0 && self.to_list == 0 && (self.from < FIRST_SLOT || self.to < FIRST_SLOT)
    }
}
