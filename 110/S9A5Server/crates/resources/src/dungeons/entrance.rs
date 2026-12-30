use super::PvfDungeon;
use crate::{
    pvf::tokens::{resource_path, sections},
    pvf::{Archive, Token},
    towns::QuestAdmission,
};
use anyhow::{Context, Result, bail, ensure};
use std::collections::{BTreeMap, BTreeSet};
use std::io::Write;

#[derive(Clone, Default, PartialEq, Eq)]
pub(super) struct Rules {
    pub minimum_level: u8,
    pub gate: u32,
    pub town_quests: QuestAdmission,
    pub dungeon_quests: Vec<u32>,
    pub active_quests: Vec<u32>,
    pub maze_quest: Option<u32>,
    pub arbitrator: Option<Box<super::arbitrator::Requirements>>,
    pub harlem: Option<Box<super::harlem::Requirements>>,
    /// 神界原生固定档位及普通本名望；剧情追加档保持原任务门和准入规则。
    pub seon: Option<(u8, u32)>,
    pub storm: Option<Box<super::storm::Requirements>>,
    pub borderline: Option<Box<super::advanced::borderline::Requirements>>,
}

impl Rules {
    fn from_town(entrance: &[Token], gate: u32) -> Result<Self> {
        let mut rules = Self {
            gate,
            ..Self::default()
        };
        let mut permission = false;
        for (field, values) in sections(entrance) {
            match field {
                "[permission]" => permission = true,
                "[/permission]" => permission = false,
                "[need level]" if permission => {
                    let [value] = values else {
                        bail!("城镇入口等级字段无效")
                    };
                    rules.minimum_level = rules
                        .minimum_level
                        .max(u8::try_from(number(value).context("入口等级无效")?)?);
                }
                _ if permission
                    && rules
                        .town_quests
                        .read(field, values)
                        .context("入口前置任务编号或字段无效")? =>
                {
                    ()
                }
                _ if permission => bail!("城镇副本入口需要处理 {field}"),
                _ => (),
            }
        }
        ensure!(!permission, "城镇入口许可缺少结束标签");

        Ok(rules)
    }

    pub fn load(
        archive: &mut Archive,
        source: &PvfDungeon,
        worlds: &mut Option<Worlds>,
    ) -> Result<Self> {
        let towns = archive.shared_list("list/town.lst")?;
        let path = towns
            .get(&i32::try_from(source.town)?)
            .context("副本入口城镇不存在")?;
        let tokens = archive.read_tokens(&resource_path("town", path))?;
        let area = crate::towns::area(&tokens, source.area)?;
        let gate = gate(area)?.context("入口地区缺少副本门")?;
        Worlds::cached(archive, worlds)?
            .route(Self::from_town(area, gate)?, source.id)
            .context("副本未登记到该入口的选图列表")
    }

    pub fn bind_maze(
        &mut self,
        archive: &mut Archive,
        dungeon: u32,
        connection: &[Token],
        story_quests: &[Token],
    ) -> Result<()> {
        // 部分 DGN 的汇总任务表缺项。仅当选图无额外条件，并且迷宫与主线 QST 双向指向时补认。
        if self.active_quests.is_empty()
            && self.dungeon_quests.is_empty()
            && let [kind, id, end] = connection
            && number(kind) == Some(0)
            && number(end) == Some(-1)
            && let Some(quest) = number(id).filter(|&q| q > 0)
            && !story_quests.iter().any(|v| number(v) == Some(quest))
            && let Some(path) = archive.shared_list("list/quest.lst")?.get(&quest)
        {
            let tokens = archive.read_tokens(&resource_path("quest", path))?;
            let epic = sections(&tokens).any(|(tag, row)| {
                tag == "[grade]" && matches!(row, [grade] if is_word(grade, "[epic]"))
            });
            if epic && sections(&tokens).any(|(tag, row)| {
                tag == "[dungeon info]" && matches!(row, [target, _] if number(target) == Some(dungeon as i32))
            }) {
                return self.restrict_maze(connection, std::slice::from_ref(id));
            }
        }
        self.restrict_maze(connection, story_quests)
    }

