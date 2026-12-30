use super::*;

fn tag(name: &str) -> Token {
    Token { kind: 3, value: 0, text: Some(name.into()) }
}

fn num(value: i32) -> Token {
    Token { kind: 0, value, text: None }
}

fn name(value: &str) -> Token {
    Token { kind: 6, value: 0, text: Some(value.into()) }
}

fn fame_block(scope: &str, id: i32, dungeon: Option<i32>, amounts: [i32; 3]) -> Vec<Token> {
    let mut tokens = vec![tag("[specific info]"), tag(scope), num(id)];
    if let Some(dungeon) = dungeon {
        tokens.extend([tag("[dungeon index]"), num(dungeon)]);
    }
    tokens.push(tag("[difficult]"));
    for (difficulty, amount) in ["normal", "expert", "master"].into_iter().zip(amounts) {
        tokens.extend([name(difficulty), num(amount)]);
    }
    tokens.extend([tag("[/difficult]"), tag("[/specific info]")]);
    tokens
}

#[test]
fn noblesse_fame_scopes_reject_duplicates_and_ignore_dungeon_rows() -> Result<()> {
    let world = fame_block("[wolrdmap index]", 325, None, [10, 20, 30]);
    let channel = fame_block("[channel kind]", 80, None, [10, 20, 30]);
    let mut tokens = fame_block("[wolrdmap index]", 325, Some(51), [1, 2, 3]);
    assert!(read_fame(&tokens, "[wolrdmap index]", 325).is_err());
    tokens.extend(world.clone());
    tokens.extend(channel.clone());
    assert_eq!(read_fame(&tokens, "[wolrdmap index]", 325)?, [10, 20, 30]);
    assert_eq!(read_fame(&tokens, "[channel kind]", 80)?, [10, 20, 30]);
    let mut duplicate = tokens.clone();
    duplicate.extend(world);
    assert!(read_fame(&duplicate, "[wolrdmap index]", 325).is_err());
    let mut truncated = channel;
    truncated.pop();
    assert!(read_fame(&truncated, "[channel kind]", 80).is_err());
    assert!(read_fame(&fame_block("[channel kind]", 80, None, [0, 20, 30]),
        "[channel kind]", 80).is_err());
    Ok(())
}

#[test]
fn noblesse_late_special_type_is_not_ordinary() {
    for kind in ["noblesse code", "noblesse code boss"] {
        let fields = [("[maze info]", &[][..]), ("[dungeon type]", &[name(kind)][..])];
        assert!(dedicated(&fields));
    }
    assert!(!dedicated(&[("[dungeon type]", &[name("normal")])]));
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_noblesse_entrance_checks_recruiting_difficulty_and_channel_qualification() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for (difficulty, fame) in [16880, 23788, 27483].into_iter().enumerate() {
        let difficulty = difficulty as u8;
        let entry = loader.noblesse_entrance(difficulty)?;
        assert_eq!((entry.recruiting, entry.waiting), ((141, 1), (141, 2)));
        assert_eq!((entry.minimum_level, entry.quest, entry.difficulty, entry.minimum_fame),
            (110, 13488, difficulty, fame));
        assert_eq!(entry.area(80, 141, 1), Some(Area::Recruiting));
        assert_eq!(entry.area(80, 141, 2), Some(Area::Waiting));
        assert_eq!(entry.area(80, 141, 0), None);
        assert_eq!(entry.area(80, 137, 1), None);
        assert_eq!(entry.area(11, 141, 1), None);
        assert!(entry.matches_selection(141, 1, difficulty));
        assert!(!entry.matches_selection(141, 2, difficulty));
        assert!(!entry.matches_selection(137, 1, difficulty));
        assert!(!entry.matches_selection(141, 1, (difficulty + 1) % 3));
        assert!(entry.allows(110, &[13488]));
        assert!(!entry.allows(109, &[13488]));
        assert!(!entry.allows(110, &[]));
    }
    for invalid in [3, 4, 5, u8::MAX] {
        assert!(loader.noblesse_entrance(invalid).is_err());
    }
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_noblesse_special_types_cannot_use_normal_town_configuration() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let list = archive.shared_list("list/dungeon.lst")?;
    for id in [400001974, 400001978] {
        let tokens = archive.read_tokens(&resource_path("dungeon", &list[&id]))?;
        assert!(dedicated(&sections(&tokens).collect::<Vec<_>>()));
        let mut loader = DungeonLoader::new(&mut archive, None, None);
        let mut items = ItemCatalog::default();
        for area in [1, 2] {
            let source = PvfDungeon {
                id: id as u32,
                town: 141,
                area,
                selection: 0,
                maze: 0,
                drops: Default::default(),
                clear_experience: None,
            };
            assert!(loader.configured(&source, &mut items).is_err());
        }
    }
    Ok(())
}
