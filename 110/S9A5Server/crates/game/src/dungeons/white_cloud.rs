//! 白云溪谷。仅登记本局服务器已确认的固定目标死亡，不创建刷怪和结算事件。
use anyhow::{Context, Result, ensure};
use resources::dungeons::advanced::white_cloud::Objectives;
use serde::{Deserialize, Serialize};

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

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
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

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Progress {
    battle: Battle,
    defeated: Vec<Defeated>,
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
            self.battle == battle && self.defeated.len() <= rule.targets.len(),
            "白云溪谷存档不属于原局"
        );
        for &event in &self.defeated {
            ensure!(restored.record(rule, event)?, "白云溪谷存档有重复死亡");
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
        self.record(rule, report.target)
    }

    fn record(&mut self, rule: &Objectives, event: Defeated) -> Result<bool> {
        if self.defeated.contains(&event) {
            return Ok(false);
        }
        let target = rule
            .targets
            .values()
            .find(|actor| (actor.map, actor.ordinal) == (event.map, event.ordinal))
            .context("白云溪谷死亡对象不是固定目标")?;
        ensure!(
            !self.cleared && self.gauge >= target.minimum,
            "白云溪谷目标尚未开放或已经通关"
        );
        let points = target.scores[usize::from(self.battle.members - 1)];
        self.gauge = self.gauge.saturating_add(points).min(rule.maximum);
        self.cleared = target.boss;
        self.defeated.push(event);
        Ok(true)
    }
}