    fn restrict_maze(&mut self, connection: &[Token], story_quests: &[Token]) -> Result<()> {
        if connection.is_empty() {
            return Ok(());
        }
        let [kind, quest, end] = connection else {
            bail!("剧情迷宫的任务连接格式尚未支持")
        };
        let quest = number(quest)
            .filter(|&quest| quest > 0)
            .context("剧情迷宫缺少有效任务编号")? as u32;
        ensure!(
            number(kind) == Some(0) && number(end) == Some(-1),
            "剧情迷宫的任务条件尚未支持"
        );
        let registered_story = self.active_quests.is_empty()
            && story_quests
                .iter()
                .any(|token| number(token).and_then(|id| u32::try_from(id).ok()) == Some(quest));
        ensure!(
            self.active_quests.contains(&quest) || registered_story,
            "剧情迷宫任务与选图条件不匹配"
        );
        if self.active_quests.contains(&quest) || self.dungeon_quests.contains(&quest) {
            self.dungeon_quests.clear();
        }
        self.active_quests = vec![quest];
        self.maze_quest = Some(quest);
        Ok(())
    }

    pub fn allows(&self, completed: &[u32], active: &[u32]) -> bool {
        if let Some(quest) = self.maze_quest {
            return active.contains(&quest) && self.allows_bound_maze(completed, active);
        }
        if !self.town_quests.allows(completed, active) {
            return false;
        }
        (self.dungeon_quests.is_empty() && self.active_quests.is_empty())
            || self
                .dungeon_quests
                .iter()
                .any(|quest| completed.contains(quest))
            || self
                .active_quests
                .iter()
                .any(|quest| active.contains(quest))
    }

    pub(super) fn allows_bound_maze(&self, completed: &[u32], active: &[u32]) -> bool {
        self.town_quests.allows(completed, active)
            && (self.dungeon_quests.is_empty()
                || self.dungeon_quests.iter().any(|quest| completed.contains(quest)))
    }
}

#[derive(Clone, Copy)]
enum Admission {
    Unrestricted,
    Completed(u32),
    Active(u32),
}

#[derive(Default)]
struct World {
    rows: BTreeMap<u32, Vec<Admission>>,
    extra: Vec<Token>,
    named_by_extra: bool,
}

pub(super) struct Worlds(BTreeMap<u32, World>);

