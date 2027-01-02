mod batch;
mod delivery;
pub mod milestones;
mod script;
mod synopsis;
pub use script::QuestScript;
pub use synopsis::load_synopses;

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
    pub required_answers: Vec<(u16, u8)>,
    pub question_choices: u8,
    /// [reach the range] 0 的中心是当前地图上 NPC 的位置。
    pub npc_range: Option<[u32; 2]>,
    pub minimum_room_transitions: usize,
    pub dungeon_movie: Option<u32>,
    pub meeting_guide: Option<(u32, u32, u32)>,
    pub delivery_dungeon: Option<u32>,
    pub delivery_maps: Vec<u32>,
    pub accept_collisions: Vec<u16>,
    collisions: Vec<u16>,
    pub related: Vec<u16>,
    cascades: Vec<(Option<(u8, u8)>, u16)>,
    pub epic: bool,
    pub awakening: Option<u8>,
    character_targets: Vec<(u8, Option<u8>, Option<u8>)>,
    excluded_characters: Vec<(u8, Option<u8>, Option<u8>)>,
    minimum_stage: Option<u8>,
    pub episode_town: bool,
    alternative_npcs: Vec<(u32, u32, u16)>,
    reveal_on_accept: Vec<u32>,
    character_rewards: Vec<(Option<u8>, Option<u8>, RewardItem)>,
    gold_multiple: u32,
    item_only_reward: bool,
    pub fixed_story_accessories: bool,
    pub fixed_story_special_equipment: bool,
    pub fixed_story_supplies: bool,
    difficulty: String,
    reward_uses_role_level: bool,
}

#[derive(PartialEq)]
pub enum Objective {
    Meet(u32),
    Cinematic { movie: u32, town: u32, area: u32, npc: u32 },
    ReachTown(TownRange),
    Battle(SoloObjective),
    UseItem(u32),
    UseStackable(Vec<u32>),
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

fn quest_paths(archive: &mut Archive) -> Result<BTreeMap<String, Vec<u16>>> {
    if !archive.contains("list/quest.lst")? {
        return Ok(BTreeMap::new());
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
    for path in paths {
        if !archive.contains(&path)? {
            by_path.remove(&path);
        }
    }
    Ok(by_path)
}

fn matches_town_map(archive: &mut Archive, town: u32, area: u32, map: i32) -> Result<bool> {
    if !archive.contains("list/town.lst")? || !archive.contains("list/map.lst")? {
        return Ok(false);
    }
    let towns = archive.shared_list("list/town.lst")?;
    let maps = archive.shared_list("list/map.lst")?;
    let Some(path) = towns.get(&(town as i32)) else { return Ok(false) };
    let Some(map_path) = maps.get(&map) else { return Ok(false) };
    let path = resource_path("town", path);
    if !archive.contains(&path)? { return Ok(false); }
    let map_path = resource_path("map", map_path);
    let town = archive.read_tokens(&path)?;
    Ok(sections(&town).any(|row| matches!(row, ("[area]", [index, name, ..])
        if number(index) == Some(area as i32) && name.text.as_deref().is_some_and(|name| {
            resource_path("map", name).eq_ignore_ascii_case(&map_path)
        }))))
}

fn delivery_maps(archive: &mut Archive, id: u16, dungeon: u32, npc: u32) -> Result<Vec<u32>> {
    let mut result = Vec::new();
    if !archive.contains("list/dungeon.lst")? || !archive.contains("list/map.lst")? {
        return Ok(result);
    }
    let dungeons = archive.shared_list("list/dungeon.lst")?;
    let maps = archive.shared_list("list/map.lst")?;
    let Some(path) = dungeons.get(&(dungeon as i32)) else { return Ok(result) };
    let path = resource_path("dungeon", path);
    if !archive.contains(&path)? { return Ok(result); }
    let mut connected = false;
    for (tag, values) in sections(&archive.read_tokens(&path)?) {
        match tag {
            "[maze info]" => connected = false,
            "[quest connection]" => connected |= matches!(values, [_, quest, _] if number(quest) == Some(i32::from(id))),
            "[map specification]" if connected => {
                for row in values.chunks_exact(4) {
                    let Some(map) = positive(&row[3]) else { continue };
                    let Some(path) = maps.get(&(map as i32)) else { continue };
                    let path = resource_path("map", path);
                    if archive.contains(&path)? && sections(&archive.read_tokens(&path)?).any(|(tag, rows)| {
                        tag.eq_ignore_ascii_case("[npc]") && rows.chunks_exact(5).any(|row| positive(&row[0]) == Some(npc))
                    }) {
                        result.push(map);
                    }
                }
            }
            _ => (),
        }
    }
    Ok(result)
}

fn supports_grade(grade: &str) -> bool {
    matches!(grade, "[side]" | "[mission]" | "[epic]" | "[episode]" | "[guide]")
}

fn fixed_reward_templates(tokens: &[Token], ids: &mut BTreeSet<u32>) {
    let mut fixed = false;
    let mut data = &[][..];
    for (tag, values) in sections(tokens) {
        match tag {
            "[reward type]" => fixed = text(values) == Some("[item]"),
            "[reward int data]" => data = values,
            "[reward selection int data]" | "[reward select int data]" if !values.is_empty() => return,
            _ => (),
        }
    }
    // 只识别整数对及物品编号。金币可以为零，数量由任务解析统一校验。
    let (rows, tail) = data.as_chunks::<2>();
    if fixed && tail.is_empty() && data.iter().all(|v| number(v).is_some()) {
        ids.extend(rows.iter().filter_map(|[item, _]| positive(item)));
    }
}

fn use_stackable_targets(values: &[Token]) -> Option<Vec<u32>> {
    let ids = values.iter().map(positive).collect::<Option<Vec<_>>>()?;
    (!ids.is_empty() && ids.len() <= 64 && ids.iter().collect::<BTreeSet<_>>().len() == ids.len())
        .then_some(ids)
}

/// 主线独立处理职业、剧情道具。其他任务只预读固定物品奖励。
pub(crate) fn item_templates(archive: &mut Archive) -> Result<(BTreeSet<u32>, BTreeSet<u32>, BTreeSet<u32>)> {
    let paths: Vec<_> = quest_paths(archive)?.into_keys().collect();
    let mut ids = BTreeSet::new();
    let mut rewards = BTreeSet::new();
    let mut guides = BTreeSet::new();
    if paths.is_empty() { return Ok((ids, rewards, guides)); }
    archive.visit_tokens(&paths, |_, tokens| {
        let grade = sections(tokens).find(|(tag, _)| *tag == "[grade]").and_then(|(_, v)| text(v));
        if grade != Some("[epic]") {
            if grade.is_some_and(supports_grade) {
                fixed_reward_templates(tokens, &mut rewards);
            }
            if grade == Some("[guide]") {
                let fields: BTreeMap<_, _> = sections(tokens).collect();
                if fields.get("[type]").and_then(|v| text(v)) == Some("[use stackable]")
                    && let Some(targets) = fields.get("[int data]").and_then(|v| use_stackable_targets(v)) {
                    guides.extend(targets);
                }
            }
            return Ok(());
        }
        let mut condition = None;
        let mut reward = None;
        for (tag, values) in sections(tokens) {
            match tag {
                "[type]" => condition = text(values),
                "[reward type]" => reward = text(values),
                "[int data]" => match (condition, values) {
                    (Some("[use item]"), [_, item, _]) => ids.extend(positive(item)),
                    (Some("[seeking]") | Some("[seek n meet npc]"), _) => {
                        ids.extend(values.chunks_exact(2).filter_map(|row| positive(&row[0])));
                    }
                    _ => (),
                },
                "[reward int data]" if reward == Some("[item]") => {
                    let mut row = values;
                    while let [item, marker, tail @ ..] = row {
                        ids.extend(positive(item));
                        row = if text(std::slice::from_ref(marker)) == Some("[job]") {
                            tail.get(3..).unwrap_or_default()
                        } else {
                            tail
                        };
                    }
                }
                _ => (),
            }
        }
        Ok(())
    })?;
    Ok((ids, rewards, guides))
}

impl Catalog {
    pub fn load(archive: &mut Archive, items: &ItemCatalog) -> Result<Self> {
        Self::load_with_rewards(archive, items, &ItemCatalog::default())
    }

    pub(crate) fn load_with_rewards(
        archive: &mut Archive, items: &ItemCatalog, extra: &ItemCatalog,
    ) -> Result<Self> {
        let by_path = quest_paths(archive)?;
        if by_path.is_empty() { return Ok(Self::default()); }
        let present: Vec<_> = by_path.keys().cloned().collect();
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
                if let Some(quest) = Quest::parse_with_rewards(id, tokens, items, &jobs, extra)
                    && (quest.progress.gold > 0 || rewards.is_some())
                {
                    quests.insert(id, quest);
                }
            }
            Ok(())
        })?;
        for (&id, quest) in &mut quests {
            if let (Some(dungeon), Some(npc)) = (quest.delivery_dungeon, quest.complete_npc) {
                quest.delivery_maps = delivery_maps(archive, id, dungeon, npc)?;
            }
            if let Some((_, _, guide)) = quest.meeting_guide {
                // 通讯接线人和实际剧情人物不同，普通导航不替换会面对象。
                let remote = if archive.contains("list/npc.lst")?
                    && let Some(path) = archive.shared_list("list/npc.lst")?.get(&(guide as i32)) {
                    let path = resource_path("npc", path);
                    archive.contains(&path)? && sections(&archive.read_tokens(&path)?).any(|(tag, data)| {
                        tag == "[role]" && data.iter().any(|v| v.text.as_deref() == Some("[image communication]"))
                    })
                } else { false };
                if !remote { quest.meeting_guide = None; }
            }
        }
        // 过场由 CMT 自己的 [MAP] 确定。缺失的影片不能降级为普通通关目标。
        let movie_id = |q: &Quest| match q.objective {
            Objective::Cinematic { movie, .. } => Some(movie),
            _ => q.dungeon_movie,
        };
        let movies = if quests.values().any(|q| movie_id(q).is_some())
            && archive.contains("list/cinematic.lst")? {
            Some(archive.shared_list("list/cinematic.lst")?)
        } else { None };
        let mut movie_maps = BTreeMap::new();
        for movie in quests.values().filter_map(movie_id) {
            let Some(listed) = movies.as_ref().and_then(|m| m.get(&(movie as i32))) else { continue };
            let path = listed.replace('\\', "/").to_ascii_lowercase();
            let path = if archive.contains(&path)? { path } else { resource_path("cinematic", &path) };
            if archive.contains(&path)? && let Some(map) = sections(&archive.read_tokens(&path)?)
                .find_map(|row| match row { ("[MAP]", [v]) => number(v), _ => None }) {
                movie_maps.insert(movie, map);
            }
        }
        let mut town_movies = BTreeSet::new();
        for (&id, quest) in &quests {
            if let Objective::Cinematic { movie, town, area, .. } = quest.objective
                && let Some(&map) = movie_maps.get(&movie)
                && (map == -1 || map > 0 && matches_town_map(archive, town, area, map)?)
            {
                town_movies.insert(id);
            }
        }
        quests.retain(|id, q| {
            let Some(movie) = movie_id(q) else { return true };
            match (&q.objective, movie_maps.get(&movie).copied()) {
                (Objective::Cinematic { .. }, _) => town_movies.contains(id),
                (Objective::Battle(SoloObjective::Clear { dungeon }), Some(map)) if map > 0 => {
                    let scene = SoloObjective::ClearMap { dungeon: *dungeon, map: map as u32 };
                    q.objective = Objective::Battle(scene);
                    q.progress.solo = Some(scene);
                    true
                }
                _ => false,
            }
        });
        // 反向索引只表示候选关系。接取仍须逐组验证前置、职业、等级和互斥。
        let mut successors = BTreeMap::<_, Vec<_>>::new();
        for (&id, script) in &scripts {
            for parent in script.prerequisites.iter().flatten().copied()
                .chain(script.required_answers.iter().map(|&(q, _)| i32::from(q)))
            {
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
        self.next_epic_level_with_answers(id, job, grow, stage, completed, active, |_| None)
    }

    pub fn next_epic_level_with_answers(
        &self, id: u16, job: u8, grow: u8, stage: u8, completed: &[u32], active: &[u32],
        answer: impl Fn(u16) -> Option<u8>,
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
            let answer_parent = script.required_answers.iter().any(|&(q, _)| q == id);
            if !script.required_answers.iter().all(|&(q, expected)| {
                completed.contains(&u32::from(q)) && answer(q) == Some(expected)
            }) || !(answer_parent && script.prerequisites.is_empty()
                || script.prerequisites.iter().any(|group| {
                    (answer_parent || group.contains(&i32::from(id))) && group.iter().all(done)
                })) || script.collisions.iter().any(done)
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
                || !script.excluded_characters.is_empty()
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
        // 普通导航在读取 NPC 角色后才会消除。通讯引导、特殊触发沿用原来的金币规则。
        let town_items = quest.item_only_reward && quest.epic && quest.progress.target == 1
            && matches!(quest.objective, Objective::Meet(_) | Objective::ReachTown(_))
            && quest.npc_range.is_none() && quest.meeting_guide.is_none()
            && quest.dungeon_movie.is_none() && quest.question_choices == 0;
        if town_items || quest.fixed_story_accessories || quest.fixed_story_special_equipment
            || quest.fixed_story_supplies {
            return Some(0);
        }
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
    pub fn cascade_ids(&self) -> impl Iterator<Item = u16> + '_ {
        self.cascades.iter().map(|&(_, id)| id)
    }

    pub fn cascade_for(&self, grow: u8, stage: u8) -> impl Iterator<Item = u16> + '_ {
        self.cascades.iter().filter_map(move |&(selector, id)| {
            selector.is_none_or(|pair| pair == (grow, stage)).then_some(id)
        })
    }

