use crate::{
    TownSpawn,
    pvf::tokens::{integer, resource_path, sections},
    pvf::{Archive, Token},
};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeMap;

const PATH: &str = "etc/tutorial/tutorialflow.etc";
pub const GATE: u32 = 65534;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Route {
    pub dungeon: u32,
    pub destination: TownSpawn,
    pub(crate) start_map: Option<u32>,
}

#[derive(Default)]
pub struct Catalog(BTreeMap<(u8, Option<u8>), Route>);

impl Catalog {
    pub fn load(archive: &mut Archive) -> Result<Self> {
        if !archive.contains(PATH)? {
            return Ok(Self::default());
        }
        let jobs = archive.shared_list("list/character.lst")?;
        let paths: BTreeMap<_, _> = jobs
            .iter()
            .map(|(&id, path)| (resource_path("character", path), id))
            .collect();
        let mut labels = BTreeMap::new();
        archive.visit_paths(paths.keys(), |_, path, tokens| {
            if let Some(label) = sections(&tokens).find_map(|(tag, values)| match (tag, values) {
                ("[job]", [token]) => word(token),
                _ => None,
            }) {
                labels.insert(label.to_ascii_lowercase(), u8::try_from(paths[path])?);
            }
            Ok(())
        })?;
        let dungeons = archive.shared_list("list/dungeon.lst")?;
        let towns = archive.shared_list("list/town.lst")?;
        let tokens = archive.read_tokens(PATH)?;
        let mut rules = sections(&tokens);
        let mut catalog = Self::default();
        while let Some((tag, selector)) = rules.next() {
            ensure!(tag == "[tutorial flow]", "职业教程入口字段无效");
            let mut fields = BTreeMap::new();
            for (tag, values) in rules.by_ref() {
                ensure!(tag != "[tutorial flow]", "职业教程缺少结束标签");
                ensure!(fields.insert(tag, values).is_none(), "职业教程字段重复");
                if tag == "[/tutorial flow]" {
                    break;
                }
            }
            ensure!(
                fields.contains_key("[/tutorial flow]"),
                "职业教程缺少结束标签"
            );
            if fields.contains_key("[first quest]")
                || fields.contains_key("[only for evnet]")
                || fields.contains_key("[only for event]")
            {
                continue;
            }
            let tags = [
                "[dungeon index]",
                "[intro]",
                "[after tutorial]",
                "[intro path]",
                "[/intro]",
                "[go town]",
                "[town]",
                "[startPos]",
                "[/go town]",
                "[/tutorial flow]",
            ];
            ensure!(
                fields.len() == tags.len() && tags.into_iter().all(|tag| fields.contains_key(tag)),
                "职业教程包含未知或缺失字段"
            );
            ensure!(
                matches!(values(&fields, "[after tutorial]"), [token] if matches!(integer(Some(token)), Some(0 | 1)))
                    && matches!(values(&fields, "[intro path]"), [token] if word(token).is_some_and(|path| !path.is_empty())),
                "职业教程过场字段无效"
            );
            let [label, branch @ ..] = selector else {
                anyhow::bail!("职业教程缺少职业")
            };
            let label = word(label)
                .context("职业教程职业无效")?
                .to_ascii_lowercase();
            let Some(&job) = labels.get(&label) else {
                continue;
            };
            let branch = match branch {
                [] => None,
                [value] => Some(u8::try_from(
                    integer(Some(value)).context("职业教程分支无效")?,
                )?),
                _ => anyhow::bail!("职业教程分支字段无效"),
            };
            let [dungeon] = values(&fields, "[dungeon index]") else {
                anyhow::bail!("职业教程缺少副本")
            };
            let dungeon = unsigned(dungeon)?;
            ensure!(
                dungeon > 0 && dungeons.contains_key(&i32::try_from(dungeon)?),
                "职业教程副本未登记"
            );
            let [town, area] = values(&fields, "[town]") else {
                anyhow::bail!("职业教程缺少返城地区")
            };
            let [x, y] = values(&fields, "[startPos]") else {
                anyhow::bail!("职业教程缺少返城坐标")
            };
            let destination = TownSpawn {
                town: unsigned(town)?,
                area: unsigned(area)?,
                x: u16::try_from(unsigned(x)?)?,
                y: u16::try_from(unsigned(y)?)?,
            };
            ensure!(
                towns.contains_key(&i32::try_from(destination.town)?),
                "职业教程返城城镇未登记"
            );
            ensure!(
                catalog
                    .0
                    .insert(
                        (job, branch),
                        Route {
                            dungeon,
                            destination,
                            start_map: None,
                        }
                    )
                    .is_none(),
                "职业教程入口重复"
            );
        }
        // 时空之门未列入 tutorialflow，DGN 也从第二格才列出地图。
        // 仅当职业、DGN 和首图在当前归档中匹配时补全这两条原生入口。
        let maps = archive.shared_list("list/map.lst")?;
        for (label, folder, start) in [
            ("[demonic swordman]", "tutorial_timegate", 61007),
            ("[creator mage]", "tutorial_timegate2", 61014),
        ] {
            let Some(&job) = labels.get(label) else {
                continue;
            };
            let Some(path) = maps.get(&start) else {
                continue;
            };
            if crate::towns::map_path(path) != format!("map/{folder}/{start}(0,0)_start.map")
                || !towns.contains_key(&38)
                || catalog.0.contains_key(&(job, None))
            {
                continue;
            }
            let dgn = format!("dungeon/tutorial/{folder}.dgn");
            let mut ids = dungeons
                .iter()
                .filter(|(_, path)| resource_path("dungeon", path) == dgn)
                .map(|(&id, _)| id);
            let (Some(dungeon), None) = (ids.next(), ids.next()) else {
                continue;
            };
            catalog.0.insert(
                (job, None),
                Route {
                    dungeon: u32::try_from(dungeon)?,
                    destination: TownSpawn {
                        town: 38,
                        area: 0,
                        x: 1677,
                        y: 222,
                    },
                    start_map: Some(start as u32),
                },
            );
        }
        Ok(catalog)
    }

    pub fn get(&self, job: u8, branch: u8) -> Option<Route> {
        self.0
            .get(&(job, Some(branch)))
            .or_else(|| self.0.get(&(job, None)))
            .copied()
    }

    pub fn routes(&self) -> impl Iterator<Item = Route> + '_ {
        self.0.values().copied()
    }

    pub fn retain(&mut self, mut keep: impl FnMut(Route) -> bool) {
        self.0.retain(|_, route| keep(*route));
    }
}

fn values<'a>(fields: &BTreeMap<&str, &'a [Token]>, tag: &str) -> &'a [Token] {
    fields.get(tag).copied().unwrap_or_default()
}

fn word(token: &Token) -> Option<&str> {
    token.text.as_deref().filter(|_| token.kind == 6)
}

fn unsigned(token: &Token) -> Result<u32> {
    u32::try_from(integer(Some(token)).context("职业教程需要整数")?).context("职业教程需要非负数")
}