impl Worlds {
    fn cached<'a>(archive: &mut Archive, worlds: &'a mut Option<Self>) -> Result<&'a Self> {
        Ok(match worlds {
            Some(worlds) => worlds,
            None => worlds.insert(Self::load(archive)?),
        })
    }

    fn load(archive: &mut Archive) -> Result<Self> {
        let worlds = archive.shared_list("list/worldmap.lst")?;
        let dungeons = archive.shared_list("list/dungeon.lst")?;
        let quests = archive.shared_list("list/quest.lst")?;
        let paths = worlds
            .iter()
            .filter_map(|(&id, path)| {
                u32::try_from(id)
                    .ok()
                    .map(|id| (resource_path("worldmap", path), id))
            })
            .collect::<BTreeMap<_, _>>();
        let mut index = BTreeMap::new();
        let present = available_paths(archive, paths.keys())?;
        archive.visit_tokens(&present, |path, tokens| {
            let mut world = World::default();
            if let Ok(rows) = world_rows(tokens) {
                world.rows = indexed_rows(rows, &dungeons, &quests);
            }
            if let Some((head, extra)) = tokens
                .iter()
                .position(|token| tag(token, "[extra map]"))
                .map(|offset| tokens.split_at(offset))
                && let Some(end) = extra.iter().position(|token| tag(token, "[/extra map]"))
            {
                world.extra = extra[..=end].to_vec();
                world.named_by_extra =
                    world_name(head).is_some_and(|name| world_name(&world.extra) == Some(name));
            }
            index.insert(paths[path], world);
            Ok(())
        })?;
        Ok(Self(index))
    }

    fn companion(&self, gate: u32) -> Option<&World> {
        let primary = self.0.get(&gate)?;
        if primary.extra.is_empty() || primary.named_by_extra {
            return None;
        }
        let mut companions = self
            .0
            .values()
            .filter(|world| world.named_by_extra && world.extra == primary.extra);
        let companion = companions.next()?;
        companions.next().is_none().then_some(companion)
    }

    fn ids(&self, gate: u32) -> BTreeSet<u32> {
        let Some(primary) = self.0.get(&gate) else {
            return BTreeSet::new();
        };
        primary.rows.keys().copied().collect()
    }

    fn route(&self, mut rules: Rules, id: u32) -> Option<Rules> {
        let direct = self.0.get(&rules.gate)?.rows.get(&id)?;
        let companion = self
            .companion(rules.gate)
            .and_then(|world| world.rows.get(&id));
        // An area already requiring all direct completion rows uses the corresponding
        // ordinary selection table when the primary WDM declares the same extra map.
        let rows = companion.filter(|_| direct.iter().all(|row| {
            matches!(row, Admission::Completed(quest) if rules.town_quests.completed.contains(quest))
        })).unwrap_or(direct);
        if !rows
            .iter()
            .any(|row| matches!(row, Admission::Unrestricted))
        {
            for row in rows {
                match row {
                    Admission::Completed(quest) => rules.dungeon_quests.push(*quest),
                    Admission::Active(quest) => rules.active_quests.push(*quest),
                    Admission::Unrestricted => (),
                }
            }
        }
        Some(rules)
    }
}

fn world_name(tokens: &[Token]) -> Option<&Token> {
    let start = tokens.iter().position(|token| tag(token, "[name]"))?;
    tokens.get(start + 1)
}

fn indexed_rows(
    rows: &[Token],
    dungeons: &BTreeMap<i32, String>,
    quests: &BTreeMap<i32, String>,
) -> BTreeMap<u32, Vec<Admission>> {
    let mut out = BTreeMap::<u32, Vec<Admission>>::new();
    let mut rows = rows;
    while let Some((id, tail)) = rows.split_first() {
        let Some(id) = number(id).filter(|id| dungeons.contains_key(id)) else {
            // Tagged sections other than the supported selectors are handled by the client.
            rows = tail;
            continue;
        };
        let marker = tail.first().filter(|token| {
            condition(token, "[in progress]") || condition(token, "[is clear quest]")
        });
        let rest = if marker.is_some() { &tail[1..] } else { tail };
        let (admission, remaining) = match rest
            .split_first()
            .and_then(|(token, next)| number(token).map(|id| (id, next)))
        {
            Some((-1, next)) if marker.is_none() => (Some(Admission::Unrestricted), next),
            Some((quest, next))
                if quests.contains_key(&quest)
                    && (marker.is_some() || !dungeons.contains_key(&quest)) =>
            {
                let admission = if marker.is_some_and(|token| condition(token, "[in progress]")) {
                    Admission::Active(quest as u32)
                } else {
                    Admission::Completed(quest as u32)
                };
                (Some(admission), next)
            }
            Some((quest, next)) if quests.contains_key(&quest) && dungeons.contains_key(&quest) => {
                (None, next)
            }
            _ if marker.is_none()
                && (rest.is_empty()
                    || rest
                        .first()
                        .and_then(number)
                        .is_some_and(|id| dungeons.contains_key(&id))) =>
            {
                (Some(Admission::Unrestricted), rest)
            }
            _ => (None, rest),
        };
        rows = remaining;
        if let Some(admission) = admission {
            out.entry(id as u32).or_default().push(admission);
        }
    }
    out
}

