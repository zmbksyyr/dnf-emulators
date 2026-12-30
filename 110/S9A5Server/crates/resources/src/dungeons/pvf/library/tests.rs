use super::*;

fn token(kind: u8, text: &str) -> Token {
    Token { kind, value: 0, text: Some(text.into()) }
}

fn num(value: i32) -> Token {
    Token { kind: 0, value, text: None }
}

#[test]
fn library_requires_unique_positive_unscoped_all_difficulty_fame() -> Result<()> {
    let block = |fame| vec![
        token(3, "[specific info]"), token(3, "[dungeon index]"), num(7),
        token(3, "[difficult]"), token(6, "all"), num(fame),
        token(3, "[/difficult]"), token(3, "[/specific info]"),
    ];
    let rule = block(46203);
    assert_eq!(all_difficulty_fame(&rule, 7)?, 46203);
    assert!(all_difficulty_fame(&rule, 8).is_err());
    assert!(all_difficulty_fame(&block(0), 7).is_err());
    let mut conflicting = rule.clone();
    conflicting.extend(block(46204));
    assert!(all_difficulty_fame(&conflicting, 7).is_err());
    let mut duplicate = rule.clone();
    duplicate.extend(rule.clone());
    assert!(all_difficulty_fame(&duplicate, 7).is_err());
    let mut missing = rule.clone();
    missing.pop();
    assert!(all_difficulty_fame(&missing, 7).is_err());
    let mut normal = rule.clone();
    normal[4] = token(6, "normal");
    assert!(all_difficulty_fame(&normal, 7).is_err());
    for tag in ["[channel kind]", "[channel enter min fame]", "[mode]", "[wolrdmap index]", "[worldmap index]"] {
        let mut scoped = block(1);
        scoped.splice(3..3, [token(3, tag), num(1)]);
        assert!(all_difficulty_fame(&scoped, 7).is_err());
        let mut unscoped_first = rule.clone();
        unscoped_first.extend(scoped.clone());
        assert_eq!(all_difficulty_fame(&unscoped_first, 7)?, 46203);
        scoped.extend(rule.clone());
        assert_eq!(all_difficulty_fame(&scoped, 7)?, 46203);
    }
    Ok(())
}

#[test]
fn single_boss_requires_one_matching_combat_target() {
    let mut actors: Vec<Monster> = serde_json::from_str(r#"[
        {"ordinal":0,"template":1,"level":5},
        {"ordinal":1,"template":2,"level":5,"boss":true}
    ]"#).unwrap();
    assert!(check_target(&actors, 2).is_ok());
    assert!(check_target(&actors, 1).is_err());
    actors[1].nonblocking = true;
    assert!(check_target(&actors, 2).is_err());
    actors[1].nonblocking = false;
    actors[0].boss = true;
    assert!(check_target(&actors, 2).is_err());
}

