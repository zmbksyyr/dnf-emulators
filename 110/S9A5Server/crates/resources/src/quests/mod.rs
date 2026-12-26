pub mod milestones;
mod script;
pub use script::QuestScript;

use crate::{
    items::{BagPage, ItemCatalog},
    pvf::tokens::{resource_path, sections},
    pvf::{Archive, Token},
};
use milestones::{Milestone, MonsterReward, RewardItem, SoloObjective};
use anyhow::Result;
use std::collections::{BTreeMap, BTreeSet};

const PROGRESS_ID_PREFIX: u32 = 0x8000_0000;

pub const fn quest_progress_id(id: u16) -> u32 {
    PROGRESS_ID_PREFIX + id as u32
}

#[derive(Default, PartialEq)]
pub struct Catalog {
    scripts: BTreeMap<u16, QuestScript>,
    successors: BTreeMap<u16, Vec<u16>>,
    quests: BTreeMap<u16, Quest>,
    rewards: Option<RewardTable>,
}

#[derive(PartialEq)]
pub struct Quest {
    pub progress: Milestone,
    pub accept_npc: u32,
    pub complete_npc: Option<u32>,
    pub objective: Objective,
    pub level: (u8, u32),
    pub minimum_fame: u32,
    pub force_trade_attach: bool,
    prerequisites: Vec<Vec<u16>>,
    pub accept_collision: Option<u16>,
    collisions: Vec<u16>,
    pub related: Vec<u16>,
    pub epic: bool,
    pub awakening: Option<u8>,
    character_targets: Vec<(u8, Option<u8>, Option<u8>)>,
    minimum_stage: Option<u8>,
    pub episode_town: bool,
    alternative_npcs: Vec<(u32, u32, u16)>,
    reveal_on_accept: Vec<u32>,
    character_rewards: Vec<(u8, Option<u8>, RewardItem)>,
    gold_multiple: u32,
    difficulty: String,
    reward_uses_role_level: bool,
}

#[derive(PartialEq)]
pub enum Objective {
    Meet(u32),
    Cinematic { movie: u32, town: u32, area: u32, npc: u32 },
    ReachTown(TownRange),
    Battle(SoloObjective),
    Deliver(Vec<RewardItem>),
    Collect {
        items: Vec<RewardItem>,
        sources: Vec<MonsterReward>,
    },
}

#[derive(PartialEq)]
pub struct TownRange {
    pub town: u32,
    pub area: u32,
    origin: [i32; 2],
    size: [i32; 2],
}

impl TownRange {
    pub fn contains(&self, position: crate::TownSpawn) -> bool {
        (position.town, position.area) == (self.town, self.area)
            && [position.x, position.y].into_iter()
                .zip(self.origin.into_iter().zip(self.size))
                .all(|(point, (start, size))| {
                    (0..i64::from(size)).contains(&(i64::from(point) - i64::from(start)))
                })
    }
}

#[derive(PartialEq)]
struct RewardTable {
    gold: Vec<i32>,
    experience: Vec<[u32; 2]>,
    difficulty: BTreeMap<String, u32>,
    basic: u32,
    penalties: [[u32; 3]; 2],
    epic_penalties: Option<[[u32; 3]; 2]>,
}

impl Catalog {
    pub fn load(archive: &mut Archive, items: &ItemCatalog) -> Result<Self> {
        if !archive.contains("list/quest.lst")? {
            return Ok(Self::default());
        }
        let mut by_path = BTreeMap::<_, Vec<_>>::new();
        for (id, path) in archive.read_list("list/quest.lst")? {
            let path = path.replace('\\', "/").to_ascii_lowercase();
            if (1..40000).contains(&id) && path.ends_with(".qst") {
                by_path.entry(path).or_default().push(id as u16);
            }
        }
        let paths: Vec<_> = by_path.keys().cloned().collect();
        archive.index(&paths)?;
        let mut present = Vec::new();
        for path in paths {
            if archive.contains(&path)? {
                present.push(path);
            }
        }
        let rewards = if archive.contains("n_quest/questparameter.etc")? {
            RewardTable::parse(&archive.read_tokens("n_quest/questparameter.etc")?)
        } else {
            None
        };
        let mut jobs = BTreeMap::new();
        if archive.contains("list/character.lst")? {
            for (id, path) in archive.read_list("list/character.lst")? {
                let tokens = archive.read_tokens(&resource_path("character", &path))?;
                if let Some(label) = sections(&tokens).find_map(|(tag, values)| {
                    (tag == "[job]").then(|| text(values)).flatten()
                }) {
                    jobs.insert(label.to_ascii_lowercase(), u8::try_from(id)?);
                }
            }
        }
        let mut quests = BTreeMap::new();
        let mut scripts = BTreeMap::new();
        archive.visit_tokens(&present, |path, tokens| {
            for &id in &by_path[path] {
                scripts.insert(id, QuestScript::read(path, tokens));
                if let Some(quest) = Quest::parse(id, tokens, items, &jobs)
                    && (quest.progress.gold > 0 || rewards.is_some())
                {
                    quests.insert(id, quest);
                }
            }
            Ok(())
        })?;
        // 城镇过场只在电影表登记且 CMT 自身声明城镇地图时开放。
        let movies = if quests.values().any(|q| matches!(q.objective, Objective::Cinematic { .. }))
            && archive.contains("list/cinematic.lst")? {
            Some(archive.shared_list("list/cinematic.lst")?)
        } else { None };
        let mut town_movies = BTreeSet::new();
        for quest in quests.values() {
            let Objective::Cinematic { movie, .. } = quest.objective else { continue };
            let Some(listed) = movies.as_ref().and_then(|m| m.get(&(movie as i32))) else { continue };
            let path = listed.replace('\\', "/").to_ascii_lowercase();
            let path = if archive.contains(&path)? { path } else { resource_path("cinematic", &path) };
            if archive.contains(&path)? && sections(&archive.read_tokens(&path)?)
                .any(|(tag, values)| tag == "[MAP]" && matches!(values, [v] if number(v) == Some(-1))) {
                town_movies.insert(movie);
            }
        }
        quests.retain(|_, q| !matches!(q.objective, Objective::Cinematic { movie, .. } if !town_movies.contains(&movie)));
        // 反向索引只表示候选关系。接取仍须逐组验证前置、职业、等级和互斥。
        let mut successors = BTreeMap::<_, Vec<_>>::new();
        for (&id, script) in &scripts {
            for &parent in script.prerequisites.iter().flatten() {
                if let Ok(parent) = u16::try_from(parent)
                    && parent != id && scripts.contains_key(&parent)
                {
                    let next = successors.entry(parent).or_default();
                    if next.last() != Some(&id) {
                        next.push(id);
                    }
                }
            }
        }
        Ok(Self { scripts, successors, quests, rewards })
    }