fn gate(tokens: &[Token]) -> Result<Option<u32>> {
    let mut gates = tokens
        .windows(2)
        .filter(|row| condition(&row[0], "[dungeon gate]"));
    let Some(row) = gates.next() else {
        return Ok(None);
    };
    ensure!(gates.next().is_none(), "入口地区具有多个副本门");
    Ok(Some(u32::try_from(
        number(&row[1])
            .filter(|&value| value > 0)
            .context("世界地图编号无效")?,
    )?))
}

// 迷宫序号是 DGN 中的原始顺序。剧情可以排在普通路线前面。
// 仅在无任务路线唯一、基础难度明确且没有额外选择器时补认非零号。
pub(super) fn ordinary_after_story(fields: &[(&str, &[Token])]) -> Option<u8> {
    let mut mazes = fields.split(|(tag, _)| *tag == "[maze info]");
    let header = mazes.next()?;
    let mut ordinary = mazes.enumerate().filter(|(_, maze)| {
        !maze.iter().any(|(tag, row)| *tag == "[quest connection]" && !row.is_empty())
    });
    let (ordinal, maze) = ordinary.next()?;
    if ordinal == 0 || ordinary.next().is_some() {
        return None;
    }
    for (tag, row) in header.iter().chain(maze) {
        match *tag {
            "[dungeon type]" if !matches!(*row, [kind] if is_word(kind, "normal") || is_word(kind, "[normal]")) => return None,
            "[difficulty level]" if !matches!(*row, [first, rest @ ..] if number(first) == Some(1) && rest.iter().all(|flag| number(flag) == Some(0))) => return None,
            "[difficulty size]" if !matches!(*row, [size] if number(size) == Some(1)) => return None,
            "[difficulty maze]" | "[difficulty random maze]" | "[difficulty another dungeon]"
            | "[designate dungeon difficulty]" | "[quest connection]" | "[tutorial dungeon]"
            | "[required item]" | "[enter limit anti evil]" | "[maximum required level]"
            | "[enterable count]" | "[account enterable max count]" | "[tournament dungeon]"
            | "[hell entrance]" => return None,
            _ => (),
        }
    }
    u8::try_from(ordinal).ok()
}