    pub fn requires_quest(&self, id: u16) -> bool {
        self.prerequisites.iter().any(|group| group.contains(&id))
            || self.required_answers.iter().any(|&(parent, _)| parent == id)
    }
    pub(crate) fn fixed_rewards(&self) -> impl Iterator<Item = &RewardItem> {
        self.progress.items.iter().chain(self.character_rewards.iter().filter_map(|(job, grow, item)| {
            (job.is_none() && grow.is_none()).then_some(item)
        }))
    }
    pub fn rewards_for_character(&self, job: u8, grow: u8) -> impl Iterator<Item = &RewardItem> {
        self.character_rewards.iter().filter_map(move |(owner, branch, reward)| {
            (owner.is_none_or(|owner| owner == job) && branch.is_none_or(|branch| branch == grow)).then_some(reward)
        })
    }

    fn completed_prerequisite_groups<'a>(&'a self, completed: &'a [u32]) -> impl Iterator<Item = &'a [u16]> {
        self.prerequisites.iter().map(Vec::as_slice)
            .filter(|group| group.iter().all(|&id| completed.contains(&u32::from(id))))
    }

    pub fn prerequisites_met(&self, completed: &[u32]) -> bool {
        self.prerequisites_with_answers(completed, |_| None)
    }

    pub fn prerequisites_with_answers(&self, completed: &[u32], answer: impl Fn(u16) -> Option<u8>) -> bool {
        (self.prerequisites.is_empty() || self.completed_prerequisite_groups(completed).next().is_some())
            && self.required_answers.iter().all(|&(id, expected)| {
                completed.contains(&u32::from(id)) && answer(id) == Some(expected)
            })
            && !self.collisions.iter().any(|&id| completed.contains(&u32::from(id)))
    }

