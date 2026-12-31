use super::*;

fn source(id: u32, maze: u8) -> PvfDungeon {
    PvfDungeon {
        id,
        maze,
        town: 162,
        area: 1,
        selection: 0,
        drops: Default::default(),
        clear_experience: None,
    }
}

#[test]
fn storm_weekly_limits_preserve_inline_counts_and_reject_duplicates() -> Result<()> {
    let rows = "[dungeon index] 123 // [dungeon index] 456\n[max charac count]\n7\n/* ignored */ [max reward count] 2";
    assert_eq!(Guide::weekly_limits(rows)?, (123, 7, 2));
    assert_eq!(Guide::weekly_limits(&format!("{rows}\0"))?, (123, 7, 2));
    assert!(Guide::weekly_limits(&rows.replace("123", "1\u{0}23")).is_err());
    assert!(Guide::weekly_limits(&format!("{rows}\n[max reward count] 1")).is_err());
    assert!(Guide::weekly_limits(&rows.replace("count] 2", "count] 0")).is_err());
    assert!(Guide::weekly_limits(&rows.replace("count] 2", "count] 2 3")).is_err());
    assert!(Guide::weekly_limits(&rows.replace("*/", "")).is_err());
    Ok(())
}

#[test]
fn storm_entrance_variable_fame_ignores_static_rows() -> Result<()> {
    let root = 400002192;
    let id = 400002193;
    let fame = BTreeMap::from([(id, Some([Some(1); 5]))]);
    let fields = [("[variable fame dungeon]", &[][..])];
    assert_eq!(storm_fame(&fields, CASTLE, root, id, 1, &fame)?, (None, true));
    assert_eq!(storm_fame(&[], CASTLE, root, id, 1, &fame)?, (Some(1), false));
    Ok(())
}

#[test]
#[ignore = "需要原始资源"]
fn storm_entrance_native_regions_roots_difficulty_and_fame() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let entries = DungeonLoader::new(&mut archive, None, None).storm_entrances()?;
    let cases = [
        (100003221, 0, 100003221, Some(11914)),
        (100003221, 1, 100003220, Some(25407)),
        (100003221, 2, 100003294, Some(30998)),
        (100003295, 0, 100003295, Some(0)),
        (100003295, 1, 100003296, Some(25407)),
        (100003295, 2, 100003297, Some(30998)),
        (400002192, 0, 400002192, Some(42821)),
        (400002192, 1, 400002193, None),
    ];
    for (town, area, gate, quest) in [(162, 1, 340, 13488), (174, 1, 350, 21115), (78, 0, 350, 12122)] {
        for (root, difficulty, id, fame) in cases {
            let entry = entries.iter().find(|entry| {
                entry.town == town && entry.area == area
                    && (entry.root, entry.difficulty) == (root, difficulty)
            }).expect("缺少风暴原生门区档位");
            assert_eq!((entry.dungeon, entry.gate(), entry.minimum_level, entry.minimum_fame),
                (id, gate, 110, fame));
            assert_eq!(entry.variable_fame, id == 400002193);
            assert!(entry.completion_quest_ids().any(|id| id == quest));
            assert!(entry.matches_selection(town, area, 0, root, difficulty));
            assert!(entry.matches_selection(town, area, gate, id, difficulty));
            assert!(!entry.matches_selection(town, area, gate + 1, id, difficulty));
            assert!(!entry.matches_selection(town, area + 1, gate, id, difficulty));
            assert!(!entry.matches_selection(town, area, gate, id, difficulty + 1));
            assert_eq!(entry.qualification(110, &[], &[], u32::MAX), None);
            assert_eq!(entry.qualification(109, &[quest], &[], u32::MAX), None);
            let expected = if fame.is_some() {
                Qualification::RoleRequirementsMet
            } else {
                Qualification::CurrentFameRequired
            };
            assert_eq!(entry.qualification(110, &[quest], &[], fame.unwrap_or(u32::MAX)), Some(expected));
            if let Some(minimum @ 1..) = fame {
                assert_eq!(entry.qualification(110, &[quest], &[], minimum - 1), None);
            }
        }
    }
    assert_eq!(entries.len(), 24);
    for (wrong, difficulty) in [(100003220, 0), (100003294, 1), (100003296, 0), (400002193, 0)] {
        assert!(!entries.iter().any(|entry| entry.matches_selection(162, 1, 340, wrong, difficulty)));
    }
    Ok(())
}

