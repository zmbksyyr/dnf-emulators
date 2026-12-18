use crate::{u16at, u32at};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeSet;

pub enum Purchase {
    Buy { template: u32, quantity: u32 },
    Sell(Vec<(u16, u32)>),
}

impl Purchase {
    pub fn shop_identity(op: u16, body: &[u8]) -> Result<(u32, u32)> {
        match op {
            21 => Ok((u32at(body, 12)?, u32at(body, 8)?)),
            22 => Ok((u32at(body, 0)?, u32at(body, 4)?)),
            _ => anyhow::bail!("未知交易操作"),
        }
    }

    pub fn parse(op: u16, body: &[u8], npc: u32, shop: u32) -> Result<Self> {
        match op {
            21 => {
                ensure!(
                    body.len() == 17
                        && u32at(body, 8)? == shop
                        && u32at(body, 12)? == npc
                        && body[16] == 0,
                    "商人或货架不匹配"
                );
                Ok(Self::Buy {
                    template: u32at(body, 0)?,
                    quantity: u32at(body, 4)?,
                })
            }
            22 => {
                let count = usize::from(*body.get(8).context("缺少出售行数量")?);
                ensure!(
                    count > 0
                        && body.len() == 9 + 11 * count
                        && u32at(body, 0)? == npc
                        && u32at(body, 4)? == shop,
                    "商人或出售行不匹配"
                );
                let mut slots = BTreeSet::new();
                let mut rows = Vec::with_capacity(count);
                for row in body[9..].chunks_exact(11) {
                    let slot = u16at(row, 1)?;
                    let quantity = u32at(row, 3)?;
                    ensure!(
                        row[0] == 0
                            && slots.insert(slot)
                            && (1..=i32::MAX as u32).contains(&quantity),
                        "出售栏位或数量无效"
                    );
                    let check = (u32::from(slot) + quantity).wrapping_mul(2);
                    ensure!(u32at(row, 7)? & !1 == check, "出售行校验不符");
                    rows.push((slot, quantity));
                }
                Ok(Self::Sell(rows))
            }
            _ => anyhow::bail!("未知交易操作"),
        }
    }
}

pub fn count_query(body: &[u8]) -> Result<()> {
    ensure!(body.len() == 4, "商店限购查询长度无效");
    Ok(())
}
