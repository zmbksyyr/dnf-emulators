//! 高级入口复核所需的现有通用战局保护回归，使用合成数据。
use super::super::*;

#[test]
fn white_cloud_shared_run_rejects_duplicate_and_stale_objects_on_revisit() -> Result<()> {
    let dungeon = SoloDungeon::parse(
        br#"{"id":17,"town":1,"area":0,"allow_backtracking":true,"rooms":[
            {"cell":[0,0],"map":100,"monsters":[
                {"ordinal":0,"template":12,"level":1},
                {"ordinal":1,"template":12,"level":1}]},
            {"cell":[1,0],"map":101},
            {"cell":[2,0],"map":102,"monsters":[
                {"ordinal":0,"template":13,"level":1,"boss":true}]}]}"#,
        &resources::items::ItemCatalog::default(),
    )?;
    let mut run = Run::new(100, 10, &dungeon);
    let keys = run.keys().to_vec();
    assert_ne!(keys[0], keys[1]);
    assert!(run.kill(&dungeon, keys[0], 11, false, false).is_err());
    assert!(run.confirm_loaded());
    let other = Run::new(500, 11, &dungeon);
    assert!(!keys.contains(&other.keys()[0]));
    assert!(
        run.kill(&dungeon, other.keys()[0], 11, false, false)
            .is_err()
    );

    assert!(
        !run.kill(&dungeon, keys[0], 12, false, false)?
            .unwrap()
            .cleared
    );
    let after_first = run.clone();
    assert!(run.kill(&dungeon, keys[0], 13, false, false)?.is_none());
    assert_eq!(run, after_first);
    assert!(!run.defeated_actor(keys[1]));
    assert!(run.walk(&dungeon, [1, 0]).is_err());
    assert!(
        !run.kill(&dungeon, keys[1], 14, false, false)?
            .unwrap()
            .cleared
    );
    assert!(run.settle(&dungeon).is_err());

    run.walk(&dungeon, [1, 0])?;
    assert!(run.confirm_loaded());
    assert!(run.kill(&dungeon, keys[0], 15, false, false).is_err());
    run.walk(&dungeon, [0, 0])?;
    let mut run: Run = serde_json::from_slice(&serde_json::to_vec(&run)?)?;
    run.resume(&dungeon, 16)?;
    assert!(!run.loaded);
    assert!(run.confirm_loaded());
    assert_eq!(run.keys(), keys.as_slice());
    for key in keys {
        assert!(run.defeated_actor(key));
        assert!(run.kill(&dungeon, key, 17, false, false)?.is_none());
    }

    run.walk(&dungeon, [1, 0])?;
    assert!(run.confirm_loaded());
    run.walk(&dungeon, [2, 0])?;
    assert!(run.confirm_loaded());
    assert!(run.settle(&dungeon).is_err());
    let boss = run.keys()[0];
    assert!(run.kill(&dungeon, boss, 18, false, false)?.unwrap().cleared);
    let before = run.clone();
    assert_eq!(run.settle(&dungeon)?, 18);
    before.require_new_settlement(&run)?;
    assert!(run.kill(&dungeon, boss, 19, false, false)?.is_none());
    assert!(run.require_new_settlement(&run).is_err());
    Ok(())
}

use super::{Battle, DeathReport, Defeated, DynamicActor, DynamicReport, Progress, RecordedDeath};
use resources::{dungeons::DungeonLoader, pvf::Archive};