#[test]
fn storm_castle_uses_each_guide_entry_and_rejects_conflicts() -> Result<()> {
    let token = |value| Token {
        kind: 0,
        value,
        text: None,
    };
    let header: Fields<'_> = &[(
        "[difficulty another dungeon]",
        &[token(15), token(16), token(0)],
    )];
    let fields: Fields<'_> = &[("[minimum required level]", &[token(95)])];
    let rows = "[contents guide info]
        [open condition level] 95
        [dungeon index] 15
        [guide dungeon index] 15
        [using diff control] 1
        [using custom diff] 0
        [custom diff dot info] 2 0
        [text info]
        0 `level` 95 100 2 `dungeon limit fame` 15 4 `room fatigue` 3
        [/text info]
        [/contents guide info]
        [link contents guide info]
        [open condition level] 95
        [dungeon index] 16
        [guide dungeon index] 16
        [using diff control] 1
        [using custom diff] 1
        [custom diff dot info] 2 1
        [text info]
        0 `level` 95 100 4 `room fatigue` 7 2 `dungeon limit fame` 16
        [/text info]
        [recommend fame value] 123
        [/link contents guide info]";
    assert_eq!(castle::room_cost(rows, 15, 0, header, fields)?, 3);
    let read = |text: &str| castle::room_cost(text, 16, 1, header, fields);
    assert_eq!(read(rows)?, 7);
    assert!(read(&format!("{rows}\n{rows}")).is_err());
    for (from, to) in [
        ("[guide dungeon index] 16", "[guide dungeon index] 15"),
        ("[open condition level] 95", "[open condition level] 94"),
        ("[custom diff dot info] 2 1", "[custom diff dot info] 2 0"),
        ("[using custom diff] 1", "[using custom diff] 0"),
        ("`level` 95 100", "`level` 95 94"),
        ("`dungeon limit fame` 16", "`dungeon limit fame` 15"),
        ("[/text info]", "[other]\n[/text info]"),
        ("4 `room fatigue` 7", ""),
        ("`room fatigue` 7", "`room fatigue` 0"),
        ("`room fatigue` 7", "`room fatigue` 65536"),
        ("`room fatigue` 7", "`room fatigue` 7 3 `room fatigue` 1"),
    ] {
        assert!(read(&rows.replace(from, to)).is_err(), "{to}");
    }
    let conflicting = [fields[0], ("[use fatigue only start dungeon]", &[][..])];
    assert!(castle::room_cost(rows, 16, 1, header, &conflicting).is_err());
    Ok(())
}

#[test]
fn storm_rejects_disabled_and_ambiguous_difficulty_mappings() -> Result<()> {
    let numbers = |values: &[i32]| {
        values
            .iter()
            .map(|&value| Token {
                kind: 0,
                value,
                text: None,
            })
            .collect::<Vec<_>>()
    };
    let levels = numbers(&[1, 1, 0]);
    let mapping = numbers(&[10, 20, 0]);
    let table = [
        ("[difficulty level]", levels.as_slice()),
        ("[difficulty another dungeon]", mapping.as_slice()),
    ];
    assert_eq!(destination(&table, 10, 1)?, 20);
    assert!(destination(&table, 20, 1).is_err());
    assert!(destination(&table, 10, 2).is_err());
    assert!(destination(&table, 10, 3).is_err());
    for invalid in [&[10, 10, 0][..], &[10, 20, 30], &[10, 20]] {
        let row = numbers(invalid);
        assert!(destination(&[table[0], ("[difficulty another dungeon]", &row)], 10, 0).is_err());
    }
    let designated = numbers(&[1]);
    let child = [
        table[0],
        ("[designate dungeon difficulty]", designated.as_slice()),
    ];
    check_difficulty(&child, CASTLE, true, 1)?;
    assert!(check_difficulty(&child, CASTLE, true, 0).is_err());
    assert!(check_difficulty(&child[..1], CASTLE, true, 2).is_err());
    Ok(())
}