#[test]
fn library_highest_creation_trigger_requires_single_positive_declaration() -> Result<()> {
    let source = "[boss map highest monster trigger index] 3";
    assert_eq!(highest_trigger(source)?, 3);
    assert!(highest_trigger(&format!("{source}\n{source}")).is_err());
    assert!(highest_trigger("[boss map highest monster trigger index] 0").is_err());
    assert!(highest_trigger("[boss map highest monster trigger index] 3 4").is_err());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
fn v50_library_single_boss_requires_completed_quest_and_stays_closed() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let config = PvfDungeon {
        id: 100004006, town: 184, area: 2, selection: 0, maze: 0,
        drops: Default::default(), clear_experience: None,
    };
    let fame = archive.read_tokens("etc/dungeonetc/antievilinfo.etc")?;
    assert_eq!(all_difficulty_fame(&fame, config.id)?, 46203);
    assert_eq!(all_difficulty_fame(&fame, 100003899)?, 46203);
    let rules = Rules::load(&mut archive, &config, &mut None)?;
    assert_eq!((rules.gate, rules.minimum_level), (374, 110));
    assert!(!rules.allows(&[], &[]));
    assert!(!rules.allows(&[], &[22581]));
    assert!(rules.allows(&[22581], &[]));

    let list = archive.shared_list("list/dungeon.lst")?;
    let tokens = archive.read_tokens(&resource_path("dungeon", &list[&(config.id as i32)]))?;
    let fields: Vec<_> = sections(&tokens).collect();
    let maze = fields.split(|(tag, _)| *tag == "[maze info]").nth(1).unwrap();
    let (map, target) = layout(maze)?;
    assert_eq!((map, target), (100012185, 109017277));
    let header = fields.split(|(tag, _)| *tag == "[maze info]").next().unwrap();
    let basis = level(field(header, "[basis level]"), 1)?;
    assert_eq!(basis, 140);
    let maps = archive.shared_list("list/map.lst")?;
    let monsters = archive.shared_list("list/monster.lst")?;
    let script = archive.read_tokens(&crate::towns::map_path(&maps[&(map as i32)]))?;
    let actors = read_monsters(&script, Some(config.id), basis, &monsters, None)?;
    assert_eq!(actors.len(), 17);
    let target_index = check_target(&actors, target)?;
    assert!(check_target(&actors, target + 1).is_err());
    assert!(read_monsters(&script, Some(config.id + 1), basis, &monsters, None).is_err());
    let map_fields = sections(&script).collect::<Vec<_>>();
    let (areas, creation) = creation_areas(&map_fields, &actors, target_index, 3)?;
    assert_eq!(areas, [[6, -232, 1150, 700], [1110, -232, 1150, 700],
        [2213, -231, 1150, 700], [3308, -232, 1150, 700]]);
    assert_eq!(creation, [3, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2]);
    assert!(creation_areas(&map_fields, &actors, target_index, 2).is_err());
    let mut wrong_trigger = values(&map_fields, "[monster create trigger]")?.to_vec();
    wrong_trigger[1].value = 2;
    let mut invalid = map_fields.clone();
    invalid.iter_mut().find(|(tag, _)| *tag == "[monster create trigger]").unwrap().1 = &wrong_trigger;
    assert!(creation_areas(&invalid, &actors, target_index, 3).is_err());
    let mut invalid = map_fields.clone();
    let first_area = invalid.iter().position(|(tag, _)| *tag == "[arcade scroll area]").unwrap() + 1;
    let mut wrong_area = invalid[first_area].1.to_vec();
    wrong_area[2].value = 1;
    invalid[first_area].1 = &wrong_area;
    assert!(creation_areas(&invalid, &actors, target_index, 3).is_err());

    let mut duplicate = maze.to_vec();
    duplicate.push(("[hunt boss]", field(maze, "[hunt boss]")));
    assert!(layout(&duplicate).is_err());
    for key in ["[size]", "[greed]", "[hunt boss]", "[boss map]"] {
        let mut row = field(maze, key).to_vec();
        let last = row.last_mut().unwrap();
        if key == "[greed]" {
            last.text = Some("AA".into());
        } else {
            last.value += 1;
        }
        let mut changed = maze.to_vec();
        changed.iter_mut().find(|(tag, _)| *tag == key).unwrap().1 = &row;
        assert!(layout(&changed).is_err(), "{key}");
    }
    let mut items = ItemCatalog::parse(b"[]")?;
    let configured = SoloDungeon::from_pvf(&mut archive, &config, &mut items, None, None);
    // 只重放自动发现交给装配器的这份 DGN，避免遍历其它副本。
    let discovered = SoloDungeon::read_pvf(
        &mut archive, &config, &mut items, &mut Preparation::default(), None, rules, Some(&fields),
    );
    for result in [configured, discovered] {
        let error = result.err().context("未核实入场和奖励的副本不能作为普通路线发布")?;
        assert_eq!(error.to_string(), "非剧情迷宫未支持清场条件，类型 asrahan library，目标 [hunt boss] 109017277");
    }
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let library = loader.library(&config)?;
    let route = library.route();
    assert_eq!((library.gate(), library.quest(), route.minimum_level, route.minimum_fame), (374, 22581, 110, 46203));
    assert_eq!(route.fatigue, FatigueRule::Start { minimum: Some(1), cost: 8 });
    assert_eq!(route.rooms.len(), 1);
    assert_eq!(route.rooms[0].map, map);
    assert_eq!(route.rooms[0].monsters.len(), 17);
    assert_eq!(library.areas(), areas.as_slice());
    assert_eq!(library.creation_triggers(), creation.as_slice());
    assert_eq!(route.rooms[0].monsters[library.target_index()].template, target);
    assert!(route.rooms[0].monsters[library.target_index()].boss);
    assert!(route.destination(0, [1, 0]).is_none());
    assert!(route.story_quest().is_none() && route.clear_experience == 0);
    assert!(route.material_drops.is_none() && route.gold_drops.is_none() && route.equipment_drops.is_none());
    assert!(route.allows_entry_with_fame(110, &[22581], &[], 46203));
    assert!(!route.allows_entry_with_fame(110, &[22581], &[], 46202));
    assert!(!route.allows_entry_with_fame(110, &[], &[22581], 46203));
    let mut wrong = config;
    wrong.id = 100003899;
    assert!(loader.library(&wrong).is_err());
    wrong.id = 100004455;
    assert!(loader.library(&wrong).is_err());
    Ok(())
}
