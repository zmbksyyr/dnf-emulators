//! 巴卡尔攻坚频道、城镇门户与已证角色资格的只读核对。
use super::{
    guide_entries::{GuideEntry, GuideKind, GuideWindow},
    *,
};

const CHANNEL: u32 = 82;
const TOWN: u32 = 152;
const GUIDE_DUNGEON: u32 = 100003165;
const GUIDE_QUEST: u32 = 21019;
const REGION_MAPS: [(u32, &str, Area); 5] = [
    (0, "seriagate/gate.map", Area::Arrival),
    (1, "waitroom.map", Area::Waiting),
    (2, "camp1.map", Area::Portal(198)),
    (3, "camp2.map", Area::Portal(118)),
    (4, "camp3.map", Area::Portal(119)),
];

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Area {
    Arrival,
    Waiting,
    Portal(u32),
}

pub struct Entrance {
    pub guide: GuideEntry,
    pub minimum_level: u8,
    pub channel_fame: u32,
    pub candidates: BTreeSet<u32>,
    areas: BTreeMap<u32, Area>,
}

impl Entrance {
    pub fn area(&self, channel: u32, town: u32, area: u32) -> Option<Area> {
        if channel != self.guide.channel || town != self.guide.navigation.town {
            return None;
        }
        self.areas.get(&area).copied()
    }

    /// 仅说明门户与副本目录的原生对应关系。
    pub fn contains_portal_candidate(
        &self,
        channel: u32,
        town: u32,
        area: u32,
        gate: u32,
        dungeon: u32,
    ) -> bool {
        self.area(channel, town, area) == Some(Area::Portal(gate))
            && self.candidates.contains(&dungeon)
    }

    /// 卡片前置、城镇最低等级与独立频道名望三个已确认条件。
    pub fn meets_known_requirements(&self, level: u8, completed: &[u32], fame: u32) -> bool {
        self.guide.guide_unlocked(level, completed)
            && level >= self.minimum_level
            && fame >= self.channel_fame
    }
}

fn is_tag(token: &Token, name: &str) -> bool {
    token.kind == 3 && token.text.as_deref() == Some(name)
}

fn area_rules(tokens: &[Token]) -> Result<(u8, Option<u32>)> {
    let mut starts = tokens
        .iter()
        .enumerate()
        .filter(|(_, token)| is_tag(token, "[permission]"));
    let (start, _) = starts.next().context("巴卡尔地区缺少许可")?;
    let mut ends = tokens
        .iter()
        .enumerate()
        .filter(|(_, token)| is_tag(token, "[/permission]"));
    let (end, _) = ends.next().context("巴卡尔地区许可未闭合")?;
    ensure!(
        starts.next().is_none() && ends.next().is_none() && end > start,
        "巴卡尔地区许可重复或冲突"
    );
    let [key, value] = &tokens[start + 1..end] else {
        bail!("巴卡尔地区存在未知许可字段")
    };
    ensure!(is_tag(key, "[need level]"), "巴卡尔地区最低等级未声明");
    let level = u8::try_from(positive(value).context("巴卡尔地区等级无效")?)?;
    let mut gates = tokens.iter().enumerate().filter(|(_, token)| {
        matches!(token.kind, 3 | 6) && token.text.as_deref() == Some("[dungeon gate]")
    });
    let gate = gates
        .next()
        .map(|(index, _)| {
            tokens
                .get(index + 1)
                .and_then(positive)
                .context("巴卡尔门户编号无效")
        })
        .transpose()?;
    ensure!(gates.next().is_none(), "巴卡尔地区存在多个门户");
    Ok((level, gate))
}

fn world_candidates(tokens: &[Token]) -> Result<BTreeSet<u32>> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let (rows, tail) = values(&fields, "[dungeon]")?.as_chunks::<2>();
    ensure!(
        !rows.is_empty() && tail.is_empty() && values(&fields, "[/dungeon]")?.is_empty(),
        "巴卡尔门户目录不完整"
    );
    let mut ids = BTreeSet::new();
    for [id, marker] in rows {
        let id = positive(id).context("巴卡尔候选图编号无效")?;
        ensure!(
            marker.kind == 0 && marker.value == -1 && ids.insert(id),
            "巴卡尔门户目录条件未知或编号重复"
        );
    }
    Ok(ids)
}

