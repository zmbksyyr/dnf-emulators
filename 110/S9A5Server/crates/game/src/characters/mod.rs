mod fame;
pub mod roster;

use crate::skills::Row;
use anyhow::{Context, Result, ensure};
use resources::{Career, Catalog};
use serde::{Deserialize, Serialize};

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Role {
    pub id: u16,
    pub name: String,
    pub job: u8,
    pub grow: u8,
    pub level: u8,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub experience: Option<u64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub clear_potion: Option<crate::dungeons::experience::ClearPotion>,
    pub stage: u8,
    pub bonus_sp: i32,
    pub bonus_tp: i32,
    pub skills: Vec<Row>,
    #[serde(default, skip_serializing_if = "std::collections::BTreeMap::is_empty")]
    pub skill_commands: std::collections::BTreeMap<u16, Vec<u8>>,
    /// 本分支技能引用的已交任务，随结算快照读取，不另存任务历史。
    #[serde(skip)]
    pub claimed_milestones: Vec<u32>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub created: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub last_town: Option<resources::TownSpawn>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub story_digest_level: Option<u8>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub selected_collection_box: Option<u8>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub pending_tutorial: Option<u32>,
    #[serde(default, skip_serializing_if = "std::collections::BTreeSet::is_empty")]
    pub skipped_cinematics: std::collections::BTreeSet<u16>,
    #[serde(default, skip_serializing_if = "std::collections::BTreeSet::is_empty")]
    pub offer_skill_guides: std::collections::BTreeSet<u16>,
    #[serde(default, skip_serializing_if = "std::collections::BTreeSet::is_empty")]
    pub read_synopses: std::collections::BTreeSet<u32>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub dungeon_life_opening_seen: bool,
}
impl Role {
    pub fn new_character(catalog: &Catalog, name: String, job: u8, grow: u8) -> Result<Self> {
        ensure!(
            !name.is_empty() && name.trim() == name && name.chars().all(char::is_alphanumeric),
            "角色名字无效"
        );
        let career = catalog.jobs.get(&job).context("职业不存在")?;
        let grow = if career.branches == [0] && grow == 1 {
            0
        } else {
            grow
        };
        ensure!(career.supports_creation(grow), "职业分支不可创建");
        let mut role = Self {
            id: 0,
            name,
            job,
            grow,
            level: 1,
            experience: None,
            clear_potion: None,
            stage: 0,
            bonus_sp: 0,
            bonus_tp: 0,
            skills: Vec::new(),
            skill_commands: Default::default(),
            claimed_milestones: Vec::new(),
            created: true,
            last_town: None,
            story_digest_level: None,
            selected_collection_box: None,
            pending_tutorial: None,
            skipped_cinematics: Default::default(),
            offer_skill_guides: Default::default(),
            read_synopses: Default::default(),
            dungeon_life_opening_seen: false,
        };
        role.refresh(catalog, false)?;
        role.points(catalog)?;
        Ok(role)
    }

    pub fn choose_first_job(&mut self, catalog: &Catalog, grow: u8) -> Result<()> {
        ensure!(
            grow != 0 && self.career(catalog)?.supports_creation(grow),
            "转职分支无效"
        );
        if self.grow == grow {
            return Ok(());
        }
        ensure!(self.grow == 0, "角色已转职");
        self.grow = grow;
        self.refresh(catalog, true)?;
        self.points(catalog)?;
        Ok(())
    }

    pub fn complete_tutorial(&mut self, dungeon: u32) -> Result<()> {
        ensure!(self.pending_tutorial == Some(dungeon), "当前角色没有此教程");
        self.pending_tutorial = None;
        Ok(())
    }

    pub fn career<'a>(&self, c: &'a Catalog) -> Result<&'a Career> {
        c.jobs.get(&self.job).context("unknown job")
    }

    pub fn cumulative_experience(&self, c: &Catalog) -> Result<u64> {
        let level = usize::from(self.level);
        let minimum = *c
            .experience
            .get(level.checked_sub(1).context("角色等级不能为零")?)
            .context("角色等级超出经验表")?;
        // 旧档可能高于当前曲线封顶。回包与结算前后都按同一范围取值。
        let cap = *c.experience.last().context("缺少累计经验表")?;
        Ok(self.experience.unwrap_or(minimum).max(minimum).min(cap))
    }

    pub fn gain_experience(&mut self, c: &Catalog, award: u64) -> Result<()> {
        let cap = *c.experience.last().context("缺少累计经验表")?;
        let current = self.cumulative_experience(c)?;
        let total = current.saturating_add(award).min(cap);
        let level = u8::try_from(c.experience.partition_point(|&start| start <= total))?;
        if level > self.level {
            self.level = level;
            self.refresh(c, false)?;
            self.points(c)?;
        }
        self.experience = Some(total);
        Ok(())
    }
}

pub trait Repository {
    fn roles(&self) -> Result<Vec<Role>>;
    fn roster(&self) -> Result<Vec<(u16, Role)>>;
    fn role_at_slot(&self, slot: u16) -> Result<Role>;
    fn get(&self, id: u16) -> Result<Role>;
    fn change<T>(&self, id: u16, edit: impl FnOnce(&mut Role) -> Result<T>) -> Result<T>;
}
