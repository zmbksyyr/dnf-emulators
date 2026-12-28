use crate::pvf::tokens::{integer, sections};
use crate::pvf::{Archive, Token};
use anyhow::{Context, Result, ensure};
use std::{collections::{BTreeMap, BTreeSet}, sync::Arc};

pub(super) type Candidates = Arc<[(u16, u32)]>;

#[derive(Clone, Debug, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub struct CustomOptions(pub(super) Arc<[Slot; 4]>);

#[derive(Clone, Debug, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub(super) enum Slot {
    Fixed(u16),
    Random(Candidates),
}

impl CustomOptions {
    pub(super) fn parse(values: &[Token], curves: &Curves) -> Option<([u16; 4], Option<Self>)> {
        let mut slots: [Option<Slot>; 4] = [None, None, None, None];
        let mut fixed = [0; 4];
        let mut custom = false;
        for [index, group, option] in values.as_chunks::<3>().0 {
            let index = usize::try_from(integer(Some(index))?.checked_sub(1)?).ok()?;
            let slot = slots.get_mut(index)?;
            if slot.is_some() {
                return None;
            }
            let group = integer(Some(group))?;
            let option = integer(Some(option))?;
            *slot = Some(match (group, option) {
                (-1, option) if option > 0 => {
                    let option = u16::try_from(option).ok()?;
                    fixed[index] = option;
                    Slot::Fixed(option)
                }
                (group, -1) if group >= 0 => {
                    custom = true;
                    Slot::Random(curves.pools.get(&group)?.clone())
                }
                _ => return None,
            });
        }
        let [a, b, c, d] = slots;
        let slots = [a?, b?, c?, d?];
        if !custom {
            return Some((fixed, None));
        }
        // 固定词条先占位。其余候选若能逐一匹配到不同的前序随机槽，就可能被抽空。
        fn can_exhaust(pool: &[(u16, u32)], fixed: &[u16; 4], earlier: &[Slot], used: u8) -> bool {
            let Some((&(id, _), rest)) = pool.split_first() else { return true };
            if fixed.contains(&id) {
                return can_exhaust(rest, fixed, earlier, used);
            }
            earlier.iter().enumerate().any(|(index, slot)| {
                let bit = 1 << index;
                used & bit == 0
                    && matches!(slot, Slot::Random(options) if options.iter().any(|&(option, _)| option == id))
                    && can_exhaust(rest, fixed, earlier, used | bit)
            })
        }
        for (index, slot) in slots.iter().enumerate() {
            if let Slot::Random(pool) = slot
                && pool.len() < slots.len()
                && can_exhaust(pool, &fixed, &slots[..index], 0)
            {
                return None;
            }
        }
        Some((fixed, Some(Self(Arc::new(slots)))))
    }

    pub fn allows(&self, options: [u16; 4]) -> bool {
        self.0.iter().zip(options).all(|(slot, chosen)| match slot {
            Slot::Fixed(option) => *option == chosen,
            Slot::Random(pool) => options.iter().filter(|&&option| option == chosen).count() == 1
                && pool.iter().any(|&(option, _)| option == chosen),
        })
    }

    pub fn select(&self, mut draw: impl FnMut(u64) -> Result<u64>) -> Result<[u16; 4]> {
        let mut options = self.0.each_ref().map(|slot| match slot { Slot::Fixed(id) => *id, Slot::Random(_) => 0 });
        for (index, slot) in self.0.iter().enumerate() {
            let Slot::Random(pool) = slot else { continue };
            let eligible = || pool.iter().copied().filter(|(id, _)| !options.contains(id));
            let total = eligible().map(|(_, weight)| u64::from(weight)).sum::<u64>();
            ensure!(total > 0, "自定义词条缺少可选项");
            let mut chance = draw(total)?;
            ensure!(chance < total, "自定义词条抽样超出权重范围");
            let selected = eligible().find_map(|(id, weight)| {
                let weight = u64::from(weight);
                if chance < weight {
                    Some(id)
                } else {
                    chance -= weight;
                    None
                }
            }).context("自定义词条权重无效")?;
            options[index] = selected;
        }
        Ok(options)
    }
}

#[derive(Default, serde::Serialize, serde::Deserialize)]
pub(super) struct Curves {
    levels: BTreeMap<i32, Vec<u64>>,
    fame: BTreeMap<i32, BTreeMap<u8, u32>>,
    pub(super) pools: BTreeMap<i32, Candidates>,
}