fn channel_fame(tokens: &[Token], guide_dungeon: u32) -> Result<u32> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let mut found = None;
    for block in fields.split(|(tag, _)| *tag == "[specific info]").skip(1) {
        let end = block.iter().position(|(tag, _)| *tag == "[/specific info]");
        let body = &block[..end.unwrap_or(block.len())];
        if !body.iter().any(|(tag, row)| {
            *tag == "[channel kind]" && row.iter().any(|token| positive(token) == Some(CHANNEL))
        }) || !body
            .iter()
            .any(|(tag, _)| *tag == "[channel enter min fame]")
        {
            continue;
        }
        ensure!(
            end.is_some_and(|i| block[i].1.is_empty())
                && number(body, "[channel kind]")? == CHANNEL
                && number(body, "[dungeon index]")? == guide_dungeon
                && !body.iter().any(|(tag, _)| matches!(
                    *tag,
                    "[mode]" | "[worldmap index]" | "[wolrdmap index]"
                ))
                && values(body, "[/difficult]")?.is_empty(),
            "巴卡尔频道名望范围无效"
        );
        let minimum = number(body, "[channel enter min fame]")?;
        ensure!(
            minimum > 0
                && matches!(values(body, "[difficult]")?, [kind, fame]
                if word(kind) == Some("all") && positive(fame) == Some(minimum))
                && found.replace(minimum).is_none(),
            "巴卡尔频道最低名望冲突或无效"
        );
    }
    found.context("缺少巴卡尔独立频道最低名望")
}

fn check_raid(archive: &mut Archive, path: &str) -> Result<()> {
    let path = resource_path("dungeon", path);
    ensure!(
        path.starts_with("contents/2022/bakalraid/dungeon/"),
        "非巴卡尔原生副本目录"
    );
    let tokens = archive.read_tokens(&path)?;
    let fields = sections(&tokens).collect::<Vec<_>>();
    ensure!(
        matches!(values(&fields, "[dungeon type]")?, [kind] if word(kind) == Some("bakal"))
            && number(&fields, "[raid dungeon]")? == 1,
        "巴卡尔专用图类型无效"
    );
    Ok(())
}

impl DungeonLoader<'_> {
    pub fn bakal_entrance(&mut self) -> Result<Entrance> {
        let guide = self.guide_entry(GuideKind::BakalRaid)?;
        ensure!(
            guide.window == GuideWindow::Raid
                && guide.guide_dungeon == GUIDE_DUNGEON
                && guide.quest == GUIDE_QUEST
                && guide.matches_navigation(CHANNEL, TOWN, 1),
            "巴卡尔手册导航身份不符"
        );
        let towns = self.archive.shared_list("list/town.lst")?;
        let town = self.archive.read_tokens(&resource_path(
            "town",
            towns.get(&(TOWN as i32)).context("巴卡尔城镇未登记")?,
        ))?;
        let mut areas = BTreeMap::new();
        let mut minimum_level = 0;
        for (region, map_name, identity) in REGION_MAPS {
            let tokens = crate::towns::area(&town, region)?;
            let map =
                crate::towns::map_path(tokens.get(1).and_then(word).context("巴卡尔地区缺少地图")?);
            ensure!(
                map == format!("contents/2022/bakalraid/map/town/{map_name}")
                    && self.archive.contains(&map)?,
                "巴卡尔地区地图不符"
            );
            let (level, gate) = area_rules(tokens)?;
            ensure!(
                gate == match identity {
                    Area::Portal(value) => Some(value),
                    _ => None,
                },
                "巴卡尔地区门户与原生身份不符"
            );
            ensure!(
                minimum_level == 0 || minimum_level == level,
                "巴卡尔各地区最低等级不一致"
            );
            minimum_level = level;
            areas.insert(region, identity);
        }

        let worlds = self.archive.shared_list("list/worldmap.lst")?;
        let mut candidates = None;
        for gate in areas.values().filter_map(|area| match *area {
            Area::Portal(gate) => Some(gate),
            _ => None,
        }) {
            let path = resource_path(
                "worldmap",
                worlds.get(&(gate as i32)).context("巴卡尔世界地图未登记")?,
            );
            let ids = world_candidates(&self.archive.read_tokens(&path)?)?;
            ensure!(
                candidates.as_ref().is_none_or(|old| old == &ids),
                "巴卡尔门户副本目录不一致"
            );
            candidates = Some(ids);
        }
        let candidates = candidates.context("缺少巴卡尔门户副本目录")?;
        ensure!(
            !candidates.contains(&guide.guide_dungeon),
            "巴卡尔指南图混入门户目录"
        );
        let dungeons = self.archive.shared_list("list/dungeon.lst")?;
        for id in candidates.iter().copied().chain([guide.guide_dungeon]) {
            let path = dungeons
                .get(&i32::try_from(id)?)
                .context("巴卡尔图未登记")?;
            check_raid(self.archive, path)?;
        }
        let fame = self
            .archive
            .read_tokens("etc/dungeonetc/antievilinfo.etc")?;
        let channel_fame = channel_fame(&fame, guide.guide_dungeon)?;
        let (channel_level, channel_quest) = entry_requirements(self.archive, guide.channel)?;
        ensure!(guide.quest == channel_quest, "手册任务与专用频道不符");
        let minimum_level = minimum_level.max(channel_level);
        Ok(Entrance {
            guide,
            minimum_level,
            channel_fame,
            candidates,
            areas,
        })
    }
}

#[cfg(test)]
mod tests;
