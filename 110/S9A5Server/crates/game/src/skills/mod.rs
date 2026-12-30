use crate::Role;
use anyhow::{Context, Result, ensure};
use resources::{Career, Catalog, Skill, quests::quest_progress_id};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet, HashSet};

#[cfg(test)]
mod tests;

#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
pub struct Row {
    #[serde(rename = "ID")]
    pub id: u16,
    #[serde(rename = "Level")]
    pub level: u8,
    #[serde(rename = "GrantedLevel")]
    pub floor: u8,
    #[serde(rename = "Slot")]
    pub slot: u16,
}

/// 每个分支只登记可学技能引用的进度，多个技能共享同一任务。
pub fn discount_milestones(catalog: &Catalog) -> BTreeMap<(u8, u8), BTreeSet<u32>> {
    let mut by_branch = BTreeMap::new();
    for (&job, career) in &catalog.jobs {
        for skill in career.skills.values().filter(|s| !s.tp) {
            let Some(quest) = skill.discount_quest else {
                continue;
            };
            for grow in 0..6 {
                if skill.limit(grow, 3) > 0 {
                    by_branch
                        .entry((job, grow))
                        .or_insert_with(BTreeSet::new)
                        .insert(quest_progress_id(quest));
                }
            }
        }
    }
    by_branch
}

impl Role {
    fn can_customize_skill(&self, definition: &Skill) -> bool {
        definition.can_customize_command()
            && definition.limit(self.grow, self.stage) > 0
            && self.skills.iter().any(|row| row.id == definition.id && row.level > 0)
    }

    pub fn custom_skill_command(&self, definition: &Skill) -> Option<&[u8]> {
        self.skill_commands.get(&definition.id)
            .filter(|keys| self.can_customize_skill(definition)
                && !keys.is_empty() && resources::skills::valid_command_keys(keys))
            .map(Vec::as_slice)
    }

    pub fn set_skill_commands(&mut self, catalog: &Catalog, updates: &[(u16, Vec<u8>)]) -> Result<()> {
        let career = self.career(catalog)?;
        let mut seen = BTreeSet::new();
        let mut commands = self.skill_commands.clone();
        for (id, keys) in updates {
            let definition = career.skills.get(id).context("技能指令缺少当前职业定义")?;
            ensure!(*id != 0 && seen.insert(*id)
                && self.can_customize_skill(definition)
                && resources::skills::valid_command_keys(keys), "技能指令或当前技能资格无效");
            if keys.is_empty() || *keys == definition.command {
                commands.remove(id);
            } else {
                commands.insert(*id, keys.clone());
            }
        }
        ensure!(commands.len() <= usize::from(u8::MAX), "技能指令覆盖数量超过应答范围");
        self.skill_commands = commands;
        Ok(())
    }

    pub fn offer_skill_guide_branch(&self) -> bool {
        (self.job, self.grow) == (16, 1)
    }

    pub fn offer_skill_guide_candidates<'a>(&'a self, catalog: &'a Catalog) -> impl Iterator<Item = u16> + 'a {
        catalog.jobs.get(&self.job)
            .filter(move |_| self.offer_skill_guide_branch())
            .into_iter()
            .flat_map(|career| career.skills.values())
            .filter(move |skill| skill.offer_skill_guide && !skill.passive && !skill.tp
                && skill.required > 0 && i32::from(self.level) >= skill.required
                && skill.limit(self.grow, self.stage) > 0)
            .map(|skill| skill.id)
    }

    pub fn record_offer_skill_guide(&mut self, catalog: &Catalog, skill: u16) -> Result<bool> {
        ensure!(self.stage == 0 && self.offer_skill_guide_candidates(catalog).any(|id| id == skill),
            "当前职业阶段或技能不满足推荐引导资格");
        Ok(self.offer_skill_guides.insert(skill))
    }

