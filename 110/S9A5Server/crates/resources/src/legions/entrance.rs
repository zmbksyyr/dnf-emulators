use super::ISLAND;
use crate::{TownSpawn, pvf::script::{number, sections, tag, vals}};
use crate::{
    pvf::tokens::{integer, resource_path, sections as fields},
    pvf::{Archive, Token},
    towns::{QuestAdmission, map_path},
};
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;

const CHANNEL: u32 = 91;

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(tag = "status", rename_all = "snake_case")]
enum ChannelRequirement {
    Known { minimum_level: u8, quest: u32 },
    Unavailable,
}

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct IslandEntrance {
    pub recruit: TownSpawn,
    pub camp: TownSpawn,
    pub gate: u32,
    minimum: u8,
    quests: Vec<QuestAdmission>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    channel_requirement: Option<ChannelRequirement>,
}

impl Default for IslandEntrance {
    // Offline wire fixture and legacy text exports.
    fn default() -> Self {
        Self {
            recruit: TownSpawn {
                town: 178,
                area: 1,
                x: 568,
                y: 311,
            },
            camp: TownSpawn {
                town: 178,
                area: 2,
                x: 644,
                y: 163,
            },
            gate: 330,
            minimum: 110,
            quests: Vec::new(),
            channel_requirement: None,
        }
    }
}

impl IslandEntrance {
    pub fn allows(&self, level: u8, completed: &[u32], active: &[u32]) -> bool {
        level >= self.minimum
            && self
                .quests
                .iter()
                .all(|rules| rules.allows(completed, active))
    }

    /// 实际军团频道还具有独立于城镇门和阶段等级的角色条件。
    pub fn allows_channel_entry(&self, level: u8, completed: &[u32], active: &[u32]) -> bool {
        self.allows(level, completed, active)
            && match &self.channel_requirement {
                Some(ChannelRequirement::Known { minimum_level, quest }) =>
                    level >= *minimum_level && completed.contains(quest),
                Some(ChannelRequirement::Unavailable) => false,
                None => true, // 旧版离线文本目录没有独立频道规则。
            }
    }

    pub fn completion_quest_ids(&self) -> impl Iterator<Item = u32> + '_ {
        self.quests.iter().flat_map(|rules| {
            rules.completed.iter().chain(&rules.completed_any).chain(&rules.closed).copied()
        }).chain(self.channel_requirement.iter().filter_map(|entry| match entry {
            ChannelRequirement::Known { quest, .. } => Some(*quest),
            ChannelRequirement::Unavailable => None,
        }))
    }
}

pub(crate) struct StageScript {
    pub path: String,
    maps: BTreeMap<u32, String>,
    minimum: u8,
    legacy_map_suffix: Option<String>,
}

impl StageScript {
    pub fn map_path(&self, id: u32) -> Result<String> {
        if let Some(suffix) = &self.legacy_map_suffix {
            let directory = self.path.rsplit_once('/').context("副本路径缺少目录")?.0;
            return Ok(format!("{directory}/map/{id}_{suffix}.map"));
        }
        self.maps.get(&id).cloned().context("幽暗岛地图未登记")
    }
}

pub(crate) fn text_export_stages() -> Vec<StageScript> {
    ["faded_historic_site", "purple_sea", "deceitful_watchtower"]
        .into_iter()
        .enumerate()
        .map(|(index, name)| {
            let suffix = format!("0{index}_{name}");
            StageScript {
                path: format!("{ISLAND}/dungeon/{suffix}/{name}.dgn"),
                maps: BTreeMap::new(),
                minimum: 0,
                legacy_map_suffix: Some(suffix),
            }
        })
        .collect()
}

pub(super) fn has_boss(placements: &str, boss: u32) -> bool {
    let fields = placements.split_whitespace().collect::<Vec<_>>();
    let mut fields = fields.as_slice();
    while let Some((row, rest)) = fields.split_first_chunk::<8>() {
        if row.iter().any(|value| value.parse::<i32>().is_err()) {
            return false;
        }
        let labels = rest.iter().position(|field| !field.starts_with('`')).unwrap_or(rest.len());
        if row[0].parse() == Ok(boss) && rest[..labels].contains(&"`[boss]`") {
            return true;
        }
        fields = &rest[labels..];
    }
    false
}

