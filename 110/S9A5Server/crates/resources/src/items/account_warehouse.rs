use crate::pvf::{Archive, script::{sections, tag}};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeMap;

pub const MAX_SLOTS: u16 = 240;

#[derive(Clone, Copy)]
pub struct Stage {
    pub capacity: u16,
    pub gold_limit: u32,
    pub material: Option<(u32, u32)>,
    pub gold_fee: u32,
    pub mall_product: Option<u32>,
}

pub struct Catalog {
    pub required_level: u8,
    stages: Vec<Stage>,
    carry_limits: BTreeMap<u8, u32>,
}

impl Catalog {
    pub fn load(archive: &mut Archive) -> Result<Option<Self>> {
        if !archive.contains("etc/accountcargo.etc")?
            || !archive.contains("etc/goldlimitbylevel.etc")?
        {
            return Ok(None);
        }
        Ok(Some(Self::parse(
            &archive.read_text("etc/accountcargo.etc")?,
            &archive.read_text("etc/goldlimitbylevel.etc")?,
        )?))
    }

    pub fn parse(stages: &str, carrying: &str) -> Result<Self> {
        let stages = sections(stages);
        let required_level = tag(&stages, "[required level]").parse::<u8>()?;
        ensure!(required_level > 0, "账号金库解锁等级无效");
        let numbers = tag(&stages, "[upgrade info]")
            .split_whitespace()
            .map(str::parse::<i32>)
            .collect::<std::result::Result<Vec<_>, _>>()?;
        let (rows, tail) = numbers.as_chunks::<6>();
        ensure!(
            !rows.is_empty() && tail.is_empty(),
            "账号金库档位记录不完整"
        );
        let mut stages = Vec::with_capacity(rows.len());
        let mut previous_capacity = 0;
        let mut previous_limit = 0;
        for &[
            capacity,
            gold_limit,
            material,
            count,
            gold_fee,
            mall_product,
        ] in rows
        {
            let capacity = u16::try_from(capacity)?;
            let gold_limit = u32::try_from(gold_limit)?;
            let gold_fee = u32::try_from(gold_fee)?;
            let material = match (material, count) {
                (-1, 0) => None,
                (id, count) if id > 0 && count > 0 => Some((id as u32, count as u32)),
                _ => anyhow::bail!("账号金库档位的材料费用无效"),
            };
            let mall_product = match mall_product {
                -1 => None,
                id if id > 0 => Some(id as u32),
                _ => anyhow::bail!("账号金库档位的商城编号无效"),
            };
            ensure!(
                (previous_capacity + 1..=MAX_SLOTS).contains(&capacity)
                    && gold_limit >= previous_limit
                    && match mall_product {
                        Some(_) => gold_fee == 0 && material.is_none(),
                        None => gold_fee > 0 || material.is_some(),
                    },
                "账号金库的容量或费用档位无效"
            );
            stages.push(Stage {
                capacity,
                gold_limit,
                material,
                gold_fee,
                mall_product,
            });
            previous_capacity = capacity;
            previous_limit = gold_limit;
        }

        let carrying = sections(carrying);
        let mut values = tag(&carrying, "[gold limit from level]")
            .split_whitespace()
            .map(str::parse::<u32>)
            .collect::<std::result::Result<Vec<_>, _>>()?
            .into_iter()
            .peekable();
        let mut carry_limits = BTreeMap::new();
        while let Some(level) = values.next() {
            let level = u8::try_from(level)?;
            let limit = values.next().context("缺少等级对应的随身金币上限")?;
            ensure!(
                carry_limits.insert(level, limit).is_none(),
                "随身金币上限等级重复"
            );
            // Additional limits start above the byte-sized next level key.
            while values
                .next_if(|value| *value > u32::from(u8::MAX))
                .is_some()
            {}
        }
        ensure!(!carry_limits.is_empty(), "缺少随身金币上限");
        Ok(Self {
            required_level,
            stages,
            carry_limits,
        })
    }

    pub fn stage(&self, capacity: u16) -> Option<&Stage> {
        self.stages.iter().find(|stage| stage.capacity == capacity)
    }

    pub fn next_stage(&self, capacity: u16) -> Option<&Stage> {
        if capacity == 0 {
            self.stages.first()
        } else {
            let current = self
                .stages
                .iter()
                .position(|stage| stage.capacity == capacity)?;
            self.stages.get(current + 1)
        }
    }

    pub fn carry_limit(&self, level: u8) -> Result<u32> {
        self.carry_limits
            .range(..=level)
            .next_back()
            .map(|(_, limit)| *limit)
            .context("角色等级没有适用的随身金币上限")
    }
}
