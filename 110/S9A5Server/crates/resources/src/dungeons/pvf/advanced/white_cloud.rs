//! 白云溪谷。入场、任务候选与固定战斗目标均来自同档原始资源。
use super::*;

#[cfg(test)]
mod tests;

type Rows<'a> = &'a [(String, String)];

pub struct Objectives {
    pub entrance: Entrance,
    pub maximum: u32,
    /// 保留原始顺序和重复次数，不自行抽取任务。
    pub mission_list: Vec<u32>,
    pub missions: BTreeMap<u32, Mission>,
    pub normal: Normal,
    pub targets: BTreeMap<u32, Target>,
}

pub struct Normal {
    pub map: u32,
    pub templates: BTreeSet<u32>,
    pub scores: [u32; 4],
}

pub struct Mission {
    pub count: u32,
    pub templates: BTreeSet<u32>,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct Target {
    pub map: u32,
    pub ordinal: u32,
    pub boss: bool,
    pub minimum: u32,
    pub scores: [u32; 4],
}

fn blocks<'a>(data: Rows<'a>, open: &str, close: &str) -> Result<Vec<Rows<'a>>> {
    let mut result = Vec::new();
    let mut start = None;
    for (i, (tag, value)) in data.iter().enumerate() {
        if tag == open {
            ensure!(
                value.trim().is_empty() && start.replace(i + 1).is_none(),
                "白云溪谷 {open} 记录嵌套或参数无效"
            );
        } else if tag == close {
            let from = start.take().context("白云溪谷记录缺少起点")?;
            ensure!(
                value.trim().is_empty() && from < i,
                "白云溪谷 {close} 记录边界异常"
            );
            result.push(&data[from..i]);
        }
    }
    ensure!(
        start.is_none() && !result.is_empty(),
        "白云溪谷 {open} 记录缺失或未关闭"
    );
    Ok(result)
}

fn raw<'a>(data: Rows<'a>, tag: &str) -> Result<&'a str> {
    let mut values = data.iter().filter(|(key, _)| key == tag);
    let (_, value) = values
        .next()
        .with_context(|| format!("白云溪谷缺少 {tag}"))?;
    ensure!(values.next().is_none(), "白云溪谷 {tag} 重复");
    Ok(value.trim().trim_matches('`'))
}

fn ids(data: Rows<'_>) -> Result<BTreeSet<u32>> {
    let values = integers(data, "[index]")?;
    let ids: BTreeSet<_> = values.iter().copied().collect();
    ensure!(
        !ids.is_empty() && ids.len() == values.len() && !ids.contains(&0),
        "白云溪谷目标为空、重复或为零"
    );
    Ok(ids)
}

fn scores(data: Rows<'_>) -> Result<[u32; 4]> {
    let values = integers(data, "[kill score]")?;
    let (pairs, rest) = values.as_chunks::<2>();
    let mut result = [0; 4];
    let mut seen = BTreeSet::new();
    for &[size, points] in pairs {
        ensure!(
            (1..=4).contains(&size) && seen.insert(size),
            "白云溪谷队伍人数配置重复或超范围"
        );
        result[(size - 1) as usize] = points;
    }
    ensure!(
        rest.is_empty() && seen.len() == result.len(),
        "白云溪谷击杀分数不完整"
    );
    Ok(result)
}

fn read_missions(
    data: Rows<'_>,
    groups: &[BTreeSet<u32>],
    list: &[u32],
) -> Result<BTreeMap<u32, Mission>> {
    let mut missions = BTreeMap::new();
    for mission in blocks(data, "[mission]", "[/mission]")? {
        let start = mission
            .iter()
            .position(|(k, _)| k == "[filter]")
            .context("白云溪谷任务缺少筛选")?;
        ensure!(
            raw(&mission[..start], "[type]")? == "kill monster",
            "白云溪谷未知任务类型"
        );
        let filters = blocks(mission, "[filter]", "[/filter]")?;
        let [filter] = filters.as_slice() else {
            bail!("白云溪谷任务筛选不唯一")
        };
        let targets = blocks(filter, "[monster]", "[/monster]")?;
        let [target] = targets.as_slice() else {
            bail!("白云溪谷任务目标不唯一")
        };
        let templates = ids(target)?;
        ensure!(
            groups
                .iter()
                .filter(|group| templates.is_subset(group))
                .count()
                == 1,
            "白云溪谷任务目标与怪物分组不匹配"
        );
        let id = scalar(mission, "[no]")?;
        let count = scalar(mission, "[value]")?;
        ensure!(
            missions.insert(id, Mission { count, templates }).is_none(),
            "白云溪谷任务重复"
        );
    }
    ensure!(
        list.iter().copied().collect::<BTreeSet<_>>() == missions.keys().copied().collect(),
        "白云溪谷档位任务引用不完整"
    );
    Ok(missions)
}