pub(super) fn native_stages(archive: &mut Archive) -> Result<Vec<StageScript>> {
    let etc = sections(&archive.read_text(&format!("{ISLAND}/etc/duskyisland.etc"))?);
    let info = vals(tag(&etc, "[dungeon info data]"));
    let (stages, remainder) = info.as_chunks::<5>();
    ensure!(
        stages.len() == 3 && remainder.is_empty(),
        "幽暗岛阶段表超出协议容量"
    );
    let dungeons = archive.shared_list("list/dungeon.lst")?;
    let maps = archive.shared_list("list/map.lst")?;
    let paths = stages
        .iter()
        .map(|[id, _, _, _, _]| {
            Ok(resource_path(
                "dungeon",
                dungeons.get(id).context("幽暗岛阶段副本未登记")?,
            ))
        })
        .collect::<Result<Vec<_>>>()?;
    archive.index(&paths)?;
    paths
        .into_iter()
        .zip(stages)
        .map(|(path, [_, monster, _, _, _])| {
            let rows = sections(&archive.read_text(&path)?);
            let clear = rows
                .split_inclusive(|(tag, _)| tag == "[/clear condition]")
                .next()
                .unwrap_or_default();
            let kind = tag(&rows, "[dungeon type]");
            ensure!(
                kind.trim_matches('`') == "duskyisland"
                    && vals(tag(clear, "[hunt boss]")) == [*monster, 1],
                "不支持的幽暗岛阶段清图规则 {path}"
            );
            let spec = vals(tag(&rows, "[map specification]"));
            let (spec, tail) = spec.as_chunks::<3>();
            ensure!(
                !spec.is_empty() && tail.is_empty(),
                "幽暗岛地图表无效 {path}"
            );
            let folder = path.rsplit_once('/').context("副本路径缺少目录")?.0;
            let local = archive.members_in(&format!("{folder}/map"), ".map")?;
            let stage_maps = spec
                .iter()
                .map(|[_, _, map]| {
                    let path = if let Some(path) = maps.get(map) {
                        map_path(path)
                    } else {
                        let prefix = format!("{map}_");
                        let mut candidates = local.iter().filter(|p| {
                            p.rsplit_once('/')
                                .is_some_and(|(_, name)| name.starts_with(&prefix))
                        });
                        let path = candidates.next().context("幽暗岛本地地图不存在")?;
                        ensure!(
                            candidates.next().is_none(),
                            "幽暗岛本地地图编号对应多个文件"
                        );
                        path.clone()
                    };
                    Ok((u32::try_from(*map)?, path))
                })
                .collect::<Result<BTreeMap<_, _>>>()?;
            archive.index(&stage_maps.values().cloned().collect::<Vec<_>>())?;
            let minimum = u8::try_from(number(&rows, "[minimum required level]", 0))?;
            ensure!(minimum > 0, "幽暗岛阶段缺少入场等级 {path}");
            Ok(StageScript {
                path,
                maps: stage_maps,
                minimum,
                legacy_map_suffix: None,
            })
        })
        .collect()
}

pub(super) fn native_entrance(
    archive: &mut Archive,
    stages: &[StageScript],
) -> Result<IslandEntrance> {
    let towns = archive.shared_list("list/town.lst")?;
    let paths = towns
        .iter()
        .map(|(&id, path)| (resource_path("town", path), id))
        .collect::<BTreeMap<_, _>>();
    let town_prefix = format!("{ISLAND}/town/");
    let mut entrance = None;
    let paths_to_load = paths.keys().cloned().collect::<Vec<_>>();
    archive.index(&paths_to_load)?;
    let paths_to_load = paths_to_load
        .into_iter()
        .filter_map(|path| {
            archive
                .contains(&path)
                .map(|present| present.then_some(path))
                .transpose()
        })
        .collect::<Result<Vec<_>>>()?;
    archive.visit_tokens(&paths_to_load, |path, tokens| {
        let areas = fields(tokens)
            .filter_map(|(key, row)| match (key, row) {
                ("[area]", [id, map, ..]) => {
                    let name = map_path(map.text.as_deref()?);
                    name.starts_with(&town_prefix)
                        .then(|| Some((u32::try_from(integer(Some(id))?).ok()?, name)))
                        .flatten()
                }
                _ => None,
            })
            .collect::<BTreeMap<_, _>>();
        if !areas.is_empty() {
            ensure!(
                entrance
                    .replace((u32::try_from(paths[path])?, areas, tokens.to_vec()))
                    .is_none(),
                "幽暗岛入口城镇不唯一"
            );
        }
        Ok(())
    })?;
    let (town, areas, tokens) = entrance.context("缺少幽暗岛城镇")?;
    let mut camp = None;
    for &id in areas.keys() {
        let area = crate::towns::area(&tokens, id)?;
        if fields(area).any(|(tag, maps)| tag == "[phase]" && maps.len() == stages.len() + 1) {
            let gate = area
                .windows(2)
                .find_map(|pair| {
                    (pair[0].text.as_deref() == Some("[dungeon gate]"))
                        .then(|| integer(pair.get(1)))
                        .flatten()
                })
                .context("幽暗岛候战区缺少副本门")?;
            ensure!(
                gate > 0 && camp.replace((id, u32::try_from(gate)?)).is_none(),
                "幽暗岛候战区不唯一"
            );
        }
    }
    let (camp, gate) = camp.context("缺少幽暗岛候战区")?;
    let camp_map = archive.read_tokens(&areas[&camp])?;
    let links = town_links(&camp_map, town)?;
    let [recruit] = links.as_slice() else {
        anyhow::bail!("候战区未指定唯一的招募区域")
    };
    let recruit_map = archive.read_tokens(areas.get(recruit).context("招募区域未登记")?)?;
    ensure!(
        town_links(&recruit_map, town)?.contains(&camp),
        "招募区域缺少候战区入口"
    );

    let mut minimum = stages
        .iter()
        .map(|stage| stage.minimum)
        .max()
        .unwrap_or_default();
    let mut quests = Vec::new();
    for id in [*recruit, camp] {
        let area = crate::towns::area(&tokens, id)?;
        let mut perm = false;
        let mut admission = QuestAdmission::default();
        for (tag, row) in fields(area) {
            match tag {
                "[permission]" => perm = true,
                "[/permission]" => perm = false,
                "[need level]" if perm => {
                    let [level] = row else {
                        anyhow::bail!("幽暗岛入口等级无效")
                    };
                    minimum = minimum.max(u8::try_from(
                        integer(Some(level)).context("幽暗岛入口等级无效")?,
                    )?);
                }
                _ if perm => ensure!(
                    admission.read(tag, row) == Some(true),
                    "不支持的幽暗岛入口条件 {tag}"
                ),
                _ => (),
            }
        }
        ensure!(!perm, "幽暗岛许可字段未闭合");
        if admission.has_quests() {
            quests.push(admission);
        }
    }
    let channel_requirement = crate::dungeons::advanced::entry_requirements(archive, CHANNEL)
        .and_then(|(minimum_level, quest)| {
            ensure!(
                archive.shared_list("list/quest.lst")?.contains_key(&i32::try_from(quest)?),
                "幽暗岛频道任务未登记"
            );
            Ok(ChannelRequirement::Known { minimum_level, quest })
        }).unwrap_or(ChannelRequirement::Unavailable);
    Ok(IslandEntrance {
        recruit: spawn(
            town,
            *recruit,
            crate::towns::area(&tokens, *recruit)?,
            &recruit_map,
        )?,
        camp: spawn(town, camp, crate::towns::area(&tokens, camp)?, &camp_map)?,
        gate,
        minimum,
        quests,
        channel_requirement: Some(channel_requirement),
    })
}

