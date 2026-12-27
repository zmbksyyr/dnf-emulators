use super::*;

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_ordinary_actor_rows_keep_faction_rank_and_ordinal() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let maps = archive.shared_list("list/map.lst")?;
    let mut cache = maps::MapCache::default();
    let mut validated = BTreeSet::new();
    for (map, expected, count, boss, friendly) in [
        (58682, 6400, 1, false, false),
        (95142, 10608, 3, false, false),
        (21314, 10409, 1, true, false),
        (42154, 10416, 1, false, true),
    ] {
        let mut script = archive.read_tokens(&crate::towns::map_path(&maps[&map]))?;
        assert!(actions::ordinary_actor_rows(&mut archive, &script, &mut validated)?);
        let mut scene = maps::SceneScripts { archive: &mut archive, cache: &mut cache };
        let mut actors = Vec::new();
        actions::characters(&mut scene, &script, &mut actors, false)?;
        assert_eq!(actors.len(), count);
        for (index, actor) in actors.iter().enumerate() {
            assert!(actor.ai_character && actor.level > 0 && actor.experience == 0);
            assert_eq!((actor.ordinal, actor.template), (index as u32, expected));
            assert_eq!((actor.boss, actor.nonblocking), (boss, friendly));
        }
        let start = script.iter().position(|t| t.text.as_deref() == Some("[ai character]")).unwrap() + 1;
        script[start + 6].value = 99;
        assert!(actions::characters(&mut scene, &script, &mut Vec::new(), false).is_err());
        script[start + 6].value = 0;
        script[start + 4].text = Some("[unknown]".into());
        assert!(actions::characters(&mut scene, &script, &mut Vec::new(), false).is_err());
    }
    Ok(())
}
