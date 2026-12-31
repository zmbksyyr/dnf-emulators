//! 已有神界剧情迷宫的原生分档。保留原普通档，追加已核实的任务路线档位。
use super::*;

// 城镇、区域、实际副本、世界门、进行中任务。仅收录有真实成功入场的组合。
const WITNESSED: &[(u32, u32, u32, u32, u32)] = &[
    (177, 1, 100003342, 352, 21171),
    (177, 1, 100003343, 352, 21172),
    (177, 1, 100003344, 352, 21173),
    (177, 1, 100003345, 352, 21176),
    (177, 1, 100003347, 352, 21177),
    (177, 1, 100003348, 352, 21179),
    (177, 1, 100003349, 352, 21180),
    (177, 1, 100003353, 352, 21184),
    (177, 1, 100003354, 352, 21185),
    (168, 5, 100003383, 352, 21224),
    (168, 5, 100003891, 352, 22580),
    (168, 6, 100003362, 353, 21201),
    (168, 6, 100003363, 353, 21202),
    (168, 6, 100003364, 353, 21203),
    (168, 6, 100003365, 353, 21204),
    (168, 6, 100003366, 353, 21205),
    (168, 6, 100003367, 353, 21206),
    (168, 6, 100003368, 353, 21207),
    (168, 6, 100003369, 353, 21208),
    (168, 6, 100003371, 353, 21210),
    (168, 6, 100003381, 353, 21212),
    (168, 6, 100003374, 353, 21213),
    (168, 6, 100003382, 353, 21221),
    (168, 6, 100003850, 353, 22545),
    (168, 6, 100003851, 353, 22548),
    (168, 6, 100003852, 353, 22549),
    (168, 6, 100003892, 353, 22753),
    (168, 7, 100003384, 354, 21225),
    (168, 7, 100003386, 354, 21227),
    (168, 7, 100003387, 354, 21228),
    (168, 7, 100003388, 354, 21229),
    (168, 7, 100003389, 354, 21230),
    (168, 7, 100003390, 354, 21231),
    (168, 7, 100003391, 354, 21232),
    (168, 7, 100003401, 354, 21234),
    (168, 7, 100003402, 354, 21236),
    (184, 1, 100003885, 360, 22572),
];

pub(super) fn requirements(
    archive: &mut Archive, source: &PvfDungeon, rules: &Rules, fields: Fields<'_>, direct_story: Option<u32>,
) -> Result<Vec<Rules>> {
    let Some(&(_, _, _, gate, quest)) = WITNESSED.iter().find(|row|
        (row.0, row.1, row.2) == (source.town, source.area, source.id)) else { return Ok(Vec::new()) };
    ensure!(source.maze == 0 && source.selection == 0 && source.drops.is_empty()
        && source.clear_experience.is_none() && rules.gate == gate
        && direct_story == Some(quest) && rules.maze_quest == Some(quest)
        && rules.active_quests == [quest] && rules.dungeon_quests.is_empty(),
        "神界剧情档位需原生进行中任务、实际入口和原迷宫");
    let mut mazes = fields.split(|(tag, _)| *tag == "[maze info]");
    let header = mazes.next().unwrap();
    let maze = mazes.next().context("神界剧情缺少原始迷宫")?;
    let mode = match values(fields, "[dungeon mode script]")? {
        [mode] => word(mode) == Some("Scenario"),
        [mode, all] => word(mode) == Some("Scenario") && word(all) == Some("all"),
        _ => false,
    };
    ensure!(mazes.next().is_none()
        && number(header, "[minimum required level]")? == 110
        && number(header, "[basis level]")? == 110
        && values(header, "[enter limit anti evil]")?.is_empty()
        && values(header, "[difficulty level]")?.iter().map(|token| (token.kind, token.value)).eq([(0, 1), (0, 1), (0, 1), (0, 1), (0, 0)])
        && mode
        && !fields.iter().any(|(tag, _)| matches!(*tag,
            "[dungeon type]" | "[difficulty maze]" | "[difficulty random maze]" | "[difficulty another dungeon]"
            | "[difficulty another dungeon parent]" | "[designate dungeon difficulty]" | "[tutorial dungeon]"
            | "[tournament dungeon]" | "[required item]" | "[hell entrance]" | "[hell dungeon]" | "[WatchValue]")),
        "神界剧情未声明相同四档及原始布局");
    ensure!(values(header, "[story mode]")?.is_empty() && values(header, "[/story mode]")?.is_empty(),
        "神界剧情模式边界无效");
    let start = header.iter().position(|(tag, _)| *tag == "[story mode]").unwrap();
    let end = header.iter().position(|(tag, _)| *tag == "[/story mode]").unwrap();
    let story = header.get(start + 1..end).context("神界剧情模式顺序无效")?;
    let (rates, rest) = values(story, "[increase exp rate]")?.as_chunks::<2>();
    ensure!(number(story, "[difficulty size]")? == 4 && number(story, "[quest list]")? == quest
        && matches!(values(maze, "[quest connection]")?, [kind, id, end]
            if kind.kind == 0 && kind.value == 0 && positive(id) == Some(quest) && end.kind == 0 && end.value == -1)
        && rest.is_empty() && rates.len() == 4 && rates[0][0].value == 100
        && rates.iter().all(|[rate, increment]| rate.kind == 0 && rate.value >= 0 && increment.kind == 0 && increment.value == 0),
        "神界剧情任务或原生经验档声明无效");
    clear_rates(header)?;
    seon::select_drop_group(fields, 0)?;
    let list = archive.shared_list("list/quest.lst")?;
    let path = list.get(&(quest as i32)).context("缺少神界原生任务")?;
    let tokens = archive.read_tokens(&resource_path("quest", path))?;
    let quest_fields = sections(&tokens).collect::<Vec<_>>();
    ensure!(matches!(values(&quest_fields, "[dungeon info]")?, [id, end]
            if positive(id) == Some(source.id) && end.kind == 0 && end.value == -1)
        && matches!(values(&quest_fields, "[type]")?, [kind] if word(kind) == Some("[clear map]")),
        "神界剧情任务与实际路线不对应");
    Ok((1..=3).map(|difficulty| {
        let mut rules = rules.clone();
        // 保持原有任务准入。旧 d0 由普通剧情装配提供，追加档才固定难度。
        rules.seon = Some((difficulty, 0));
        rules
    }).collect())
}