    pub fn scripts(&self) -> &BTreeMap<u16, QuestScript> {
        &self.scripts
    }

    pub fn successors(&self, id: u16) -> &[u16] {
        self.successors.get(&id).map_or(&[], Vec::as_slice)
    }

    /// 使用交付后的任务状态。并行主线只需满足最低门槛，不沿后继继续跳级。
    pub fn next_epic_level(
        &self, id: u16, job: u8, grow: u8, stage: u8, completed: &[u32], active: &[u32],
    ) -> Option<u8> {
        let done = |q: &i32| completed.contains(&(*q as u32));
        let running = |q: &i32| active.contains(&(*q as u32));
        self.successors(id).iter().filter_map(|&next| {
            let script = self.scripts.get(&next)?;
            if script.grade != "[epic]" || completed.contains(&u32::from(next))
                || active.contains(&u32::from(next))
            {
                return None;
            }
            if !script.prerequisites.iter().any(|group| {
                group.contains(&i32::from(id)) && group.iter().all(done)
            }) || script.collisions.iter().any(done)
                || script.collisions.iter().chain(&script.accept_collisions).any(running)
            {
                return None;
            }
            if let Some(quest) = self.get(next) {
                return quest.matches_character(job, grow, stage).then_some(quest.level.0);
            }
            // 地图或 NPC 尚未装配时，通用主线仍可从 QST 取得等级，不开放接取。
            let (min, max) = script.level?;
            if !matches!(script.job.as_str(), "" | "[all]") || !script.characters.is_empty()
                || script.grow.unwrap_or(-1) != -1 || script.stage.unwrap_or(-1) != -1
                || min <= 0 || min > max
            {
                return None;
            }
            u8::try_from(min).ok()
        }).min()
    }

    pub fn get(&self, id: u16) -> Option<&Quest> {
        self.quests.get(&id)
    }

    pub fn by_progress_id(&self, id: u32) -> Option<&Quest> {
        let quest = u16::try_from(id.checked_sub(PROGRESS_ID_PREFIX)?).ok()?;
        self.get(quest)
    }

    pub fn definitions(&self) -> impl ExactSizeIterator<Item = (&u16, &Quest)> {
        self.quests.iter()
    }

    pub fn retain(&mut self, keep: impl FnMut(&u16, &mut Quest) -> bool) {
        self.quests.retain(keep);
    }

    pub fn revealed_accept_target(&self, quest: &Quest, completed: &[u32]) -> Option<u32> {
        let Objective::Meet(target) = quest.objective else {
            return None;
        };
        (target != quest.accept_npc
            && quest.complete_npc == Some(target)
            && quest.completed_prerequisite_groups(completed).flatten().any(|id| {
                    self.get(*id).is_some_and(|previous| {
                        previous.reveal_on_accept.contains(&quest.accept_npc)
                    })
            }))
        .then_some(target)
    }

    pub fn gold(&self, quest: &Quest, level: u8) -> Option<i64> {
        if quest.progress.gold > 0 {
            return Some(quest.progress.gold);
        }
        let table = self.rewards.as_ref()?;
        let (index, percent) = table.level_factor(quest, level)?;
        let amount = i64::from(*table.gold.get(index)?);
        let gold = amount.checked_mul(i64::from(percent))? / 100;
        gold.checked_mul(i64::from(quest.gold_multiple))
            .map(|value| value / 100)
    }

    pub fn experience(&self, quest: &Quest, level: u8) -> Option<u32> {
        let table = self.rewards.as_ref()?;
        let (index, percent) = table.level_factor(quest, level)?;
        let [base, extra] = *table.experience.get(index)?;
        let difficulty = table
            .difficulty
            .get(&quest.difficulty)
            .copied()
            .unwrap_or(100);
        let amount = u64::from(base).checked_mul(u64::from(difficulty))? / 100;
        let amount = amount.checked_mul(100 + u64::from(extra))? / 100;
        u32::try_from(amount.checked_mul(u64::from(percent))? / 100).ok()
    }

    pub(crate) fn base_experience(&self, level: u8) -> Option<u32> {
        let index = usize::from(level.checked_sub(1)?);
        Some(self.rewards.as_ref()?.experience.get(index)?[0])
    }
}

impl Quest {
    pub fn requires_quest(&self, id: u16) -> bool {
        self.prerequisites.iter().any(|group| group.contains(&id))
    }
    pub fn rewards_for_character(&self, job: u8, grow: u8) -> impl Iterator<Item = &RewardItem> {
        self.character_rewards.iter().filter_map(move |(owner, branch, reward)| {
            (*owner == job && branch.is_none_or(|branch| branch == grow)).then_some(reward)
        })
    }

    fn completed_prerequisite_groups<'a>(&'a self, completed: &'a [u32]) -> impl Iterator<Item = &'a [u16]> {
        self.prerequisites.iter().map(Vec::as_slice)
            .filter(|group| group.iter().all(|&id| completed.contains(&u32::from(id))))
    }

    pub fn prerequisites_met(&self, completed: &[u32]) -> bool {
        (self.prerequisites.is_empty() || self.completed_prerequisite_groups(completed).next().is_some())
            && !self.collisions.iter().any(|&id| completed.contains(&u32::from(id)))
    }

    pub fn conflicts_with_active(&self, active: &[u32]) -> bool {
        self.collisions.iter().chain(self.accept_collision.iter())
            .any(|&id| active.contains(&u32::from(id)))
    }

    pub fn matches_character(&self, job: u8, grow: u8, stage: u8) -> bool {
        self.minimum_stage.is_none_or(|minimum| stage >= minimum)
            && self.awakening.is_none_or(|next| stage.checked_add(1) == Some(next))
            && (self.character_targets.is_empty() || self.character_targets.iter().any(|&(owner, branch, phase)| {
                owner == job && branch.is_none_or(|branch| branch == grow) && phase.is_none_or(|phase| phase == stage)
            }))
    }

    pub fn npc(&self, original: u32, completed: &[u32]) -> u32 {
        let mut current = original;
        for &(source, replacement, required) in &self.alternative_npcs {
            if (source == current || source == original) && completed.contains(&u32::from(required))
            {
                current = replacement;
            }
        }
        current
    }