#[test]
#[ignore = "需要本版原始资源"]
fn v50_white_cloud_keeps_progress_on_original_battle_and_requires_real_boss() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for (difficulty, score, required) in [(0, 190, 3usize), (1, 165, 4), (2, 150, 5)] {
        let rule = loader.white_cloud_objectives(difficulty)?;
        let battle = Battle {
            run: 201,
            character: 7,
            dungeon: 100003312,
            difficulty,
            members: 1,
        };
        let mut progress = Progress::start(&rule, battle)?;
        let event = |template: u32| {
            let t = &rule.targets[&template];
            Defeated {
                map: t.map,
                ordinal: t.ordinal,
            }
        };
        let boss = event(109015745);
        let intrusion = event(109015770);
        let first = event(109015750);
        let report = |target| DeathReport {
            source: battle,
            target,
        };
        let initial = progress.clone();
        for invalid in [
            Battle { run: 202, ..battle },
            Battle {
                character: 9,
                ..battle
            },
            Battle {
                difficulty: (difficulty + 1) % 3,
                ..battle
            },
            Battle {
                members: 0,
                ..battle
            },
            Battle {
                members: 2,
                ..battle
            },
            Battle {
                dungeon: 100003942,
                ..battle
            },
        ] {
            assert!(progress.defeat(&rule, invalid, report(first)).is_err());
            assert!(
                progress
                    .defeat(
                        &rule,
                        battle,
                        DeathReport {
                            source: invalid,
                            target: first
                        }
                    )
                    .is_err()
            );
            assert_eq!(progress, initial);
        }

        // 固定对象的地图和序号在两局中相同，回执仍属于最初确认死亡的那一局。
        let current = Battle { run: 202, ..battle };
        let old_report = report(first);
        let mut old = progress.clone();
        assert!(old.defeat(&rule, battle, old_report)?);
        let old_saved = old.clone();
        let legacy = serde_json::to_value(&old_saved)?;
        assert!(legacy.get("dynamic").is_none());
        assert_eq!(legacy["defeated"][0], serde_json::to_value(first)?);
        let old_readback: Progress = serde_json::from_value(legacy)?;
        old_readback.validate(&rule, battle)?;
        assert_eq!(old_readback, old_saved);
        assert!(old.defeat(&rule, current, old_report).is_err());
        assert_eq!(old, old_saved);
        let mut fresh = Progress::start(&rule, current)?;
        let fresh_saved = fresh.clone();
        assert!(fresh.defeat(&rule, current, old_report).is_err());
        assert_eq!(fresh, fresh_saved);
        let current_report = DeathReport {
            source: current,
            target: first,
        };
        assert!(fresh.defeat(&rule, current, current_report)?);
        assert_eq!(fresh.gauge(), score);
        let fresh_saved = fresh.clone();
        fresh = serde_json::from_slice(&serde_json::to_vec(&fresh)?)?;
        fresh.validate(&rule, current)?;
        assert!(fresh.defeat(&rule, current, old_report).is_err());
        assert!(!fresh.defeat(&rule, current, current_report)?);
        assert_eq!(fresh, fresh_saved);

        for invalid in [
            boss,
            intrusion,
            Defeated {
                map: 100008767,
                ordinal: 0,
            },
            Defeated {
                ordinal: u32::MAX,
                ..first
            },
        ] {
            assert!(progress.defeat(&rule, battle, report(invalid)).is_err());
        }
        // 同一房间的附属对象不在固定目标组内。
        let named = event(109015765);
        assert_eq!(named.map, 100008771);
        let mut same_room = progress.clone();
        assert!(
            same_room
                .defeat(
                    &rule,
                    battle,
                    report(Defeated {
                        ordinal: 1 - named.ordinal,
                        ..named
                    })
                )
                .is_err()
        );
        assert_eq!(same_room, progress);
        assert!(same_room.defeat(&rule, battle, report(named))?);
        assert!(
            Progress::start(
                &rule,
                Battle {
                    members: 5,
                    ..battle
                }
            )
            .is_err()
        );
        assert_eq!(progress.gauge(), 0);
        for (n, template) in [109015750, 109015755, 109015760, 109015765, 109015770]
            .into_iter()
            .take(required)
            .enumerate()
        {
            assert!(progress.defeat(&rule, battle, report(event(template)))?);
            assert_eq!(progress.gauge(), (n as u32 + 1) * score);
            assert!(!progress.cleared());
            let previous = progress.clone();
            assert!(!progress.defeat(&rule, battle, report(event(template)))?);
            assert_eq!(previous, progress);
            progress = serde_json::from_slice(&serde_json::to_vec(&progress)?)?;
            progress.validate(&rule, battle)?;
            let mut early = progress.clone();
            early.cleared = true;
            assert!(early.validate(&rule, battle).is_err());
            let mut wrong = progress.clone();
            wrong.gauge = 0;
            assert!(wrong.validate(&rule, battle).is_err());
            if n + 1 < required {
                assert!(progress.defeat(&rule, battle, report(boss)).is_err());
            }
        }
        let mut repeated = progress.clone();
        repeated.defeated.push(RecordedDeath::Fixed(first));
        assert!(repeated.validate(&rule, battle).is_err());
        assert_eq!(progress.gauge(), rule.maximum);
        let full = progress.clone();
        assert!(
            progress
                .defeat(
                    &rule,
                    battle,
                    DeathReport {
                        source: current,
                        target: boss
                    }
                )
                .is_err()
        );
        assert_eq!(progress, full);
        let mut alternate = progress.clone();
        alternate.defeated.swap(0, 1);
        alternate.validate(&rule, battle)?;
        if required < 5 {
            assert!(alternate.defeat(&rule, battle, report(intrusion))?);
            assert!(!alternate.defeat(&rule, battle, report(intrusion))?);
            assert_eq!(alternate.gauge(), rule.maximum);
            assert!(!alternate.cleared());
        }
        let mut premature = alternate.clone();
        let end = premature.defeated.len() - 1;
        premature.defeated.swap(0, end);
        assert!(premature.validate(&rule, battle).is_err());
        assert!(progress.defeat(&rule, battle, report(boss))?);
        assert!(progress.cleared());
        let after = progress.clone();
        assert!(!progress.defeat(&rule, battle, report(boss))?);
        assert!(
            progress
                .defeat(
                    &rule,
                    battle,
                    DeathReport {
                        source: current,
                        target: boss
                    }
                )
                .is_err()
        );
        if required < 5 {
            assert!(progress.defeat(&rule, battle, report(intrusion)).is_err());
        }
        assert_eq!(progress, after);
        progress.validate(&rule, battle)?;
        let mut reordered = after.clone();
        reordered.defeated.swap(0, required);
        assert!(reordered.validate(&rule, battle).is_err());
        let other = loader.white_cloud_objectives((difficulty + 1) % 3)?;
        assert!(progress.validate(&other, battle).is_err());
        for members in 2..=4 {
            let group = Battle { members, ..battle };
            let mut replay = Progress::start(&rule, group)?;
            for &death in &after.defeated {
                let RecordedDeath::Fixed(death) = death else {
                    panic!("固定目标回归意外出现动态死亡")
                };
                assert!(replay.defeat(
                    &rule,
                    group,
                    DeathReport {
                        source: group,
                        target: death
                    }
                )?);
            }
            assert!(replay.cleared());
            assert_eq!(replay.gauge(), rule.maximum);
            replay.validate(&rule, group)?;
            assert!(replay.validate(&rule, battle).is_err());
        }
    }
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_white_cloud_central_dynamic_objects_keep_original_identity_and_party_scores() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for difficulty in 0..3 {
        let rule = loader.white_cloud_objectives(difficulty)?;
        let template = *rule.normal.templates.first().unwrap();
        let changed_template = *rule.normal.templates.last().unwrap();
        for (members, points) in [(1, 4), (2, 3), (3, 3), (4, 2)] {
            let battle = Battle {
                run: 101,
                character: 7,
                dungeon: rule.entrance.dungeon,
                difficulty,
                members,
            };
            let current = Battle { run: 102, ..battle };
            let actor = DynamicActor {
                instance: 1,
                map: rule.normal.map,
                template,
            };
            let report = DynamicReport {
                source: battle,
                actor,
            };
            let mut progress = Progress::start(&rule, battle)?;
            let saved = progress.clone();
            assert!(progress.defeat_dynamic(&rule, battle, report).is_err());
            for invalid in [
                DynamicReport {
                    source: current,
                    ..report
                },
                DynamicReport {
                    source: Battle {
                        difficulty: (difficulty + 1) % 3,
                        ..battle
                    },
                    ..report
                },
                DynamicReport {
                    actor: DynamicActor {
                        instance: 0,
                        ..actor
                    },
                    ..report
                },
                DynamicReport {
                    actor: DynamicActor {
                        map: rule.targets.values().next().unwrap().map,
                        ..actor
                    },
                    ..report
                },
                DynamicReport {
                    actor: DynamicActor {
                        template: *rule.targets.keys().next().unwrap(),
                        ..actor
                    },
                    ..report
                },
            ] {
                assert!(progress.register_dynamic(&rule, battle, invalid).is_err());
            }
            assert!(progress.register_dynamic(&rule, current, report).is_err());
            assert_eq!(progress, saved);
            assert!(progress.register_dynamic(&rule, battle, report)?);
            let saved = progress.clone();
            assert!(!progress.register_dynamic(&rule, battle, report)?);
            let changed = DynamicReport {
                actor: DynamicActor {
                    template: changed_template,
                    ..actor
                },
                ..report
            };
            assert!(progress.register_dynamic(&rule, battle, changed).is_err());
            assert!(progress.defeat_dynamic(&rule, battle, changed).is_err());
            assert_eq!(progress, saved);
            assert!(progress.defeat_dynamic(&rule, battle, report)?);
            assert_eq!(progress.gauge(), points);
            let second = DynamicReport {
                actor: DynamicActor {
                    instance: 2,
                    ..actor
                },
                ..report
            };
            assert!(progress.register_dynamic(&rule, battle, second)?);
            assert!(progress.defeat_dynamic(&rule, battle, second)?);
            assert_eq!(progress.gauge(), points * 2);
            let saved = progress.clone();
            progress = serde_json::from_slice(&serde_json::to_vec(&progress)?)?;
            progress.validate(&rule, battle)?;
            assert!(!progress.register_dynamic(&rule, battle, report)?);
            assert!(!progress.defeat_dynamic(&rule, battle, report)?);
            assert!(progress.defeat_dynamic(&rule, current, report).is_err());
            assert_eq!(progress, saved);
            let mut new = Progress::start(&rule, current)?;
            let current_report = DynamicReport {
                source: current,
                ..report
            };
            assert!(new.register_dynamic(&rule, current, current_report)?);
            let saved = new.clone();
            assert!(new.defeat_dynamic(&rule, current, report).is_err());
            assert_eq!(new, saved);
            assert!(new.defeat_dynamic(&rule, current, current_report)?);
            assert_eq!(new.gauge(), points);
        }
    }

    // 真实动态分数可以打开既有固定目标门槛，但满进度不可自行结束原局。
    let rule = loader.white_cloud_objectives(0)?;
    let battle = Battle {
        run: 103,
        character: 7,
        dungeon: rule.entrance.dungeon,
        difficulty: 0,
        members: 1,
    };
    let mut progress = Progress::start(&rule, battle)?;
    let report = |instance| DynamicReport {
        source: battle,
        actor: DynamicActor {
            instance,
            map: rule.normal.map,
            template: *rule.normal.templates.first().unwrap(),
        },
    };
    let fixed = |template| {
        let target = rule.targets[&template];
        DeathReport {
            source: battle,
            target: Defeated {
                map: target.map,
                ordinal: target.ordinal,
            },
        }
    };
    let intrusion = fixed(109015770);
    let boss = fixed(109015745);
    for instance in 1..=48 {
        assert!(progress.register_dynamic(&rule, battle, report(instance))?);
        assert!(progress.defeat_dynamic(&rule, battle, report(instance))?);
        if instance == 47 {
            assert_eq!(progress.gauge(), 188);
            let saved = progress.clone();
            assert!(progress.defeat(&rule, battle, intrusion).is_err());
            assert_eq!(progress, saved);
        }
    }
    assert_eq!(progress.gauge(), 192);
    assert!(progress.defeat(&rule, battle, intrusion)?);
    let mut premature = progress.clone();
    premature.defeated.swap(0, 48);
    assert!(premature.validate(&rule, battle).is_err());
    let mut wrong = progress.clone();
    wrong.dynamic.remove(&1);
    assert!(wrong.validate(&rule, battle).is_err());
    let mut repeated = progress.clone();
    repeated
        .defeated
        .push(RecordedDeath::Dynamic(report(1).actor));
    assert!(repeated.validate(&rule, battle).is_err());
    let saved = progress.clone();
    assert!(progress.defeat(&rule, battle, boss).is_err());
    assert_eq!(progress, saved);
    let mut progress: Progress = serde_json::from_slice(&serde_json::to_vec(&progress)?)?;
    progress.validate(&rule, battle)?;
    assert_eq!(progress, saved);
    assert!(progress.defeat(&rule, battle, fixed(109015750))?);
    assert_eq!(progress.gauge(), rule.maximum);
    assert!(!progress.cleared());
    assert!(progress.defeat(&rule, battle, boss)?);
    let saved = progress.clone();
    assert!(progress.cleared());
    assert!(!progress.register_dynamic(&rule, battle, report(1))?);
    assert!(!progress.defeat_dynamic(&rule, battle, report(1))?);
    assert!(
        progress
            .register_dynamic(&rule, battle, report(49))
            .is_err()
    );
    assert_eq!(progress, saved);
    progress.validate(&rule, battle)?;
    Ok(())
}