    pub fn is_plain_epic_meeting(&self) -> bool {
        self.epic && matches!(self.objective, Objective::Meet(_))
            && self.progress.target == 1
            && self.question_choices == 0
            && self.npc_range.is_none()
            && self.meeting_guide.is_none()
            && self.awakening.is_none()
    }

    pub fn conflicts_with_active(&self, active: &[u32]) -> bool {
        self.collisions.iter().chain(&self.accept_collisions)
            .any(|&id| active.contains(&u32::from(id)))
    }

    pub fn matches_character(&self, job: u8, grow: u8, stage: u8) -> bool {
        let matches = |&(owner, branch, phase): &(u8, Option<u8>, Option<u8>)| {
            owner == job && branch.is_none_or(|branch| branch == grow) && phase.is_none_or(|phase| phase == stage)
        };
        self.minimum_stage.is_none_or(|minimum| stage >= minimum)
            && self.awakening.is_none_or(|next| stage.checked_add(1) == Some(next))
            && (self.character_targets.is_empty() || self.character_targets.iter().any(matches))
            && !self.excluded_characters.iter().any(matches)
    }

    pub fn alternative_quest_ids(&self) -> impl Iterator<Item = u16> + '_ {
        self.alternative_npcs.iter().map(|&(_, _, required)| required)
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

    #[cfg(test)]
    fn parse(id: u16, tokens: &[Token], items: &ItemCatalog, jobs: &BTreeMap<String, u8>) -> Option<Self> {
        Self::parse_with_rewards(id, tokens, items, jobs, &ItemCatalog::default())
    }

