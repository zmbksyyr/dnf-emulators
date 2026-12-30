//! 苏醒之森实际招募、候战区域及已确认的入场条件。
use super::*;

const LEGIONS: &str = "contents/2022/stolenlandispins/etc/legionsystem.etc";
const CHANNEL: u32 = 96;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Mode {
    Normal,
    Hard,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Area {
    Recruiting,
    Waiting(Mode),
}

impl Mode {
    fn contents(self) -> &'static str {
        match self {
            Self::Normal => "ForestOfAwakeningNormal",
            Self::Hard => "ForestOfAwakeningHard",
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Entrance {
    pub mode: Mode,
    pub channel: u32,
    pub recruiting: TownSpawn,
    pub waiting: TownSpawn,
    pub quest: u32,
    pub minimum_level: u8,
    pub minimum_fame: u32,
}

impl Entrance {
    pub fn matches_recruiting(&self, channel: u32, town: u32, area: u32) -> bool {
        channel == self.channel && (town, area) == (self.recruiting.town, self.recruiting.area)
    }

    pub fn matches_waiting(&self, channel: u32, town: u32, area: u32) -> bool {
        channel == self.channel && (town, area) == (self.waiting.town, self.waiting.area)
    }

    /// 只预检已证实的角色等级、入场任务及原生名望门槛。
    pub fn meets_known_requirements(&self, level: u8, completed: &[u32], fame: u32) -> bool {
        level >= self.minimum_level && completed.contains(&self.quest) && fame >= self.minimum_fame
    }
}

fn block<'a>(
    fields: Fields<'a>,
    opening: &str,
    closing: &str,
    matches: impl Fn(Fields<'a>) -> bool,
) -> Result<Fields<'a>> {
    let mut found = None;
    for (start, (_, head)) in fields
        .iter()
        .enumerate()
        .filter(|(_, (tag, _))| *tag == opening)
    {
        let tail = &fields[start + 1..];
        let next = tail
            .iter()
            .position(|(tag, _)| *tag == opening)
            .unwrap_or(tail.len());
        let section = &tail[..next];
        let end = section.iter().position(|(tag, _)| *tag == closing);
        let body = &section[..end.unwrap_or(section.len())];
        if matches(body) {
            ensure!(
                head.is_empty()
                    && end.is_some_and(|i| section[i].1.is_empty())
                    && section.iter().filter(|(tag, _)| *tag == closing).count() == 1
                    && found.replace(body).is_none(),
                "苏醒之森原生入口分段无效或重复"
            );
        }
    }
    found.context("缺少苏醒之森原生入口分段")
}

fn spawn(fields: Fields<'_>, key: &str) -> Result<TownSpawn> {
    let row = values(fields, key)?;
    let [town, area, x, y] = row else {
        bail!("苏醒之森 {key} 地点不完整");
    };
    ensure!(
        row.iter().all(|v| v.kind == 0) && town.value > 0,
        "苏醒之森地点无效"
    );
    Ok(TownSpawn {
        town: town.value.try_into()?,
        area: area.value.try_into()?,
        x: x.value.try_into()?,
        y: y.value.try_into()?,
    })
}

fn closed_values<'a>(fields: Fields<'a>, key: &str, end: &str) -> Result<&'a [Token]> {
    let row = values(fields, key)?;
    ensure!(
        values(fields, end)?.is_empty()
            && fields
                .windows(2)
                .any(|pair| pair[0].0 == key && pair[1].0 == end),
        "苏醒之森 {key} 边界无效"
    );
    Ok(row)
}

fn entry_fame(fields: Fields<'_>) -> Result<u32> {
    let (rows, rest) = closed_values(fields, "[enter data]", "[/enter data]")?.as_chunks::<6>();
    ensure!(rest.is_empty() && rows.len() == 6, "苏醒之森准入行不完整");
    let mut seen = BTreeSet::new();
    let mut minimum = None;
    for [difficulty, members, first, second, fame, other] in rows {
        let difficulty = word(difficulty).context("苏醒之森作战档位无效")?;
        let members = word(members).context("苏醒之森成员类型无效")?;
        let fame = positive(fame).context("苏醒之森准入名望无效")?;
        ensure!(
            matches!(difficulty, "normal" | "expert" | "master")
                && matches!(members, "solo" | "party")
                && seen.insert((difficulty, members))
                && [first, second]
                    .iter()
                    .all(|value| value.kind == 0 && value.value == 0)
                && positive(other).is_some()
                && minimum.is_none_or(|previous| previous == fame),
            "苏醒之森准入行含未支持的条件、重复或冲突"
        );
        // 原生行末另有正整数，未证其含义，不作为名望门槛。
        minimum = Some(fame);
    }
    minimum.context("缺少苏醒之森准入名望")
}

