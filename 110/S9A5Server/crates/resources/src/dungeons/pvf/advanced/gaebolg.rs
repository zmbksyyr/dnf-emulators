//! 盖波加的专用频道与入口资格，核对招募、候战和原生图目录。
use super::{
    guide_entries::{GuideEntry, GuideKind},
    *,
};

const CONTENT: &str = "contents/2023/codenamegaebolg/etc/codenamegaebolg.cos";
const DUNGEON_TYPE: &str = "code name gaebolg";

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Area {
    Recruiting,
    Waiting,
}

pub struct Entrance {
    pub guide: GuideEntry,
    pub channel: u32,
    pub quest: u32,
    pub recruiting: TownSpawn,
    pub waiting: TownSpawn,
    pub worldmap: u32,
    pub minimum_level: u8,
    pub minimum_fame: u32,
    pub count_dungeon: u32,
    pub reward_dungeon: u32,
    pub stage_dungeons: BTreeSet<u32>,
    pub world_dungeons: BTreeSet<u32>,
}

impl Entrance {
    pub fn area(&self, channel: u32, town: u32, area: u32) -> Option<Area> {
        if channel != self.channel {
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

    /// 仅核对已证入口最低资格，不授权编队、开战或收益。
    pub fn meets_requirements(&self, level: u8, completed: &[u32], fame: u32) -> bool {
        level >= self.minimum_level && fame >= self.minimum_fame && completed.contains(&self.quest)
    }
}

fn stage_dungeons(fields: &[(String, String)], count: u32, reward: u32) -> Result<BTreeSet<u32>> {
    let mut stages = fields
        .iter()
        .enumerate()
        .filter(|(_, (tag, _))| tag == "[stage dungeon]");
    let (at, (_, row)) = stages.next().context("盖波加缺少阶段图目录")?;
    ensure!(
        stages.next().is_none()
            && fields
                .get(at + 1)
                .is_some_and(|(tag, row)| tag == "[/stage dungeon]" && row.trim().is_empty()),
        "盖波加阶段图目录重复或不完整"
    );
    let words = row.split_whitespace().collect::<Vec<_>>();
    let (rows, tail) = words.as_chunks::<6>();
    ensure!(
        tail.is_empty() && rows.len() == 4,
        "盖波加阶段图目录形状无效"
    );
    let mut ordered = Vec::with_capacity(rows.len());
    for row in rows {
        let id: u32 = row[0].parse()?;
        ensure!(
            id > 0 && row[1..4].iter().all(|v| v.parse::<u32>().is_ok()) && !ordered.contains(&id),
            "盖波加阶段图目录编号无效"
        );
        ordered.push(id);
    }
    ensure!(
        ordered.first() == Some(&count) && ordered.last() == Some(&reward) && count != reward,
        "盖波加次数图和奖励图与目录不符"
    );
    Ok(ordered.into_iter().collect())
}

fn area_requirements(
    archive: &mut Archive,
    town: &[Token],
    area: u32,
    marker: &str,
) -> Result<(u8, u32)> {
    let tokens = crate::towns::area(town, area)?;
    let map = tokens.get(1).and_then(word).context("盖波加地区缺少地图")?;
    ensure!(
        archive.contains(&crate::towns::map_path(map))?,
        "盖波加地区地图不存在"
    );
    let fields = sections(tokens).collect::<Vec<_>>();
    let start = fields
        .iter()
        .position(|(tag, _)| *tag == "[permission]")
        .context("盖波加地区缺少许可")?;
    let end = fields
        .iter()
        .position(|(tag, _)| *tag == "[/permission]")
        .context("盖波加地区许可未闭合")?;
    ensure!(
        end == start + 2 && values(&fields, "[permission]")?.is_empty(),
        "盖波加地区许可未支持"
    );
    values(&fields, "[/permission]")?;
    let level = u8::try_from(number(&fields[start + 1..end], "[need level]")?)?;
    ensure!(level > 0, "盖波加地区等级无效");
    let mut gates = tokens.iter().enumerate().filter(|(_, token)| {
        matches!(token.kind, 3 | 6)
            && matches!(token.text.as_deref(), Some("[normal]" | "[dungeon gate]"))
    });
    let (offset, label) = gates.next().context("盖波加地区缺少地图标记")?;
    ensure!(
        label.text.as_deref() == Some(marker) && gates.next().is_none(),
        "盖波加地区地图标记不符或重复"
    );
    let gate = tokens
        .get(offset + 1)
        .and_then(positive)
        .context("盖波加地区地图标记无效")?;
    Ok((level, gate))
}

fn channel_fame(tokens: &[Token], channel: u32, dungeon: u32) -> Result<u32> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let mut found = None;
    for section in fields.split(|(tag, _)| *tag == "[specific info]").skip(1) {
        let end = section
            .iter()
            .position(|(tag, _)| *tag == "[/specific info]");
        let body = &section[..end.unwrap_or(section.len())];
        if !body.iter().any(|(tag, row)| {
            *tag == "[channel kind]" && row.iter().any(|v| positive(v) == Some(channel))
        }) {
            continue;
        }
        let minimum = number(body, "[channel enter min fame]")?;
        ensure!(
            end.is_some_and(|offset| section[offset].1.is_empty())
                && number(body, "[channel kind]")? == channel
                && number(body, "[dungeon index]")? == dungeon
                && !body.iter().any(|(tag, _)| matches!(
                    *tag,
                    "[mode]" | "[worldmap index]" | "[wolrdmap index]"
                ))
                && minimum > 0
                && matches!(values(body, "[difficult]")?, [tier, fame] if word(tier) == Some("all") && positive(fame) == Some(minimum))
                && values(body, "[/difficult]")?.is_empty()
                && found.replace(minimum).is_none(),
            "盖波加频道名望范围无效或重复"
        );
    }
    found.context("缺少盖波加频道最低名望")
}

fn check_quest(archive: &mut Archive, quest: u32, level: u8) -> Result<u32> {
    let quests = archive.shared_list("list/quest.lst")?;
    let path = quests
        .get(&i32::try_from(quest)?)
        .context("盖波加入口任务未登记")?;
    let tokens = archive.read_tokens(&resource_path("quest", path))?;
    let fields = sections(&tokens).collect::<Vec<_>>();
    let previous = number(&fields, "[pre required quest]")?;
    ensure!(
        matches!(values(&fields, "[grade]")?, [v] if word(v) == Some("[side]"))
            && matches!(values(&fields, "[type]")?, [v] if word(v) == Some("[reach the range]"))
            && matches!(values(&fields, "[level]")?, [min, max] if positive(min) == Some(u32::from(level)) && positive(max).is_some())
            && previous > 0
            && previous != quest
            && quests.contains_key(&i32::try_from(previous)?),
        "盖波加入口任务条件无效"
    );
    Ok(previous)
}

impl DungeonLoader<'_> {
    pub fn gaebolg_entrance(&mut self) -> Result<Option<Entrance>> {
        if !self.archive.contains(CONTENT)? || !self.archive.contains(CHANNELS)? {
            return Ok(None);
        }
        let guide = self.guide_entry(GuideKind::GaeBolg)?;
        let channel = guide.channel;
        let (level, quest) = entry_requirements(self.archive, channel)?;
        ensure!(quest == guide.quest, "盖波加手册关联任务与频道入口不符");
        let previous = check_quest(self.archive, quest, level)?;
        check_quest(self.archive, previous, level)?;

        let content = text_fields(&self.archive.read_text(CONTENT)?)?;
        let recruiting = location(&content, "[recruiting area]")?;
        let waiting = location(&content, "[party waiting area]")?;
        ensure!(
            recruiting.area > 0
                && waiting.area > 0
                && recruiting.area != waiting.area
                && recruiting.town == waiting.town
                && guide.matches_navigation(channel, recruiting.town, recruiting.area),
            "盖波加招募与候战区域不符"
        );
        let count_dungeon = scalar(&content, "[incount dungeon index]")?;
        let reward_dungeon = scalar(&content, "[reward dungeon index]")?;
        ensure!(
            count_dungeon == guide.guide_dungeon,
            "盖波加手册关联图与次数图不符"
        );
        let stage_dungeons = stage_dungeons(&content, count_dungeon, reward_dungeon)?;

        let channels = self.archive.read_tokens("etc/clientchannelinfo.etc")?;
        let fields = sections(&channels).collect::<Vec<_>>();
        let mut found = false;
        for section in fields
            .split(|(tag, _)| *tag == "[client channel info]")
            .skip(1)
        {
            let end = section
                .iter()
                .position(|(tag, _)| *tag == "[/client channel info]");
            let body = &section[..end.unwrap_or(section.len())];
            if body.iter().any(|(tag, row)| {
                *tag == "[channel type]" && row.iter().any(|v| positive(v) == Some(channel))
            }) {
                ensure!(
                    !found
                        && end.is_some_and(|offset| section[offset].1.is_empty())
                        && number(body, "[channel type]")? == channel
                        && number(body, "[isLegion]")? == 0
                        && number(body, "[seriaRoomTown]")? == recruiting.town
                        && number(body, "[seriaRoomArea]")? == 0,
                    "盖波加频道和实际城镇不符"
                );
                found = true;
            }
        }
        ensure!(found, "盖波加频道未登记");

        let towns = self.archive.shared_list("list/town.lst")?;
        let path = towns
            .get(&i32::try_from(recruiting.town)?)
            .context("盖波加城镇未登记")?;
        let town = self.archive.read_tokens(&resource_path("town", path))?;
        let (recruit_level, recruit_gate) =
            area_requirements(self.archive, &town, recruiting.area, "[normal]")?;
        let (waiting_level, worldmap) =
            area_requirements(self.archive, &town, waiting.area, "[dungeon gate]")?;
        ensure!(recruit_gate == worldmap, "盖波加招募和候战地图目录不符");
        let worlds = self.archive.shared_list("list/worldmap.lst")?;
        let path = worlds
            .get(&i32::try_from(worldmap)?)
            .context("盖波加世界图未登记")?;
        let world = self.archive.read_tokens(&resource_path("worldmap", path))?;
        let world = sections(&world).collect::<Vec<_>>();
        let (rows, tail) = values(&world, "[dungeon]")?.as_chunks::<2>();
        let mut world_dungeons = BTreeSet::new();
        ensure!(
            tail.is_empty()
                && values(&world, "[/dungeon]")?.is_empty()
                && rows.len() == 5
                && rows.iter().all(|[id, flag]| flag.kind == 0
                    && flag.value == -1
                    && positive(id).is_some_and(|id| world_dungeons.insert(id)))
                && stage_dungeons.is_subset(&world_dungeons),
            "盖波加世界图和专用阶段目录不符"
        );
        let dungeons = self.archive.shared_list("list/dungeon.lst")?;
        let mut minimum_level = level.max(recruit_level).max(waiting_level);
        for id in &world_dungeons {
            let path = dungeons
                .get(&i32::try_from(*id)?)
                .context("盖波加候选图未登记")?;
            let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
            let fields = sections(&tokens).collect::<Vec<_>>();
            ensure!(
                matches!(values(&fields, "[dungeon type]")?, [v] if word(v) == Some(DUNGEON_TYPE))
                    && values(&fields, "[enter limit anti evil]")?.is_empty(),
                "盖波加候选图类型或图级名望限制不符"
            );
            let level = u8::try_from(number(&fields, "[minimum required level]")?)?;
            ensure!(level > 0, "盖波加候选图等级无效");
            minimum_level = minimum_level.max(level);
        }
        let minimum_fame = channel_fame(
            &self
                .archive
                .read_tokens("etc/dungeonetc/antievilinfo.etc")?,
            channel,
            count_dungeon,
        )?;
        Ok(Some(Entrance {
            guide,
            channel,
            quest,
            recruiting,
            waiting,
            worldmap,
            minimum_level,
            minimum_fame,
            count_dungeon,
            reward_dungeon,
            stage_dungeons,
            world_dungeons,
        }))
    }
}

#[cfg(test)]
mod tests;