#[test]
fn storm_drop_group_keeps_other_sections_and_rejects_invalid_slots() -> Result<()> {
    let n = |value| Token {
        kind: 0,
        value,
        text: None,
    };
    let rows: Fields<'_> = &[
        ("[maze info]", &[]),
        ("[difficulty dropitem group list]", &[]),
        ("[group info]", &[]),
        ("[item index]", &[n(15)]),
        ("[normal group index]", &[n(1), n(8)]),
        ("[/group info]", &[]),
        ("[group info]", &[]),
        ("[item index]", &[n(16)]),
        ("[normal group index]", &[n(1), n(9)]),
        ("[/group info]", &[]),
        ("[/difficulty dropitem group list]", &[]),
        ("[disable exp]", &[]),
    ];
    let mut selected = rows.to_vec();
    select_drop_group(&mut selected, 1)?;
    assert_eq!(selected, [&rows[..2], &rows[6..]].concat());
    assert!(select_drop_group(&mut rows.to_vec(), 2).is_err());
    for i in [1, 5, 7, 8, 9, 10] {
        let mut invalid = rows.to_vec();
        invalid.remove(i);
        let unchanged = invalid.clone();
        assert!(select_drop_group(&mut invalid, 1).is_err());
        assert_eq!(invalid, unchanged);
    }
    Ok(())
}

fn assert_storm_drops(fields: Fields<'_>, id: u32, difficulty: u8) -> Result<()> {
    let (count, expected): (usize, &[i32]) = match id {
        100003221 => (3, &[2, 10900, 21030, 2, 10011, 9001]),
        100003220 => (2, &[2, 10900, 21030, 3, 10012, 1011, 1221]),
        100003294 => (3, &[2, 10900, 21030, 3, 10013, 1011, 1221]),
        100003295 => (3, &[2, 10900, 21030, 5, 10014, 10015, 10024, 10021, 11085]),
        100003296 => (
            2,
            &[2, 10900, 21030, 6, 10016, 10017, 10025, 10026, 10022, 11085],
        ),
        100003297 => (
            3,
            &[2, 10900, 21030, 6, 10018, 10019, 10025, 10026, 10023, 11085],
        ),
        400002192 => (2, &[7, 10046, 20007, 20010, 20044, 80020, 80021, 80022]),
        400002193 => (
            2,
            &[
                1, 10047, 1, 10045, 6, 10046, 10043, 10044, 10023, 80021, 80022,
            ],
        ),
        _ => unreachable!(),
    };
    assert_eq!(
        fields.iter().filter(|(k, _)| *k == "[group info]").count(),
        count
    );
    let mut selected = fields.to_vec();
    select_drop_group(&mut selected, difficulty)?;
    assert_eq!(
        values(&selected, "[normal group index]")?
            .iter()
            .map(|v| v.value)
            .collect::<Vec<_>>(),
        expected
    );
    Ok(())
}