    fn parse(id: u16, tokens: &[Token], items: &ItemCatalog, jobs: &BTreeMap<String, u8>) -> Option<Self> {
        let mut fields = BTreeMap::new();
        let mut alternatives = Vec::new();
        let mut prerequisites = Vec::new();
        let mut accept_collision = None;
        let mut collisions = Vec::new();
        let mut reveal_on_accept = Vec::new();
        let mut visibility: Option<(Option<u32>, Option<&str>, Option<&str>)> = None;
        let mut text_variant: Option<bool> = None;
        let mut dialog_end = None;
        let mut reward_notice = None;
        let mut script = sections(tokens);
        while let Some((tag, values)) = script.next() {
            if let Some(end) = dialog_end.take() {
                if tag != end || !values.is_empty() {
                    return None;
                }
                continue;
            }
            if let Some(has_selector) = &mut text_variant {
                match (tag, values) {
                    ("[character]", [job, grow, stage]) if !*has_selector
                        && character_label(job) && number(grow)? >= -1 && number(stage)? >= -1 => {
                        *has_selector = true;
                    }
                    ("[name]" | "[depend message]" | "[condition message]" | "[solve message]", [message])
                        if *has_selector && display_text(message) => (),
                    ("[/change depend on grow job]", []) if *has_selector => text_variant = None,
                    _ => return None,
                }
                continue;
            }
            if let Some((npc, condition, action)) = &mut visibility {
                match (tag, values) {
                    ("[npc]", [value]) if npc.is_none() => *npc = Some(positive(value)?),
                    ("[/npc]", []) if npc.is_some() => (),
                    ("[condition]", _) if condition.is_none() => {
                        let value = text(values)?;
                        if !matches!(value, "[accept]" | "[clear]" | "[clearable]") {
                            return None;
                        }
                        *condition = Some(value);
                    }
                    ("[visibility]", _) if action.is_none() => {
                        let value = text(values)?;
                        if !matches!(value, "[show]" | "[hide]" | "[delete]") {
                            return None;
                        }
                        *action = Some(value);
                    }
                    ("[/npc visibility]", []) => {
                        let npc = (*npc)?;
                        // The client applies the QST visibility rules from the current quest snapshot.
                        if ((*condition)?, (*action)?) == ("[accept]", "[show]") {
                            reveal_on_accept.push(npc);
                        }
                        visibility = None;
                    }
                    _ => return None,
                }
                continue;
            }
            match tag {
                "[change depend on grow job]" if values.is_empty() => {
                    text_variant = Some(false);
                    continue;
                }
                "[depend message depend on job]" | "[solve message depend on job]" => {
                    let [job, message] = values else { return None; };
                    if !character_label(job) || !display_text(message) { return None; }
                    continue;
                }
                "[/int data]"
                | "[/pre required quest]"
                | "[/reward int data]"
                | "[/reward selection int data]"
                | "[/reward select int data]"
                | "[/target character]"
                | "[/change town name on quest clear]"
                | "[/episode town use]"
                | "[/not use fatigue quest]"
                | "[/dungeon info]"
                | "[/monster reward item]" => continue,
                "[npc visibility]" if values.is_empty() => {
                    visibility = Some((None, None, None));
                    continue;
                }
                "[dialog]" | "[dialog depend on job]" => {
                    let job_dependent = tag == "[dialog depend on job]";
                    room_dialog(values, job_dependent)?;
                    dialog_end = Some(if job_dependent { "[/dialog depend on job]" } else { "[/dialog]" });
                    continue;
                }
                "[get quest item noti]" if values.is_empty() && reward_notice.is_none() => {
                    let Some(("[item index]", [item])) = script.next() else { return None };
                    let Some(("[noti message]", [message])) = script.next() else { return None };
                    if positive(item).is_none() || !display_text(message)
                        || !matches!(script.next(), Some(("[/get quest item noti]", [])))
                    {
                        return None;
                    }
                    reward_notice = positive(item);
                    continue;
                }
                "[reward item trade instance]" if matches!(values, [value] if matches!(number(value), Some(0 | 1))) => (),
                "[pre required quest]" => {
                    let group = values.iter().map(|token| {
                        u16::try_from(number(token)?).ok().filter(|&v| (1..40000).contains(&v) && v != id)
                    }).collect::<Option<Vec<_>>>()?;
                    if !group.is_empty() {
                        prerequisites.push(group);
                    }
                    continue;
                }
                "[collision accept quest]" if accept_collision.is_none() => {
                    let [value] = values else { return None };
                    accept_collision = Some(quest_reference(value, id)?);
                    continue;
                }
                "[/collision accept quest]" if accept_collision.is_some() && values.is_empty() => continue,
                "[collision quest]" => {
                    for value in values {
                        collisions.push(quest_reference(value, id)?);
                    }
                    continue;
                }
                "[/collision quest]" if values.is_empty() => continue,
                "[go guide]" => (),
                "[/go guide]" => continue,
                "[alternative npc index]" => {
                    let [source, replacement, condition, required] = values else {
                        return None;
                    };
                    let required = u16::try_from(positive(required)?).ok()?;
                    if text(std::slice::from_ref(condition))? != "[cleared quest]"
                        || required >= 40000
                        || required == id
                    {
                        return None;
                    }
                    alternatives.push((positive(source)?, positive(replacement)?, required));
                    continue;
                }
                "[name]"
                | "[depend message]"
                | "[condition message]"
                | "[solve message]"
                | "[grade]"
                | "[difficulty]"
                | "[npc index]"
                | "[complete npc index]"
                | "[job]"
                | "[grow type]"
                | "[grow number]"
                | "[job change quest]"
                | "[target character]"
                | "[episode town use]"
                | "[not use fatigue quest]"
                | "[change town name on quest clear]"
                | "[change name]"
                | "[name change town index]"
                | "[level]"
                | "[fame value]"
                | "[imagine level]"
                | "[starting epic quest to new job]"
                | "[type]"
                | "[dungeon info]"
                | "[monster reward item]"
                | "[sub type]"
                | "[int data]"
                | "[reward type]"
                | "[reward int data]"
                | "[reward selection int data]"
                | "[reward select int data]"
                | "[ignore quest level 4 exp]"
                | "[gold multiple]"
                | "[exposed by npc]"
                | "[first exposed by npc]"
                | "[relation quest]" => (),
                _ => return None,
            }
            if fields.insert(tag, values).is_some() {
                return None;
            }
        }
        // 部分原始脚本以完整普通对话行结束，省略尾部闭标签。职业对话仍需显式闭合。
        if visibility.is_some() || text_variant.is_some() || dialog_end == Some("[/dialog depend on job]") {
            return None;
        }
        let field = |tag| fields.get(tag).copied().unwrap_or_default();
        let grade = text(field("[grade]"))?;
        let epic = grade == "[epic]";
        if let Some(starting) = fields.get("[starting epic quest to new job]")
            && (!epic || !matches!(*starting, [value] if number(value) == Some(2)))
        {
            return None;
        }
        let advancement = scalar(field("[job change quest]"), 0)?;
        let awakening_route = epic && matches!(advancement, 3 | 4);
        let target_stage = advancement.checked_sub(1).and_then(|stage| u8::try_from(stage).ok());
        let awakening = match (text(field("[reward type]")), field("[reward int data]")) {
            (Some("[awakening type]"), [stage]) if awakening_route
                && u8::try_from(number(stage)?).ok() == target_stage => target_stage,
            (None, _) if !fields.contains_key("[reward type]") => None,
            (Some("[item]"), _) => None,
            _ => return None,
        };
        let mut character_targets = Vec::new();
        let selector = |value: i32, maximum: u8| match value {
            -1 => Some(None),
            value => Some(Some(u8::try_from(value).ok().filter(|&value| value <= maximum)?)),
        };
        if fields.contains_key("[target character]") {
            let (targets, tail) = field("[target character]").as_chunks::<3>();
            if targets.is_empty() || !tail.is_empty() {
                return None;
            }
            for [job, grow, stage] in targets {
                let label = text(std::slice::from_ref(job))?.to_ascii_lowercase();
                let row = (*jobs.get(&label)?, selector(number(grow)?, 15)?, selector(number(stage)?, 3)?);
                if character_targets.contains(&row) {
                    return None;
                }
                character_targets.push(row);
            }
        }
        if awakening_route {
            let Some(&(first_job, first_branch, _)) = character_targets.first() else { return None };
            if !field("[episode town use]").is_empty()
                || !field("[not use fatigue quest]").is_empty()
                || !first_branch.is_some_and(|branch| (1..=5).contains(&branch))
                || character_targets.iter().any(|&(job, branch, stage)| {
                    job != first_job || branch != first_branch || !stage.is_some_and(|stage| i32::from(stage) >= advancement - 2)
                }) {
                return None;
            }
            if let Some(basis) = fields.get("[grow number]")
                && !(0..=5).contains(&scalar(basis, -1)?)
            {
                return None;
            }
            if fields.contains_key("[change town name on quest clear]")
                && (!field("[change town name on quest clear]").is_empty()
                    || !(matches!(field("[change name]"), [name] if display_text(name))
                        || advancement == 4 && field("[change name]").is_empty())
                    || !matches!(field("[name change town index]"), [town] if positive(town).is_some()))
            {
                return None;
            }
        } else if advancement != 0 || ["[episode town use]", "[not use fatigue quest]",
            "[change town name on quest clear]", "[change name]", "[name change town index]"]
            .iter().any(|tag| fields.contains_key(tag))
        {
            return None;
        }
        let job = match fields.get("[job]") {
            Some(values) => text(values)?,
            None => "[all]",
        };
        let grow = selector(scalar(field("[grow type]"), -1)?, 15)?;
        let stage = if awakening_route { None } else { selector(scalar(field("[grow number]"), -1)?, 3)? };
        if job != "[all]" && character_targets.is_empty() {
            character_targets.push((*jobs.get(&job.to_ascii_lowercase())?, grow, stage));
        } else if job != "[all]" || grow.is_some() || stage.is_some() {
            // 两套限定同时出现且语义未确定时，不能把它们当作任选其一。
            return None;
        }
        if !matches!(grade, "[side]" | "[mission]" | "[epic]" | "[episode]" | "[guide]")
            || !field("[reward selection int data]").is_empty()
            || !field("[reward select int data]").is_empty()
        {
            return None;
        }
        let [min, max] = field("[level]") else {
            return None;
        };
        let min = u8::try_from(number(min)?).ok().filter(|&v| v > 0)?;
        let max = positive(max).filter(|&v| v >= u32::from(min))?;
        if let Some(imagine) = fields.get("[imagine level]") {
            let imagine = scalar(imagine, -1)?;
            if !epic || !(1..=i32::from(u8::MAX)).contains(&imagine) {
                return None;
            }
        }
        let subtype = scalar(field("[sub type]"), -1)?;
        let battle_dungeon = || match field("[dungeon info]") {
            [id, difficulty] if matches!(number(difficulty)?, -1 | 0) => positive(id),
            _ => None,
        };
        let mut target_count = 1;
        let objective = match (text(field("[type]"))?, subtype, field("[int data]")) {
            ("[look cinematic]", -1, [movie]) if field("[dungeon info]").is_empty()
                && field("[monster reward item]").is_empty() =>
            {
                let [town, area, npc, mode, direction] = field("[go guide]") else { return None };
                if number(mode)? != -1 || !character_label(direction) { return None; }
                Objective::Cinematic {
                    movie: positive(movie)?, town: u32::try_from(number(town)?).ok()?,
                    area: u32::try_from(number(area)?).ok()?, npc: positive(npc)?,
                }
            }
            ("[meet npc]", -1 | 1, [target])
                if !fields.contains_key("[monster reward item]")
                    && !fields.contains_key("[dungeon info]") =>
            {
                Objective::Meet(positive(target)?)
            }
            ("[reach the range]", 1, [town, area, x, y, width, height])
                if field("[dungeon info]").is_empty() && field("[monster reward item]").is_empty() =>
            {
                Objective::ReachTown(TownRange {
                    town: u32::try_from(number(town)?).ok()?,
                    area: u32::try_from(number(area)?).ok()?,
                    origin: [number(x)?, number(y)?],
                    size: [i32::try_from(positive(width)?).ok()?, i32::try_from(positive(height)?).ok()?],
                })
            }
            ("[seeking]", -1, target) => collection(
                target,
                field("[dungeon info]"),
                field("[monster reward item]"),
                items,
            )?,
            ("[seek n meet npc]", -1, [target @ .., npc])
                if field("[monster reward item]").is_empty()
                    && field("[dungeon info]").is_empty()
                    && positive(npc)? == u32::try_from(scalar(field("[complete npc index]"), -1)?).ok()? =>
            {
                Objective::Deliver(collection_items(target, items)?)
            }
            ("[hunt monster]", -1, [id, difficulty, monster, count])
            | ("[hunt enemy]", -1, [id, difficulty, monster, Token { kind: 0, value: 1, .. }, count])
                if number(difficulty)? == -1 && field("[monster reward item]").is_empty() =>
            {
                let dungeon = positive(id)?;
                if battle_dungeon() != Some(dungeon) {
                    return None;
                }
                target_count = positive(count).filter(|&count| count <= 0x1ff)?;
                Objective::Battle(SoloObjective::Kill { dungeon, monster: positive(monster)? })
            }
            ("[clear map]", -1, [map]) if field("[monster reward item]").is_empty() => {
                Objective::Battle(SoloObjective::ClearMap {
                    dungeon: battle_dungeon()?,
                    map: positive(map)?,
                })
            }
            ("[clear a dungeon]", -1, [id, difficulty])
                if matches!(number(difficulty)?, -1 | 0)
                    && field("[monster reward item]").is_empty() =>
            {
                let dungeon = positive(id)?;
                if !field("[dungeon info]").is_empty() && battle_dungeon() != Some(dungeon) {
                    return None;
                }
                Objective::Battle(SoloObjective::Clear { dungeon })
            }
            _ => return None,
        };
        if awakening.is_some() && !matches!(objective, Objective::Meet(_)) {
            return None;
        }
        let accept_npc = u32::try_from(scalar(field("[npc index]"), -1)?).ok()?;
        if accept_npc == 0 {
            return None;
        }
        let complete_npc = match scalar(field("[complete npc index]"), -1)? {
            -1 => None,
            0 if matches!(objective, Objective::Battle(_)) => None,
            value if value > 0 => Some(value as u32),
            _ => return None,
        };
        let mut npcs = BTreeSet::from([accept_npc]);
        npcs.extend(complete_npc);
        if let Objective::Meet(target) = objective {
            npcs.insert(target);
        }
        for &(source, replacement, _) in &alternatives {
            if !npcs.contains(&source) || !npcs.insert(replacement) {
                return None;
            }
        }
        let mut rewards = if awakening.is_some() { &[] } else { field("[reward int data]") };
        let mut gold = None;
        let mut grants = Vec::new();
        let mut character_rewards = Vec::new();
        while let Some((template, tail)) = rewards.split_first() {
            let template = u32::try_from(number(template)?).ok()?;
            if let [marker, job, grow, amount, rest @ ..] = tail
                && text(std::slice::from_ref(marker)) == Some("[job]")
            {
                let job = u8::try_from(number(job)?).ok()?;
                if !epic || template == 0 {
                    return None;
                }
                let grow = match number(grow)? {
                    -1 => None,
                    grow => Some(u8::try_from(grow).ok().filter(|&grow| grow <= 15)?),
                };
                // Validate the selected reward at delivery, since another job's item is irrelevant there.
                character_rewards.push((job, grow, RewardItem { template, quantity: positive(amount)? }));
                rewards = rest;
                continue;
            }
            let (amount, rest) = tail.split_first()?;
            rewards = rest;
            let amount = u32::try_from(number(amount)?).ok()?;
            if template == 0 {
                if amount > 2_000_000 || gold.replace(i64::from(amount)).is_some() {
                    return None;
                }
            } else {
                let item = items.get(template).ok()?;
                if amount == 0 || !(item.client_material.is_some() || epic && item.ordinary_shop_equipment()) {
                    return None;
                }
                grants.push(RewardItem {
                    template,
                    quantity: amount,
                });
            }
        }
        if reward_notice.is_some_and(|item| grants.iter().all(|reward| reward.template != item)) {
            return None;
        }
        let force_trade_attach = scalar(field("[reward item trade instance]"), 0)? == 1;
        if force_trade_attach {
            if grants.iter().any(|reward| {
                !items.get(reward.template).is_ok_and(|item| matches!(item.bag_page, Some(BagPage::Quest)))
            }) {
                return None;
            }
        }
        Some(Self {
            progress: Milestone {
                id: quest_progress_id(id),
                name: field("[name]").first()?.text.as_deref()?.to_owned(),
                target: match &objective {
                    Objective::Meet(_) | Objective::Cinematic { .. } | Objective::ReachTown(_) | Objective::Battle(_) | Objective::Deliver(_) => target_count,
                    Objective::Collect { items, .. } => items.len() as u32,
                },
                track_practice: false,
                solo: match objective {
                    Objective::Battle(battle) => Some(battle),
                    _ => None,
                },
                collection: None,
                client_quest: Some(id),
                requires: None,
                gold: gold.unwrap_or_default(),
                experience: 0,
                items: grants,
            },
            accept_npc,
            complete_npc,
            objective,
            alternative_npcs: alternatives,
            reveal_on_accept,
            character_rewards,
            level: (min, max),
            minimum_fame: u32::try_from(scalar(field("[fame value]"), 0)?).ok()?,
            force_trade_attach,
            prerequisites,
            accept_collision,
            collisions,
            related: field("[relation quest]").iter()
                .map(|token| quest_reference(token, id)).collect::<Option<_>>()?,
            epic,
            awakening,
            character_targets,
            minimum_stage: target_stage.filter(|_| awakening_route).map(|stage| stage - 1),
            episode_town: fields.contains_key("[episode town use]"),
            gold_multiple: u32::try_from(scalar(field("[gold multiple]"), 100)?).ok()?,
            difficulty: field("[difficulty]")
                .first()
                .and_then(|token| {
                    if token.kind == 0 {
                        Some(token.value.to_string())
                    } else {
                        token.text.as_deref().map(str::to_owned)
                    }
                })
                .unwrap_or_default()
                .to_ascii_lowercase(),
            reward_uses_role_level: match scalar(field("[ignore quest level 4 exp]"), 0)? {
                0 => false,
                1 => true,
                _ => return None,
            },
        })
    }
}