    fn parse_with_rewards(
        id: u16, tokens: &[Token], items: &ItemCatalog, jobs: &BTreeMap<String, u8>, extra: &ItemCatalog,
    ) -> Option<Self> {
        let mut fields = BTreeMap::new();
        let mut alternatives = Vec::new();
        let mut prerequisites = Vec::new();
        let mut required_answers = Vec::new();
        let mut cascades = Vec::new();
        let mut related = Vec::new();
        let mut accept_collisions = Vec::new();
        let mut collisions = Vec::new();
        let mut reveal_on_accept = Vec::new();
        let mut visibility: Option<(Option<Vec<u32>>, Option<&str>, Option<&str>)> = None;
        let mut text_variant: Option<bool> = None;
        let mut variant_is_duplicate = false;
        let mut dialog_end = None;
        let mut reward_notice = None;
        let mut script = sections(tokens);
        while let Some((tag, values)) = script.next() {
            if let Some(end) = dialog_end.take() {
                if (tag != end && tag != "[/dialog]") || !values.is_empty() {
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
                        if *has_selector && display_text(message) => {
                        variant_is_duplicate &= fields.get(tag) == Some(&values);
                    }
                    ("[/change depend on grow job]", []) if *has_selector => text_variant = None,
                    _ => return None,
                }
                continue;
            }
            if let Some((npc, condition, action)) = &mut visibility {
                match (tag, values) {
                    ("[npc]", values) if npc.is_none() && !values.is_empty() => {
                        let ids = values.iter().filter(|v| v.kind != 7)
                            .map(positive).collect::<Option<Vec<_>>>()?;
                        if ids.is_empty() { return None; }
                        *npc = Some(ids);
                    }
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
                        let npc = npc.take()?;
                        // The client applies the QST visibility rules from the current quest snapshot.
                        if ((*condition)?, (*action)?) == ("[accept]", "[show]") {
                            reveal_on_accept.extend(npc);
                        }
                        visibility = None;
                    }
                    _ => return None,
                }
                continue;
            }
            match tag {
                "[substitutive names]" if !values.is_empty() && values.iter().all(display_text) => continue,
                "[/substitutive names]" if values.is_empty() => continue,
                "[solve video]" | "[male depend message]" | "[male solve message]"
                    if matches!(values, [v] if display_text(v)) => continue,
                "[exception filter]" if text(values) == Some("character") => continue,
                "[quest clear noti]" if values.is_empty() => {
                    let Some(("[image info]", [image, frame])) = script.next() else { return None };
                    let Some(("[noti message]", [message])) = script.next() else { return None };
                    if !display_text(image) || number(frame)? < 0 || !display_text(message)
                        || !matches!(script.next(), Some(("[/quest clear noti]", []))) {
                        return None;
                    }
                    continue;
                }
                "[change depend on grow job]" if values.is_empty() => {
                    text_variant = Some(false);
                    variant_is_duplicate = true;
                    continue;
                }
                "[depend message depend on job]" | "[solve message depend on job]" => {
                    let [job, message] = values else { return None; };
                    if !character_label(job) || !display_text(message) { return None; }
                    continue;
                }
                "[/int data]"
                | "[/question info]"
                | "[/pre required quest answer]"
                | "[/non target character]"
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
                "[pre required quest answer]" => {
                    let pair = script::required_answer(values)?;
                    if pair.0 == id { return None; }
                    required_answers.push(pair);
                    continue;
                }
                "[casecade clear]" => {
                    for value in values {
                        cascades.push((None, quest_reference(value, id)?));
                    }
                    continue;
                }
                "[target casecade clear]" => {
                    let [job, grow, stage, target] = values else { return None };
                    if text(std::slice::from_ref(job)) != Some("[all]") { return None; }
                    let selector = (u8::try_from(number(grow)?).ok()?, u8::try_from(number(stage)?).ok()?);
                    cascades.push((Some(selector), quest_reference(target, id)?));
                    continue;
                }
                "[/casecade clear]" | "[/target casecade clear]" if values.is_empty() => continue,
                "[collision accept quest]" if !values.is_empty() => {
                    for value in values {
                        let other = quest_reference(value, id)?;
                        if !accept_collisions.contains(&other) {
                            accept_collisions.push(other);
                        }
                    }
                    continue;
                }
                "[/collision accept quest]" if !accept_collisions.is_empty() && values.is_empty() => continue,
                "[collision quest]" => {
                    for value in values {
                        // 个别脚本把自身列为互斥项，已接取/完成状态本身就排除再次接取。
                        if positive(value)? != u32::from(id) {
                            collisions.push(quest_reference(value, id)?);
                        }
                    }
                    continue;
                }
                "[/collision quest]" if values.is_empty() => continue,
                "[relation quest]" => {
                    for token in values {
                        related.push(quest_reference(token, id)?);
                    }
                    continue;
                }
                "[job change quest]" | "[episode town use]" | "[target character]" | "[non target character]"
                | "[reward type]" | "[reward int data]"
                    if fields.get(tag) == Some(&values) => continue,
                "[add episode check quest]" => {
                    let [other] = values else { return None };
                    quest_reference(other, id)?;
                    continue;
                }
                "[awakening skip quest]" => {
                    let [owner, stage] = values else { return None };
                    if !character_label(owner) || number(stage)? != 1 { return None; }
                    continue;
                }
                "[/awakening skip quest]" | "[/add episode check quest]" if values.is_empty() => continue,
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
                | "[non target character]"
                | "[question info]"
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
                | "[first exposed by npc]" => (),
                _ => return None,
            }
            if fields.insert(tag, values).is_some() && tag != "[npc index]" {
                return None;
            }
        }
        // 部分原始脚本以完整普通对话行结束，省略尾部闭标签。职业对话仍需显式闭合。
        // 个别职业文本段在文件尾省略闭标签，仅在原文重复、未覆盖任何字段时容忍。
        if visibility.is_some() || text_variant.is_some_and(|selector| !selector || !variant_is_duplicate)
            || dialog_end == Some("[/dialog depend on job]") {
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
        let first_awakening = epic && advancement == 2;
        let awakening_route = epic && matches!(advancement, 3 | 4);
        let target_stage = advancement.checked_sub(1).and_then(|stage| u8::try_from(stage).ok());
        let awakening = match (text(field("[reward type]")), field("[reward int data]")) {
            (Some("[awakening type]"), [stage]) if (first_awakening || awakening_route)
                && u8::try_from(number(stage)?).ok() == target_stage => target_stage,
            (None, _) if !fields.contains_key("[reward type]") => None,
            (Some("[item]"), _) => None,
            _ => return None,
        };
        let selector = |value: i32, maximum: u8| match value {
            -1 => Some(None),
            value => Some(Some(u8::try_from(value).ok().filter(|&value| value <= maximum)?)),
        };
        let selectors = |tag| {
            let mut rows = Vec::new();
            if !fields.contains_key(tag) { return Some(rows); }
            let (targets, tail) = field(tag).as_chunks::<3>();
            if targets.is_empty() || !tail.is_empty() {
                return None;
            }
            for (index, target) in targets.iter().enumerate() {
                let [job, grow, stage] = target;
                let label = text(std::slice::from_ref(job))?.to_ascii_lowercase();
                let row = (*jobs.get(&label)?, selector(number(grow)?, 15)?, selector(number(stage)?, 3)?);
                if rows.contains(&row) {
                    // 只合并本组内完全相同的声明，不合并映射到同一职业的不同写法。
                    if targets[..index].contains(target) {
                        continue;
                    }
                    return None;
                }
                rows.push(row);
            }
            Some(rows)
        };
        let mut character_targets = selectors("[target character]")?;
        let excluded_characters = selectors("[non target character]")?;
        if awakening_route {
            let Some(&(first_job, first_branch, _)) = character_targets.first() else { return None };
            if !field("[episode town use]").is_empty()
                || !field("[not use fatigue quest]").is_empty()
                || !first_branch.is_some_and(|branch| branch <= 5)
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
        } else if (advancement != 0 && !first_awakening) || ["[episode town use]", "[not use fatigue quest]",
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
        if !supports_grade(grade)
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
        let mut question_choices = 0;
        let mut npc_range = None;
        let mut minimum_room_transitions = 0;
        let mut dungeon_movie = None;
        let mut meeting_guide = None;
        let mut delivery_dungeon = None;
        let objective = match (text(field("[type]"))?, subtype, field("[int data]")) {
            ("[question]", -1, [npc]) if epic && field("[dungeon info]").is_empty() => {
                question_choices = script::question_choices(field("[question info]"))?;
                Objective::Meet(positive(npc)?)
            }
            ("[look cinematic]", -1, [movie]) if !field("[dungeon info]").is_empty()
                && field("[monster reward item]").is_empty() =>
            {
                dungeon_movie = Some(positive(movie)?);
                Objective::Battle(SoloObjective::Clear { dungeon: battle_dungeon()? })
            }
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
            ("[meet npc]", -1..=2, [target])
                if !fields.contains_key("[monster reward item]")
                    && !fields.contains_key("[dungeon info]") =>
            {
                let target = positive(target)?;
                if let [town, area, guide, mode, _] = field("[go guide]")
                    && number(mode)? == -1 && let Some(guide) = positive(guide)
                    && target != guide && number(town)? >= 0 && number(area)? >= 0 {
                    meeting_guide = Some((number(town)? as u32, number(area)? as u32, guide));
                }
                Objective::Meet(target)
            }
            ("[reach the range]", 0, [npc, width, height])
                if field("[dungeon info]").is_empty() && field("[monster reward item]").is_empty() =>
            {
                npc_range = Some([positive(width)?, positive(height)?]);
                Objective::Meet(positive(npc)?)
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
            ("[use item]", 1, [kind, item, count])
                if number(kind)? == 1 && field("[dungeon info]").is_empty() =>
            {
                let template = positive(item)?;
                items.get(template).ok()?;
                target_count = positive(count)?;
                Objective::UseItem(template)
            }
            ("[use stackable]", -1, values) if grade == "[guide]"
                && field("[dungeon info]").is_empty() && field("[monster reward item]").is_empty() => {
                let targets = use_stackable_targets(values)?;
                if !targets.iter().all(|&id| items.get(id).is_ok_and(|item| {
                    item.client_material == Some(id) && item.use_recipe.as_ref().is_some_and(|recipe| recipe.scene.guided())
                })) {
                    return None;
                }
                Objective::UseStackable(targets)
            }
            ("[seek n meet npc]", -1, [target @ .., npc])
                if field("[monster reward item]").is_empty()
                    && (field("[dungeon info]").is_empty() || battle_dungeon().is_some())
                    && positive(npc)? == u32::try_from(scalar(field("[complete npc index]"), -1)?).ok()? =>
            {
                delivery_dungeon = battle_dungeon();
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
            ("[condition under clear]", 11, [id, difficulty, parameter])
                if number(difficulty)? == -1 && field("[monster reward item]").is_empty() =>
            {
                let dungeon = positive(id)?;
                if battle_dungeon() != Some(dungeon) { return None; }
                if number(parameter)? != -1 {
                    minimum_room_transitions = usize::try_from(positive(parameter)?).ok()?;
                }
                Objective::Battle(SoloObjective::Clear { dungeon })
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
        if first_awakening {
            if awakening != Some(1) || character_targets.is_empty()
                || !matches!(objective, Objective::Battle(SoloObjective::ClearMap { .. })) {
                return None;
            }
        } else if awakening.is_some() && !matches!(objective, Objective::Meet(_)) {
            return None;
        }
        let accept_npc = match field("[npc index]") {
            [value] if epic && number(value)? == -1 => 0,
            [value] => positive(value)?,
            _ => return None,
        };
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
        let force_trade_attach = scalar(field("[reward item trade instance]"), 0)? == 1;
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
                character_rewards.push((Some(job), grow, RewardItem { template, quantity: positive(amount)? }));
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
                let item = match items.get(template) {
                    Ok(item) => item,
                    Err(_) if !epic && text(field("[reward type]")) == Some("[item]") => {
                        extra.get(template).ok()?
                    }
                    Err(_) => return None,
                };
                if amount == 0 || !(item.client_material.is_some() || epic && item.ordinary_shop_equipment()) {
                    return None;
                }
                if !epic && item.epic_period_days.is_some()
                    && (force_trade_attach || text(field("[reward type]")) != Some("[item]"))
                {
                    return None;
                }
                let grant = RewardItem { template, quantity: amount };
                if item.epic_period_days.is_some() || force_trade_attach && item.ordinary_shop_equipment() {
                    // 限时物品和带交易属性的装备都要在交付时写入实例属性。
                    character_rewards.push((None, None, grant));
                } else {
                    grants.push(grant);
                }
            }
        }
        if force_trade_attach {
            if grants.iter().any(|reward| {
                !items.get(reward.template).is_ok_and(|item| matches!(item.bag_page, Some(BagPage::Quest)))
            }) {
                return None;
            }
        }
        // 模板 0、数量 0 是等级金币行。显式倍率也要保留。
        let item_only_reward = gold.is_none() && !fields.contains_key("[gold multiple]")
            && text(field("[reward type]")) == Some("[item]")
            && (!grants.is_empty() || !character_rewards.is_empty());
        let fixed_slots = |slots: [u8; 3]| item_only_reward && epic && target_count == 1
            && !fields.contains_key("[episode town use]") && dungeon_movie.is_none() && meeting_guide.is_none()
            && npc_range.is_none() && awakening.is_none() && question_choices == 0
            && character_rewards.is_empty() && grants.len() == slots.len()
            && slots.into_iter().all(|slot| grants.iter().any(|reward| reward.quantity == 1
                && items.get(reward.template).is_ok_and(|item| {
                    item.equipment_slot == Some(slot) && item.ordinary_shop_equipment()
                })));
        // 只有同一人委托并验收的清图首饰任务开放赛丽亚房间交付。
        let fixed_story_accessories = matches!(objective, Objective::Battle(SoloObjective::ClearMap { .. }))
            && complete_npc == Some(accept_npc) && minimum_room_transitions == 0 && fixed_slots([7, 8, 9]);
        // 过门达标后直接领取辅助装备、魔法石与耳环，不改变其他清图任务的交付资格。
        let fixed_story_special_equipment = matches!(objective, Objective::Battle(SoloObjective::Clear { .. }))
            && complete_npc.is_none() && minimum_room_transitions > 0 && fixed_slots([10, 11, 13]);
        // 单目标清图后直接领取三种固定消耗品，仍按 QST 的金币声明判断。
        let fixed_story_supplies = matches!(objective, Objective::Battle(SoloObjective::ClearMap { .. }))
            && complete_npc.is_none() && minimum_room_transitions == 0
            && item_only_reward && epic && target_count == 1
            && !fields.contains_key("[episode town use]") && dungeon_movie.is_none() && meeting_guide.is_none()
            && npc_range.is_none() && awakening.is_none() && question_choices == 0
            && character_rewards.is_empty() && grants.len() == 3
            && grants.iter().map(|r| r.template).collect::<BTreeSet<_>>().len() == grants.len()
            && grants.iter().all(|r| items.get(r.template).is_ok_and(|item| {
                matches!(item.bag_page, Some(BagPage::Consumables))
                    && item.max_stack > 1 && item.client_material.is_some()
                    && item.epic_period_days.is_none() && item.shared_material_slot().is_none()
            }));
        let quest = Self {
            progress: Milestone {
                id: quest_progress_id(id),
                name: field("[name]").first()?.text.as_deref()?.to_owned(),
                target: match &objective {
                    Objective::Meet(_) | Objective::Cinematic { .. } | Objective::ReachTown(_) | Objective::Battle(_) | Objective::Deliver(_) | Objective::UseItem(_) | Objective::UseStackable(_) => target_count,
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
            required_answers,
            cascades,
            question_choices,
            npc_range,
            minimum_room_transitions,
            dungeon_movie,
            meeting_guide,
            delivery_dungeon,
            delivery_maps: Vec::new(),
            accept_collisions,
            collisions,
            related,
            epic,
            awakening,
            character_targets,
            excluded_characters,
            minimum_stage: target_stage.filter(|_| awakening_route).map(|stage| stage - 1),
            episode_town: fields.contains_key("[episode town use]"),
            gold_multiple: u32::try_from(scalar(field("[gold multiple]"), 100)?).ok()?,
            item_only_reward,
            fixed_story_accessories,
            fixed_story_special_equipment,
            fixed_story_supplies,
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
        };
        if let Some(item) = reward_notice {
            let matches = |reward: &RewardItem| reward.template == item;
            let found = if epic { quest.progress.items.iter().any(matches) } else { quest.fixed_rewards().any(matches) };
            if !found { return None; }
        }
        Some(quest)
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
    let mut sources = rows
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
                    && items.iter().any(|item| item.template == template))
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
    // 同一掉落来源可能按刷怪点重复声明，完全相同的行只处理一次。
    let mut seen = BTreeSet::new();
    sources.retain(|s| seen.insert((s.dungeon, s.monster, s.template, s.quantity, s.percent, s.max_held)));
    let mut keys = BTreeSet::new();
    if !sources.iter().all(|s| keys.insert((s.dungeon, s.monster, s.template))) {
        return None;
    }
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
        if !character_label(job) || number(first_selector)? < -1 || number(second_selector)? < -1 {
            return None;
        }
        values
    } else {
        values
    };
    // 房间、触发参数与可选对白由客户端读取，不能把演员或进度参数限定为零。
    let [a, b, third, map, c, d, actor, percent, message @ ..] = values else { return None };
    if [a, third, d].into_iter().any(|v| !matches!(number(v), Some(0 | 1)))
        || number(b)? != 0 || number(c)? != 0 || positive(map).is_none()
        || number(actor)? < 0 || !(0..=100).contains(&number(percent)?) {
        return None;
    }
    (message.is_empty() || matches!(message, [v] if display_text(v))).then_some(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn side_quest_rewards_require_supported_fixed_items() -> Result<()> {
        let field = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
        let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let items = ItemCatalog::default();
        let extra = ItemCatalog::parse(br#"[{"template":51,"name":"gift","max_stack":99,
            "client_material":51,"bag_page":"materials"}]"#)?;
        let script = |grade: &str, reward: &[Token]| {
            let mut data = vec![
                field("[name]"), word("meeting"), field("[grade]"), word(grade),
                field("[level]"), int(1), int(110), field("[npc index]"), int(12),
                field("[type]"), word("[meet npc]"), field("[int data]"), int(13),
                field("[reward type]"), word("[item]"), field("[reward int data]"),
            ];
            data.extend_from_slice(reward);
            data
        };
        let parse = |grade: &str, reward: &[Token]| {
            Quest::parse_with_rewards(41, &script(grade, reward), &items, &BTreeMap::new(), &extra)
        };
        let reward = [int(0), int(0), int(51), int(2)];
        let timed_book = br#"[{"template":61,"name":"book","max_stack":1,
            "client_material":61,"bag_page":"consumables","epic_period_days":7}]"#;
        let book = ItemCatalog::parse(timed_book)?;
        let mut ids = BTreeSet::new();
        fixed_reward_templates(&script("[side]", &reward), &mut ids);
        assert_eq!(ids, BTreeSet::from([51]));
        for grade in ["[side]", "[mission]", "[episode]", "[guide]"] {
            let q = parse(grade, &reward).unwrap();
            assert_eq!(q.progress.gold, 0);
            assert_eq!(q.progress.items, [RewardItem { template: 51, quantity: 2 }]);
            let timed = script(grade, &[int(61), int(1)]);
            for (base, candidates) in [(&book, &items), (&items, &book)] {
                let q = Quest::parse_with_rewards(42, &timed, base, &BTreeMap::new(), candidates).unwrap();
                assert!(q.progress.items.is_empty());
                assert_eq!(q.fixed_rewards().count(), 1);
                for (job, grow) in [(0, 0), (16, 1)] {
                    assert!(q.rewards_for_character(job, grow).eq([&RewardItem { template: 61, quantity: 1 }]));
                }
            }
            let mut invalid = timed;
            invalid.extend([field("[reward item trade instance]"), int(1)]);
            assert!(Quest::parse_with_rewards(42, &invalid, &book, &BTreeMap::new(), &items).is_none());
        }
        let timed = script("[side]", &[int(61), int(1)]);
        let mut timed_quests = Catalog::default();
        let q = Quest::parse_with_rewards(42, &timed, &items, &BTreeMap::new(), &book).unwrap();
        timed_quests.quests.insert(42, q);
        let mut registered = ItemCatalog::default();
        registered.register_quest_rewards(&timed_quests, book)?;
        assert_eq!(registered.get(61)?.epic_period_days.unwrap().get(), 7);
        let mut conflict = ItemCatalog::parse(br#"[{"template":61,"name":"plain","max_stack":1,
            "client_material":61,"bag_page":"consumables"}]"#)?;
        assert!(conflict.register_quest_rewards(&timed_quests, ItemCatalog::parse(timed_book)?).is_err());
        assert!(conflict.get(61)?.epic_period_days.is_none());
        assert!(parse("[epic]", &[int(51), int(2)]).is_none());
        assert!(parse("[unknown]", &[int(51), int(2)]).is_none());
        assert!(parse("[side]", &[int(52), int(2)]).is_none());
        assert!(parse("[side]", &[int(51), int(0)]).is_none());
        assert!(parse("[side]", &[int(51)]).is_none());
        assert!(parse("[side]", &[int(51), word("[job]"), int(16), int(1), int(1)]).is_none());
        assert!(parse("[side]", &[int(51), int(2), field("[reward select int data]"), int(51), int(1)]).is_none());
        let mut catalog = Catalog::default();
        catalog.quests.insert(41, parse("[side]", &reward).unwrap());
        catalog.retain(|_, _| false);
        let mut items = items;
        items.register_quest_rewards(&catalog, extra)?;
        assert!(items.get(51).is_err());
        Ok(())
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
    fn side_quest_reward_availability() -> Result<()> {
        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path)?;
        archive.prepare_index();
        let mut items = ItemCatalog::default();
        items.merge_from_pvf(&mut archive)?;
        // 对照准备主线与已确认的引导消耗目标后、补装其他支线固定奖励前的任务定义。
        let (epic, candidates, guides) = item_templates(&mut archive)?;
        items.prepare_guided_items(&mut archive, guides, &mut None)?;
        items.prepare_reward_items(&mut archive, epic, &mut None, true)?;
        let before = Catalog::load(&mut archive, &items)?;
        let missing: BTreeSet<_> = candidates.into_iter().filter(|&id| items.get(id).is_err()).collect();
        let (after, extra) = items.load_quests(&mut archive)?;
        assert!(extra.get(10159143).is_ok() && items.get(10159143).is_err());
        items.register_quest_rewards(&after, extra)?;
        assert!(before.definitions().all(|(&id, q)| after.get(id) == Some(q)));
        let added: Vec<_> = after.definitions().filter_map(|(&id, _)| before.get(id).is_none().then_some(id)).collect();
        eprintln!("资源层补载固定奖励后新增任务 {added:?}");
        let mut books = Vec::new();
        for (&id, q) in after.definitions().filter(|(_, quest)| !quest.epic) {
            for reward in q.fixed_rewards() {
                if let Some(days) = items.get(reward.template)?.epic_period_days {
                    assert!(!q.progress.items.iter().any(|item| item.template == reward.template));
                    books.push((id, reward.template, days));
                }
            }
        }
        eprintln!("非主线固定限时故事书 {books:?}");
        for id in [2903, 2904, 6404, 8711, 9179, 12181, 12991, 12993, 22751] {
            assert!(after.get(id).is_some(), "未解析任务 {id}");
        }
        for (id, grade, template, quantity) in [
            (2903, "[side]", 10159143, 5),
            (2904, "[side]", 10159623, 1),
            (9179, "[guide]", 10327282, 36),
        ] {
            let quest = after.get(id).unwrap();
            assert!(!quest.epic);
            assert_eq!(after.scripts()[&id].grade, grade);
            assert_eq!(quest.progress.items, [RewardItem { template, quantity }]);
            let item = items.get(template)?;
            assert_eq!(item.client_material, Some(template));
            assert!(item.epic_period_days.is_none() && item.use_recipe.is_none());
        }
        // 只有通过完整校验的任务可以把候选奖励登记到物品目录。
        let granted: BTreeSet<_> = added.iter().flat_map(|&id| after.get(id).unwrap().fixed_rewards())
            .map(|item| item.template).collect();
        assert!(missing.iter().any(|id| !granted.contains(id)));
        for id in missing {
            assert_eq!(items.get(id).is_ok(), granted.contains(&id), "模板 {id}");
        }
        Ok(())
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
    fn v50_epic_branches_and_cinematics_follow_original_scripts() -> Result<()> {
        let source = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&source)?;
        let mut items = ItemCatalog::parse(b"[]")?;
        items.merge_from_pvf(&mut archive)?;
        let (catalog, _) = items.load_quests(&mut archive)?;
        for (parent, choices) in [
            (3868, &[3870, 3871, 3873][..]),
            (3869, &[3872, 3874][..]),
            (12884, &[12912, 12885][..]),
        ] {
            assert_eq!(catalog.get(parent).unwrap().question_choices as usize, choices.len());
            for (answer, &child) in choices.iter().enumerate() {
                let next = catalog.get(child).unwrap();
                assert!(catalog.successors(parent).contains(&child));
                let completed = [u32::from(parent)];
                assert!(!next.prerequisites_met(&completed));
                assert!(!next.prerequisites_with_answers(&[], |_| Some(answer as u8)));
                for candidate in 0..choices.len() {
                    assert_eq!(
                        next.prerequisites_with_answers(&completed, |id| (id == parent).then_some(candidate as u8)),
                        candidate == answer
                    );
                }
            }
        }
        assert!(catalog.get(3868).unwrap().matches_character(16, 1, 1));
        assert!(!catalog.get(3869).unwrap().matches_character(16, 1, 1));
        for (index, id) in [21096, 21137, 22606, 22607].into_iter().enumerate() {
            let awakening = catalog.get(id).unwrap();
            assert_eq!(awakening.awakening, Some(1));
            assert!(awakening.matches_character(16, index as u8 + 1, 0));
            assert!(!awakening.matches_character(16, index as u8 + 1, 1));
            assert!(matches!(awakening.objective, Objective::Battle(SoloObjective::ClearMap {
                dungeon: 7123, map: 100008696,
            })));
        }
        for (parent, stage, skip) in [(3678, 0, 22212), (12422, 1, 22473)] {
            let definition = catalog.get(parent).unwrap();
            assert!(definition.cascade_for(1, stage).eq([skip]));
            assert!(definition.cascade_for(1, stage + 1).next().is_none());
            assert_eq!(definition.awakening, None);
        }
        assert_eq!(catalog.get(3281).unwrap().npc_range, Some([250, 250]));
        assert_eq!(catalog.get(3741).unwrap().meeting_guide, Some((14, 1, 78)));
        assert_eq!(catalog.get(21174).unwrap().meeting_guide, None);
        assert_eq!(catalog.get(3634).unwrap().delivery_maps, [91798]);
        assert_eq!(catalog.get(3952).unwrap().npc_range, Some([2000, 2000]));
        for (id, item) in [(13559, 10160467), (13560, 10160468), (13561, 10160469)] {
            assert_eq!(items.get(item)?.epic_period_days.unwrap().get(), 14);
            assert!(catalog.get(id).unwrap().rewards_for_character(16, 1).any(|r| r.template == item));
        }
        assert_eq!(catalog.get(13130).unwrap().minimum_room_transitions, 7);
        assert!(matches!(catalog.get(12122).unwrap().objective, Objective::UseItem(10312154)));
        for (id, movie, dungeon, map) in [
            (3599, 2406, 96, 76114),
            (4861, 2910, 5114, 312203),
            (4862, 2911, 5114, 312205),
            (4863, 2912, 5114, 312207),
        ] {
            let quest = catalog.get(id).unwrap();
            assert_eq!(quest.dungeon_movie, Some(movie));
            assert!(quest.objective == Objective::Battle(SoloObjective::ClearMap { dungeon, map }));
        }
        for id in [22557, 22603] {
            assert!(matches!(catalog.get(id).unwrap().objective, Objective::Cinematic { town: 184, .. }));
        }
        Ok(())
    }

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
    fn alternative_npc_history_is_independent_of_prerequisites() {
        let field = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
        let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let mut data = [
            field("[name]"), word("meeting"), field("[grade]"), word("[side]"),
            field("[level]"), int(1), int(110), field("[npc index]"), int(11),
            field("[type]"), word("[meet npc]"), field("[int data]"), int(12),
            field("[complete npc index]"), int(12), field("[pre required quest]"), int(21),
            field("[alternative npc index]"), int(12), int(13), word("[cleared quest]"), int(22),
            field("[alternative npc index]"), int(13), int(14), word("[cleared quest]"), int(23),
        ];
        let parse = |tokens: &[Token]| Quest::parse(501, tokens, &ItemCatalog::default(), &BTreeMap::new());
        let quest = parse(&data).unwrap();
        assert!(quest.alternative_quest_ids().eq([22, 23]));
        assert!(quest.prerequisites_met(&[21]));
        assert!(!quest.prerequisites_met(&[22, 23]));
        assert_eq!(quest.npc(12, &[21, 23]), 12);
        assert_eq!(quest.npc(12, &[21, 22]), 13);
        assert_eq!(quest.npc(12, &[21, 22, 23]), 14);
        assert_eq!(quest.npc(11, &[21, 22, 23]), 11);
        *data.last_mut().unwrap() = int(501);
        assert!(parse(&data).is_none());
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
    fn accept_collisions_match_all_script_references_only_while_running() {
        let field = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
        let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let mut data = vec![
            field("[name]"), word("meeting"), field("[grade]"), word("[side]"),
            field("[level]"), int(1), int(110), field("[npc index]"), int(11),
            field("[type]"), word("[meet npc]"), field("[int data]"), int(12),
            field("[pre required quest]"), int(41), field("[collision quest]"), int(46),
            field("[collision accept quest]"), int(47), int(48), field("[/collision accept quest]"),
            field("[collision accept quest]"), int(48), int(49),
        ];
        let parse = |tokens: &[Token]| Quest::parse(42, tokens, &ItemCatalog::default(), &BTreeMap::new());
        let quest = parse(&data).unwrap();
        assert_eq!(quest.accept_collisions, [47, 48, 49]);
        let script = QuestScript::read("meeting.qst", &data);
        for other in script.accept_collisions {
            assert!(quest.conflicts_with_active(&[other as u32]));
        }
        assert!(quest.conflicts_with_active(&[46]));
        assert!(!quest.conflicts_with_active(&[50]));
        assert!(quest.prerequisites_met(&[41, 47, 48, 49]));
        assert!(!quest.prerequisites_met(&[41, 46]));
        for invalid in [int(42), int(0), int(-1), int(40000), word("[other]")] {
            *data.last_mut().unwrap() = invalid;
            assert!(parse(&data).is_none());
        }
        data.truncate(data.len() - 2);
        assert!(parse(&data).is_none());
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
    fn epic_meeting_distinguishes_item_only_rewards_from_gold_rows() {
        let field = |s: &str| Token { kind: 3, value: 0, text: Some(s.into()) };
        let word = |s: &str| Token { kind: 6, value: 0, text: Some(s.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let items = ItemCatalog::parse(br#"[{"template":51,"name":"gift","max_stack":99,
            "client_material":51,"bag_page":"consumables"}]"#).unwrap();
        let catalog = Catalog {
            rewards: Some(RewardTable {
                gold: vec![0, 200], basic: 100, experience: vec![], difficulty: BTreeMap::new(),
                penalties: [[10, 20, 50]; 2], epic_penalties: None,
            }),
            ..Catalog::default()
        };
        let parse = |reward: &[Token]| {
            let mut data = vec![
                field("[grade]"), word("[epic]"), field("[level]"), int(1), int(110),
                field("[npc index]"), int(11), field("[type]"), word("[meet npc]"),
                field("[int data]"), int(12), field("[name]"), word("meeting"),
                field("[reward type]"), word("[item]"), field("[reward int data]"),
            ];
            data.extend_from_slice(reward);
            Quest::parse(41, &data, &items, &BTreeMap::new()).unwrap()
        };
        let gold = |reward: &[Token]| catalog.gold(&parse(reward), 1);
        assert_eq!(gold(&[int(51), int(2)]), Some(0));
        assert_eq!(gold(&[int(51), word("[job]"), int(16), int(1), int(2)]), Some(0));
        assert_eq!(gold(&[int(0), int(0), int(51), int(2)]), Some(200));
        assert_eq!(gold(&[int(51), int(2), int(0), int(45)]), Some(45));
        assert_eq!(gold(&[int(51), int(2), field("[gold multiple]"), int(50)]), Some(100));
        assert_eq!(gold(&[int(0), int(0)]), Some(200));

        let mut guided = parse(&[
            int(51), int(2), field("[go guide]"), int(1), int(2), int(3), int(-1), int(0),
        ]);
        assert_eq!(guided.meeting_guide, Some((1, 2, 3)));
        assert_eq!(catalog.gold(&guided, 1), Some(200));
        guided.meeting_guide = None;
        assert_eq!(catalog.gold(&guided, 1), Some(0));
    }

    #[test]
    fn fixed_story_special_equipment_requires_transitions_and_no_gold_row() {
        let field = |s: &str| Token { kind: 3, value: 0, text: Some(s.into()) };
        let word = |s: &str| Token { kind: 6, value: 0, text: Some(s.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let items = ItemCatalog::parse(br#"[
            {"template":10,"name":"support","max_stack":1,"equipment_slot":10,"client_equipment":{"template":10,"durability":30}},
            {"template":11,"name":"stone","max_stack":1,"equipment_slot":11,"client_equipment":{"template":11,"durability":30}},
            {"template":13,"name":"earring","max_stack":1,"equipment_slot":13,"client_equipment":{"template":13,"durability":30}}
        ]"#).unwrap();
        let catalog = Catalog {
            rewards: Some(RewardTable {
                gold: vec![0, 200], basic: 100, experience: vec![], difficulty: BTreeMap::new(),
                penalties: [[10, 20, 50]; 2], epic_penalties: None,
            }),
            ..Catalog::default()
        };
        let reward = |count, npc, tail: &[Token]| {
            let mut data = vec![
                field("[grade]"), word("[epic]"), field("[level]"), int(1), int(110),
                field("[type]"), word("[condition under clear]"), field("[sub type]"), int(11),
                field("[npc index]"), int(1), field("[complete npc index]"), int(npc),
                field("[int data]"), int(3), int(-1), int(count), field("[dungeon info]"), int(3), int(-1),
                field("[name]"), word("gear"), field("[reward type]"), word("[item]"),
                field("[reward int data]"), int(13), int(1), int(10), int(1),
            ];
            data.extend_from_slice(tail);
            let q = Quest::parse(41, &data, &items, &BTreeMap::new()).unwrap();
            assert!(!q.fixed_story_accessories);
            (q.fixed_story_special_equipment, catalog.gold(&q, 1).unwrap())
        };
        let last = [int(11), int(1)];
        assert_eq!(reward(7, -1, &last), (true, 0));
        assert_eq!(reward(-1, -1, &last), (false, 200));
        assert_eq!(reward(7, 2, &last), (false, 200));
        assert_eq!(reward(7, -1, &[int(10), int(1)]), (false, 200));
        assert_eq!(reward(7, -1, &[int(11), int(2)]), (false, 200));
        assert_eq!(reward(7, -1, &[int(11), int(1), int(0), int(0)]), (false, 200));
        assert_eq!(reward(7, -1, &[int(11), int(1), int(0), int(40)]), (false, 40));
        assert_eq!(reward(7, -1, &[int(11), int(1), field("[gold multiple]"), int(50)]), (false, 100));
    }

    #[test]
    fn fixed_story_accessories_keep_explicit_gold_and_excludes_mixed_rewards() {
        let field = |s: &str| Token { kind: 3, value: 0, text: Some(s.into()) };
        let word = |s: &str| Token { kind: 6, value: 0, text: Some(s.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let items = ItemCatalog::parse(br#"[
            {"template":10,"name":"amulet","max_stack":1,"equipment_slot":7,"client_equipment":{"template":10,"durability":30}},
            {"template":11,"name":"ore","max_stack":10,"client_material":11,"bag_page":"materials"},
            {"template":12,"name":"wrist","max_stack":1,"equipment_slot":8,"client_equipment":{"template":12,"durability":30}},
            {"template":13,"name":"ring","max_stack":1,"equipment_slot":9,"client_equipment":{"template":13,"durability":30}}
        ]"#).unwrap();
        let catalog = Catalog {
            rewards: Some(RewardTable {
                gold: vec![0, 200], basic: 100, experience: vec![], difficulty: BTreeMap::new(),
                penalties: [[10, 20, 50]; 2], epic_penalties: None,
            }),
            ..Catalog::default()
        };
        let reward = |tail: &[Token]| {
            let mut data = vec![
                field("[grade]"), word("[epic]"), field("[level]"), int(1), int(110),
                field("[type]"), word("[clear map]"), field("[npc index]"), int(1),
                field("[complete npc index]"), int(1), field("[int data]"), int(20),
                field("[dungeon info]"), int(3), int(-1), field("[name]"), word("gear"),
                field("[reward type]"), word("[item]"), field("[reward int data]"), int(10), int(1), int(12), int(1),
            ];
            data.extend_from_slice(tail);
            let q = Quest::parse(41, &data, &items, &BTreeMap::new()).unwrap();
            (q.fixed_story_accessories, catalog.gold(&q, 1).unwrap())
        };
        assert_eq!(reward(&[int(13), int(1)]), (true, 0));
        assert_eq!(reward(&[]), (false, 200));
        assert_eq!(reward(&[int(10), int(1)]), (false, 200));
        assert_eq!(reward(&[int(13), int(2)]), (false, 200));
        assert_eq!(reward(&[int(11), int(1)]), (false, 200));
        assert_eq!(reward(&[int(13), int(1), int(0), int(0)]), (false, 200));
        assert_eq!(reward(&[int(13), int(1), int(0), int(40)]), (false, 40));
        assert_eq!(reward(&[int(13), int(1), field("[gold multiple]"), int(50)]), (false, 100));
        assert_eq!(reward(&[int(13), int(1), int(11), int(1)]), (false, 200));
        assert_eq!(reward(&[int(13), int(1), int(12), word("[job]"), int(16), int(1), int(1)]), (false, 200));
    }

    #[test]
    fn fixed_story_supplies_exclude_gold_rows_npc_and_mixed_rewards() {
        let field = |s: &str| Token { kind: 3, value: 0, text: Some(s.into()) };
        let word = |s: &str| Token { kind: 6, value: 0, text: Some(s.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let items = ItemCatalog::parse(br#"[
            {"template":51,"name":"gift","max_stack":99,"client_material":51,"bag_page":"consumables"},
            {"template":52,"name":"potion","max_stack":99,"client_material":52,"bag_page":"consumables"},
            {"template":53,"name":"food","max_stack":99,"client_material":53,"bag_page":"consumables"},
            {"template":54,"name":"ore","max_stack":99,"client_material":54,"bag_page":"materials"}
        ]"#).unwrap();
        let catalog = Catalog {
            rewards: Some(RewardTable {
                gold: vec![0, 200], basic: 100, experience: vec![], difficulty: BTreeMap::new(),
                penalties: [[10, 20, 50]; 2], epic_penalties: None,
            }),
            ..Catalog::default()
        };
        let reward = |npc, rewards: &[Token]| {
            let mut data = vec![
                field("[grade]"), word("[epic]"), field("[level]"), int(1), int(110),
                field("[type]"), word("[clear map]"), field("[npc index]"), int(1),
                field("[complete npc index]"), int(npc), field("[int data]"), int(20),
                field("[dungeon info]"), int(3), int(-1), field("[name]"), word("supplies"),
                field("[reward type]"), word("[item]"), field("[reward int data]"),
            ];
            data.extend_from_slice(rewards);
            let q = Quest::parse(41, &data, &items, &BTreeMap::new()).unwrap();
            (q.fixed_story_supplies, catalog.gold(&q, 1).unwrap())
        };
        let supplies = [int(51), int(1), int(52), int(10), int(53), int(10)];
        assert_eq!(reward(-1, &supplies), (true, 0));
        assert_eq!(reward(-1, &[int(53), int(10), int(51), int(1), int(52), int(10)]), (true, 0));
        assert_eq!(reward(1, &supplies), (false, 200));
        assert_eq!(reward(-1, &supplies[..4]), (false, 200));
        assert_eq!(reward(-1, &[int(51), int(1), int(52), int(10), int(54), int(10)]), (false, 200));
        assert_eq!(reward(-1, &[int(51), int(1), int(52), int(10), int(51), int(10)]), (false, 200));
        for (tail, gold) in [
            (vec![int(0), int(0)], 200),
            (vec![int(0), int(40)], 40),
            (vec![field("[gold multiple]"), int(50)], 100),
            (vec![int(54), int(1)], 200),
            (vec![int(51), word("[job]"), int(16), int(1), int(1)], 200),
        ] {
            assert_eq!(reward(-1, &[supplies.as_slice(), &tail].concat()), (false, gold));
        }
    }

    #[test]
    fn plain_epic_meeting_excludes_special_triggers() {
        let field = |s: &str| Token { kind: 3, value: 0, text: Some(s.into()) };
        let word = |s: &str| Token { kind: 6, value: 0, text: Some(s.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let data = [
            field("[grade]"), word("[epic]"), field("[level]"), int(1), int(110),
            field("[type]"), word("[meet npc]"), field("[npc index]"), int(11),
            field("[int data]"), int(12), field("[name]"), word("meeting"),
        ];
        let parse = || Quest::parse(501, &data, &ItemCatalog::default(), &BTreeMap::new()).unwrap();
        assert!(parse().is_plain_epic_meeting());
        for special in [
            Quest { question_choices: 2, ..parse() },
            Quest { npc_range: Some([4, 6]), ..parse() },
            Quest { meeting_guide: Some((1, 2, 3)), ..parse() },
            Quest { awakening: Some(1), ..parse() },
            Quest { epic: false, ..parse() },
            Quest { objective: Objective::UseItem(12), ..parse() },
        ] {
            assert!(!special.is_plain_epic_meeting());
        }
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
    fn quest_character_selectors_only_deduplicate_identical_declarations() {
        let field = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
        let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let jobs = BTreeMap::from([("[archer]".into(), 16), ("[gunner]".into(), 1)]);
        let base = [
            field("[name]"), word("meeting"), field("[grade]"), word("[side]"),
            field("[level]"), int(1), int(110), field("[npc index]"), int(11),
            field("[type]"), word("[meet npc]"), field("[int data]"), int(12),
            field("[target character]"), word("[gunner]"), int(2), int(-1),
            word("[archer]"), int(-1), int(-1),
        ];
        let parse = |tail: &[Token]| {
            let mut data = base.to_vec();
            data.extend_from_slice(tail);
            Quest::parse(503, &data, &ItemCatalog::default(), &jobs)
        };
        let excluded = [
            field("[non target character]"), word("[gunner]"), int(2), int(1),
            word("[gunner]"), int(2), int(1), field("[/non target character]"),
        ];
        let mut repeated = vec![word("[gunner]"), int(2), int(-1), field("[/target character]")];
        repeated.extend_from_slice(&excluded);
        repeated.extend_from_slice(&excluded);
        let quest = parse(&repeated).unwrap();
        assert_eq!(quest.character_targets.len(), 2);
        assert_eq!(quest.excluded_characters.len(), 1);
        assert!(quest.matches_character(16, 3, 1));
        assert!(quest.matches_character(1, 2, 2));
        assert!(!quest.matches_character(1, 2, 1));
        assert!(!quest.matches_character(1, 3, 2));
        repeated.extend([field("[non target character]"), word("[gunner]"), int(2), int(0)]);
        assert!(parse(&repeated).is_none());
        assert!(parse(&[field("[target character]"), word("[archer]"), int(2), int(0)]).is_none());
        assert!(parse(&[field("[job]"), word("[archer]")]).is_none());
        assert!(parse(&[word("[GUNNER]"), int(2), int(-1)]).is_none());
        assert!(parse(&[word("[unknown]"), int(2), int(0)]).is_none());
        assert!(parse(&[word("[gunner]"), int(16), int(0)]).is_none());
        assert!(parse(&[word("[gunner]"), int(2), int(4)]).is_none());
        assert!(parse(&[word("[gunner]"), int(2)]).is_none());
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