#[test]
fn island_channel_requirement_keeps_legacy_area_rule_and_rejects_unknown_native_condition() {
    let mut entrance = IslandEntrance::default();
    assert!(entrance.allows(110, &[], &[]));
    assert!(entrance.allows_channel_entry(110, &[], &[]));
    entrance.channel_requirement = Some(ChannelRequirement::Unavailable);
    assert!(entrance.allows(110, &[], &[]));
    assert!(!entrance.allows_channel_entry(110, &[], &[]));
    entrance.channel_requirement = Some(ChannelRequirement::Known { minimum_level: 110, quest: 21284 });
    assert!(!entrance.allows_channel_entry(110, &[], &[21284]));
    assert!(entrance.allows_channel_entry(110, &[21284], &[]));
}

fn town_links(map: &[Token], town: u32) -> Result<Vec<u32>> {
    let mut links = Vec::new();
    for (_, rows) in fields(map).filter(|(tag, _)| *tag == "[town movable area]") {
        let (rows, tail) = rows.as_chunks::<6>();
        ensure!(tail.is_empty(), "幽暗岛城镇传送区域格式无效");
        for [_, _, _, _, next_town, area] in rows {
            if integer(Some(next_town)) == i32::try_from(town).ok() {
                links.push(u32::try_from(
                    integer(Some(area)).context("幽暗岛传送区域编号无效")?,
                )?);
            }
        }
    }
    links.sort_unstable();
    links.dedup();
    Ok(links)
}

fn spawn(town: u32, area: u32, rows: &[Token], map: &[Token]) -> Result<TownSpawn> {
    let gate = rows.windows(3).find_map(|row| {
        (row[0].text.as_deref() == Some("[gate]"))
            .then(|| Some([integer(row.get(1))?, integer(row.get(2))?]))
            .flatten()
    });
    // The area may omit its gate coordinate. Use a position inside the largest declared walkable rectangle.
    let [x, y] = gate
        .or_else(|| {
            fields(map)
                .filter(|(tag, _)| *tag == "[virtual movable area]")
                .flat_map(|(_, row)| row.as_chunks::<4>().0)
                .filter_map(|row| {
                    let [Some(x), Some(y), Some(width), Some(height)] =
                        row.each_ref().map(|v| integer(Some(v)))
                    else {
                        return None;
                    };
                    (width > 0 && height > 0)
                        .then(|| {
                            Some((
                                i64::from(width) * i64::from(height),
                                [x.checked_add(width / 2)?, y.checked_add(height / 2)?],
                            ))
                        })
                        .flatten()
                })
                .max_by_key(|(size, _)| *size)
                .map(|(_, xy)| xy)
        })
        .context("幽暗岛城镇缺少可用的落点")?;
    Ok(TownSpawn {
        town,
        area,
        x: x.try_into()?,
        y: y.try_into()?,
    })
}