    pub fn allows_switch_skill(&self, c: &Catalog, id: u16) -> bool {
        if (self.job, self.grow, id) != (16, 1, 48) {
            return false;
        }
        let Some(skill) = c.jobs.get(&self.job).and_then(|job| job.skills.get(&id)) else {
            return false;
        };
        !skill.passive && !skill.tp && self.skills.iter().any(|row| {
            let rank = i32::from(row.level);
            row.id == id && rank > 0 && rank <= skill.limit(self.grow, self.stage)
                && skill.required + (rank - 1) * skill.step <= i32::from(self.level)
                && skill.needs.iter().all(|(id, level)| {
                    self.skills.iter().any(|row| row.id == *id && row.level >= *level)
                })
        })
    }

    fn skill_discount(&self, skill: &Skill) -> bool {
        // 原生减免任务同时授予三觉，旧调试目录只有金额时沿用阶段条件。
        self.stage == 3
            && !skill.discounts.is_empty()
            && skill
                .discount_quest
                .is_none_or(|quest| self.claimed_milestones.contains(&quest_progress_id(quest)))
    }

    pub fn total_sp(&self, c: &Catalog) -> Result<i32> {
        c.sp[self.level as usize].checked_add(self.bonus_sp).context("SP overflow")
    }

    fn budget(&self, c: &Catalog, legacy_prices: bool) -> Result<(i32, i32)> {
        let job = self.career(c)?;
        let mut sp = self.total_sp(c)?;
        let mut tp = c.tp[self.level as usize]
            .checked_add(self.bonus_tp)
            .context("TP overflow")?;
        for row in &self.skills {
            let d = job.skills.get(&row.id).context("unknown skill")?;
            let discounted = self.skill_discount(d) || (legacy_prices && self.stage == 3);
            for rank in i32::from(row.floor) + 1..=i32::from(row.level) {
                let target = if d.tp { &mut tp } else { &mut sp };
                *target = target
                    .checked_sub(d.price(rank as u8, discounted)?)
                    .context("point overflow")?;
            }
        }
        Ok((sp, tp))
    }
    pub fn points(&self, c: &Catalog) -> Result<(u16, u16)> {
        self.available_points(c, true)
    }

    fn available_points(&self, c: &Catalog, allow_recovery: bool) -> Result<(u16, u16)> {
        let (mut s, t) = self.budget(c, false)?;
        // 缺少交付历史的三觉旧档可能已花完折扣后的 SP。只允许展示和退还，
        // 每次仍从原始总额扣除实际费用，不补点，也不让新增学习造成透支。
        if s < 0 && allow_recovery && self.stage == 3 && self.budget(c, true)?.0 >= 0 {
            s = 0;
        }
        Ok((s.try_into()?, t.try_into()?))
    }

    const MAX_AWAKENING: u8 = 3;

    fn supports_awakening(&self, job: &Career, stage: u8) -> bool {
        // 外传职业在基础分支直接声明觉醒技能，不需要先转入另一分支。
        stage <= Self::MAX_AWAKENING
            && (self.grow != 0
                || stage == 0
                || job.grants.iter().any(|&(grow, s, ..)| grow == self.grow && s == stage))
    }

    pub fn awakening_stages(&self, c: &Catalog) -> Result<Vec<u8>> {
        let job = self.career(c)?;
        Ok((0..=Self::MAX_AWAKENING)
            .filter(|&stage| self.supports_awakening(job, stage))
            .collect())
    }

    /// 已获赠的一觉固定主动按等级成长，保留原槽位和其他技能。
    pub fn grow_first_awakening(&mut self, c: &Catalog) -> Result<bool> {
        if self.stage == 0 {
            return Ok(false);
        }
        let job = self.career(c)?;
        let mut changed = false;
        let level = i32::from(self.level);
        for &(grow, stage, id, initial, minimum) in &job.grants {
            if stage != 1 || grow != self.grow || initial == 0 || self.level < minimum {
                continue;
            }
            let d = job.skills.get(&id).context("CHR grant missing skill")?;
            if !d.fixed || d.passive || d.tp || !d.second.contains(&1)
                || d.required <= 0 || level < d.required || d.step <= 0
                || d.prices.is_empty() || d.prices.iter().any(|&price| price != 0)
            {
                continue;
            }
            let rank = (1 + (level - d.required) / d.step).min(d.limit(self.grow, self.stage));
            if let Some(row) = self.skills.iter_mut().find(|r| r.id == id)
                && row.floor > 0 && i32::from(row.floor) < rank
            {
                row.floor = rank.try_into()?;
                row.level = row.level.max(row.floor);
                changed = true;
            }
        }
        Ok(changed)
    }