fn collection_items(target: &[Token], catalog: &ItemCatalog) -> Option<Vec<RewardItem>> {
    let (targets, tail) = target.as_chunks::<2>();
    if !tail.is_empty() || !(1..=32).contains(&targets.len()) {
        return None;
    }
    let mut templates = BTreeSet::new();
    targets
        .iter()
        .map(|[template, quantity]| {
            let template = positive(template)?;
            let quantity = positive(quantity)?;
            let item = catalog.get(template).ok()?;
            (templates.insert(template)
                && matches!(item.bag_page, Some(BagPage::Quest))
                && item.client_material == Some(template))
            .then_some(RewardItem { template, quantity })
        })
        .collect()
}

fn collection(
    target: &[Token],
    dungeons: &[Token],
    sources: &[Token],
    catalog: &ItemCatalog,
) -> Option<Objective> {
    let items = collection_items(target, catalog)?;
    let (dungeons, tail) = dungeons.as_chunks::<2>();
    if !tail.is_empty() || dungeons.is_empty() {
        return None;
    }
    let dungeons = dungeons
        .iter()
        .map(|[dungeon, difficulty]| {
            matches!(number(difficulty)?, -1 | 0).then_some(positive(dungeon)?)
        })
        .collect::<Option<BTreeSet<_>>>()?;
    let (rows, tail) = sources.as_chunks::<7>();
    if !tail.is_empty() || rows.is_empty() {
        return None;
    }
    let mut seen = BTreeSet::new();
    let sources = rows
        .iter()
        .map(
            |[
                monster,
                dungeon,
                difficulty,
                template,
                quantity,
                percent,
                limit,
            ]| {
                let monster = positive(monster)?;
                let dungeon = positive(dungeon)?;
                let template = positive(template)?;
                let quantity = positive(quantity).filter(|count| *count <= 100)?;
                let percent = u32::try_from(number(percent)?)
                    .ok()
                    .filter(|rate| *rate <= 100)?;
                let max_held = match number(limit)? {
                    -1 => None,
                    n if n >= 0 => Some(n as u32),
                    _ => return None,
                };
                (matches!(number(difficulty)?, -1 | 0)
                    && dungeons.contains(&dungeon)
                    && items.iter().any(|item| item.template == template)
                    && seen.insert((dungeon, monster, template)))
                .then_some(MonsterReward {
                    dungeon,
                    monster,
                    template,
                    quantity,
                    percent,
                    max_held,
                })
            },
        )
        .collect::<Option<Vec<_>>>()?;
    if items.iter().any(|item| {
        !sources
            .iter()
            .any(|source| source.template == item.template && source.percent > 0)
    }) || dungeons
        .iter()
        .any(|dungeon| !sources.iter().any(|source| source.dungeon == *dungeon))
    {
        return None;
    }
    Some(Objective::Collect { items, sources })
}