pub(super) fn discover(
    archive: &mut Archive,
    worlds: &mut Option<Worlds>,
    trace: bool,
    mut visit: impl FnMut(&mut Archive, PvfDungeon, Rules, &[(&str, &[Token])], Option<u32>),
) -> Result<usize> {
    let mut skipped = 0;
    let worlds = Worlds::cached(archive, worlds)?;
    let towns = archive.shared_list("list/town.lst")?;
    let dungeons = archive.shared_list("list/dungeon.lst")?;
    let town_paths = towns
        .iter()
        .filter_map(|(&id, path)| {
            u32::try_from(id)
                .ok()
                .map(|id| (resource_path("town", path), id))
        })
        .collect::<BTreeMap<_, _>>();
    let mut entrances = Vec::new();
    let present = available_paths(archive, town_paths.keys())?;
    archive.visit_tokens(&present, |path, tokens| {
        let town = town_paths[path];
        for (tag, values) in sections(tokens) {
            if tag != "[area]" {
                continue;
            }
            let Some(area) = values
                .first()
                .and_then(number)
                .and_then(|id| u32::try_from(id).ok())
            else {
                continue;
            };
            let rules = crate::towns::area(tokens, area).and_then(|tokens| {
                gate(tokens)?
                    .map(|gate| Rules::from_town(tokens, gate))
                    .transpose()
            });
            match rules {
                Ok(Some(rules)) => entrances.push((town, area, rules)),
                Ok(None) => (),
                Err(error) => {
                    skipped += 1;
                    if trace {
                        let _ = writeln!(std::io::stderr(), "跳过副本入口 {path} {area}: {error:#}");
                    }
                }
            }
        }
        Ok(())
    })?;
    let mut by_path = BTreeMap::<_, Vec<_>>::new();
    for (town, area, rules) in entrances {
        for id in worlds.ids(rules.gate) {
            if let Some(entry_rules) = worlds.route(rules.clone(), id)
                && let Some(path) = dungeons.get(&(id as i32))
            {
                by_path
                    .entry(resource_path("dungeon", path))
                    .or_default()
                    .push((id, town, area, entry_rules));
            }
        }
    }
    let present = available_paths(archive, by_path.keys())?;
    archive.visit_owned_tokens(&present, |archive, path, tokens| {
        let sections: Vec<_> = sections(&tokens).collect();
        let mut mazes = sections.split(|(tag, _)| *tag == "[maze info]");
        let header = mazes.next().unwrap_or_default();
        let quest_list = header.iter().find(|(tag, _)| *tag == "[quest list]").map_or(&[][..], |(_, row)| *row);
        let mut story_only = false;
        let mut seon = false;
        for (tag, row) in header {
            match *tag {
                "[tutorial dungeon]" => return Ok(()),
                "[dungeon type]" => match *row {
                    [kind] if matches!(kind.text.as_deref(), Some("normal" | "[normal]" | "outrage of storm")) => (),
                    [kind] if is_word(kind, "seon normal") => seon = true,
                    [kind] if matches!(kind.text.as_deref(), Some("dungeon" | "Mt range of exile quest")) => story_only = true,
                    _ => return Ok(()),
                },
                _ => (),
            }
        }
        let ordinary = ordinary_after_story(&sections);
        let circulation = ordinary_circulation(&sections);
        for (maze, rows) in mazes.enumerate() {
            let Ok(maze) = u8::try_from(maze) else { break };
            let connection = rows.iter().find(|(tag, _)| *tag == "[quest connection]").map_or(&[][..], |(_, row)| *row);
            // 神界普通白图先接入已核对的原始默认迷宫；其他布局及注视度迷宫需独立证据。
            if seon && (maze != 0 || !connection.is_empty()) {
                continue;
            }
            if connection.is_empty() && (story_only || maze != 0 && Some(maze) != ordinary && !circulation) {
                continue;
            }
            for (id, town, area, rules) in &by_path[path] {
                // The maze supplies the exact story selector. Ordinary maps require a
                // completed or unrestricted WDM row even if the same WDM has active rows.
                if connection.is_empty() && rules.dungeon_quests.is_empty() && !rules.active_quests.is_empty() {
                    continue;
                }
                let direct_story = match rules.active_quests.as_slice() {
                    [quest] if rules.dungeon_quests.is_empty() => Some(*quest),
                    _ => None,
                };
                let mut rules = rules.clone();
                match rules.bind_maze(archive, *id, connection, quest_list) {
                    Ok(()) => visit(archive, PvfDungeon {
                        id: *id, town: *town, area: *area, selection: 0, maze,
                        drops: BTreeMap::new(), clear_experience: None,
                    }, rules, &sections, direct_story),
                    Err(error) => {
                        skipped += 1;
                        if trace {
                            let _ = writeln!(std::io::stderr(), "跳过副本 {path} 迷宫 {maze}: {error:#}");
                        }
                    }
                }
            }
        }
        Ok(())
    })?;
    Ok(skipped)
}

fn available_paths<'a>(
    archive: &mut Archive,
    paths: impl Iterator<Item = &'a String>,
) -> Result<Vec<String>> {
    let paths = paths.cloned().collect::<Vec<_>>();
    archive.index(&paths)?;
    paths
        .into_iter()
        .filter_map(|path| {
            archive
                .contains(&path)
                .map(|present| present.then_some(path))
                .transpose()
        })
        .collect()
}

