use crate::protocol::read_var;
use crate::{inventory, u32at};
use anyhow::{Context, Result, ensure};
use game::inventory::Container;
use std::collections::BTreeSet;

pub struct DiscardRow {
    pub action: u32,
    pub slot: u16,
    pub template: u32,
    pub quantity: u32,
}

pub struct DiscardRequest(pub(crate) Vec<DiscardRow>);

impl DiscardRequest {
    pub fn rows(&self) -> &[DiscardRow] {
        &self.0
    }

    pub fn parse(body: &[u8]) -> Result<Self> {
        let length = u32at(body, 0)? as usize;
        let (mut input, tail) = body[4..]
            .split_at_checked(length)
            .context("物品丢弃正文长度不符")?;
        ensure!(matches!(tail, [] | [0] | [1]), "物品丢弃尾字段无效");
        let mut root = 0;
        let mut seen = BTreeSet::new();
        let mut rows = Vec::new();
        while !input.is_empty() {
            match read_var(&mut input)? {
                tag @ (16 | 32) => {
                    let bit = tag / 16;
                    ensure!(
                        root & bit == 0 && read_var(&mut input)? == 0,
                        "丢弃容器或来源无效"
                    );
                    root |= bit;
                }
                26 if rows.len() < 64 => {
                    let length = read_var(&mut input)? as usize;
                    let (mut row, rest) = input
                        .split_at_checked(length)
                        .context("物品丢弃条目长度不符")?;
                    input = rest;
                    let mut fields = [None; 4];
                    while !row.is_empty() {
                        let tag = read_var(&mut row)?;
                        ensure!(matches!(tag, 8 | 16 | 24 | 32), "未知物品丢弃字段");
                        let value = &mut fields[(tag / 8 - 1) as usize];
                        ensure!(value.is_none(), "物品丢弃字段重复");
                        *value = Some(read_var(&mut row)?);
                    }
                    let [action, Some(slot), Some(template), Some(quantity)] = fields else {
                        anyhow::bail!("物品丢弃条目缺少来源或数量");
                    };
                    let action = action.unwrap_or(0);
                    let slot = u16::try_from(slot)?;
                    let position = inventory::position(0, slot)?;
                    let private_crystal =
                        position.container == Container::Bag && (3033..=3037).contains(&template);
                    ensure!(
                        (matches!(action, 0 | 1)
                            || action == 2
                                && (private_crystal
                                    || resources::items::shared_material_template(slot)
                                        == Some(template)))
                            && (1..=i32::MAX as u32).contains(&quantity)
                            && (2..=i32::MAX as u32).contains(&template)
                            && seen.insert(slot),
                        "普通丢弃来源、数量或动作无效"
                    );
                    rows.push(DiscardRow {
                        action,
                        slot,
                        template,
                        quantity,
                    });
                }
                _ => anyhow::bail!("未知或过多的物品丢弃条目"),
            }
        }
        ensure!(!rows.is_empty(), "物品丢弃条目为空");
        ensure!(
            !rows.iter().any(|row| row.action == 2) || rows.iter().all(|row| row.action == 2),
            "共享耗材与普通丢弃不可混用"
        );
        Ok(Self(rows))
    }

    pub fn includes_quest_slots(&self) -> bool {
        self.0
            .iter()
            .any(|row| game::inventory::BAG_QUEST_SLOTS.contains(&row.slot.saturating_sub(1)))
    }

    pub fn includes_shared_materials(&self) -> bool {
        self.0
            .iter()
            .any(|row| resources::items::shared_material_template(row.slot).is_some())
    }

    pub fn includes_private_crystals(&self) -> bool {
        self.0.iter().any(|row| {
            row.action == 2 && resources::items::shared_material_template(row.slot).is_none()
        })
    }
}