impl Curves {
    pub(super) fn load(archive: &mut Archive, fame: &[Token]) -> Result<Self> {
        const PATH: &str = "etc/newrandomoption/randomoptionleveldesign.etc";
        if !archive.contains(PATH)? {
            return Ok(Self::default());
        }
        let level_tokens = archive.read_tokens(PATH)?;
        let mut curves = Self::default();
        for (tag, values) in sections(&level_tokens) {
            if tag != "[random option level design info]" {
                continue;
            }
            let ([group], mut rows) = values.split_first_chunk().context("词条经验缺少等级组")?;
            let group = integer(Some(group)).context("无效词条经验等级组")?;
            if !matches!(group, 0 | 110) {
                continue;
            }
            let mut levels = vec![0];
            while !rows.is_empty() {
                let ([level, word], tail) = rows.split_first_chunk().context("词条经验行缺少值")?;
                let level = integer(Some(level)).context("词条经验等级无效")?;
                ensure!(level as usize == levels.len() && level <= u8::MAX.into(), "词条经验等级不连续");
                let experience = match word.kind {
                    0 => {
                        rows = tail;
                        u64::try_from(word.value)?
                    }
                    9 => {
                        let (low, rest) = tail.split_first().context("词条扩展经验缺少低位")?;
                        ensure!(low.kind == 9, "词条扩展经验低位无效");
                        rows = rest;
                        (u64::from(word.value as u32) << 32) | u64::from(low.value as u32)
                    }
                    _ => anyhow::bail!("词条经验值无效"),
                };
                ensure!(experience > *levels.last().unwrap(), "词条经验等级边界须递增");
                levels.push(experience);
            }
            ensure!(levels.len() > 1 && curves.levels.insert(group, levels).is_none(), "词条经验等级组无效或重复");
        }
        for (tag, values) in sections(fame) {
            if tag != "[random option fame value]" {
                continue;
            }
            let ([group], rows) = values.split_first_chunk().context("词条名望缺少等级组")?;
            let group = integer(Some(group)).context("词条名望等级组无效")?;
            if !matches!(group, 0 | 110) {
                continue;
            }
            let (rows, tail) = rows.as_chunks::<2>();
            ensure!(tail.is_empty() && !rows.is_empty(), "词条名望行无效");
            let mut table = BTreeMap::new();
            for [level, value] in rows {
                let level = u8::try_from(integer(Some(level)).context("词条名望等级无效")?)?;
                let value = u32::try_from(integer(Some(value)).context("词条名望值无效")?)?;
                ensure!(level > 0 && table.insert(level, value).is_none(), "词条名望等级无效或重复");
            }
            ensure!(curves.fame.insert(group, table).is_none(), "词条名望等级组重复");
        }
        const POOLS: &str = "etc/newrandomoption/randomoptiondropgroup.etc";
        if archive.contains(POOLS)? {
            let tokens = archive.read_tokens(POOLS)?;
            let options = archive.shared_list("etc/newrandomoption/newrandomoption.lst")?;
            for (tag, values) in sections(&tokens) {
                if tag != "[random option type group]" {
                    continue;
                }
                let ([group], values) = values.split_first_chunk().context("自定义词条池缺少编号")?;
                let group = integer(Some(group)).filter(|&group| group >= 0).context("自定义词条池编号无效")?;
                let (rows, tail) = values.as_chunks::<2>();
                ensure!(tail.is_empty() && !rows.is_empty(), "自定义词条池的候选行不完整");
                let mut pool = Vec::new();
                let mut seen = BTreeSet::new();
                for [id, weight] in rows {
                    let id = integer(Some(id)).filter(|&id| options.contains_key(&id)).context("自定义词条未登记")?;
                    let weight = u32::try_from(integer(Some(weight)).context("自定义词条权重无效")?)?;
                    let id = u16::try_from(id)?;
                    ensure!(id != 0 && seen.insert(id), "自定义词条池存在无效或重复候选");
                    if weight != 0 {
                        pool.push((id, weight));
                    }
                }
                ensure!(!pool.is_empty() && curves.pools.insert(group, pool.into()).is_none(), "自定义词条池为空或重复");
            }
        }
        Ok(curves)
    }

    pub(super) fn experience(&self, minimum_level: u8, level: u8) -> Option<u64> {
        self.levels.get(&group(minimum_level))?.get(usize::from(level)).copied()
    }

    pub(super) fn fame(&self, minimum_level: u8, experience: u64) -> u32 {
        let group = group(minimum_level);
        let Some(levels) = self.levels.get(&group) else { return 0 };
        let level = (levels.partition_point(|&boundary| boundary <= experience) - 1) as u8;
        self.fame.get(&group).and_then(|table| table.get(&level)).copied().unwrap_or_default()
    }
}

fn group(minimum_level: u8) -> i32 {
    if minimum_level >= 110 { 110 } else { 0 }
}

#[test]
fn custom_options_allow_small_pools_only_when_every_draw_can_finish() -> Result<()> {
    let mut curves = Curves::default();
    for id in 1..=4 {
        curves.pools.insert(id, Arc::from([(id as u16, 1)]));
    }
    curves.pools.insert(5, Arc::from([(1, 1), (2, 3)]));
    curves.pools.insert(6, Arc::from([(1, 1), (3, 1)]));
    let parse = |rows: [(i32, i32); 4]| {
        let tokens = rows.into_iter().enumerate()
            .flat_map(|(index, (group, option))| [index as i32 + 1, group, option])
            .map(|value| Token { kind: 0, value, text: None })
            .collect::<Vec<_>>();
        CustomOptions::parse(&tokens, &curves)?.1
    };

    let disjoint = parse([(1, -1), (2, -1), (3, -1), (4, -1)]).unwrap();
    assert_eq!(disjoint.select(|_| Ok(0))?, [1, 2, 3, 4]);
    assert!(disjoint.allows([1, 2, 3, 4]));
    let mixed = parse([(5, -1), (-1, 1), (-1, 3), (-1, 4)]).unwrap();
    assert_eq!(mixed.select(|_| Ok(0))?, [2, 1, 3, 4]);
    assert!(!mixed.allows([1, 1, 3, 4]));
    let shared = parse([(5, -1), (3, -1), (5, -1), (-1, 4)]).unwrap();
    assert_eq!(shared.select(|_| Ok(0))?, [1, 3, 2, 4]);
    assert_eq!(shared.select(|limit| Ok(limit - 1))?, [2, 3, 1, 4]);
    assert!(shared.allows([2, 3, 1, 4]));

    assert!(parse([(1, -1), (-1, 1), (-1, 3), (-1, 4)]).is_none());
    assert!(parse([(5, -1), (1, -1), (3, -1), (4, -1)]).is_none());
    // 前两槽分别抽到 2 和 1 时，第三槽无候选。
    assert!(parse([(5, -1), (6, -1), (5, -1), (-1, 4)]).is_none());
    Ok(())
}