fn assert_storm_layout(d: &SoloDungeon, maze: Fields<'_>) -> Result<()> {
    let [w, h] = pair(values(maze, "[size]")?).unwrap();
    let exits = door_grid(values(maze, "[greed]")?, w, h)?;
    assert_eq!(Some(d.rooms[0].cell), pair(values(maze, "[start map]")?));
    let last = d.rooms.last().unwrap();
    assert_eq!(Some(last.cell), pair(values(maze, "[boss map]")?));
    assert_eq!(last.enemies().filter(|m| m.boss).count(), 1);
    let (maps, tail) = values(maze, "[map specification]")?.as_chunks::<4>();
    assert!(tail.is_empty());
    assert_eq!(maps.len(), d.rooms.len());
    for [kind, x, y, map] in maps {
        let cell = coordinates(x, y).unwrap();
        let room = d.rooms.iter().find(|r| r.cell == cell).unwrap();
        assert_eq!(positive(map), Some(room.map));
        assert_eq!(word(kind) == Some("boss"), cell == last.cell);
        let offset = usize::from(cell[1]) * usize::from(w) + usize::from(cell[0]);
        assert_eq!(room.exits, Some(exits[offset]));
    }
    Ok(())
}

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_routes_use_native_entrances_difficulty_and_tickets() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let guide = Guide::load(&mut archive)?;
    assert_eq!(
        (guide.weekly, guide.characters, guide.rewards),
        (100003221, 10, 1)
    );
    assert_eq!(guide.tickets.stones, BTreeSet::from([10327283, 10334795]));
    assert_eq!(guide.tickets.passes.len(), 23);
    assert_eq!(
        guide.tickets.permanent,
        BTreeSet::from([10327283, 10334795, 10348584, 10348586, 10348587])
    );
    let stackables = archive.shared_list("list/stackable.lst")?;
    for &id in guide
        .tickets
        .stones
        .iter()
        .chain(guide.tickets.passes.keys())
    {
        let tokens = archive.read_tokens(&resource_path("stackable", &stackables[&(id as i32)]))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        assert!(
            matches!(values(&fields, "[stackable type]")?, [name,sub] if word(name) == Some("[material]") && sub.kind == 0 && sub.value == 0),
            "风暴入场物品 {id}"
        );
    }
    assert_eq!(
        guide.tickets.passes[&10338768],
        Pass {
            quantity: 1,
            consumable: false,
            free_fatigue: true
        }
    );
    assert_eq!(
        guide.tickets.passes[&10338765],
        Pass {
            quantity: 1,
            consumable: true,
            free_fatigue: false
        }
    );
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for id in [
        100003294, 100003295, 100003296, 100003297, 400002192, 400002193,
    ] {
        assert!(loader.configured(&source(id, 0), &mut items).is_err());
    }
    let list = loader.archive().shared_list("list/dungeon.lst")?;
    for (root, difficulty, id, mazes, rooms, fame) in [
        (100003221, 0, 100003221, 1, 9, Some(11914)),
        (100003221, 1, 100003220, 1, 9, Some(25407)),
        (100003221, 2, 100003294, 1, 9, Some(30998)),
        (100003295, 0, 100003295, 24, 4, Some(0)),
        (100003295, 1, 100003296, 24, 4, Some(25407)),
        (100003295, 2, 100003297, 24, 4, Some(30998)),
        (400002192, 0, 400002192, 3, 12, Some(42821)),
        (400002192, 1, 400002193, 3, 12, None),
    ] {
        let data = loader.archive().read_tokens(&list[&(id as i32)])?;
        let fields = sections(&data).collect::<Vec<_>>();
        assert_storm_drops(&fields, id, difficulty)?;
        let layouts = fields
            .split(|(tag, _)| *tag == "[maze info]")
            .skip(1)
            .collect::<Vec<_>>();
        assert_eq!(layouts.len(), mazes);
        for (maze, layout) in layouts.into_iter().enumerate() {
            let maze = u8::try_from(maze)?;
            let d = loader
                .storm(&guide, &source(root, maze), difficulty, &mut items)
                .with_context(|| format!("风暴 {id}/{maze}"))?;
            assert_eq!(
                (d.id, d.maze, d.rooms.len(), d.minimum_level),
                (id, maze, rooms, 110)
            );
            assert_storm_layout(&d, layout)?;
            let r = d.storm().unwrap();
            assert_eq!(r.variable_fame, id == 400002193);
            assert_eq!(r.stage.pathgate_objects.len(), 10);
            assert!(
                r.stage
                    .pathgate_objects
                    .iter()
                    .copied()
                    .map(Some)
                    .eq(values(&fields, "[pathgate object]")?.iter().map(positive))
            );
            assert_eq!(
                r.stage.keep_on_move,
                matches!(r.mode, Mode::Castle).then_some(stage::KeepState {
                    character_death: false,
                    buff_and_summons: false,
                    hp_mp: false,
                    skill_cooltime: false,
                    skill_use_count: false,
                })
            );
            assert_eq!(
                r.stage.clear_result,
                matches!(r.mode, Mode::Daily { .. }).then_some(stage::ClearResult {
                    reward_card: false,
                    result_board: false,
                })
            );
            assert_eq!(
                r.stage.disable_clear_reward,
                matches!(r.mode, Mode::Daily { .. })
            );
            assert_eq!(r.stage.disable_exp, matches!(r.mode, Mode::Weekly { .. }));
            assert_eq!(
                r.stage.no_giveup_penalty,
                matches!(r.mode, Mode::Weekly { .. })
            );
            assert!(!r.stage.disable_drop);
            assert_eq!(
                r.stage.no_experience_monster_and_result,
                matches!(r.mode, Mode::Castle | Mode::Weekly { .. })
            );
            assert!(d.matches_selection(340));
            assert!(d.matches_selection(0));
            assert!(!d.matches_selection(350));
            assert_eq!(
                (r.root, r.minimum_fame, d.designated_difficulty()),
                (root, fame, Some(difficulty))
            );
            assert!(d.allows_difficulty(difficulty));
            assert!(!d.allows_difficulty(difficulty + 1));
            assert!(!d.allows_entry_with_fame(110, &[], &[], u32::MAX));
            assert!(!d.allows_entry_with_fame(109, &[13488], &[], u32::MAX));
            assert_eq!(
                d.allows_entry_with_fame(110, &[13488], &[], fame.unwrap_or(u32::MAX)),
                fame.is_some()
            );
            if let Some(n @ 1..) = fame {
                assert!(!d.allows_entry_with_fame(110, &[13488], &[], n - 1));
            }
            if id == 100003294 {
                let i = d.rooms.iter().position(|r| r.cell == [6, 0]).unwrap();
                assert!(d.rooms[i].warps.contains(&[6, 1]) && d.destination(i, [6, 1]).is_some());
                let target = d.destination(i, [6, 1]).unwrap();
                assert!(!d.rooms[target].warps.contains(&[6, 0]));
                // 传送条件单向，门网格另有双向普通出口。
                assert_eq!(d.destination(target, [6, 0]), Some(i));
                let [warp] = r.warps.as_slice() else {
                    panic!("周常机关数量不符")
                };
                assert_eq!((warp.from, warp.to), ([6, 0], [6, 1]));
                assert_eq!((warp.gate, warp.checker), (109110049, 109110046));
                assert_eq!((warp.position, warp.distance), ([1415, 265, 0], 150));
                assert_eq!(
                    warp.monsters,
                    BTreeSet::from([109015657, 109015658, 109015659, 109015660])
                );
                assert_eq!(
                    warp.landings,
                    [
                        Landing {
                            action: 0,
                            frame: [10, 10],
                            following: None,
                            position: [610, 260, 600]
                        },
                        Landing {
                            action: 2,
                            frame: [8, 8],
                            following: Some(109110050),
                            position: [610, 260, 0]
                        },
                    ]
                );
            } else {
                assert!(r.warps.is_empty());
            }
            if matches!(r.mode, Mode::Castle) {
                assert_eq!(d.fatigue, FatigueRule::PerRoom(1));
                // 模拟服务端确认的当期门槛，静态档不能被同图参数覆盖。
                let current = (id, 45555);
                let allows = |level, completed: &[u32], fame, rule| {
                    d.allows_variable_fame_entry(level, completed, &[], fame, rule)
                };
                assert_eq!(allows(110, &[13488], 45555, current), id == 400002193);
                assert!(!allows(110, &[13488], 45555, (root, 45555)));
                assert!(!allows(110, &[13488], 45555, (id, 0)));
                assert!(!allows(110, &[13488], 45554, current));
                assert!(!allows(109, &[13488], 45555, current));
                assert!(!allows(110, &[], 45555, current));
            }
            if let Mode::Daily { cost, .. } = &r.mode {
                for &id in guide
                    .tickets
                    .stones
                    .iter()
                    .chain(guide.tickets.passes.keys())
                {
                    assert_eq!(
                        r.accepts_payment(id, 110, 1),
                        guide.tickets.permanent.contains(&id)
                    );
                }
                assert_eq!(
                    (*cost, d.fatigue),
                    (
                        30,
                        FatigueRule::Start {
                            minimum: Some(1),
                            cost: 6
                        }
                    )
                );
            }
        }
    }
    let mut second_gate = source(100003220, 0);
    second_gate.town = 174;
    let d = loader.storm(&guide, &second_gate, 1, &mut items)?;
    assert!(d.allows_entry_with_fame(110, &[21115], &[], 25407));
    assert!(!d.allows_entry_with_fame(110, &[13488], &[], 25407));
    for (id, difficulty, maze) in [
        (100003220, 0, 0),
        (100003297, 1, 0),
        (100003221, 3, 0),
        (100003295, 1, 24),
        (400002193, 0, 0),
        (3, 0, 0),
    ] {
        assert!(
            loader
                .storm(&guide, &source(id, maze), difficulty, &mut items)
                .is_err()
        );
    }
    Ok(())
}

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_experience_uses_the_selected_difficulty_and_all_maze_flags() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let guide = Guide::load(&mut archive)?;
    let mut items = ItemCatalog::default();
    let quests = crate::quests::Catalog::load(&mut archive, &items)?;
    let clear = ClearExperience::load(&mut archive, &quests)?.context("缺少通关经验表")?;
    let monsters = MonsterExperience::load(&mut archive)?.context("缺少击杀经验表")?;
    let mut loader = DungeonLoader::new(&mut archive, Some(&clear), Some(&monsters));
    // 普通逆鳞只禁普通通关奖励，三个战斗图使用各自的击杀倍率。
    for (difficulty, amount) in [(0, 22261), (1, 34248), (2, 42810)] {
        for maze in [0, 23] {
            let daily = loader.storm(&guide, &source(100003295, maze), difficulty, &mut items)?;
            assert_eq!(daily.clear_reward(difficulty), 0);
            let mut actors = daily.rooms.iter().flat_map(|r| r.enemies()).peekable();
            assert!(actors.peek().is_some());
            assert!(actors.all(|m| m.level == 140 && m.experience == amount));
        }
        let weekly = loader.storm(&guide, &source(100003221, 0), difficulty, &mut items)?;
        assert_eq!(weekly.clear_reward(difficulty), 0);
        assert!(
            weekly
                .rooms
                .iter()
                .flat_map(|r| r.enemies())
                .all(|m| m.experience == 0)
        );
    }
    for difficulty in 0..=1 {
        for maze in 0..3 {
            let d = loader.storm(&guide, &source(400002192, maze), difficulty, &mut items)?;
            assert!(d.storm().unwrap().stage.no_experience_monster_and_result);
            assert!(
                (0..5).all(|level| d.clear_reward(level) == 0),
                "幽城 {difficulty}/{maze} 通关经验"
            );
            assert!(
                d.rooms
                    .iter()
                    .flat_map(|room| room
                        .monsters
                        .iter()
                        .chain(room.layers.iter().flat_map(|layer| &layer.monsters)))
                    .all(|actor| actor.experience == 0),
                "幽城 {difficulty}/{maze} 击杀经验"
            );
        }
    }
    Ok(())
}

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_draws_only_within_the_selected_gate_and_difficulty() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut guide = Guide::load(&mut archive)?;
    // 模拟动态档意外混入静态门槛。第二座城镇仍须按本图当期门槛和本地前置复核。
    assert!(guide.fame.insert(400002193, Some([Some(1); 5])).is_none());
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let mut items = ItemCatalog::default();
    for (root, difficulty, id, count) in [
        (100003221, 0, 100003221, 1),
        (100003221, 1, 100003220, 1),
        (100003221, 2, 100003294, 1),
        (100003295, 0, 100003295, 24),
        (100003295, 1, 100003296, 24),
        (100003295, 2, 100003297, 24),
        (400002192, 0, 400002192, 3),
        (400002192, 1, 400002193, 3),
    ] {
        let mut request = source(root, 0);
        request.town = 174;
        request.selection = 350;
        let route = loader.choose_storm(&guide, &request, difficulty, &mut items, |n| {
            assert_eq!(n, count);
            n - 1
        })?;
        assert_eq!((route.id, route.maze), (id, count - 1));
        assert!(route.matches_selection(0) && route.matches_selection(350));
        assert!(!route.matches_selection(340));
        if id == 400002193 {
            assert_eq!(route.storm().unwrap().minimum_fame, None);
            assert!(!route.allows_entry_with_fame(110, &[21115], &[], u32::MAX));
            assert!(route.allows_variable_fame_entry(110, &[21115], &[], 9, (id, 9)));
            assert!(!route.allows_variable_fame_entry(110, &[13488], &[], 9, (id, 9)));
        } else {
            assert!(route.allows_entry_with_fame(110, &[21115], &[], route.minimum_fame));
        }
        assert!(!route.allows_entry_with_fame(110, &[13488], &[], u32::MAX));
        request.id = id;
        request.maze = route.maze;
        request.selection = 0;
        let saved = loader.storm(&guide, &request, difficulty, &mut items)?;
        assert!(saved == route);
        assert!(
            loader
                .choose_storm(&guide, &request, difficulty, &mut items, |n| n)
                .is_err()
        );
        request.selection = 340;
        assert!(
            loader
                .storm(&guide, &request, difficulty, &mut items)
                .is_err()
        );
    }
    // 旧的九房收集任务入口保持普通路线，不附加周资格。
    for id in [100003220, 100003221] {
        let ordinary = loader.configured(&source(id, 0), &mut items)?;
        assert!(ordinary.storm().is_none());
        assert_eq!(ordinary.rooms.len(), 9);
    }
    Ok(())
}