fn world_rows(tokens: &[Token]) -> Result<&[Token]> {
    let start = tokens
        .iter()
        .take_while(|token| !tag(token, "[extra map]"))
        .position(|token| tag(token, "[dungeon]"))
        .context("世界地图缺少普通选图列表")?;
    let rows = &tokens[start + 1..];
    let end = rows
        .iter()
        .position(|token| {
            token.kind == 3
                && !condition(token, "[in progress]")
                && !condition(token, "[is clear quest]")
        })
        .unwrap_or(rows.len());
    Ok(&rows[..end])
}

fn tag(token: &Token, name: &str) -> bool {
    token.kind == 3 && token.text.as_deref() == Some(name)
}

fn is_word(token: &Token, name: &str) -> bool {
    token.kind == 6 && token.text.as_deref() == Some(name)
}

// 公共字段也能出现在最后一段迷宫之后。只识别普通档、无任务与专属选择器的循环图。
pub(super) fn ordinary_circulation(fields: &[(&str, &[Token])]) -> bool {
    let declared = |key: &str, expected: i32| {
        let mut rows = fields.iter().filter(|(tag, _)| *tag == key);
        matches!(rows.next(), Some((_, [v])) if number(v) == Some(expected))
            && rows.next().is_none()
    };
    declared("[circulation dungeon]", 1)
        && declared("[designate dungeon difficulty]", 0)
        && fields.iter().all(|&(tag, row)| match tag {
            "[difficulty]" => matches!(row, [v] if number(v) == Some(0)),
            "[difficulty level]" => matches!(row, [first, rest @ ..] if number(first) == Some(1)
                && rest.len() == 4 && rest.iter().all(|v| matches!(number(v), Some(0 | 1)))),
            "[dungeon type]" => matches!(row, [kind] if is_word(kind, "normal") || is_word(kind, "[normal]")),
            "[difficulty maze]" | "[difficulty random maze]" | "[difficulty another dungeon]"
            | "[difficulty another dungeon parent]" | "[mode script]" | "[tutorial dungeon]"
            | "[quest connection]" | "[tournament dungeon]" | "[enter limit anti evil]"
            | "[required item]" | "[maximum required level]" | "[enterable count]"
            | "[account enterable max count]" | "[hell entrance]" => false,
            _ => true,
        })
}

fn condition(token: &Token, name: &str) -> bool {
    tag(token, name) || is_word(token, name)
}

fn number(token: &Token) -> Option<i32> {
    (token.kind == 0).then_some(token.value)
}