fn entrance(fields: Fields<'_>, mode: Mode) -> Result<(Entrance, u32)> {
    let fields = block(
        fields,
        "[legion data set]",
        "[/legion data set]",
        |fields| {
            fields.iter().any(|(tag, row)| {
                *tag == "[contents]" && row.iter().any(|token| word(token) == Some(mode.contents()))
            })
        },
    )?;
    ensure!(
        matches!(values(fields, "[contents]")?, [name] if word(name) == Some(mode.contents())),
        "苏醒之森内容身份不符"
    );
    let [quest, clear_quest] = closed_values(fields, "[quest index]", "[/quest index]")? else {
        bail!("苏醒之森任务索引格式无效");
    };
    let quest = positive(quest).context("苏醒之森入场任务无效")?;
    let clear_quest = positive(clear_quest).context("苏醒之森通关任务无效")?;
    ensure!(
        quest != clear_quest && u16::try_from(quest).is_ok(),
        "苏醒之森入口任务索引无效"
    );
    let level = u8::try_from(number(fields, "[limit level]")?)?;
    ensure!(level > 0, "苏醒之森最低等级无效");
    Ok((
        Entrance {
            mode,
            channel: CHANNEL,
            recruiting: spawn(fields, "[recruiting area info]")?,
            waiting: spawn(fields, "[waiting area info]")?,
            quest,
            minimum_level: level,
            minimum_fame: entry_fame(fields)?,
        },
        clear_quest,
    ))
}

fn channel_fame(tokens: &[Token]) -> Result<u32> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let fields = block(&fields, "[specific info]", "[/specific info]", |fields| {
        fields.iter().any(|(tag, row)| {
            *tag == "[channel kind]" && row.iter().any(|value| positive(value) == Some(CHANNEL))
        })
    })?;
    ensure!(
        number(fields, "[channel kind]")? == CHANNEL
            && !fields
                .iter()
                .any(|(tag, _)| matches!(*tag, "[dungeon index]" | "[wolrdmap index]" | "[mode]")),
        "苏醒之森频道名望范围无效"
    );
    let [all, fame] = closed_values(fields, "[difficult]", "[/difficult]")? else {
        bail!("苏醒之森频道名望声明无效");
    };
    ensure!(word(all) == Some("all"), "苏醒之森频道名望存在未支持的档位");
    positive(fame).context("苏醒之森频道名望无效")
}

fn check_town_area(archive: &mut Archive, town: &[Token], area: u32, level: u8) -> Result<()> {
    let area = crate::towns::area(town, area)?;
    let map = area
        .get(1)
        .and_then(word)
        .context("苏醒之森入口区域地图缺失")?;
    ensure!(
        archive.contains(&crate::towns::map_path(map))?,
        "苏醒之森入口地图未登记"
    );
    let fields = sections(area).collect::<Vec<_>>();
    let (start, _) = fields
        .iter()
        .enumerate()
        .find(|(_, (tag, _))| *tag == "[permission]")
        .context("苏醒之森入口区域缺少许可")?;
    let end = fields[start + 1..]
        .iter()
        .position(|(tag, _)| *tag == "[/permission]")
        .context("苏醒之森入口区域许可未闭合")?
        + start
        + 1;
    let area_level = number(&fields[start + 1..end], "[need level]")?;
    ensure!(
        end == start + 2
            && fields
                .iter()
                .filter(|(tag, _)| *tag == "[permission]")
                .count()
                == 1
            && (1..=u32::from(level)).contains(&area_level),
        "苏醒之森入口区域含未支持的许可条件"
    );
    Ok(())
}

