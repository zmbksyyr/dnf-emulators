//! 伊斯大陆的原生区域、入口任务与最低名望，只用于入口资格读取。
use super::{
    guide_entries::{GuideEntry, GuideKind},
    *,
};

const SYSTEM: &str = "contents/2022/stolenlandispins/etc/legionsystem.etc";
const DUNGEON_TYPE: &str = "stolen land ispins";

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Area {
    Recruiting,
    Waiting,
}

pub struct Entrance {
    pub guide: GuideEntry,
    pub recruiting: TownSpawn,
    pub waiting: TownSpawn,
    pub worldmap: u32,
    pub minimum_level: u8,
    pub minimum_fame: u32,
    pub candidates: BTreeSet<u32>,
}

impl Entrance {
    pub fn area(&self, channel: u32, town: u32, area: u32) -> Option<Area> {
        if channel != self.guide.channel {
            return None;
        }
        if (town, area) == (self.recruiting.town, self.recruiting.area) {
            Some(Area::Recruiting)
        } else if (town, area) == (self.waiting.town, self.waiting.area) {
            Some(Area::Waiting)
        } else {
            None
        }
    }

    /// 已确认的最低资格。完整组队、次数及作战授权由各自业务核对。
    pub fn meets_requirements(&self, level: u8, completed: &[u32], fame: u32) -> bool {
        level >= self.minimum_level
            && fame >= self.minimum_fame
            && completed.contains(&self.guide.quest)
    }
}

fn block<'a>(
    fields: Fields<'a>,
    start: &str,
    end: &str,
    matches: impl Fn(Fields<'_>) -> bool,
) -> Result<Fields<'a>> {
    let mut found = None;
    for section in fields.split(|(tag, _)| *tag == start).skip(1) {
        let close = section.iter().position(|(tag, _)| *tag == end);
        let body = &section[..close.unwrap_or(section.len())];
        if matches(body) {
            ensure!(
                close.is_some_and(|offset| section[offset].1.is_empty())
                    && found.replace(body).is_none(),
                "伊斯大陆 {start} 范围不完整或重复"
            );
        }
    }
    found.with_context(|| format!("伊斯大陆缺少 {start} 资料"))
}

fn point(row: &[Token]) -> Result<TownSpawn> {
    let [town, area, x, y] = row else {
        bail!("伊斯大陆区域定位无效")
    };
    Ok(TownSpawn {
        town: positive(town).context("伊斯大陆城镇无效")?,
        area: positive(area).context("伊斯大陆区域无效")?,
        x: u16::try_from(positive(x).context("伊斯大陆横坐标无效")?)?,
        y: u16::try_from(positive(y).context("伊斯大陆纵坐标无效")?)?,
    })
}

fn area_requirements(
    archive: &mut Archive,
    town: &[Token],
    area: u32,
) -> Result<(u8, Option<u32>)> {
    let tokens = crate::towns::area(town, area)?;
    let map = tokens
        .get(1)
        .and_then(word)
        .context("伊斯大陆城镇地区缺少地图")?;
    ensure!(
        archive.contains(&crate::towns::map_path(map))?,
        "伊斯大陆地区地图不存在"
    );
    let fields = sections(tokens).collect::<Vec<_>>();
    let start = fields
        .iter()
        .position(|(tag, _)| *tag == "[permission]")
        .context("伊斯大陆地区缺少许可")?;
    let end = fields
        .iter()
        .position(|(tag, _)| *tag == "[/permission]")
        .context("伊斯大陆地区许可未闭合")?;
    ensure!(
        end == start + 2 && values(&fields, "[permission]")?.is_empty(),
        "伊斯大陆地区许可未支持"
    );
    values(&fields, "[/permission]")?;
    let level = u8::try_from(number(&fields[start + 1..end], "[need level]")?)?;
    ensure!(level > 0, "伊斯大陆地区等级无效");
    let mut gates = tokens.iter().enumerate().filter(|(_, token)| {
        matches!(token.kind, 3 | 6) && token.text.as_deref() == Some("[dungeon gate]")
    });
    let gate = gates
        .next()
        .map(|(index, _)| {
            tokens
                .get(index + 1)
                .and_then(positive)
                .context("伊斯大陆城镇门无效")
        })
        .transpose()?;
    ensure!(gates.next().is_none(), "伊斯大陆城镇门重复");
    Ok((level, gate))
}