impl DungeonLoader<'_> {
    pub fn white_cloud_objectives(&mut self, difficulty: u8) -> Result<Objectives> {
        let tier = ["normal", "expert", "master"]
            .get(usize::from(difficulty))
            .context("白云溪谷未知难度")?;
        let entrance = self.advanced_entrance(Kind::WhiteCloudValley, difficulty)?;
        let (_, path) = Kind::WhiteCloudValley.source();
        let folder = path.rsplit_once('/').context("白云溪谷资源目录无效")?.0;
        let main = text_fields(&self.archive.read_text(path)?)?;
        let [center_x, center_y] = *integers(&main, "[center battle field]")?.as_slice() else {
            bail!("白云溪谷中心区域坐标缺失")
        };
        let center = [u8::try_from(center_x)?, u8::try_from(center_y)?];
        let mut selected = None;
        for data in blocks(&main, "[dungeon]", "[/dungeon]")? {
            if scalar(data, "[index]")? == entrance.dungeon && raw(data, "[diff]")? == *tier {
                ensure!(selected.replace(data).is_none(), "白云溪谷重复档位");
            }
        }
        let data = selected.context("白云溪谷缺少所选档位")?;
        let maximum = scalar(data, "[max progress bar gauge]")?;
        let mission_list = integers(data, "[mission list]")?;

        let list = self.archive.shared_list("list/dungeon.lst")?;
        let dgn = list
            .get(&i32::try_from(entrance.dungeon)?)
            .context("白云溪谷入口未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", dgn))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let basis = u8::try_from(number(&fields, "[basis level]")?)?;
        let [n, indices @ ..] = values(&fields, "[kill monster]")? else {
            bail!("白云溪谷缺少目标")
        };
        let declared = indices
            .iter()
            .map(|v| positive(v).context("白云溪谷目标编号无效"))
            .collect::<Result<BTreeSet<_>>>()?;
        ensure!(
            positive(n) == Some(u32::try_from(declared.len())?) && declared.len() == indices.len(),
            "白云溪谷目标数量或编号不符"
        );
        let (placements, rest) = values(&fields, "[map specification]")?.as_chunks::<4>();
        let mut layout = BTreeMap::new();
        let mut maps_seen = BTreeSet::new();
        for [kind, x, y, map] in placements {
            let tag = word(kind).context("白云溪谷地图类型缺失")?;
            let cell = coordinates(x, y).context("白云溪谷地图坐标不完整")?;
            let id = positive(map).context("白云溪谷地图编号无效")?;
            ensure!(
                matches!(tag, "map" | "boss")
                    && maps_seen.insert(id)
                    && layout.insert(cell, (id, tag == "boss")).is_none(),
                "白云溪谷地图类型、编号或坐标冲突"
            );
        }
        let boss = pair(values(&fields, "[boss map]")?).context("白云溪谷终点缺失")?;
        ensure!(
            rest.is_empty()
                && layout.values().filter(|(_, b)| *b).count() == 1
                && layout.get(&boss).is_some_and(|(_, b)| *b),
            "白云溪谷终点或布局无效"
        );

        let maps = self.archive.shared_list("list/map.lst")?;
        let monsters = self.archive.shared_list("list/monster.lst")?;
        let config = text_fields(&self.archive.read_text(&format!("{folder}/monsters.cos"))?)?;
        let mut targets = BTreeMap::new();
        let mut groups = Vec::<BTreeSet<u32>>::new();
        let mut normal = None;
        for group in blocks(&config, "[monster]", "[/monster]")? {
            let templates = ids(group)?;
            ensure!(
                groups
                    .iter()
                    .all(|previous| previous.is_disjoint(&templates))
                    && templates
                        .iter()
                        .all(|id| i32::try_from(*id).is_ok_and(|id| monsters.contains_key(&id))),
                "白云溪谷怪物模板未登记或重叠"
            );
            let grade = raw(group, "[grade]")?;
            let position = raw(group, "[map]")?
                .split_whitespace()
                .map(str::parse::<i32>)
                .collect::<Result<Vec<_>, _>>()?;
            let [x, y, _, _] = *position.as_slice() else {
                bail!("白云溪谷怪物坐标缺失")
            };
            let cell = [x.try_into()?, y.try_into()?];
            let &(map, boss) = layout.get(&cell).context("白云溪谷怪物坐标不属于本图")?;
            ensure!(
                matches!(grade, "normal" | "named" | "boss") && boss == (grade == "boss"),
                "白云溪谷怪物类型与位置不符"
            );
            groups.push(templates.clone());
            let mut selected = None;
            for env in blocks(group, "[env]", "[/env]")? {
                if raw(env, "[difficulty]")? == *tier {
                    ensure!(selected.replace(env).is_none(), "白云溪谷目标档位重复");
                }
            }
            let env = selected.context("白云溪谷目标档位缺失")?;
            let scores = scores(env)?;
            let path = maps
                .get(&i32::try_from(map)?)
                .context("白云溪谷地图未登记")?;
            let script = self.archive.read_tokens(&crate::towns::map_path(path))?;
            if grade == "normal" {
                // 只登记原生中央动态组的模板和分数；实际对象产生由原局消费者确认。
                let fields = sections(&script).collect::<Vec<_>>();
                let owner = values(&fields, "[dungeon]")?;
                ensure!(
                    cell == center
                        && position[2..] == [-1, -1]
                        && !scores.contains(&0)
                        && owner.iter().all(|id| positive(id).is_some())
                        && owner
                            .iter()
                            .any(|id| positive(id) == Some(entrance.dungeon))
                        && field(&fields, "[monster]").is_empty()
                        && normal
                            .replace(Normal {
                                map,
                                templates,
                                scores
                            })
                            .is_none(),
                    "白云溪谷中央动态组与实际地图或档位不符"
                );
                continue;
            }
            let actors = read_monsters(&script, Some(entrance.dungeon), basis, &monsters, None)?;
            ensure!(templates.len() == 1, "白云溪谷固定目标模板不唯一");
            let template = *templates.first().unwrap();
            let [minimum] = *integers(env, "[need progressbar gauge value]")?.as_slice() else {
                bail!("白云溪谷目标门槛不完整")
            };
            ensure!(
                if boss {
                    minimum == maximum && scores == [0; 4]
                } else {
                    minimum < maximum && !scores.contains(&0)
                },
                "白云溪谷目标门槛或分值不符"
            );
            let mut placed = actors.iter().filter(|m| m.template == template);
            let actor = placed.next().context("白云溪谷缺少实际目标")?;
            ensure!(
                placed.next().is_none()
                    && actor.boss == boss
                    && !actor.nonblocking
                    && !actor.ai_character,
                "白云溪谷固定战斗目标不唯一或不匹配"
            );
            targets.insert(
                template,
                Target {
                    map,
                    ordinal: actor.ordinal,
                    boss,
                    minimum,
                    scores,
                },
            );
        }
        ensure!(
            targets.keys().copied().eq(declared)
                && targets.values().filter(|t| t.boss).count() == 1,
            "白云溪谷固定目标与副本声明不符"
        );
        let config = text_fields(&self.archive.read_text(&format!("{folder}/missions.cos"))?)?;
        let missions = read_missions(&config, &groups, &mission_list)?;
        Ok(Objectives {
            entrance,
            maximum,
            mission_list,
            missions,
            normal: normal.context("白云溪谷缺少中央动态怪物组")?,
            targets,
        })
    }
}