impl RewardTable {
    fn parse(tokens: &[Token]) -> Option<Self> {
        let fields: BTreeMap<_, _> = sections(tokens).collect();
        let gold = fields
            .get("[gold reward table]")?
            .iter()
            .map(number)
            .collect::<Option<Vec<_>>>()?;
        if gold.is_empty() || gold.iter().any(|&amount| amount < 0) {
            return None;
        }
        let experience = fields
            .get("[exp reward table]")
            .and_then(|tokens| {
                let (pairs, rest) = tokens.as_chunks::<2>();
                if !rest.is_empty() {
                    return None;
                }
                pairs
                    .iter()
                    .map(|[base, extra]| {
                        Some([
                            u32::try_from(number(base)?).ok()?,
                            number(extra)?.max(0) as u32,
                        ])
                    })
                    .collect::<Option<Vec<_>>>()
            })
            .unwrap_or_default();
        let difficulty = fields
            .get("[difficulty]")
            .into_iter()
            .flat_map(|tokens| {
                tokens
                    .as_chunks::<2>()
                    .0
                    .iter()
                    .filter_map(|[name, weight]| {
                        Some((
                            text(std::slice::from_ref(name))?.to_ascii_lowercase(),
                            u32::try_from(number(weight)?).ok()?,
                        ))
                    })
            })
            .collect();
        let penalty = |tag| {
            let [min, max, percent] = *fields.get(tag)? else {
                return None;
            };
            let min = u32::try_from(number(min)?).ok()?;
            let max = u32::try_from(number(max)?).ok()?;
            let percent = u32::try_from(number(percent)?).ok()?;
            (min <= max).then_some([min, max, percent])
        };
        Some(Self {
            gold,
            experience,
            difficulty,
            basic: u32::try_from(scalar(fields.get("[basic level penalty]")?, -1)?).ok()?,
            penalties: [
                penalty("[grey level penalty]")?,
                penalty("[green level penalty]")?,
            ],
            epic_penalties: penalty("[epic grey level penalty]")
                .zip(penalty("[epic green level penalty]"))
                .map(|(grey, green)| [grey, green]),
        })
    }

