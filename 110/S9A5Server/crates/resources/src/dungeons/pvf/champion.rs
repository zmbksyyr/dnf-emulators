use super::*;

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
fn v50_ordinary_champion_consumes_its_own_effect_count() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let maps = archive.shared_list("list/map.lst")?;
    let monsters = archive.shared_list("list/monster.lst")?;
    let mut script = archive.read_tokens(&crate::towns::map_path(&maps[&58570]))?;
    let parse = |tokens: &[Token]| read_monsters(tokens, Some(9), 8, &monsters, None);
    let actors = parse(&script)?;
    assert_eq!(actors.len(), 8);
    assert_eq!(actors.iter().filter(|m| m.champion).count(), 1);
    assert!(actors.iter().all(|m| !m.boss));
    assert!(actors[2].champion && actors[2].template == 3);
    assert_eq!(actors[3].template, 10);
    let mut objects = |tokens: &[Token]| -> Result<Vec<Monster>> {
        let mut actors = Vec::new();
        objects::read(
            &mut archive,
            tokens,
            &objects::Pools::new(&[], &[]),
            &mut ItemCatalog::parse(b"[]")?,
            &monsters,
            None,
            &mut actors,
            &mut objects::Preparation::default(),
            false,
        )?;
        Ok(actors)
    };
    let deferred = objects(&script)?;
    assert_eq!(deferred.len(), 7);
    assert_eq!((deferred[0].deferred_parent, deferred[0].template), (Some(0), 10));
    let condition = script.iter().position(|t| t.kind == 0 && t.value == -11).unwrap();
    for value in [0, 1] {
        script[condition].value = value;
        assert!(objects(&script).is_err());
    }
    script[condition].value = -11;
    assert!(read_monsters(&script, Some(5), 8, &monsters, None).is_err());

    let index = script.iter().position(|t| word(t) == Some("[champion]")).unwrap();
    let count = index + 1;
    assert_eq!((script[count].kind, script[count].value), (0, 0));
    for value in [-1, 1] {
        script[count].value = value;
        assert!(parse(&script).is_err());
    }
    script[count].value = 0;
    script[count].kind = 4;
    assert!(parse(&script).is_err());
    script[count].kind = 0;
    script[index].text = Some("[unknown]".into());
    assert!(parse(&script).is_err());
    script[index].text = Some("[champion]".into());
    script.remove(count);
    assert!(parse(&script).is_err());
    Ok(())
}
