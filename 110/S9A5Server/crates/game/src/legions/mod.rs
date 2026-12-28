use anyhow::{Context, Result, ensure};
use resources::{Card, Catalog, Dungeon};

#[derive(serde::Serialize, serde::Deserialize, Clone, Copy, Debug, PartialEq, Eq)]
pub enum Stage {
    Recruiting,
    Waiting,
    Picking,
    Ready,
    Loading,
    Fighting,
    Cleared,
    Finished,
}

/// 随队伍保留的招募显示，不包含成员身份、战局或未回显的请求尾部。
#[derive(serde::Serialize, serde::Deserialize, PartialEq, Clone)]
pub struct Recruitment {
    pub flags: [u8; 2],
    pub name: Vec<u8>,
    pub settings: [u8; 12],
    pub extra: [u8; 8],
}

impl std::fmt::Debug for Recruitment {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Recruitment").finish_non_exhaustive()
    }
}

#[derive(serde::Serialize, serde::Deserialize, PartialEq, Clone, Debug)]
pub struct Island {
    pub stage: Stage,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub recruitment: Option<Recruitment>,
    pub phase: usize,
    pub choices: [Card; 4],
    pub selected: [Option<Card>; 3],
    pub cell: [u8; 2],
    pub object: u16,
    pub seed: u32,
    pub rerolls: u16,
    pub dead: bool,
    #[serde(default)]
    pub room_changed: bool,
    pub run: u64,
    pub started: u64,
    pub elapsed: u64,
    pub cleared: usize,
    #[serde(default)]
    stage_ids: Option<[u32; 3]>,
    pub(crate) rng: u64,
}
impl Default for Island {
    fn default() -> Self {
        Self {
            stage: Stage::Recruiting,
            recruitment: None,
            phase: 0,
            choices: Default::default(),
            selected: Default::default(),
            cell: [0, 0],
            object: 0,
            seed: 0,
            rerolls: 0,
            dead: false,
            room_changed: false,
            run: 0,
            started: 0,
            elapsed: 0,
            cleared: 0,
            stage_ids: None,
            rng: 1,
        }
    }
}
impl Island {
    pub fn recruit(&mut self) -> Result<()> {
        ensure!(self.stage == Stage::Recruiting, "队伍已存在");
        self.stage = Stage::Waiting;
        Ok(())
    }
    fn next(&mut self) -> u32 {
        self.rng = self.rng.wrapping_mul(6364136223846793005).wrapping_add(1);
        (self.rng >> 32) as u32
    }
    fn roll(&mut self, c: &Catalog) -> Result<()> {
        for tier in 0..4 {
            let cards = c.cards.iter().filter(|v| v.tier == tier);
            let pool: Vec<_> = if tier == 3 {
                cards.skip(self.phase).take(1).collect()
            } else {
                cards.collect()
            };
            let sum: u64 = pool.iter().map(|v| u64::from(v.weight)).sum();
            ensure!(sum > 0, "empty card pool");
            let mut draw = u64::from(self.next()) % sum;
            let mut card = **pool
                .iter()
                .find(|v| {
                    if draw < u64::from(v.weight) {
                        true
                    } else {
                        draw -= u64::from(v.weight);
                        false
                    }
                })
                .context("empty pool")?;
            if card.maximum > card.value && card.step > 0 {
                let (min, max, step) = (
                    i32::from(card.value),
                    i32::from(card.maximum),
                    i32::from(card.step),
                );
                let values = ((max - min) / step + 1) as u32;
                card.value = i16::try_from(min + step * (self.next() % values) as i32)?;
            }
            self.choices[tier as usize] = card;
        }
        Ok(())
    }
    pub fn start(&mut self, c: &Catalog, run: u64, now: u64) -> Result<()> {
        ensure!(
            matches!(
                self.stage,
                Stage::Waiting | Stage::Picking | Stage::Finished
            ),
            "无法开始追踪"
        );
        if self.stage == Stage::Picking {
            // 重复开始仍是原局，不能用新目录覆盖已绑定的阶段。
            return self.validate_checkpoint(c);
        }
        *self = Self {
            stage: Stage::Picking,
            stage_ids: Some(stage_ids(c)?),
            run,
            started: now,
            rng: run,
            object: self.object,
            recruitment: self.recruitment.take(),
            ..Self::default()
        };
        self.roll(c)
    }
    pub fn redraw(&mut self, c: &Catalog) -> Result<()> {
        ensure!(
            matches!(self.stage, Stage::Picking | Stage::Ready),
            "当前无法重抽"
        );
        self.selected[self.phase] = None;
        self.stage = Stage::Picking;
        self.rerolls = self.rerolls.checked_add(1).context("重抽次数超出范围")?;
        self.roll(c)
    }
    pub fn pick(&mut self, c: &Catalog, id: u16, fame: u32) -> Result<()> {
        ensure!(
            matches!(self.stage, Stage::Picking | Stage::Ready),
            "当前无法选牌"
        );
        // 首选和重发都先按牌号解释，未命中才按本轮候选槽位解释。
        let card = *self
            .choices
            .iter()
            .find(|v| v.id == id)
            .or_else(|| self.choices.get(usize::from(id)))
            .context("未提供的作战牌")?;
        if self.stage == Stage::Ready {
            ensure!(
                self.selected[self.phase].is_some_and(|selected| selected.id == card.id),
                "当前场次已选定其他作战牌"
            );
            return Ok(());
        }
        ensure!(
            fame >= c.island_required_fame(card.tier),
            "名望不足以选择该作战档位"
        );
        self.selected[self.phase] = Some(card);
        self.stage = Stage::Ready;
        Ok(())
    }
    pub fn dungeon<'a>(&self, c: &'a Catalog) -> &'a Dungeon {
        &c.dungeons[self.phase]
    }
    pub fn enter(&mut self, c: &Catalog, phase: usize) -> Result<bool> {
        ensure!(phase == self.phase, "场次不符");
        if matches!(self.stage, Stage::Loading | Stage::Fighting) {
            return Ok(false);
        }
        ensure!(self.stage == Stage::Ready, "请先选牌");
        self.cell = self.dungeon(c).start;
        self.seed = self.next().max(1);
        self.object = match self.object {
            0 => (self.next() % 60000 + 16) as u16,
            65534..=65535 => 16,
            key => key + 1,
        };
        self.dead = false;
        self.room_changed = false;
        self.stage = Stage::Loading;
        Ok(true)
    }
    pub fn loaded(&mut self) -> Result<bool> {
        if self.stage == Stage::Fighting {
            return Ok(std::mem::take(&mut self.room_changed));
        }
        ensure!(self.stage == Stage::Loading, "场景尚未入场");
        self.stage = Stage::Fighting;
        Ok(true)
    }
    pub fn walk(&mut self, c: &Catalog, to: [u8; 2]) -> Result<bool> {
        ensure!(
            self.stage == Stage::Fighting && !self.dead && !self.room_changed,
            "当前房间尚未就绪或角色不能移动"
        );
        if self.cell == to {
            return Ok(false);
        }
        ensure!(
            self.dungeon(c).connects(self.cell, to),
            "当前房间没有通往目标的门"
        );
        self.room_changed = true;
        self.cell = to;
        Ok(true)
    }
    pub fn kill(&mut self, c: &Catalog, key: u32, now: u64) -> Result<bool> {
        ensure!(
            key == u32::from(self.object) && self.cell == self.dungeon(c).boss,
            "首领对象或房间错误"
        );
        if self.stage == Stage::Cleared {
            return Ok(false);
        }
        ensure!(
            self.stage == Stage::Fighting && !self.dead && !self.room_changed,
            "当前房间尚未就绪或无法击杀"
        );
        self.stage = Stage::Cleared;
        self.cleared = self.phase + 1;
        self.elapsed = now.saturating_sub(self.started);
        Ok(true)
    }
    pub fn retreat(&mut self) -> Result<()> {
        ensure!(
            matches!(self.stage, Stage::Loading | Stage::Fighting),
            "当前无法撤退"
        );
        self.stage = Stage::Ready;
        self.dead = false;
        self.room_changed = false;
        self.cell = [0; 2];
        self.seed = 0;
        Ok(())
    }
    pub fn abandon(&mut self) -> Result<()> {
        ensure!(self.stage != Stage::Recruiting, "无作战队伍");
        *self = Self {
            stage: Stage::Waiting,
            object: self.object,
            recruitment: self.recruitment.take(),
            ..Self::default()
        };
        Ok(())
    }
    pub fn camp(&mut self, c: &Catalog) -> Result<()> {
        match self.stage {
            Stage::Cleared if self.phase + 1 == c.dungeons.len() => self.stage = Stage::Finished,
            Stage::Cleared => {
                self.phase += 1;
                self.stage = Stage::Picking;
                self.roll(c)?
            }
            Stage::Loading | Stage::Fighting => self.retreat()?,
            _ => anyhow::bail!("当前不在副本内"),
        };
        Ok(())
    }

    pub fn validate_checkpoint(&mut self, c: &Catalog) -> Result<()> {
        let ids = stage_ids(c)?;
        ensure!(
            self.stage_ids.is_none_or(|saved| saved == ids)
                && self.phase < ids.len()
                && self.cleared <= self.phase + 1,
            "幽暗岛存档的阶段与当前资源不符"
        );
        let known_card = |card: &Card| {
            c.cards.iter().any(|known| {
                // 权重只影响下一次抽牌，不能用新权重否定已经抽出的牌。
                known.id == card.id
                    && known.tier == card.tier
                    && known.weight > 0
                    && card.weight > 0
                    && known.step == card.step
                    && known.maximum == card.maximum
                    && (known.value..=known.maximum.max(known.value)).contains(&card.value)
            })
        };
        let stage_card = |phase, card: &Card| {
            known_card(card)
                && (card.tier != 3
                    || c.cards
                        .iter()
                        .filter(|source| source.tier == 3)
                        .nth(phase)
                        .is_some_and(|source| source.id == card.id))
        };
        ensure!(
            self.selected
                .iter()
                .enumerate()
                .all(|(phase, card)| card.as_ref().is_none_or(|card| stage_card(phase, card)))
                && (self.run == 0
                    || self.choices.iter().enumerate().all(|(tier, card)| {
                        usize::from(card.tier) == tier && stage_card(self.phase, card)
                    })),
            "幽暗岛存档的作战牌与当前资源不符"
        );
        if matches!(
            self.stage,
            Stage::Loading | Stage::Fighting | Stage::Cleared
        ) {
            ensure!(
                self.dungeon(c)
                    .maps
                    .iter()
                    .any(|&(x, y, _)| self.cell == [x, y]),
                "幽暗岛存档的房间与当前资源不符"
            );
        }
        if self.run != 0 {
            self.stage_ids = Some(ids);
        }
        Ok(())
    }
}

fn stage_ids(c: &Catalog) -> Result<[u32; 3]> {
    let [first, second, third] = c.dungeons.as_slice() else {
        anyhow::bail!("幽暗岛阶段数超出协议容量")
    };
    Ok([first.id, second.id, third.id])
}