    fn level_factor(&self, quest: &Quest, level: u8) -> Option<(usize, u32)> {
        let difference = u32::from(level.checked_sub(quest.level.0)?);
        if quest.reward_uses_role_level {
            return Some((usize::from(level), self.basic));
        }
        let penalties = if quest.epic {
            self.epic_penalties.as_ref().unwrap_or(&self.penalties)
        } else {
            &self.penalties
        };
        let percent = penalties
            .iter()
            .find(|[min, max, _]| (*min..=*max).contains(&difference))
            .map_or(self.basic, |[_, _, percent]| *percent);
        Some((usize::from(quest.level.0), percent))
    }
}

fn number(token: &Token) -> Option<i32> {
    (token.kind == 0).then_some(token.value)
}

fn positive(token: &Token) -> Option<u32> {
    u32::try_from(number(token)?)
        .ok()
        .filter(|&value| value > 0)
}

fn scalar(tokens: &[Token], default: i32) -> Option<i32> {
    match tokens {
        [] => Some(default),
        [token] => number(token),
        _ => None,
    }
}

fn text(tokens: &[Token]) -> Option<&str> {
    let [token] = tokens else { return None };
    (token.kind == 6).then_some(token.text.as_deref()?)
}

fn character_label(token: &Token) -> bool {
    text(std::slice::from_ref(token)).is_some_and(|label| label.starts_with('[') && label.ends_with(']'))
}

fn display_text(token: &Token) -> bool {
    matches!(token.kind, 6 | 8) && token.text.is_some()
}

fn quest_reference(token: &Token, own_id: u16) -> Option<u16> {
    u16::try_from(positive(token)?).ok().filter(|id| *id < 40000 && *id != own_id)
}

