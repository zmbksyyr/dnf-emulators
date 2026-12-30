use crate::{u16at, u32at};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeSet;

pub enum Purchase {
    Buy { template: u32, quantity: u32 },
    Sell(Vec<(u16, u32)>),
}

impl Purchase {
    pub fn buy_body(body: &[u8]) -> Result<&[u8]> {
        ensure!(
            matches!(body.len(), 17 | 21) && body[16..].iter().all(|&value| value == 0),
            "商人或货架不匹配"
        );
        // 仅将已核对的纯零扩展归一为原有普通购买形状。
        Ok(&body[..17])
    }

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
                let body = Self::buy_body(body)?;
                ensure!(
                    u32at(body, 8)? == shop && u32at(body, 12)? == npc,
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

#[test]
fn ordinary_buy_accepts_only_zero_extended_supported_shapes() -> Result<()> {
    let mut order = [101u32, 2, 201, 301]
        .into_iter()
        .flat_map(u32::to_le_bytes)
        .collect::<Vec<_>>();
    order.push(0);
    let mut extended = order.clone();
    extended.extend([0; 4]);
    for body in [&order[..], &extended[..]] {
        assert_eq!(Purchase::buy_body(body)?, order.as_slice());
        assert_eq!(Purchase::shop_identity(21, body)?, (301, 201));
        assert!(matches!(
            Purchase::parse(21, body, 301, 201)?,
            Purchase::Buy { template: 101, quantity: 2 }
        ));
        assert!(Purchase::parse(21, body, 302, 201).is_err());
        assert!(Purchase::parse(21, body, 301, 202).is_err());
    }
    for size in [0, 16, 18, 19, 20, 22] {
        let mut invalid = extended.clone();
        invalid.resize(size, 0);
        assert!(Purchase::parse(21, &invalid, 301, 201).is_err());
    }
    for offset in 16..21 {
        let mut invalid = extended.clone();
        invalid[offset] = 1;
        assert!(Purchase::parse(21, &invalid, 301, 201).is_err());
    }
    order[16] = 1;
    assert!(Purchase::parse(21, &order, 301, 201).is_err());
    Ok(())
}
