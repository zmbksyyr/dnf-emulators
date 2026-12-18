pub(crate) mod entrance;
pub use entrance::IslandEntrance;

use crate::{Catalog, dungeons, pvf::{self, script::{ScriptSource, number, sections, tag, vals}}};
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};

pub(crate) const ISLAND: &str = "contents/2023/duskyisland";

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct Card {
    pub id: u16,
    pub value: i16,
    pub tier: u8,
    pub weight: u32,
    pub maximum: i16,
    pub step: i16,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Dungeon {
    pub id: u32,
    pub monster: u32,
    pub level: u8,
    pub boss: [u8; 2],
    pub start: [u8; 2],
    pub maps: Vec<(u8, u8, u32)>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub room_exits: Vec<u8>,
}
impl Dungeon {
    pub fn connects(&self, from: [u8; 2], to: [u8; 2]) -> bool {
        let Some(from_room) = self.maps.iter().position(|&(x, y, _)| [x, y] == from) else { return false };
        let Some(to_room) = self.maps.iter().position(|&(x, y, _)| [x, y] == to) else { return false };
        let Some((entry, opposite)) = dungeons::exit_bits(from, to) else { return false };
        self.room_exits.is_empty() || self.room_exits.get(from_room).is_some_and(|mask| mask & entry != 0)
            && self.room_exits.get(to_room).is_some_and(|mask| mask & opposite != 0)
    }
}

impl Catalog {
    pub fn island_required_fame(&self, tier: u8) -> u32 {
        let fallback = [50_248, 51_947, 54_142, self.fame];
        self.island_fame.unwrap_or(fallback).get(usize::from(tier)).copied().unwrap_or(u32::MAX)
    }

    pub(crate) fn validate_island(&self) -> Result<()> {
        if let Some(fame) = self.island_fame {
            ensure!(fame[0] > 0 && fame[3] == self.fame && fame.windows(2).all(|pair| pair[0] <= pair[1]),
                "作战牌名望门槛无效");
        }
        let mut dungeon_ids = std::collections::BTreeSet::new();
        for d in &self.dungeons {
            ensure!(
                d.id != 0 && dungeon_ids.insert(d.id) && d.monster != 0 && d.level > 0,
                "invalid dungeon {}",
                d.id
            );
            let cells: std::collections::BTreeSet<_> =
                d.maps.iter().map(|&(x, y, _)| (x, y)).collect();
            ensure!(
                cells.len() == d.maps.len() && d.maps.iter().all(|r| r.2 > 0)
                    && (d.room_exits.is_empty() || d.room_exits.len() == d.maps.len()),
                "invalid room table in {}",
                d.id
            );
            for [x, y] in [d.start, d.boss] {
                ensure!(
                    d.maps.iter().any(|m| (m.0, m.1) == (x, y)),
                    "missing room in {}",
                    d.id
                )
            }
            let mut reachable = std::collections::BTreeSet::from([d.start]);
            let mut pending = vec![d.start];
            while let Some(from) = pending.pop() {
                for &(x, y, _) in &d.maps {
                    if d.connects(from, [x, y]) && reachable.insert([x, y]) {
                        pending.push([x, y]);
                    }
                }
            }
            ensure!(reachable.contains(&d.boss), "幽暗岛阶段 {} 的首领房不可达", d.id);
        }
        let ids: std::collections::BTreeSet<_> = self.cards.iter().map(|c| c.id).collect();
        ensure!(
            ids.len() == self.cards.len()
                && !ids.contains(&0)
                && self
                    .cards
                    .iter()
                    .all(|c| c.weight > 0 && c.tier < 4 && c.step >= 0),
            "invalid operation cards"
        );
        ensure!(self.cards.iter().filter(|card| card.tier == 3).count() == self.dungeons.len(),
            "幽暗岛每个阶段需要一个解放作战牌池");
        for tier in 0..4 {
            ensure!(
                self.cards.iter().any(|c| c.tier == tier),
                "missing card pool"
            )
        }
        Ok(())
    }
}

impl Catalog {
    pub fn load_pvf_island(&mut self, archive: &mut pvf::Archive) -> Result<()> {
        let stages = entrance::native_stages(archive)?;
        let entrance = entrance::native_entrance(archive, &stages)?;
        self.install_island(archive, stages, entrance)
    }

    pub(crate) fn install_island(&mut self, source: &mut impl ScriptSource,
        stages: Vec<entrance::StageScript>, entrance: IslandEntrance) -> Result<()> {
        let etc = sections(&source.text(&format!("{ISLAND}/etc/duskyisland.etc"))?);
        let info = vals(tag(&etc, "[dungeon info data]"));
        ensure!(info.len() == 15, "invalid dungeon info");
        let mut dungeons = vec![];
        for (i, stage) in stages.iter().enumerate() {
            let rows = sections(&source.text(&stage.path)?);
            let cell = |k| -> Result<[u8; 2]> {
                let v = vals(tag(&rows, k));
                ensure!(v.len() == 2, "missing cell {k}");
                Ok([v[0].try_into()?, v[1].try_into()?])
            };
            let mut maps = vec![];
            let specification = vals(tag(&rows, "[map specification]"));
            let (placements, tail) = specification.as_chunks::<3>();
            ensure!(!placements.is_empty() && tail.is_empty(), "幽暗岛迷宫房间表无效");
            for r in placements {
                maps.push((r[0].try_into()?, r[1].try_into()?, r[2].try_into()?))
            }
            let [width, height] = cell("[size]")?;
            let door_grid = dungeons::decode_door_grid(tag(&rows, "[greed]").trim_matches('`'), width, height)?;
            let room_exits = maps.iter().map(|&(x, y, _)| {
                ensure!(x < width && y < height, "幽暗岛房间坐标超出迷宫网格");
                Ok(door_grid[usize::from(y) * usize::from(width) + usize::from(x)])
            }).collect::<Result<Vec<_>>>()?;
            let boss = cell("[boss map]")?;
            let monster = u32::try_from(info[i * 5 + 1])?;
            for &(x, y, map) in &maps {
                let map_text = source.text(&stage.map_path(map)?)?;
                if [x, y] == boss {
                    let rows = sections(&map_text);
                    let has_boss = rows.iter().any(|(key, value)| {
                        key == "[monster]" && entrance::has_boss(value, monster)
                    });
                    ensure!(has_boss, "missing boss {monster} in map {map}");
                }
            }
            dungeons.push(Dungeon {
                id: info[i * 5].try_into()?,
                monster,
                level: number(&rows, "[basis level]", 0).try_into()?,
                boss,
                start: cell("[start map]")?,
                maps,
                room_exits,
            });
        }
        let mut cards = vec![];
        let mut fame = 0;
        let mut island_fame = [0; 4];
        let normal = etc.split(|row| row.0 == "[operation]").skip(1)
            .take_while(|rows| rows.iter().any(|row| row.0 == "[/operation]"))
            .filter(|rows| tag(rows, "[type]").trim_matches(char::from(96)) == "normal")
            .collect::<Vec<_>>();
        let [normal] = normal.as_slice() else { anyhow::bail!("幽暗岛需要一个普通作战表") };
        let first_ids = vals(tag(normal, "[index]"));
        let mut liberation_pools = Vec::new();
        for group in etc.split(|r| r.0 == "[operation data set]").skip(1) {
            let id = number(group, "[index]", 0);
            if !first_ids.contains(&id) {
                continue;
            }
            let range = vals(tag(group, "[random range value]"));
            let liberation = number(group, "[is unshackled]", 0);
            ensure!(matches!(liberation, 0 | 1), "幽暗岛解放标记无效");
            let pool = u8::try_from(number(group, "[select pool]", -1))?;
            let tier = if liberation == 1 {
                ensure!(pool >= 4 && !liberation_pools.contains(&pool), "解放作战牌必须使用独立池");
                liberation_pools.push(pool);
                3
            } else {
                ensure!(pool < 3, "普通作战牌池超出协议档位");
                pool
            };
            cards.push(Card {
                id: u16::try_from(id)?,
                tier,
                value: i16::try_from(*range.first().unwrap_or(&0))?,
                maximum: i16::try_from(*range.get(1).unwrap_or(&0))?,
                step: i16::try_from(*range.get(2).unwrap_or(&0))?,
                weight: u32::try_from(number(group, "[probability]", 1))?,
            });
            let threshold = u32::try_from(number(group, "[recommend fame]", 0))?;
            let required = island_fame.get_mut(usize::from(tier)).context("作战牌档位无效")?;
            ensure!(*required == 0 || *required == threshold, "同档作战牌名望门槛不一致");
            *required = threshold;
            fame = fame.max(threshold);
        }
        ensure!(cards.len() == first_ids.len(), "普通作战表与作战牌定义不匹配");
        self.dungeons = dungeons;
        self.cards = cards;
        self.fame = fame;
        self.island_fame = Some(island_fame);
        self.select_seconds = u32::try_from(number(&etc, "[operation select limit time]", 0))?;
        self.island_entrance = entrance;
        self.validate()
    }
}
