//! 只在加载资源时解析，战斗中按副本、难度和权益标识查表。
use super::experience::factor;
use crate::pvf::{Archive, Token, tokens::sections};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeMap;

#[derive(Default)]
pub struct ExperienceTables {
    times: BTreeMap<(u32, u8), Vec<u32>>,
    defaults: BTreeMap<u8, Vec<u32>>,
    grades: Vec<u8>,
    rank: Vec<u32>,
    pub growth: BTreeMap<u8, u32>,
    pub premium: BTreeMap<u8, u32>,
    pub adventure: BTreeMap<u8, u32>,
    pub fatigue: BTreeMap<u8, u32>,
}

// 资源中的比例与百分数在边界统一转换为基点，入账只做整数运算。
pub(crate) fn basis_points(value: &Token, scale: u32) -> Option<u32> {
    let n = factor(value)? * f64::from(scale);
    (n >= 0.0 && n <= f64::from(u32::MAX) && (n - n.round()).abs() < 0.000001)
        .then(|| n.round() as u32)
}

fn byte(t: &Token) -> Option<u8> {
    (t.kind == 0).then(|| u8::try_from(t.value).ok()).flatten()
}

impl ExperienceTables {
    pub fn load(a: &mut Archive) -> Result<Self> {
        let mut data = Self::default();
        let mut read = |path: &str| -> Result<Vec<Token>> {
            if a.contains(path)? {
                a.read_tokens(path)
            } else {
                Ok(Vec::new())
            }
        };
        for (tag, v) in sections(&read("etc/(r)serverparameter.etc")?) {
            if tag == "[clear rank exp bonusrate]" {
                data.rank = v
                    .iter()
                    .rev()
                    .map(|t| basis_points(t, 10000).context("评级经验倍率无效"))
                    .collect::<Result<_>>()?;
            }
        }
        for (tag, v) in sections(&read("etc/ranksysteminfo.etc")?) {
            match tag {
                "[rank grade]" => {
                    data.grades = v
                        .iter()
                        .map(|t| {
                            byte(t)
                                .filter(|p| (1..=100).contains(p))
                                .context("评级门槛无效")
                        })
                        .collect::<Result<_>>()?;
                    ensure!(
                        data.grades.windows(2).all(|p| p[0] > p[1]),
                        "评级门槛必须递减"
                    );
                }
                "[dungeon clear time average]" => {
                    let (rows, rest) = v.as_chunks::<7>();
                    ensure!(rest.is_empty(), "通关时间表缺列");
                    for [id, count, ms @ ..] in rows {
                        let members = byte(count).filter(|n| *n > 0).context("通关人数无效")?;
                        ensure!(
                            id.kind == 0
                                && id.value > 0
                                && ms.iter().all(|t| t.kind == 0 && t.value >= 0),
                            "通关时间表无效"
                        );
                        data.times.insert(
                            (id.value as u32, members),
                            ms.iter().map(|t| t.value as u32).collect(),
                        );
                    }
                }
                _ => {}
            }
        }
        for &(_, members) in data.times.keys() {
            data.defaults.entry(members).or_insert_with(|| {
                (0..5)
                    .map(|d| {
                        let mut times: Vec<_> = data
                            .times
                            .iter()
                            .filter(|((_, n), _)| *n == members)
                            .map(|(_, t)| t[d])
                            .filter(|t| *t != 0)
                            .collect();
                        times.sort_unstable();
                        times.get(times.len() / 2).copied().unwrap_or_default()
                    })
                    .collect()
            });
        }
        let mut contract = None;
        let mut item = false;
        for (tag, v) in sections(&read("etc/premiumlist_new.etc")?) {
            match (tag, v) {
                ("[type]", [id]) => contract = byte(id),
                ("[item]", _) => item = true,
                ("[/item]", _) => item = false,
                ("[exp]" | "[bonus exp]", [rate]) if !item => {
                    if let (Some(id), Some(bp)) = (contract, basis_points(rate, 100)) {
                        let table = if tag == "[exp]" {
                            &mut data.premium
                        } else {
                            &mut data.growth
                        };
                        table.insert(id, bp);
                    }
                }
                _ => {}
            }
        }
        let mut level = None;
        for (tag, v) in sections(&read("etc/adventurersystem/adventurersystem2018.etc")?) {
            match (tag, v) {
                ("[attribute]", [id]) => level = byte(id),
                ("[/attribute]", _) => level = None,
                ("[grow]", [req, kind, rate, ..])
                    if kind.text.as_deref() == Some("clear result exp up") =>
                {
                    if let (Some(l), Some(min), Some(bp)) =
                        (level, byte(req), basis_points(rate, 100))
                        && l >= min
                    {
                        data.adventure.insert(l, bp);
                    }
                }
                _ => {}
            }
        }
        for (tag, v) in sections(&read("etc/chn_qqpcroompremium.etc")?) {
            if tag == "[accel fatigue bonus exp rate]" {
                for pair in v.chunks_exact(2) {
                    if let (Some(tier), Some(bp)) = (byte(&pair[0]), basis_points(&pair[1], 100)) {
                        data.fatigue.insert(tier, bp);
                    }
                }
            }
        }
        Ok(data)
    }

    pub fn rating(
        &self,
        id: u32,
        members: u8,
        difficulty: u8,
        elapsed_ms: u64,
    ) -> Option<(u8, u32)> {
        if elapsed_ms == 0 {
            return None;
        }
        let times = self
            .times
            .get(&(id, members))
            .or_else(|| self.defaults.get(&members))?;
        let target = *times.get(usize::from(difficulty))?;
        if target == 0 || self.grades.is_empty() || self.rank.is_empty() {
            return None;
        }
        let score = (u64::from(target) * 100 / elapsed_ms).min(100) as u8;
        let rate = self
            .grades
            .iter()
            .position(|&g| score >= g)
            .and_then(|i| self.rank.get(i))
            .copied()
            .unwrap_or_default();
        Some((score, rate))
    }
}
