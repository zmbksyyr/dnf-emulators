//! 缥渺殿记录室离线预检及已确认动态波次的原局记录。
use crate::accounts::AccountId;
use anyhow::{Context, Result, ensure};
use resources::dungeons::{FatigueRule, scriptorium::Scriptorium};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};

#[derive(Clone, Copy)]
pub struct Entry<'a> {
    pub account: AccountId,
    pub character: u16,
    pub town: u32,
    pub area: u32,
    pub selection: u32,
    pub level: u8,
    pub fame: u32,
    pub fatigue: Option<u16>,
    pub material: Option<(u32, u32)>,
    pub completed: &'a [u32],
    pub active: &'a [u32],
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Owner {
    pub account: AccountId,
    pub character: u16,
    pub run: u64,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct WaveIdentity {
    pub map: u32,
    pub ordinal: usize,
}

#[derive(Clone, Copy)]
pub struct Scene {
    /// 场景回执归属。当前授权原局由调用方另行传入各业务操作。
    pub owner: Owner,
    pub wave: WaveIdentity,
}

#[derive(Clone, Copy)]
pub struct Actor {
    pub key: u16,
    pub template: u32,
}

/// 恢复返回的原波次记录。实际状态变更仍由 Visit 专用操作完成。
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct WaveState {
    pub identity: WaveIdentity,
    pub actors: BTreeMap<u16, u32>,
    pub defeated: BTreeSet<u16>,
    pub loaded: bool,
    pub confirmed: bool,
}

impl WaveState {
    fn valid(&self, resource: &Scriptorium) -> bool {
        let Some(expected) = resource.wave(self.identity.map, self.identity.ordinal) else {
            return false;
        };
        let mut count = BTreeMap::new();
        for (&key, &template) in &self.actors {
            if key == 0 || !expected.contains_key(&template) {
                return false;
            }
            *count.entry(template).or_insert(0u32) += 1;
        }
        &count == expected
            && self
                .defeated
                .iter()
                .all(|key| self.actors.contains_key(key))
            && (!self.confirmed || self.defeated.len() == self.actors.len())
    }
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Visit {
    account: u16,
    character: u16,
    run: u64,
    origin: (u32, u32, u32),
    dungeon: u32,
    waves: Vec<WaveState>,
    started: u64,
    checkpoint: u64,
    cleared: Option<u64>,
    closed: bool,
}

impl Visit {
    /// 只预检原生门槛及拥有足量费用的情况，不扣疲劳、材料，也不生成对象。
    pub fn prepare(resource: &Scriptorium, entry: Entry<'_>, run: u64, now: u64) -> Result<Self> {
        ensure!(
            entry.account.0 != 0
                && entry.character != 0
                && run != 0
                && resource.allows(
                    entry.town,
                    entry.area,
                    entry.selection,
                    entry.level,
                    entry.fame,
                    entry.completed,
                    entry.active
                ),
            "记录室入口、角色、等级、任务或名望不足"
        );
        ensure!(
            matches!(resource.fatigue, FatigueRule::Start { minimum: None, cost }
            if entry.fatigue.is_some_and(|amount| amount >= cost)),
            "记录室入场疲劳不足或未确认"
        );
        ensure!(
            entry
                .material
                .is_some_and(|(id, quantity)| id == resource.ticket.template
                    && quantity >= resource.ticket.quantity),
            "记录室入场材料不足或不符"
        );
        Ok(Self {
            account: entry.account.0,
            character: entry.character,
            run,
            origin: (resource.town, resource.area, resource.gate()),
            dungeon: resource.dungeon,
            waves: Vec::new(),
            started: now,
            checkpoint: now,
            cleared: None,
            closed: false,
        })
    }

    pub fn current_wave(&self) -> Option<WaveIdentity> {
        self.waves.last().map(|state| state.identity)
    }

    pub fn cleared(&self) -> Option<u64> {
        self.cleared
    }

    fn check(&self, resource: &Scriptorium, owner: Owner, now: u64) -> Result<()> {
        ensure!(
            !self.closed
                && owner.run != 0
                && owner.account.0 != 0
                && owner.character != 0
                && (self.account, self.character, self.run)
                    == (owner.account.0, owner.character, owner.run)
                && self.dungeon == resource.dungeon
                && self.origin == (resource.town, resource.area, resource.gate())
                && self.started <= self.checkpoint
                && now >= self.checkpoint,
            "记录室原局、角色、入口或时间不符"
        );
        ensure!(
            self.waves
                .first()
                .is_none_or(|state| state.identity.map == resource.start_map)
                && self
                    .waves
                    .iter()
                    .enumerate()
                    .all(|(index, state)| state.valid(resource)
                        && !self.waves[..index]
                            .iter()
                            .any(|old| old.identity == state.identity)
                        && (index + 1 == self.waves.len() || state.loaded && state.confirmed))
                && self
                    .cleared
                    .is_none_or(|time| (self.started..=self.checkpoint).contains(&time)
                        && self.waves.last().is_some_and(|state| state.identity.map
                            == resource.clear_map
                            && state.confirmed)),
            "记录室原局波次或清场存档不一致"
        );
        Ok(())
    }

    fn check_scene(
        &self,
        resource: &Scriptorium,
        owner: Owner,
        scene: Scene,
        now: u64,
    ) -> Result<()> {
        self.check(resource, owner, now)?;
        ensure!(scene.owner == owner, "记录室场景回执与当前授权原局不符");
        Ok(())
    }

    /// 按独立当前授权原局登记场景已确认的普通波次完整动态对象集合。
    /// 这里不决定新波次的触发或运行顺序。
    pub fn register_wave(
        &mut self,
        resource: &Scriptorium,
        owner: Owner,
        scene: Scene,
        actors: &[Actor],
        now: u64,
    ) -> Result<bool> {
        self.check_scene(resource, owner, scene, now)?;
        ensure!(self.cleared.is_none(), "记录室已确认终点清图");
        let actor_map = actors
            .iter()
            .map(|actor| (actor.key, actor.template))
            .collect::<BTreeMap<_, _>>();
        ensure!(actor_map.len() == actors.len(), "记录室动态对象键重复");
        let state = WaveState {
            identity: scene.wave,
            actors: actor_map,
            defeated: BTreeSet::new(),
            loaded: false,
            confirmed: false,
        };
        ensure!(
            state.valid(resource),
            "记录室动态对象集合与选定普通波次配置不符"
        );
        if let Some(active) = self.waves.last() {
            if active.identity == scene.wave {
                ensure!(
                    active.actors == state.actors,
                    "记录室同一波次对象集合已变化"
                );
                return Ok(false);
            }
            ensure!(
                active.loaded && active.confirmed,
                "记录室原波次尚未加载和确认完成"
            );
        } else {
            ensure!(
                scene.wave.map == resource.start_map,
                "记录室首个普通波次不在原入口图"
            );
        }
        ensure!(
            !self.waves.iter().any(|old| old.identity == scene.wave),
            "记录室已完成旧波次不可重放"
        );
        self.waves.push(state);
        self.checkpoint = now;
        Ok(true)
    }

    fn current(
        &mut self,
        resource: &Scriptorium,
        owner: Owner,
        scene: Scene,
        now: u64,
    ) -> Result<&mut WaveState> {
        self.check_scene(resource, owner, scene, now)?;
        let active = self.waves.last_mut().context("记录室尚未登记当前波次")?;
        ensure!(
            active.identity == scene.wave,
            "记录室回执不属于原局当前地图和波次"
        );
        Ok(active)
    }

    pub fn load(
        &mut self,
        resource: &Scriptorium,
        owner: Owner,
        scene: Scene,
        now: u64,
    ) -> Result<bool> {
        let active = self.current(resource, owner, scene, now)?;
        if active.loaded {
            return Ok(false);
        }
        active.loaded = true;
        self.checkpoint = now;
        Ok(true)
    }

    pub fn defeat(
        &mut self,
        resource: &Scriptorium,
        owner: Owner,
        scene: Scene,
        key: u16,
        now: u64,
    ) -> Result<bool> {
        let active = self.current(resource, owner, scene, now)?;
        ensure!(
            active.loaded && active.actors.contains_key(&key),
            "记录室死亡回执不属于已加载当前对象"
        );
        if !active.defeated.insert(key) {
            return Ok(false);
        }
        self.checkpoint = now;
        Ok(true)
    }

    /// 波次结束必须另有可信消费者确认；普通怪死亡记录不能自行决定下一波和清图。
    pub fn confirm_wave(
        &mut self,
        resource: &Scriptorium,
        owner: Owner,
        scene: Scene,
        now: u64,
    ) -> Result<bool> {
        let active = self.current(resource, owner, scene, now)?;
        ensure!(
            active.loaded && active.defeated.len() == active.actors.len(),
            "记录室波次尚有未确认死亡对象"
        );
        if active.confirmed {
            return Ok(false);
        }
        active.confirmed = true;
        self.checkpoint = now;
        Ok(true)
    }

    /// 只接收专用场景已产生的真实清图事实。末图普通波次完成并不主动产生该事实。
    pub fn confirm_map_clear(
        &mut self,
        resource: &Scriptorium,
        owner: Owner,
        scene: Scene,
        now: u64,
    ) -> Result<bool> {
        let active = self.current(resource, owner, scene, now)?;
        ensure!(
            active.loaded && active.confirmed && active.identity.map == resource.clear_map,
            "记录室未在原终点图确认普通波次和实际清图"
        );
        if self.cleared.is_some() {
            return Ok(false);
        }
        self.cleared = Some(now);
        self.checkpoint = now;
        Ok(true)
    }

    /// 重选后返回原波次的权威对象及状态，只重置本次加载确认，不生成对象。
    pub fn resume(
        &mut self,
        resource: &Scriptorium,
        owner: Owner,
        now: u64,
    ) -> Result<Option<&WaveState>> {
        self.check(resource, owner, now)?;
        if let Some(active) = self.waves.last_mut() {
            active.loaded = false;
        }
        self.checkpoint = now;
        Ok(self.waves.last())
    }

    /// 已确认实际终点清图后关闭离线记录，不产生普通卡片或奖励。
    pub fn leave(
        &mut self,
        resource: &Scriptorium,
        owner: Owner,
        scene: Scene,
        now: u64,
    ) -> Result<()> {
        let active = self.current(resource, owner, scene, now)?;
        ensure!(
            active.loaded && self.cleared.is_some(),
            "记录室尚未确认终点清图"
        );
        self.checkpoint = now;
        self.closed = true;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use resources::{
        dungeons::{DungeonLoader, PvfDungeon, scriptorium::Wave},
        pvf::Archive,
    };

    // 动态键由离线测试代入；业务只接收运行消费者已确认的对象集合。
    fn actors(wave: &Wave) -> Vec<Actor> {
        let mut result = Vec::new();
        for (&template, &quantity) in wave {
            for _ in 0..quantity {
                result.push(Actor {
                    key: (result.len() + 1) as u16,
                    template,
                });
            }
        }
        result
    }

    #[test]
    #[ignore = "需要本版原始资源"]
    fn v50_scriptorium_visit_checks_dynamic_wave_identity_confirmation_and_resume() -> Result<()> {
        let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
        let resource = DungeonLoader::new(&mut archive, None, None).scriptorium(&PvfDungeon {
            id: 100003899,
            town: 184,
            area: 2,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        })?;
        let owner = Owner {
            account: AccountId(1),
            character: 19,
            run: 42,
        };
        let entry = Entry {
            account: owner.account,
            character: owner.character,
            town: 184,
            area: 2,
            selection: 374,
            level: 110,
            fame: 46203,
            fatigue: Some(30),
            material: Some((10354987, 1)),
            completed: &[22581],
            active: &[],
        };
        for invalid in [
            Entry {
                character: 0,
                ..entry
            },
            Entry {
                account: AccountId(0),
                ..entry
            },
            Entry { town: 185, ..entry },
            Entry { area: 1, ..entry },
            Entry {
                selection: 373,
                ..entry
            },
            Entry {
                level: 109,
                ..entry
            },
            Entry {
                fame: 46202,
                ..entry
            },
            Entry {
                completed: &[],
                active: &[22581],
                ..entry
            },
            Entry {
                fatigue: Some(0),
                ..entry
            },
            Entry {
                fatigue: Some(29),
                ..entry
            },
            Entry {
                fatigue: None,
                ..entry
            },
            Entry {
                material: None,
                ..entry
            },
            Entry {
                material: Some((resource.key_object, 1)),
                ..entry
            },
            Entry {
                material: Some((resource.ticket.template, 0)),
                ..entry
            },
        ] {
            assert!(Visit::prepare(&resource, invalid, owner.run, 100).is_err());
        }
        let mut visit = Visit::prepare(&resource, entry, owner.run, 100)?;
        let current_owner = Owner { run: 43, ..owner };
        let mut current_visit = Visit::prepare(&resource, entry, current_owner.run, 100)?;
        let saved = visit.clone();
        assert!(visit.resume(&resource, owner, 100)?.is_none());
        assert_eq!(visit, saved);
        let first = Scene {
            owner,
            wave: WaveIdentity {
                map: resource.start_map,
                ordinal: 0,
            },
        };
        let next = Scene {
            owner,
            wave: WaveIdentity {
                map: resource.start_map,
                ordinal: 1,
            },
        };
        let final_scene = Scene {
            owner,
            wave: WaveIdentity {
                map: resource.clear_map,
                ordinal: 0,
            },
        };
        let first_actors = actors(resource.wave(first.wave.map, first.wave.ordinal).unwrap());
        let current_first = Scene {
            owner: current_owner,
            ..first
        };
        let final_actors = actors(
            resource
                .wave(final_scene.wave.map, final_scene.wave.ordinal)
                .unwrap(),
        );
        let saved = visit.clone();
        let current_saved = current_visit.clone();
        assert!(
            visit
                .register_wave(&resource, current_owner, first, &first_actors, 101)
                .is_err()
        );
        assert!(
            current_visit
                .register_wave(&resource, current_owner, first, &first_actors, 101)
                .is_err()
        );
        assert_eq!(current_visit, current_saved);
        assert!(
            visit
                .register_wave(&resource, owner, final_scene, &final_actors, 101)
                .is_err()
        );
        assert!(
            visit
                .register_wave(&resource, owner, first, &first_actors[..1], 101)
                .is_err()
        );
        let mut duplicate = first_actors.clone();
        duplicate[1].key = duplicate[0].key;
        assert!(
            visit
                .register_wave(&resource, owner, first, &duplicate, 101)
                .is_err()
        );
        let mut wrong = first_actors.clone();
        wrong[0].template = resource.dreamy_no_reward;
        assert!(
            visit
                .register_wave(&resource, owner, first, &wrong, 101)
                .is_err()
        );
        for special in [&resource.ssr, &resource.sssr] {
            assert!(
                visit
                    .register_wave(&resource, owner, first, &actors(special), 101)
                    .is_err()
            );
        }
        assert_eq!(visit, saved);
        assert!(visit.register_wave(&resource, owner, first, &first_actors, 101)?);
        assert!(!visit.register_wave(&resource, owner, first, &first_actors, 101)?);
        let saved = visit.clone();
        assert!(
            visit
                .register_wave(&resource, current_owner, first, &first_actors, 102)
                .is_err()
        );
        assert!(visit.load(&resource, current_owner, first, 102).is_err());
        assert!(
            visit
                .defeat(&resource, owner, first, first_actors[0].key, 102)
                .is_err()
        );
        assert!(
            visit
                .register_wave(
                    &resource,
                    owner,
                    next,
                    &actors(resource.wave(next.wave.map, next.wave.ordinal).unwrap()),
                    102
                )
                .is_err()
        );
        assert_eq!(visit, saved);
        assert!(visit.load(&resource, owner, first, 102)?);
        assert!(!visit.load(&resource, owner, first, 102)?);
        let saved = visit.clone();
        assert!(
            visit
                .defeat(&resource, current_owner, first, first_actors[0].key, 103)
                .is_err()
        );
        assert_eq!(visit, saved);
        assert!(current_visit.register_wave(
            &resource,
            current_owner,
            current_first,
            &first_actors,
            101
        )?);
        assert!(current_visit.load(&resource, current_owner, current_first, 102)?);
        let current_saved = current_visit.clone();
        assert!(
            current_visit
                .defeat(&resource, current_owner, first, first_actors[0].key, 103)
                .is_err()
        );
        assert_eq!(current_visit, current_saved);
        assert!(current_visit.defeat(
            &resource,
            current_owner,
            current_first,
            first_actors[0].key,
            103
        )?);
        assert!(visit.defeat(&resource, owner, first, first_actors[0].key, 103)?);
        assert!(!visit.defeat(&resource, owner, first, first_actors[0].key, 103)?);
        let saved = visit.clone();
        assert!(visit.confirm_wave(&resource, owner, first, 103).is_err());
        assert!(
            visit
                .confirm_map_clear(&resource, owner, first, 103)
                .is_err()
        );
        for invalid in [
            Scene {
                owner: Owner { run: 41, ..owner },
                ..first
            },
            Scene {
                owner: Owner {
                    account: AccountId(2),
                    ..owner
                },
                ..first
            },
            Scene {
                owner: Owner {
                    character: 20,
                    ..owner
                },
                ..first
            },
            Scene {
                wave: WaveIdentity {
                    map: resource.auxiliary_maps[0],
                    ordinal: 0,
                },
                ..first
            },
            next,
        ] {
            assert!(
                visit
                    .defeat(&resource, owner, invalid, first_actors[1].key, 104)
                    .is_err()
            );
        }
        assert_eq!(visit, saved);
        let mut visit: Visit = serde_json::from_str(&serde_json::to_string(&visit)?)?;
        assert!(
            visit
                .resume(&resource, Owner { run: 41, ..owner }, 104)
                .is_err()
        );
        assert_eq!(visit, saved);
        let expected = saved.waves.last().unwrap();
        let restored = visit
            .resume(&resource, owner, 104)?
            .context("缺少原局当前波次")?;
        assert_eq!(restored.identity, expected.identity);
        assert_eq!(restored.actors, expected.actors);
        assert_eq!(restored.defeated, expected.defeated);
        assert_eq!(restored.confirmed, expected.confirmed);
        assert!(!restored.loaded);
        let original_actors = restored
            .actors
            .iter()
            .map(|(&key, &template)| Actor { key, template })
            .collect::<Vec<_>>();
        let saved = visit.clone();
        let mut changed = original_actors.clone();
        changed[0].key = u16::MAX;
        assert!(
            visit
                .register_wave(&resource, owner, first, &changed, 105)
                .is_err()
        );
        assert!(!visit.register_wave(&resource, owner, first, &original_actors, 105)?);
        assert_eq!(visit, saved);
        assert!(
            visit
                .defeat(&resource, owner, first, first_actors[1].key, 105)
                .is_err()
        );
        visit.load(&resource, owner, first, 105)?;
        assert!(!visit.defeat(&resource, owner, first, first_actors[0].key, 106)?);
        for actor in &first_actors[1..] {
            assert!(visit.defeat(&resource, owner, first, actor.key, 106)?);
        }
        let saved = visit.clone();
        assert!(
            visit
                .confirm_wave(&resource, current_owner, first, 107)
                .is_err()
        );
        assert_eq!(visit, saved);
        assert!(visit.confirm_wave(&resource, owner, first, 107)?);
        let saved = visit.clone();
        assert!(!visit.confirm_wave(&resource, owner, first, 108)?);
        assert_eq!(visit, saved);
        assert!(
            visit
                .confirm_map_clear(&resource, owner, first, 107)
                .is_err()
        );
        assert!(visit.cleared().is_none());

        // 场景消费者逐一确认后续普通波次；这里只核对其身份和对象，不触发或选择地图。
        let mut now = 108;
        for floor in &resource.floors {
            for ordinal in 0..floor.waves.len() {
                let scene = Scene {
                    owner,
                    wave: WaveIdentity {
                        map: floor.map,
                        ordinal,
                    },
                };
                if scene.wave == first.wave {
                    continue;
                }
                let dynamic = actors(&floor.waves[ordinal]);
                visit.register_wave(&resource, owner, scene, &dynamic, now)?;
                assert!(
                    visit
                        .register_wave(&resource, owner, first, &first_actors, now)
                        .is_err()
                );
                visit.load(&resource, owner, scene, now)?;
                if visit.waves.len() == 2 {
                    let saved = visit.clone();
                    // 动态对象键值可重复，但此前波的回执不能操作本波对象。
                    assert!(dynamic.iter().any(|actor| actor.key == first_actors[0].key));
                    assert!(
                        visit
                            .defeat(&resource, owner, first, first_actors[0].key, now)
                            .is_err()
                    );
                    assert_eq!(visit, saved);
                }
                for actor in dynamic {
                    visit.defeat(&resource, owner, scene, actor.key, now + 1)?;
                }
                visit.confirm_wave(&resource, owner, scene, now + 2)?;
                assert!(visit.cleared().is_none());
                if visit.waves.len() == 2 {
                    let original = visit.clone();
                    assert!(original.waves[0].loaded && original.waves[0].confirmed);
                    let mut invalid = original.clone();
                    invalid.waves[0].loaded = false;
                    let mut invalid: Visit =
                        serde_json::from_str(&serde_json::to_string(&invalid)?)?;
                    let saved = invalid.clone();
                    assert!(invalid.resume(&resource, owner, now + 2).is_err());
                    assert_eq!(invalid, saved);

                    // 仅当前末波在确认后断开时允许暂时卸载。
                    let resumed = visit.resume(&resource, owner, now + 2)?.unwrap();
                    assert!(!resumed.loaded && resumed.confirmed);
                    assert_eq!(resumed.actors, original.waves[1].actors);
                    assert_eq!(resumed.defeated, original.waves[1].defeated);
                    visit = serde_json::from_str(&serde_json::to_string(&visit)?)?;
                    let resumed = visit.resume(&resource, owner, now + 2)?.unwrap();
                    assert!(!resumed.loaded && resumed.confirmed);
                    assert_eq!(resumed.identity, scene.wave);
                    assert!(visit.load(&resource, owner, scene, now + 2)?);
                    assert_eq!(visit, original);
                }
                now += 3;
            }
        }
        let current = Scene {
            owner,
            wave: visit.current_wave().unwrap(),
        };
        let saved = visit.clone();
        assert_eq!(current.wave.map, resource.clear_map);
        assert!(visit.leave(&resource, owner, current, now).is_err());
        assert!(
            visit
                .confirm_map_clear(&resource, current_owner, current, now)
                .is_err()
        );
        assert_eq!(visit, saved);
        assert!(visit.confirm_map_clear(&resource, owner, current, now)?);
        let saved = visit.clone();
        assert!(!visit.confirm_map_clear(&resource, owner, current, now + 1)?);
        assert!(
            visit
                .leave(&resource, current_owner, current, now + 1)
                .is_err()
        );
        assert_eq!(visit, saved);
        assert_eq!(visit.cleared(), Some(now));
        let mut invalid = visit.clone();
        invalid.waves.last_mut().unwrap().defeated.clear();
        let saved = invalid.clone();
        assert!(invalid.resume(&resource, owner, now + 2).is_err());
        assert_eq!(invalid, saved);
        let mut visit: Visit = serde_json::from_str(&serde_json::to_string(&visit)?)?;
        let expected = visit.waves.last().unwrap().clone();
        let resumed = visit.resume(&resource, owner, now + 2)?.unwrap();
        assert_eq!(resumed.identity, expected.identity);
        assert_eq!(resumed.actors, expected.actors);
        assert_eq!(resumed.defeated, expected.defeated);
        assert!(!resumed.loaded && resumed.confirmed);
        let saved = visit.clone();
        assert!(
            visit
                .confirm_map_clear(&resource, owner, current, now + 2)
                .is_err()
        );
        assert_eq!(visit, saved);
        visit.load(&resource, owner, current, now + 3)?;
        assert_eq!(visit.cleared(), Some(now));
        let saved = visit.clone();
        assert!(!visit.confirm_map_clear(&resource, owner, current, now + 3)?);
        assert_eq!(visit, saved);
        visit.leave(&resource, owner, current, now + 4)?;
        assert!(visit.resume(&resource, owner, now + 5).is_err());
        assert!(
            visit
                .confirm_map_clear(&resource, owner, current, now + 5)
                .is_err()
        );
        Ok(())
    }
}
