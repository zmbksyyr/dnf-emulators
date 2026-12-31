//! 索利达里斯离线候选航路的原局复核。
use crate::accounts::AccountId;
use anyhow::{Context, Result, ensure};
use resources::dungeons::advanced::{Kind, solidaris::{Cell, Route, ShipKind}};
use serde::{Deserialize, Serialize};

pub struct Entry<'a> {
    pub account: AccountId,
    pub character: u16,
    pub town: u32,
    pub area: u32,
    pub selection: u32,
    pub dungeon: u32,
    pub level: u8,
    pub fame: u32,
    pub completed: &'a [u32],
    pub active: &'a [u32],
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct PlannedShip {
    pub cell: Cell,
    pub map: u32,
    /// 旧候选回执未保存船型，缺失时保留为未知。
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub ship_type: Option<u8>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub kind: Option<ShipKind>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Visit {
    account: u16,
    character: u16,
    run_id: u64,
    dungeon: u32,
    difficulty: u8,
    origin: (u32, u32, u32),
    candidates: Vec<Vec<PlannedShip>>,
}

impl Visit {
    /// 入口及候选布局均需核验。候选组由可信调用方提供，此处不产生随机结果。
    pub fn prepare(
        route: &Route,
        entry: Entry<'_>,
        run_id: u64,
        candidates: &[Vec<Cell>],
    ) -> Result<Self> {
        let entrance = &route.entrance;
        ensure!(
            entry.account.0 != 0
                && entry.character != 0
                && run_id != 0
                && entrance.kind == Kind::Solidaris
                && entrance.matches_selection(
                    entry.town,
                    entry.area,
                    entry.selection,
                    entry.dungeon
                )
                && entrance.allows(entry.level, entry.completed, entry.active, entry.fame),
            "索利达里斯入口或原局身份不符"
        );
        route.validate_candidates(candidates)?;
        let candidates = candidates
            .iter()
            .map(|stage| {
                stage
                    .iter()
                    .map(|&cell| {
                        let ship = route
                            .ships
                            .get(&cell)
                            .context("索利达里斯候选地图不存在")?;
                        Ok(PlannedShip {
                            cell,
                            map: ship.map,
                            ship_type: Some(ship.ship_type),
                            kind: Some(ship.kind),
                        })
                    })
                    .collect::<Result<Vec<_>>>()
            })
            .collect::<Result<Vec<_>>>()?;
        Ok(Self {
            account: entry.account.0,
            character: entry.character,
            run_id,
            dungeon: entrance.dungeon,
            difficulty: entrance.difficulty,
            origin: (entry.town, entry.area, entrance.gate()),
            candidates,
        })
    }

    /// 按原局取回完整候选序列。尚未确认实际船间移动、通过和增益触发语义。
    pub fn resume(
        &self,
        route: &Route,
        account: AccountId,
        character: u16,
        run_id: u64,
    ) -> Result<&[Vec<PlannedShip>]> {
        let entrance = &route.entrance;
        ensure!(
            account.0 != 0
                && character != 0
                && run_id != 0
                && entrance.kind == Kind::Solidaris
                && (self.account, self.character, self.run_id) == (account.0, character, run_id)
                && (self.dungeon, self.difficulty) == (entrance.dungeon, entrance.difficulty)
                && self.origin
                    == (
                        entrance.waiting.town,
                        entrance.waiting.area,
                        entrance.gate()
                    ),
            "索利达里斯原局或入口不符"
        );
        let cells = self
            .candidates
            .iter()
            .map(|stage| stage.iter().map(|ship| ship.cell).collect())
            .collect::<Vec<Vec<_>>>();
        route.validate_candidates(&cells)?;
        ensure!(
            self.candidates.iter().flatten().all(|ship| route
                .ships
                .get(&ship.cell)
                .is_some_and(|map| {
                    map.map == ship.map
                        && ship.ship_type.is_none_or(|value| value == map.ship_type)
                        && ship.kind.is_none_or(|value| value == map.kind)
                })),
            "索利达里斯原局候选地图或船型已变化"
        );
        Ok(&self.candidates)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use resources::{dungeons::DungeonLoader, pvf::Archive};

    fn entry() -> Entry<'static> {
        Entry {
            account: AccountId(7),
            character: 1,
            town: 168,
            area: 7,
            selection: 354,
            dungeon: 100003318,
            level: 110,
            fame: 54098,
            completed: &[21194, 21237],
            active: &[],
        }
    }

    #[test]
    #[ignore = "需要本版原始资源"]
    fn v50_solidaris_resumes_original_candidate_layout_and_rejects_mixed_runs() -> Result<()> {
        let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
        let mut loader = DungeonLoader::new(&mut archive, None, None);
        let mut original = loader.solidaris(0)?;
        let another = loader.solidaris(1)?;
        let candidates = |route: &Route| {
            route
                .stages
                .iter()
                .map(|stage| stage.cells[..stage.minimum].to_vec())
                .collect::<Vec<_>>()
        };
        let plan = candidates(&original);
        let account = entry().account;
        let id = 7;
        for invalid in [
            Entry { area: 5, ..entry() },
            Entry {
                selection: 352,
                ..entry()
            },
            Entry {
                completed: &[21237],
                ..entry()
            },
            Entry {
                fame: 36131,
                ..entry()
            },
        ] {
            assert!(Visit::prepare(&original, invalid, id, &plan).is_err());
        }
        assert!(Visit::prepare(&another, entry(), id, &plan).is_err());
        let visit = Visit::prepare(&original, entry(), id, &plan)?;
        let saved = visit.resume(&original, account, 1, id)?.to_vec();
        for ship in saved.iter().flatten() {
            let native = &original.ships[&ship.cell];
            assert_eq!((ship.map, ship.ship_type, ship.kind),
                (native.map, Some(native.ship_type), Some(native.kind)));
        }
        let restored: Visit = serde_json::from_slice(&serde_json::to_vec(&visit)?)?;
        assert_eq!(restored, visit);
        assert_eq!(restored.resume(&original, account, 1, id)?, saved);
        assert!(restored.resume(&another, account, 1, id).is_err());
        assert!(restored.resume(&original, account, 2, id).is_err());
        assert!(restored.resume(&original, AccountId(8), 1, id).is_err());
        assert!(restored.resume(&original, account, 1, id + 1).is_err());
        let mut mixed = restored.clone();
        mixed.candidates.swap(1, 3);
        assert!(mixed.resume(&original, account, 1, id).is_err());
        let mut mixed = restored.clone();
        mixed.candidates[1][0].map += 1;
        assert!(mixed.resume(&original, account, 1, id).is_err());
        let mut mixed = restored.clone();
        mixed.candidates[1][0].ship_type = Some(0);
        assert!(mixed.resume(&original, account, 1, id).is_err());
        let mut mixed = restored.clone();
        mixed.candidates[1][0].kind = Some(ShipKind::Boss);
        assert!(mixed.resume(&original, account, 1, id).is_err());
        let cell = saved[1][0].cell;
        let ship = original.ships.get_mut(&cell).unwrap();
        let ship_type = ship.ship_type;
        ship.ship_type = ship_type % 4 + 1;
        assert!(restored.resume(&original, account, 1, id).is_err());
        original.ships.get_mut(&cell).unwrap().ship_type = ship_type;

        // 原有 JSON 只保存坐标和地图，支持读回，不补写无法证明的旧船型。
        let mut legacy = serde_json::to_value(&restored)?;
        for stage in legacy["candidates"].as_array_mut().unwrap() {
            for ship in stage.as_array_mut().unwrap() {
                let fields = ship.as_object_mut().unwrap();
                fields.remove("ship_type");
                fields.remove("kind");
            }
        }
        let legacy_visit: Visit = serde_json::from_value(legacy.clone())?;
        let legacy_saved = legacy_visit.resume(&original, account, 1, id)?;
        assert!(legacy_saved.iter().flatten().all(|ship| ship.ship_type.is_none() && ship.kind.is_none()));
        assert_eq!(serde_json::to_value(&legacy_visit)?, legacy);
        assert_eq!(restored, visit);
        Ok(())
    }
}