fn check_quest(
    archive: &mut Archive,
    id: u32,
    grade: &str,
    kind: &str,
    level: u8,
    previous: Option<u32>,
) -> Result<()> {
    let quests = archive.shared_list("list/quest.lst")?;
    let path = quests
        .get(&i32::try_from(id)?)
        .context("苏醒之森任务未登记")?;
    let tokens = archive.read_tokens(&resource_path("quest", path))?;
    let fields = sections(&tokens).collect::<Vec<_>>();
    ensure!(
        matches!(values(&fields, "[grade]")?, [token] if word(token) == Some(grade))
            && matches!(values(&fields, "[type]")?, [token] if word(token) == Some(kind))
            && matches!(values(&fields, "[level]")?, [minimum, other]
                if positive(minimum) == Some(u32::from(level)) && positive(other).is_some()),
        "苏醒之森入口任务与通关任务不符"
    );
    if let Some(quest) = previous {
        ensure!(
            number(&fields, "[pre required quest]")? == quest,
            "苏醒之森通关任务前置不符"
        );
    }
    Ok(())
}

impl DungeonLoader<'_> {
    /// 两种候战入口的只读资格。队伍、周次数和完整开战资格仍由后续业务处理。
    pub fn forest_entrances(&mut self) -> Result<[Entrance; 2]> {
        let tokens = self.archive.read_tokens(LEGIONS)?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let (normal, normal_clear) = entrance(&fields, Mode::Normal)?;
        let (hard, hard_clear) = entrance(&fields, Mode::Hard)?;
        ensure!(
            normal.recruiting == hard.recruiting
                && normal.waiting.town == normal.recruiting.town
                && hard.waiting.town == normal.recruiting.town
                && [
                    normal.recruiting.area,
                    normal.waiting.area,
                    hard.waiting.area
                ]
                .iter()
                .all(|&area| area > 0)
                && normal.waiting.area != hard.waiting.area
                && normal.waiting.area != normal.recruiting.area
                && hard.waiting.area != normal.recruiting.area
                && normal.quest == hard.quest
                && normal_clear == hard_clear
                && normal.minimum_level == hard.minimum_level,
            "苏醒之森普通与极难入口资料不一致"
        );
        let channels = self.archive.read_tokens("etc/clientchannelinfo.etc")?;
        let fields = sections(&channels).collect::<Vec<_>>();
        let fields = block(
            &fields,
            "[client channel info]",
            "[/client channel info]",
            |fields| {
                fields.iter().any(|(tag, row)| {
                    *tag == "[channel type]"
                        && row.iter().any(|value| positive(value) == Some(CHANNEL))
                })
            },
        )?;
        ensure!(
            number(fields, "[channel type]")? == CHANNEL
                && number(fields, "[isLegion]")? == 1
                && number(fields, "[seriaRoomTown]")? == normal.recruiting.town
                && number(fields, "[seriaRoomArea]")? == 0,
            "苏醒之森实际频道与招募城镇不一致"
        );
        let fame = self
            .archive
            .read_tokens("etc/dungeonetc/antievilinfo.etc")?;
        let fame = channel_fame(&fame)?;
        ensure!(
            normal.minimum_fame == fame && hard.minimum_fame == fame,
            "苏醒之森频道与军团名望不一致"
        );
        check_quest(
            self.archive,
            normal.quest,
            "[epic]",
            "[meet npc]",
            normal.minimum_level,
            None,
        )?;
        check_quest(
            self.archive,
            normal_clear,
            "[side]",
            "[legion content clear]",
            normal.minimum_level,
            Some(normal.quest),
        )?;
        let towns = self.archive.shared_list("list/town.lst")?;
        let path = towns
            .get(&i32::try_from(normal.recruiting.town)?)
            .context("苏醒之森招募城镇未登记")?;
        let town = self.archive.read_tokens(&resource_path("town", path))?;
        for area in [
            0,
            normal.recruiting.area,
            normal.waiting.area,
            hard.waiting.area,
        ] {
            check_town_area(self.archive, &town, area, normal.minimum_level)?;
        }
        let (level, quest) = entry_requirements(self.archive, normal.channel)?;
        ensure!(normal.quest == quest, "苏醒之森军团任务与专用频道不符");
        let mut entries = [normal, hard];
        for entry in &mut entries {
            entry.minimum_level = entry.minimum_level.max(level);
        }
        Ok(entries)
    }
}

#[cfg(test)]
mod tests;