pub(super) fn story_return(header: &[(&str, &[Token])], quest: u32) -> Option<crate::TownSpawn> {
    for block in header.split(|(tag, _)| *tag == "[story mode]").skip(1) {
        let end = block.iter().position(|(tag, _)| *tag == "[/story mode]")?;
        let story = &block[..end];
        // 任务表可在落点之后；空表由已核验的迷宫任务连接确定归属。
        if let Some((_, quests)) = story.iter().find(|(tag, _)| *tag == "[quest list]")
            && !quests.is_empty()
            && !quests.iter().any(|id| number(id).and_then(|n| u32::try_from(n).ok()) == Some(quest))
        {
            continue;
        }
        let Some((_, [town, area, x, y])) = story.iter().find(|(tag, _)| *tag == "[move town]") else {
            continue;
        };
        return Some(crate::TownSpawn {
            town: number(town)?.try_into().ok()?,
            area: number(area)?.try_into().ok()?,
            x: number(x)?.try_into().ok()?,
            y: number(y)?.try_into().ok()?,
        });
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    fn num(value: i32) -> Token {
        Token {
            kind: 0,
            value,
            text: None,
        }
    }

    fn word(text: &str) -> Token {
        Token {
            kind: 6,
            value: 0,
            text: Some(text.into()),
        }
    }

    fn tag_token(text: &str) -> Token {
        Token {
            kind: 3,
            ..word(text)
        }
    }

    #[test]
    fn ordinary_after_story_keeps_the_original_nonzero_ordinal() {
        let story = [num(0), num(31), num(-1)];
        let difficulty = [num(1), num(0), num(0), num(0), num(0)];
        let kind = [word("normal")];
        let fields: [(&str, &[Token]); 8] = [
            ("[dungeon type]", &kind),
            ("[difficulty level]", &difficulty),
            ("[maze info]", &[]),
            ("[quest connection]", &story),
            ("[maze info]", &[]),
            ("[quest connection]", &story),
            ("[maze info]", &[]),
            ("[map specification]", &[]),
        ];
        assert_eq!(ordinary_after_story(&fields), Some(2));
        assert_eq!(ordinary_after_story(&fields[4..]), Some(1));
        assert_eq!(ordinary_after_story(&fields[..6]), None);
        let mut ambiguous = fields.to_vec();
        ambiguous.push(("[maze info]", &[]));
        assert_eq!(ordinary_after_story(&ambiguous), None);
        let disabled = [num(0), num(1)];
        let special = [word("asrahan library")];
        for (tag, row) in [
            ("[difficulty level]", &disabled[..]),
            ("[difficulty random maze]", &difficulty),
            ("[difficulty maze]", &difficulty),
            ("[required item]", &difficulty),
            ("[enter limit anti evil]", &difficulty),
            ("[tutorial dungeon]", &difficulty),
            ("[dungeon type]", &special),
            ("[quest connection]", &[]),
        ] {
            let mut blocked = fields.to_vec();
            blocked.push((tag, row));
            assert_eq!(ordinary_after_story(&blocked), None, "{tag}");
            let mut blocked = fields.to_vec();
            blocked.insert(0, (tag, row));
            assert_eq!(ordinary_after_story(&blocked), None, "{tag}");
        }
    }

    #[test]
    fn story_return_is_bound_to_its_story_block_and_maze() {
        let spawn = crate::TownSpawn { town: 175, area: 0, x: 1320, y: 252 };
        let coords = [num(175), num(0), num(1320), num(252)];
        let quests = [num(21185)];
        let mut header: [(&str, &[Token]); 5] = [
            ("[story mode]", &[]), ("[move town]", &coords), ("[/move town]", &[]),
            ("[quest list]", &quests), ("[/story mode]", &[]),
        ];
        assert_eq!(story_return(&header, 21185), Some(spawn));
        assert_eq!(story_return(&header, 21166), None);
        assert_eq!(story_return(&header[1..], 21185), None);
        header[3].1 = &[];
        assert_eq!(story_return(&header, 21166), Some(spawn));
    }

    #[test]
    fn ordinary_gate_honors_quest_and_level_with_acceleration_metadata() {
        let rules = Rules::from_town(&[
            tag_token("[permission]"),
            tag_token("[need level]"), num(100),
            tag_token("[need quest or]"), num(20), num(21),
            tag_token("[/need quest or]"),
            tag_token("[level acc enter force level]"), num(105), num(110),
            tag_token("[/permission]"),
        ], 1).unwrap();
        assert_eq!(rules.minimum_level, 100);
        assert!(rules.allows(&[21], &[]));
        assert!(!rules.allows(&[], &[21]));
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT"]
    fn v50_missing_dgn_summary_needs_matching_epic_dungeon() {
        let source = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&source).unwrap();
        let connection = [num(0), num(3244), num(-1)];
        let mut rules = Rules::default();
        assert!(rules.bind_maze(&mut archive, 36, &connection, &[]).is_err());
        rules.bind_maze(&mut archive, 35, &connection, &[]).unwrap();
        assert!(rules.allows(&[], &[3244]));
        assert!(!rules.allows(&[3244], &[]));
    }

    #[test]
    fn story_route_requires_the_current_quest_and_specific_maze() {
        let block = [
            tag_token("[dungeon]"),
            num(4),
            tag_token("[in progress]"),
            num(30),
            num(4),
            word("[is clear quest]"),
            num(20),
            num(4),
            word("[in progress]"),
            num(40),
            num(5),
            num(-1),
            tag_token("[/dungeon]"),
            tag_token("[extra map]"),
            tag_token("[dungeon]"),
            num(4),
            num(-1),
        ];
        let dungeons = BTreeMap::from([(4, String::new()), (5, String::new())]);
        let quests = BTreeMap::from([
            (20, String::new()),
            (30, String::new()),
            (40, String::new()),
        ]);
        let rows = indexed_rows(world_rows(&block).unwrap(), &dungeons, &quests);
        let worlds = Worlds(BTreeMap::from([(
            567,
            World {
                rows,
                ..World::default()
            },
        )]));
        let mut rules = worlds
            .route(
                Rules {
                    gate: 567,
                    town_quests: QuestAdmission {
                        completed: vec![10],
                        ..QuestAdmission::default()
                    },
                    ..Rules::default()
                },
                4,
            )
            .unwrap();
        assert!(!rules.allows(&[], &[30]));
        assert!(rules.allows(&[10], &[30]));
        assert!(rules.allows(&[10, 20], &[]));
        assert!(!rules.allows(&[10, 30], &[]));
        assert!(
            rules
                .restrict_maze(&[num(0), num(31), num(-1)], &[num(31)])
                .is_err()
        );
        rules
            .restrict_maze(&[num(0), num(30), num(-1)], &[])
            .unwrap();
        assert!(rules.allows(&[10], &[30]));
        assert!(!rules.allows(&[10], &[40]));
        assert!(!rules.allows(&[10, 20], &[]));

        let mut ordinary = worlds
            .route(
                Rules {
                    gate: 567,
                    ..Rules::default()
                },
                5,
            )
            .unwrap();
        assert!(ordinary.allows(&[], &[]));
        assert!(
            ordinary
                .restrict_maze(&[num(0), num(30), num(-1)], &[num(31)])
                .is_err()
        );
        ordinary
            .restrict_maze(&[num(0), num(30), num(-1)], &[num(30)])
            .unwrap();
        assert!(!ordinary.allows(&[], &[]));
        assert!(ordinary.allows(&[], &[30]));
    }

    #[test]
    fn shared_extra_map_selects_ordinary_rows_for_reidentified_entrance() {
        let (gate, world, dungeon, town_quest, dungeon_quest) = (9001, 3277, 567012, 28002, 28003);
        let extra = vec![
            tag_token("[extra map]"),
            word("legacy"),
            tag_token("[/extra map]"),
        ];
        let primary = World {
            rows: BTreeMap::from([(dungeon, vec![Admission::Completed(town_quest)])]),
            extra: extra.clone(),
            named_by_extra: false,
        };
        let ordinary = World {
            rows: BTreeMap::from([(dungeon, vec![Admission::Completed(dungeon_quest)])]),
            extra,
            named_by_extra: true,
        };
        let worlds = Worlds(BTreeMap::from([(gate, primary), (world, ordinary)]));
        let mut rules = worlds
            .route(
                Rules {
                    gate,
                    town_quests: QuestAdmission {
                        completed: vec![town_quest],
                        ..QuestAdmission::default()
                    },
                    ..Rules::default()
                },
                dungeon,
            )
            .unwrap();
        assert_eq!(rules.gate, gate);
        assert!(!rules.allows(&[town_quest], &[dungeon_quest]));
        assert!(rules.allows(&[town_quest, dungeon_quest], &[]));
        rules
            .restrict_maze(
                &[num(0), num(dungeon_quest as i32), num(-1)],
                &[num(dungeon_quest as i32)],
            )
            .unwrap();
        assert!(rules.allows(&[town_quest], &[dungeon_quest]));
        assert!(!rules.allows(&[], &[dungeon_quest]));
    }
}
