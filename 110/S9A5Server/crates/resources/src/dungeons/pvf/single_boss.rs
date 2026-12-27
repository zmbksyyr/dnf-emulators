use super::*;

fn layout(maze: &[(&str, &[Token])]) -> Result<(u32, u32)> {
    for key in ["[dungeon type]", "[size]", "[start map]", "[boss map]", "[greed]",
        "[map specification]", "[clear condition]", "[hunt boss]", "[/clear condition]"] {
        ensure!(maze.iter().filter(|(tag, _)| *tag == key).count() == 1, "图书馆字段 {key} 缺失或重复");
    }
    ensure!(
        matches!(field(maze, "[dungeon type]"), [kind] if kind.text.as_deref() == Some("asrahan library"))
            && pair(field(maze, "[size]")) == Some([1, 1])
            && pair(field(maze, "[start map]")) == Some([0, 0])
            && pair(field(maze, "[boss map]")) == Some([0, 0])
            && !maze.iter().any(|(tag, _)| matches!(*tag, "[quest connection]" | "[warp map condition]"
                | "[hell entrance]" | "[move map even enemy]" | "[tournament dungeon]")),
        "图书馆需要独立单格迷宫"
    );
    // EE 只证明存在朝左门位，不能为它添加目标房间。
    ensure!(door_grid(field(maze, "[greed]"), 1, 1)? == [4], "图书馆门位不符");
    let [kind, x, y, map] = field(maze, "[map specification]") else {
        bail!("图书馆需要唯一地图");
    };
    ensure!(word(kind) == Some("boss") && coordinates(x, y) == Some([0, 0]), "图书馆首领格无效");
    let target = maze.windows(3).find_map(|rows| match rows {
        [("[clear condition]", []), ("[hunt boss]", [id, count]), ("[/clear condition]", [])]
            if positive(count) == Some(1) => positive(id),
        _ => None,
    }).context("图书馆需要击杀唯一指定首领一次")?;
    Ok((positive(map).context("图书馆地图编号无效")?, target))
}

fn check_target(actors: &[Monster], target: u32) -> Result<()> {
    let mut bosses = actors.iter().filter(|actor| actor.boss);
    ensure!(
        bosses.next().is_some_and(|boss| {
            boss.template == target && !boss.nonblocking && !boss.cinematic_retirement
                && !boss.ai_character && boss.deferred_parent.is_none()
        }) && bosses.next().is_none(),
        "单格指定首领与地图中的唯一战斗首领不符"
    );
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
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
fn v50_library_single_boss_requires_completed_quest_and_stays_closed() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let config = PvfDungeon {
        id: 100004006, town: 184, area: 2, selection: 0, maze: 0,
        drops: Default::default(), clear_experience: None,
    };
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
    check_target(&actors, target)?;
    assert!(check_target(&actors, target + 1).is_err());
    assert!(read_monsters(&script, Some(config.id + 1), basis, &monsters, None).is_err());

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
    Ok(())
}