fn room_dialog(values: &[Token], job_dependent: bool) -> Option<()> {
    let values = if job_dependent {
        let [job, first_selector, second_selector, values @ ..] = values else { return None };
        if !character_label(job) || number(first_selector)? != -1 || number(second_selector)? != -1 {
            return None;
        }
        values
    } else {
        values
    };
    // Eight integers precede the display text. The original rows vary only at positions 2 and 3.
    let [a, b, third, map, c, d, e, f, message] = values else { return None };
    if [a, b, c, d, e, f].into_iter().any(|token| number(token) != Some(0)) || !display_text(message) {
        return None;
    }
    (matches!(number(third)?, 0 | 1) && positive(map).is_some()).then_some(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn next_epic_level_uses_only_matching_direct_branches() {
        let mut catalog = Catalog::default();
        catalog.successors.insert(1, vec![2, 3, 4]);
        for (id, grade, min, group) in [
            (2, "[side]", 5, vec![1]),
            (3, "[epic]", 20, vec![1, 8]),
            (4, "[epic]", 25, vec![1]),
        ] {
            catalog.scripts.insert(id, QuestScript {
                grade: grade.into(),
                level: Some((min, 110)),
                prerequisites: vec![group],
                ..Default::default()
            });
        }
        let next = |done: &[u32], active: &[u32]| catalog.next_epic_level(1, 0, 0, 0, done, active);
        assert_eq!(next(&[1], &[]), Some(25));
        assert_eq!(next(&[1, 8], &[]), Some(20));
        assert_eq!(next(&[1, 8, 3], &[4]), None);
    }

    #[test]
    fn battle_quest_requires_consistent_dungeon_map_and_difficulty() {
        let field = |name: &str| Token {
            kind: 3,
            value: 0,
            text: Some(name.into()),
        };
        let word = |name: &str| Token {
            kind: 6,
            value: 0,
            text: Some(name.into()),
        };
        let int = |value| Token {
            kind: 0,
            value,
            text: None,
        };
        let items = ItemCatalog::parse(b"[]").unwrap();
        let mut data = vec![
            field("[name]"),
            word("Clear the courtyard"),
            field("[grade]"),
            word("[side]"),
            field("[level]"),
            int(1),
            int(110),
            field("[type]"),
            word("[clear map]"),
            field("[sub type]"),
            int(-1),
            field("[npc index]"),
            int(11),
            field("[complete npc index]"),
            int(12),
            field("[int data]"),
            int(113),
            field("[dungeon info]"),
            int(110),
            int(-1),
        ];
        data.extend([
            field("[pre required quest]"), int(21), int(22), field("[/pre required quest]"),
            field("[pre required quest]"), int(24), field("[/pre required quest]"),
        ]);
        let quest = Quest::parse(501, &data, &items, &BTreeMap::new()).unwrap();
        assert!(!quest.prerequisites_met(&[21]));
        assert!(quest.prerequisites_met(&[21, 22]));
        assert!(quest.prerequisites_met(&[24]));
        assert!(matches!(
            quest.progress.solo,
            Some(SoloObjective::ClearMap {
                dungeon: 110,
                map: 113
            })
        ));
        let mut invalid = data;
        let difficulty = invalid.iter().position(|token| token.text.as_deref() == Some("[dungeon info]")).unwrap() + 2;
        invalid[difficulty] = int(3);
        assert!(Quest::parse(501, &invalid, &items, &BTreeMap::new()).is_none());
    }

    #[test]
    fn quest_hunt_uses_monster_count_role_and_collisions() {
        let field = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
        let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let mut data = vec![
            field("[name]"), word("hunt"), field("[grade]"), word("[epic]"),
            field("[level]"), int(20), int(110), field("[npc index]"), int(13),
            field("[job]"), word("[thief]"), field("[grow type]"), int(2),
            field("[grow number]"), int(0), field("[fame value]"), int(837),
            field("[pre required quest]"), int(41), field("[collision quest]"), int(46), int(47),
            field("[dungeon info]"), int(15), int(-1), field("[type]"), word("[hunt enemy]"),
            field("[int data]"), int(15), int(-1), int(210), int(1), int(7),
        ];
        let items = ItemCatalog::default();
        let jobs = BTreeMap::from([("[thief]".into(), 6)]);
        let quest = Quest::parse(42, &data, &items, &jobs).unwrap();
        assert!(quest.matches_character(6, 2, 0));
        assert!(!quest.matches_character(6, 2, 1) && !quest.matches_character(6, 1, 0));
        assert_eq!(quest.minimum_fame, 837);
        assert!(quest.prerequisites_met(&[41]));
        assert!(!quest.prerequisites_met(&[41, 47]));
        assert!(quest.conflicts_with_active(&[46]));
        assert_eq!(quest.progress.target, 7);
        assert!(matches!(quest.progress.solo, Some(SoloObjective::Kill { dungeon: 15, monster: 210 })));
        let kind = data.len() - 2;
        data[kind] = int(3);
        assert!(Quest::parse(42, &data, &items, &jobs).is_none());
        assert_eq!(QuestScript::read("hunt.qst", &data).objective, [15, -1, 210, 3, 7]);
    }

    #[test]
    fn quest_text_variants_preserve_base_objectives_and_reject_modified_rules() {
        let source = |kind, text: &str| Token { kind, value: 0, text: Some(text.into()) };
        let field = |name| source(3, name);
        let word = |name| source(6, name);
        let display = |name| source(8, name);
        let int = |value| Token { kind: 0, value, text: None };
        let mut data = vec![
            field("[grade]"), word("[epic]"), field("[level]"), int(1), int(110),
            field("[type]"), word("[meet npc]"), field("[npc index]"), int(909),
            field("[int data]"), int(910), field("[name]"), display("original"),
            field("[depend message depend on job]"), word("[gunner]"), display("start text"),
            field("[solve message depend on job]"), word("[gunner]"), display("result text"),
            field("[depend message depend on job]"), word("[swordman]"), display("other start text"),
            field("[change depend on grow job]"), field("[character]"), word("[gunner]"), int(5), int(-1),
            field("[name]"), display("variation"), field("[solve message]"), display("result variation"),
            field("[/change depend on grow job]"),
        ];
        let items = ItemCatalog::parse(b"[]").unwrap();
        let jobs = BTreeMap::new();
        let quest = Quest::parse(502, &data, &items, &jobs).unwrap();
        assert!(matches!(quest.objective, Objective::Meet(910)));
        assert_eq!(quest.accept_npc, 909);
        let end = data.pop().unwrap();
        assert!(Quest::parse(502, &data, &items, &jobs).is_none());
        data.extend([field("[int data]"), int(911), end]);
        assert!(Quest::parse(502, &data, &items, &jobs).is_none());
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
    fn v50_skycastle_3168_loads_original_dialog_and_rewards() {
        let source = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&source).unwrap();
        let mut items = ItemCatalog::parse(b"[]").unwrap();
        items.merge_from_pvf(&mut archive).unwrap();
        let catalog = Catalog::load(&mut archive, &items).unwrap();
        let quest = catalog.get(3168).expect("原始任务 3168 未载入");
        assert!(quest.epic);
        assert_eq!(quest.level, (15, 10000));
        assert_eq!((quest.accept_npc, quest.complete_npc), (2, Some(444)));
        assert!(matches!(quest.objective, Objective::Battle(SoloObjective::ClearMap {
            dungeon: 11, map: 57894,
        })));
        assert!(!quest.prerequisites_met(&[3156]));
        assert!(quest.prerequisites_met(&[3160]));
        assert_eq!(quest.progress.items.iter().map(|item| (item.template, item.quantity)).collect::<Vec<_>>(),
            [(100310840, 1), (100310581, 1), (100320649, 1)]);

        let mut original = archive.read_tokens(
            "contents/2022/new_scenario_renewal/season_1/skycastle/quest/skycastle_03.qst",
        ).unwrap();
        let tags: Vec<_> = sections(&original).collect();
        assert!(tags.iter().any(|(tag, values)| *tag == "[relation quest]"
            && matches!(*values, [target] if number(target) == Some(21094))));
        assert_eq!(tags.iter().filter(|(tag, _)| *tag == "[dialog]").count(), 2);
        assert_eq!(tags.iter().filter(|(tag, _)| *tag == "[dialog depend on job]").count(), 4);
        assert!(Quest::parse(3168, &original[..original.len() - 1], &items, &BTreeMap::new()).is_none());
        let first = original.iter().position(|token| token.text.as_deref() == Some("[dialog]")).unwrap();
        original[first + 4].value = -1;
        assert!(Quest::parse(3168, &original, &items, &BTreeMap::new()).is_none());
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
    fn v50_skycastle_3169_loads_quest_item_and_dialog() {
        let source = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&source).unwrap();
        let mut items = ItemCatalog::parse(b"[]").unwrap();
        items.merge_from_pvf(&mut archive).unwrap();
        let catalog = Catalog::load(&mut archive, &items).unwrap();
        let quest = catalog.get(3169).expect("原始任务 3169 未载入");
        assert!(quest.epic);
        assert_eq!(quest.level, (16, 10000));
        assert_eq!((quest.accept_npc, quest.complete_npc), (2, Some(1250)));
        assert!(matches!(quest.objective, Objective::Battle(SoloObjective::ClearMap {
            dungeon: 12, map: 57911,
        })));
        assert!(!quest.prerequisites_met(&[3168]));
        assert!(quest.prerequisites_met(&[21094]));
        let [reward] = quest.progress.items.as_slice() else { panic!("原始奖励数量不匹配") };
        assert_eq!((reward.template, reward.quantity), (10164787, 1));
        let item = items.get(reward.template).unwrap();
        assert_eq!(item.client_material, Some(10164787));
        assert!(matches!(item.bag_page, Some(BagPage::Quest)));
        let followup = catalog.get(3170).expect("原始任务 3170 未载入");
        assert_eq!(followup.level, (16, 10000));
        assert_eq!((followup.accept_npc, followup.complete_npc), (1250, Some(358)));
        assert!(matches!(followup.objective, Objective::Battle(SoloObjective::ClearMap {
            dungeon: 13, map: 57918,
        })));
        assert!(!followup.prerequisites_met(&[21094]));
        assert!(followup.prerequisites_met(&[3169]));
        assert!(followup.progress.items.is_empty());
        assert!(item.personal_warehouse_blocked && !item.account_warehouse_allowed);

        let mut original = archive.read_tokens(
            "contents/2022/new_scenario_renewal/season_1/skycastle/quest/skycastle_04.qst",
        ).unwrap();
        let tags: Vec<_> = sections(&original).collect();
        assert!(tags.iter().any(|(tag, values)| *tag == "[relation quest]"
            && matches!(*values, [target] if number(target) == Some(3170))));
        assert_eq!(tags.iter().filter(|(tag, _)| *tag == "[dialog]").count(), 3);
        let at = original.iter().position(|token| token.text.as_deref() == Some("[item index]")).unwrap();
        original[at + 1].value = 10164786;
        assert!(Quest::parse(3169, &original, &items, &BTreeMap::new()).is_none());
    }

    #[test]
    fn epic_character_targets_accept_wildcards_and_preserve_excluded_branches() {
        let field = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
        let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let data = [
            field("[grade]"), word("[epic]"), field("[level]"), int(109), int(110),
            field("[type]"), word("[meet npc]"), field("[npc index]"), int(909),
            field("[int data]"), int(910), field("[name]"), word("meeting"),
            field("[target character]"), word("[archer]"), int(-1), int(-1),
            word("[gunner]"), int(0), int(0), word("[gunner]"), int(2), int(-1),
            field("[/target character]"),
        ];
        let jobs = BTreeMap::from([("[archer]".into(), 16), ("[gunner]".into(), 1)]);
        let quest = Quest::parse(503, &data, &ItemCatalog::parse(b"[]").unwrap(), &jobs).unwrap();
        assert!(quest.matches_character(16, 3, 2));
        assert!(quest.matches_character(1, 2, 2));
        assert!(quest.matches_character(1, 0, 0));
        assert!(!quest.matches_character(1, 0, 1));
        assert!(!quest.matches_character(1, 3, 2));
        assert!(!quest.matches_character(2, 2, 2));
    }

    #[test]
    fn starting_epic_quest_reads_rewards_for_each_job_and_branch() {
        let field = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
        let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let data = [
            field("[grade]"), word("[epic]"), field("[level]"), int(1), int(10000),
            field("[type]"), word("[clear map]"), field("[npc index]"), int(1),
            field("[complete npc index]"), int(2), field("[int data]"), int(76126),
            field("[dungeon info]"), int(3), int(-1), field("[name]"), word("Rescue"),
            field("[starting epic quest to new job]"), int(2),
            field("[reward int data]"), int(0), int(5),
            int(117020010), word("[job]"), int(16), int(3), int(1),
            int(117030010), word("[job]"), int(16), int(4), int(1),
            int(10403), word("[job]"), int(6), int(-1), int(2),
        ];
        let items = ItemCatalog::parse(b"[]").unwrap();
        let quest = Quest::parse(3145, &data, &items, &BTreeMap::new()).unwrap();
        assert_eq!(quest.progress.gold, 5);
        assert_eq!(quest.rewards_for_character(16, 3).map(|reward| reward.template).collect::<Vec<_>>(), [117020010]);
        assert_eq!(quest.rewards_for_character(16, 4).map(|reward| reward.template).collect::<Vec<_>>(), [117030010]);
        assert_eq!(quest.rewards_for_character(6, 2).map(|reward| reward.quantity).collect::<Vec<_>>(), [2]);
        assert_eq!(quest.rewards_for_character(16, 2).count(), 0);
    }

    #[test]
    fn town_range_preserves_signed_origin_and_excludes_the_far_edge() {
        let range = TownRange { town: 12, area: 3, origin: [18, -12], size: [30, 24] };
        let position = crate::TownSpawn { town: 12, area: 3, x: 18, y: 0 };
        assert!(range.contains(position));
        assert!(range.contains(crate::TownSpawn { x: 47, y: 11, ..position }));
        assert!(!range.contains(crate::TownSpawn { x: 48, ..position }));
        assert!(!range.contains(crate::TownSpawn { y: 12, ..position }));
        assert!(!range.contains(crate::TownSpawn { area: 2, ..position }));
    }
}