pub(super) fn clear_rates(header: Fields<'_>) -> Result<[u32; 5]> {
    let [a, b, c, d, e] = values(header, "[dungeonclear exp rate]")? else {
        bail!("神界剧情通关经验缺少原生档位")
    };
    let rates = [a, b, c, d, e];
    ensure!(rates.iter().all(|token| token.kind == 0 && token.value >= 0)
        && a.value == 100 && e.value == 0, "神界剧情通关经验档声明无效");
    Ok(rates.map(|token| token.value as u32))
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
fn v50_seon_story_only_publishes_complete_native_difficulties() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let mut items = ItemCatalog::parse(b"[]")?;
    items.merge_from_pvf(&mut archive)?;
    let quests = crate::quests::Catalog::load(&mut archive, &items)?;
    let clear = ClearExperience::load(&mut archive, &quests)?;
    let monster = MonsterExperience::load(&mut archive)?;
    let mut loader = DungeonLoader::new(&mut archive, clear.as_ref(), monster.as_ref());
    let routes = loader.discover(&mut items)?;
    let list = loader.archive().shared_list("list/dungeon.lst")?;
    let mut complete = 0;
    for &(town, area, id, gate, quest) in WITNESSED {
        let source = PvfDungeon { id, town, area, selection: 0, maze: 0, drops: BTreeMap::new(), clear_experience: None };
        let mut here: Vec<_> = routes.iter().filter(|r| (r.id, r.town, r.area, r.maze, r.story_quest())
            == (id, town, area, 0, Some(quest))).collect();
        here.sort_by_key(|r| r.maximum_difficulty());
        let original = loader.configured(&source, &mut items);
        let original = match original {
            Ok(original) => original,
            Err(error) => {
                eprintln!("剧情 {id} 原档未装配: {error:#}");
                assert!(here.is_empty(), "旧档缺失不能新增剧情档 {id}");
                assert_ne!(id, 100003391, "实证目标原剧情仍缺装配前提");
                continue;
            }
        };
        assert!(matches!(here.len(), 1 | 4), "剧情 {id} 只可发布原档或完整四档");
        assert!(here[0] == &original, "剧情 {id} 原 d0 需保持一致");
        if here.len() == 1 {
            eprintln!("剧情 {id} 保留原 d0，追加档未装配齐全");
            assert_ne!(id, 100003391, "实证目标四档仍未装配齐全");
            continue;
        }
        complete += 1;
        let tokens = loader.archive().read_tokens(&resource_path("dungeon", &list[&(id as i32)]))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let header = fields.split(|(tag, _)| *tag == "[maze info]").next().unwrap();
        assert_eq!(clear_rates(header)?, [100, 70, 60, 52, 0]);
        for (difficulty, route) in here.into_iter().enumerate() {
            let difficulty = difficulty as u8;
            assert_eq!((route.maximum_difficulty(), route.minimum_level, route.minimum_fame), (difficulty, 110, original.minimum_fame));
            assert_eq!(route.designated_difficulty(), (difficulty != 0).then_some(difficulty));
            assert!(route.matches_selection(gate) && route.allows_difficulty(difficulty));
            assert!(!route.allows_difficulty((difficulty + 1) % 4) && !route.allows_difficulty(4));
            assert!(!route.allows_entry(110, &[quest], &[]) && !route.visible_on_seon_menu(110, &[], &[]));
            assert_eq!(route.rooms.iter().map(|r| (r.map, r.cell)).collect::<Vec<_>>(),
                original.rooms.iter().map(|r| (r.map, r.cell)).collect::<Vec<_>>());
            let selected = seon::select_drop_group(&fields, difficulty)?;
            assert_eq!(selected.iter().filter(|(tag, _)| *tag == "[group info]").count(), 1);
            if id == 100003391 {
                let first = route.rooms.iter().find(|room| room.map == 100009821).unwrap();
                assert_eq!(first.monsters.len(), 13);
                let layer = first.layers.iter().find(|layer| layer.map == 100009826).unwrap();
                assert_eq!(layer.monsters.len(), 15);
                assert!(first.monsters.iter().chain(&layer.monsters).all(|actor| route.monster_level(actor.level, difficulty) == 110));
                loot::assert_seon_story_native_drop_group(loader.archive(), &selected, &mut items, route, difficulty)?;
            }
        }
    }
    eprintln!("神界剧情原生四档完整装配 {complete}/{}", WITNESSED.len());
    assert!(complete > 0);
    assert!(routes.iter().filter(|route| matches!(route.id, 100004473 | 100004474)).all(|route| route.maximum_difficulty() == 0));
    Ok(())
}