fn channel_fame(tokens: &[Token], channel: u32, candidates: &BTreeSet<u32>) -> Result<u32> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let fields = block(&fields, "[specific info]", "[/specific info]", |fields| {
        fields.iter().any(|(tag, row)| {
            *tag == "[channel kind]" && row.iter().any(|v| positive(v) == Some(channel))
        })
    })?;
    let minimum = number(fields, "[channel enter min fame]")?;
    ensure!(
        number(fields, "[channel kind]")? == channel
            && candidates.contains(&number(fields, "[dungeon index]")?)
            && !fields
                .iter()
                .any(|(tag, _)| matches!(*tag, "[mode]" | "[worldmap index]" | "[wolrdmap index]"))
            && minimum > 0
            && matches!(values(fields, "[difficult]")?, [tier, fame] if word(tier) == Some("all") && positive(fame) == Some(minimum))
            && values(fields, "[/difficult]")?.is_empty(),
        "伊斯大陆频道名望范围或档位无效"
    );
    Ok(minimum)
}

fn check_quests(archive: &mut Archive, quest: u32, clear_quest: u32, level: u8) -> Result<()> {
    let quests = archive.shared_list("list/quest.lst")?;
    for (id, grade, kind) in [
        (quest, "[epic]", "[reach the range]"),
        (clear_quest, "[side]", "[legion content clear]"),
    ] {
        let path = quests
            .get(&i32::try_from(id)?)
            .context("伊斯大陆任务未登记")?;
        let tokens = archive.read_tokens(&resource_path("quest", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        ensure!(
            matches!(values(&fields, "[grade]")?, [v] if word(v) == Some(grade))
                && matches!(values(&fields, "[type]")?, [v] if word(v) == Some(kind))
                && matches!(values(&fields, "[level]")?, [min, max] if positive(min) == Some(u32::from(level)) && positive(max).is_some()),
            "伊斯大陆入口任务与通关任务不符"
        );
        if id == clear_quest {
            ensure!(
                number(&fields, "[pre required quest]")? == quest,
                "伊斯大陆通关任务前置不符"
            );
        }
    }
    Ok(())
}

impl DungeonLoader<'_> {
    pub fn ispins_entrance(&mut self) -> Result<Option<Entrance>> {
        if !self.archive.contains(SYSTEM)? {
            return Ok(None);
        }
        let guide = self.guide_entry(GuideKind::Ispins)?;
        let system = self.archive.read_tokens(SYSTEM)?;
        let fields = sections(&system).collect::<Vec<_>>();
        let fields = block(
            &fields,
            "[legion data set]",
            "[/legion data set]",
            |fields| {
                fields.iter().any(|(tag, row)| {
                    *tag == "[contents]" && row.iter().any(|v| word(v) == Some("Ispins"))
                })
            },
        )?;
        ensure!(
            matches!(values(fields, "[contents]")?, [v] if word(v) == Some("Ispins")),
            "伊斯大陆军团类型无效"
        );
        let recruiting = point(values(fields, "[recruiting area info]")?)?;
        let waiting = point(values(fields, "[waiting area info]")?)?;
        ensure!(
            guide.matches_navigation(guide.channel, recruiting.town, recruiting.area)
                && recruiting.town == waiting.town
                && recruiting.area != waiting.area,
            "伊斯大陆招募和候战区域不符"
        );
        let level = u8::try_from(number(fields, "[limit level]")?)?;
        ensure!(level > 0, "伊斯大陆军团最低等级无效");
        let [quest, clear_quest] = values(fields, "[quest index]")? else {
            bail!("伊斯大陆任务声明无效")
        };
        let clear_quest = positive(clear_quest).context("伊斯大陆通关任务无效")?;
        ensure!(
            positive(quest) == Some(guide.quest)
                && clear_quest != guide.quest
                && values(fields, "[/quest index]")?.is_empty(),
            "伊斯大陆入口任务不符"
        );
        check_quests(self.archive, guide.quest, clear_quest, level)?;

        let channel = self.archive.read_tokens("etc/clientchannelinfo.etc")?;
        let channel = sections(&channel).collect::<Vec<_>>();
        let channel = block(
            &channel,
            "[client channel info]",
            "[/client channel info]",
            |fields| {
                fields.iter().any(|(tag, row)| {
                    *tag == "[channel type]"
                        && row.iter().any(|v| positive(v) == Some(guide.channel))
                })
            },
        )?;
        ensure!(
            number(channel, "[channel type]")? == guide.channel
                && number(channel, "[isLegion]")? == 1
                && number(channel, "[seriaRoomTown]")? == recruiting.town
                && number(channel, "[seriaRoomArea]")? == 0,
            "伊斯大陆频道和招募城镇不符"
        );
        let channel_quests = self
            .archive
            .read_tokens("etc/enterablespecialchannel.etc")?;
        let channel_quests = sections(&channel_quests).collect::<Vec<_>>();
        ensure!(
            number(&channel_quests, "[stolen land Ispins]")? == guide.quest,
            "伊斯大陆频道任务不符"
        );

        let towns = self.archive.shared_list("list/town.lst")?;
        let path = towns
            .get(&i32::try_from(recruiting.town)?)
            .context("伊斯大陆城镇未登记")?;
        let town = self.archive.read_tokens(&resource_path("town", path))?;
        let (recruit_level, recruit_gate) =
            area_requirements(self.archive, &town, recruiting.area)?;
        let (waiting_level, waiting_gate) = area_requirements(self.archive, &town, waiting.area)?;
        ensure!(recruit_gate.is_none(), "伊斯大陆招募地区含副本门");
        let worldmap = waiting_gate.context("伊斯大陆候战地区缺少副本门")?;
        let worlds = self.archive.shared_list("list/worldmap.lst")?;
        let path = worlds
            .get(&i32::try_from(worldmap)?)
            .context("伊斯大陆世界地图未登记")?;
        let world = self.archive.read_tokens(&resource_path("worldmap", path))?;
        let world = sections(&world).collect::<Vec<_>>();
        let row = values(&world, "[dungeon]")?;
        let candidates = row
            .iter()
            .map(positive)
            .collect::<Option<BTreeSet<_>>>()
            .context("伊斯大陆世界地图候选图号无效")?;
        ensure!(
            row.len() == 4
                && candidates.len() == row.len()
                && !candidates.contains(&guide.guide_dungeon)
                && values(&world, "[/dungeon]")?.is_empty(),
            "伊斯大陆世界地图战斗目录无效"
        );
        let dungeons = self.archive.shared_list("list/dungeon.lst")?;
        let mut minimum_level = level.max(recruit_level).max(waiting_level);
        for id in &candidates {
            let path = dungeons
                .get(&i32::try_from(*id)?)
                .context("伊斯大陆候选图未登记")?;
            let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
            let fields = sections(&tokens).collect::<Vec<_>>();
            ensure!(
                matches!(values(&fields, "[dungeon type]")?, [v] if word(v) == Some(DUNGEON_TYPE)),
                "伊斯大陆候选图类型不符"
            );
            let level = u8::try_from(number(&fields, "[minimum required level]")?)?;
            ensure!(level > 0, "伊斯大陆候选图等级无效");
            minimum_level = minimum_level.max(level);
        }

        let minimum_fame = channel_fame(
            &self
                .archive
                .read_tokens("etc/dungeonetc/antievilinfo.etc")?,
            guide.channel,
            &candidates,
        )?;
        let (rows, tail) = values(fields, "[enter data]")?.as_chunks::<6>();
        let mut modes = BTreeSet::new();
        ensure!(
            tail.is_empty()
                && rows.len() == 6
                && values(fields, "[/enter data]")?.is_empty()
                && rows
                    .iter()
                    .all(|[tier, group, first, second, fame, other]| {
                        matches!(word(tier), Some("normal" | "expert" | "master"))
                            && matches!(word(group), Some("solo" | "party"))
                            && [first, second].iter().all(|v| v.kind == 0 && v.value == 0)
                            && positive(fame) == Some(minimum_fame)
                            && positive(other).is_some()
                            && modes.insert((word(tier), word(group)))
                    }),
            "伊斯大陆军团最低名望与频道不符"
        );
        let (channel_level, channel_quest) = entry_requirements(self.archive, guide.channel)?;
        ensure!(guide.quest == channel_quest, "手册任务与专用频道不符");
        let minimum_level = minimum_level.max(channel_level);
        Ok(Some(Entrance {
            guide,
            recruiting,
            waiting,
            worldmap,
            minimum_level,
            minimum_fame,
            candidates,
        }))
    }
}

#[cfg(test)]
mod tests;
