//! 白云溪谷。仅登记本局服务器已确认的固定目标与中央动态对象，不创建刷怪和结算事件。
use anyhow::{Context, Result, ensure};
use resources::dungeons::advanced::white_cloud::Objectives;
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};

#[cfg(test)]
mod tests;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Battle {
    pub run: u64,
    pub character: u16,
    pub dungeon: u32,
    pub difficulty: u8,
    pub members: u8,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Defeated {
    pub map: u32,
    pub ordinal: u32,
}

/// 死亡来源由产生该回执的服务端战局提供，独立于当前授权。
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct DeathReport {
    pub source: Battle,
    pub target: Defeated,
}

/// 由原局场景提供稳定的动态对象身份，不以模板或客户端累计数代替真实对象。
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct DynamicActor {
    pub instance: u64,
    pub map: u32,
    pub template: u32,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct DynamicReport {
    pub source: Battle,
    pub actor: DynamicActor,
}

// 旧存档的固定死亡仍是原 map/ordinal 形状；动态对象与其共用同一死亡顺序。
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(untagged)]
enum RecordedDeath {
    Fixed(Defeated),
    Dynamic(DynamicActor),
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Progress {
    battle: Battle,
    defeated: Vec<RecordedDeath>,
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    dynamic: BTreeMap<u64, DynamicActor>,
    gauge: u32,
    cleared: bool,
}

impl Progress {
    /// 此处要求上游已完成原局的选图和入场资格校验。
    pub fn start(rule: &Objectives, battle: Battle) -> Result<Self> {
        ensure!(
            battle.run != 0
                && battle.character != 0
                && battle.dungeon == rule.entrance.dungeon
                && battle.difficulty == rule.entrance.difficulty
                && (1..=4).contains(&battle.members),
            "白云溪谷战局身份或难度无效"
        );
        Ok(Self {
            battle,
            defeated: Vec::new(),
            dynamic: BTreeMap::new(),
            gauge: 0,
            cleared: false,
        })
    }

    pub fn gauge(&self) -> u32 {
        self.gauge
    }
    pub fn cleared(&self) -> bool {
        self.cleared
    }

    /// 从原始击杀顺序重算，拒绝跨档、伪造进度及提前终局。
    pub fn validate(&self, rule: &Objectives, battle: Battle) -> Result<()> {
        let mut restored = Self::start(rule, battle)?;
        ensure!(
            self.battle == battle
                && self.defeated.len() <= rule.targets.len().saturating_add(self.dynamic.len())
                && self
                    .dynamic
                    .iter()
                    .all(|(&instance, actor)| instance == actor.instance
                        && Self::valid_dynamic(rule, *actor)),
            "白云溪谷存档不属于原局"
        );
        restored.dynamic = self.dynamic.clone();
        let mut seen = BTreeSet::new();
        for &event in &self.defeated {
            ensure!(seen.insert(event), "白云溪谷存档有重复死亡");
            restored.apply_death(rule, event)?;
        }
        ensure!(self == &restored, "白云溪谷进度与死亡记录不符");
        Ok(())
    }

    pub fn defeat(
        &mut self,
        rule: &Objectives,
        authorized: Battle,
        report: DeathReport,
    ) -> Result<bool> {
        self.validate(rule, authorized)?;
        ensure!(
            report.source == authorized,
            "白云溪谷死亡回执不属于当前授权战局"
        );
        self.record(rule, RecordedDeath::Fixed(report.target))
    }

    fn valid_dynamic(rule: &Objectives, actor: DynamicActor) -> bool {
        actor.instance != 0
            && actor.map == rule.normal.map
            && rule.normal.templates.contains(&actor.template)
    }

    /// 登记可信原局场景实际创建的中央普通对象，身份不能重用到别的模板。
    pub fn register_dynamic(
        &mut self,
        rule: &Objectives,
        authorized: Battle,
        report: DynamicReport,
    ) -> Result<bool> {
        self.validate(rule, authorized)?;
        let actor = report.actor;
        ensure!(
            report.source == authorized && Self::valid_dynamic(rule, actor),
            "白云溪谷动态对象不属于当前原局中央组"
        );
        if let Some(original) = self.dynamic.get(&actor.instance) {
            ensure!(*original == actor, "白云溪谷原动态对象已变化");
            return Ok(false);
        }
        ensure!(!self.cleared, "白云溪谷已经通关");
        self.dynamic.insert(actor.instance, actor);
        Ok(true)
    }

    pub fn defeat_dynamic(
        &mut self,
        rule: &Objectives,
        authorized: Battle,
        report: DynamicReport,
    ) -> Result<bool> {
        self.validate(rule, authorized)?;
        ensure!(
            report.source == authorized,
            "白云溪谷动态死亡回执不属于当前授权战局"
        );
        self.record(rule, RecordedDeath::Dynamic(report.actor))
    }

    fn record(&mut self, rule: &Objectives, event: RecordedDeath) -> Result<bool> {
        if self.defeated.contains(&event) {
            return Ok(false);
        }
        self.apply_death(rule, event)?;
        Ok(true)
    }

    fn apply_death(&mut self, rule: &Objectives, event: RecordedDeath) -> Result<()> {
        ensure!(!self.cleared, "白云溪谷已经通关");
        let member = usize::from(self.battle.members - 1);
        let (points, boss) = match event {
            RecordedDeath::Dynamic(actor) => {
                ensure!(
                    self.dynamic.get(&actor.instance) == Some(&actor),
                    "白云溪谷死亡对象未在原局登记"
                );
                (rule.normal.scores[member], false)
            }
            RecordedDeath::Fixed(target_event) => {
                let target = rule
                    .targets
                    .values()
                    .find(|actor| {
                        (actor.map, actor.ordinal) == (target_event.map, target_event.ordinal)
                    })
                    .context("白云溪谷死亡对象不是固定目标")?;
                ensure!(self.gauge >= target.minimum, "白云溪谷目标尚未开放");
                (target.scores[member], target.boss)
            }
        };
        self.gauge = self.gauge.saturating_add(points).min(rule.maximum);
        self.cleared = boss;
        self.defeated.push(event);
        Ok(())
    }
}