    pub fn refresh(&mut self, c: &Catalog, changing: bool) -> Result<()> {
        let job = self.career(c)?;
        ensure!(self.supports_awakening(job, self.stage), "觉醒阶段无效");
        let mut grants: Vec<(u16, u8)> = vec![];
        let mut grant = |id: u16, rank: u8| {
            if rank > 0 {
                if let Some((_, old)) = grants.iter_mut().find(|p| p.0 == id) {
                    *old = (*old).max(rank)
                } else {
                    grants.push((id, rank))
                }
            }
        };
        for &(g, s, id, rank, lv) in &job.grants {
            if (g == 255 || g == self.grow) && s <= self.stage && self.level >= lv {
                let d = job.skills.get(&id).context("CHR grant missing skill")?;
                if s == 0 || i32::from(self.level) >= d.required {
                    grant(id, rank.min(d.limit(self.grow, self.stage) as u8));
                }
            }
        }
        if self.stage == 3 {
            for d in job.skills.values().filter(|d| {
                !d.tp
                    && d.second.contains(&2)
                    && !d.discounts.is_empty()
                    && i32::from(self.level) >= d.required
            }) {
                let mut cap = d
                    .limit(self.grow, self.stage)
                    .min(1 + (i32::from(self.level) - d.required) / d.step.max(1))
                    .min(i32::from(u8::MAX));
                if !self.skill_discount(d) {
                    if changing {
                        continue;
                    }
                    // 旧档缺交付记录时只保留此前已赠的免费等级，升级也不补发。
                    let Some(row) = self.skills.iter().find(|row| row.id == d.id) else {
                        continue;
                    };
                    cap = cap.min(i32::from(row.floor));
                }
                let mut rank = 0;
                while i32::from(rank) < cap && d.price(rank + 1, true)? == 0 {
                    rank += 1
                }
                grant(d.id, rank)
            }
        }
        for r in &mut self.skills {
            let d = job.skills.get(&r.id).context("存档技能不在资源中")?;
            let floor = grants.iter().find(|g| g.0 == r.id).map_or(0, |g| g.1);
            if changing {
                // 新赠予覆盖已购的同一级，失效的旧赠予也不能变成已购等级。
                let paid = r.level.saturating_sub(r.floor.max(floor));
                r.level = floor
                    .saturating_add(paid)
                    .min(d.limit(self.grow, self.stage) as u8)
            }
            r.floor = floor;
            r.level = r.level.max(floor)
        }
        for (id, rank) in grants {
            if !self.skills.iter().any(|s| s.id == id) {
                self.skills.push(Row {
                    id,
                    level: rank,
                    floor: rank,
                    slot: u16::MAX,
                })
            }
        }
        self.grow_first_awakening(c)?;
        if changing {
            loop {
                let old = self.skills.len();
                let ranks = self
                    .skills
                    .iter()
                    .map(|r| (r.id, r.level))
                    .collect::<std::collections::BTreeMap<_, _>>();
                self.skills.retain(|r| {
                    r.level != 0
                        && (r.level <= r.floor
                            || job.skills[&r.id]
                                .needs
                                .iter()
                                .all(|(id, l)| ranks.get(id).copied().unwrap_or(0) >= *l))
                });
                if old == self.skills.len() {
                    break;
                }
            }
        }
        let mut ids = HashSet::new();
        let mut occupied = BTreeSet::new();
        for r in &self.skills {
            ensure!(
                ids.insert(r.id) && (r.slot == u16::MAX || r.slot < 206 && occupied.insert(r.slot)),
                "重复技能或槽位"
            );
            let d = &job.skills[&r.id];
            if r.level > r.floor {
                ensure!(
                    !d.fixed
                        && i32::from(r.level) <= d.limit(self.grow, self.stage)
                        && d.required + (i32::from(r.level) - 1) * d.step <= i32::from(self.level)
                        && d.needs.iter().all(|(id, l)| self
                            .skills
                            .iter()
                            .any(|s| s.id == *id && s.level >= *l)),
                    "不满足技能学习条件"
                );
            }
        }
        for r in self.skills.iter_mut().filter(|r| r.slot == u16::MAX) {
            let preferred = if job.skills[&r.id].passive {
                102..138
            } else {
                0..14
            };
            r.slot = if (200..=211).contains(&r.id) {
                138 + r.id - 200
            } else {
                preferred
                    .chain(14..138)
                    .chain(150..206)
                    .find(|s| !occupied.contains(s))
                    .context("技能槽不足")?
            };
            ensure!(occupied.insert(r.slot), "技能槽重复")
        }
        Ok(())
    }
    pub fn set_awakening(&mut self, c: &Catalog, stage: u8) -> Result<()> {
        let changing = self.stage != stage;
        self.stage = stage;
        self.refresh(c, changing)
    }
    pub fn edit(&mut self, c: &Catalog, stage: u8, sp: u16, tp: u16) -> Result<()> {
        self.set_awakening(c, stage)?;
        self.bonus_sp = 0;
        self.bonus_tp = 0;
        let (s, t) = self.budget(c, false)?;
        self.bonus_sp = i32::from(sp) - s;
        self.bonus_tp = i32::from(tp) - t;
        Ok(())
    }
    pub fn learn(&mut self, c: &Catalog, changes: &[(u16, i16)]) -> Result<()> {
        let job = self.career(c)?;
        let mut touched = HashSet::new();
        for &(id, delta) in changes {
            ensure!(delta != 0 && touched.insert(id), "重复或无效技能");
            ensure!(!job.skills.get(&id).is_some_and(|d| d.fixed), "固定等级技能不能手动调整");
            if !self.skills.iter().any(|r| r.id == id) {
                self.skills.push(Row {
                    id,
                    floor: 0,
                    level: 0,
                    slot: u16::MAX,
                })
            }
            let r = self.skills.iter_mut().find(|r| r.id == id).unwrap();
            r.level = (i16::from(r.level) + delta).try_into()?;
            ensure!(r.level >= r.floor, "低于赠予等级")
        }
        self.refresh(c, false)?;
        self.available_points(c, changes.iter().all(|&(_, delta)| delta < 0))?;
        Ok(())
    }
    pub fn reset_skills(&mut self, c: &Catalog) -> Result<()> {
        // 先按当前职业和交付记录核对赠予，旧档的免费等级仍由原下限约束。
        self.refresh(c, false)?;
        self.skills.retain_mut(|row| {
            row.level = row.floor;
            row.level > 0
        });
        self.points(c)?;
        Ok(())
    }
    pub fn bind(&mut self, c: &Catalog, a: u8, b: u8) -> Result<()> {
        ensure!(
            [a, b]
                .into_iter()
                .all(|s| s < 206 && !(138..150).contains(&s)),
            "无效槽位"
        );
        let job = self.career(c)?;
        let mut found = false;
        for row in &mut self.skills {
            let next = if row.slot == a as u16 {
                b
            } else if row.slot == b as u16 {
                a
            } else {
                continue;
            };
            ensure!(
                next >= 14 || !job.skills[&row.id].passive,
                "被动技能无法绑定"
            );
            row.slot = u16::from(next);
            found = true
        }
        ensure!(found, "两个槽都为空");
        Ok(())
    }
}
