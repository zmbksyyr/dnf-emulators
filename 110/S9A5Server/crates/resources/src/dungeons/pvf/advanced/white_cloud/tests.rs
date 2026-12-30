use super::*;
use std::collections::BTreeSet;

/// 原生资源间的引用检查，不装配战斗路线或结算规则。
#[test]
#[ignore = "需要本版原始资源"]
fn white_cloud_native_objective_references_agree() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let dungeon = {
        let mut loader = DungeonLoader::new(&mut archive, None, None);
        loader.advanced_entrance(Kind::WhiteCloudValley, 0)?.dungeon
    };
    let (_, path) = Kind::WhiteCloudValley.source();
    let directory = path.rsplit_once('/').context("专用资源目录缺失")?.0;
    let missions = text_fields(&archive.read_text(&format!("{directory}/missions.cos"))?)?;
    let monsters = text_fields(&archive.read_text(&format!("{directory}/monsters.cos"))?)?;
    let main = text_fields(&archive.read_text(path)?)?;
    let mut mission_ids = BTreeSet::new();
    let mut filters = Vec::new();
    for block in missions.split(|(tag, _)| tag == "[mission]").skip(1) {
        let id = scalar(block, "[no]")?;
        assert!(mission_ids.insert(id));
        let start = block
            .iter()
            .position(|(tag, _)| tag == "[filter]")
            .context("任务筛选缺失")?;
        let end = block
            .iter()
            .position(|(tag, _)| tag == "[/filter]")
            .context("任务筛选未关闭")?;
        assert!(start < end);
        let indices = integers(&block[start + 1..end], "[index]")?;
        let unique: BTreeSet<_> = indices.iter().copied().collect();
        assert!(!unique.is_empty() && unique.len() == indices.len());
        filters.push(unique);
    }
    assert!(!mission_ids.is_empty());

    let mut groups = Vec::new();
    let mut core = BTreeSet::new();
    for block in monsters.split(|(tag, _)| tag == "[monster]").skip(1) {
        let grade = block
            .iter()
            .find(|(tag, _)| tag == "[grade]")
            .context("怪物分组缺少类型")?;
        let indices = integers(block, "[index]")?;
        let unique: BTreeSet<_> = indices.iter().copied().collect();
        assert!(!unique.is_empty() && unique.len() == indices.len());
        assert!(
            groups
                .iter()
                .all(|group: &BTreeSet<u32>| group.is_disjoint(&unique))
        );
        if matches!(grade.1.trim().trim_matches('`'), "named" | "boss") {
            core.extend(unique.iter().copied());
        }
        groups.push(unique);
    }
    assert!(!groups.is_empty());
    for filter in filters {
        assert_eq!(
            groups
                .iter()
                .filter(|group| filter.is_subset(group))
                .count(),
            1
        );
    }

    let mut difficulty_blocks = 0;
    for block in main.split(|(tag, _)| tag == "[dungeon]").skip(1) {
        if scalar(block, "[index]")? != dungeon {
            continue;
        }
        let references: BTreeSet<_> = integers(block, "[mission list]")?.into_iter().collect();
        assert_eq!(references, mission_ids);
        difficulty_blocks += 1;
    }
    assert_eq!(difficulty_blocks, 3);

    let list = archive.shared_list("list/dungeon.lst")?;
    let path = list
        .get(&i32::try_from(dungeon)?)
        .context("入口副本未登记")?;
    let tokens = archive.read_tokens(&resource_path("dungeon", path))?;
    let fields = sections(&tokens).collect::<Vec<_>>();
    let [count, indices @ ..] = values(&fields, "[kill monster]")? else {
        bail!("清场目标缺失")
    };
    assert_eq!(
        usize::try_from(positive(count).context("目标数量无效")?)?,
        indices.len()
    );
    let declared = indices
        .iter()
        .map(|index| positive(index).context("目标编号无效"))
        .collect::<Result<BTreeSet<_>>>()?;
    assert_eq!(declared.len(), indices.len());
    assert!(!core.is_empty());
    assert_eq!(declared, core);
    Ok(())
}

#[test]
fn white_cloud_rejects_broken_objective_and_party_size_rows() -> Result<()> {
    let config =
        "[monster]\n[env]\n[kill score]\n1 10 2 9 3 8 4 7\n[/kill score]\n[/env]\n[/monster]";
    let parse = |source: &str| {
        let f = text_fields(source)?;
        let rows = blocks(&f, "[monster]", "[/monster]")?;
        let env = blocks(rows[0], "[env]", "[/env]")?;
        scores(env[0])
    };
    assert_eq!(parse(config)?, [10, 9, 8, 7]);
    for broken in [
        config.replace("4 7", "4"),
        config.replace("4 7", "3 7"),
        config.replace("1 10", "0 10"),
        config.replace("[/env]", ""),
        config.replace("[/env]", "[env]\n[/env]"),
        config.replace("[/monster]", ""),
    ] {
        assert!(parse(&broken).is_err());
    }
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_white_cloud_tiers_bind_maps_missions_and_gated_actors() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for (difficulty, maximum, limit, score) in
        [(0, 570, 190, 190), (1, 660, 330, 165), (2, 750, 300, 150)]
    {
        let rule = loader.white_cloud_objectives(difficulty)?;
        assert_eq!(
            (
                rule.entrance.dungeon,
                rule.entrance.difficulty,
                rule.entrance.gate()
            ),
            (100003312, difficulty, 352)
        );
        assert_eq!(
            (rule.maximum, rule.missions.len(), rule.mission_list.len()),
            (maximum, 9, 17)
        );
        assert_eq!(rule.mission_list.iter().filter(|&&i| i == 1).count(), 3);
        assert_eq!(
            (rule.missions[&1].count, rule.missions[&1].templates.len()),
            (50, 10)
        );
        assert_eq!(rule.missions[&5].templates, BTreeSet::from([109015750]));
        assert_eq!(rule.normal.map, 100008767);
        assert_eq!(rule.normal.scores, [4, 3, 3, 2]);
        assert_eq!(rule.normal.templates, rule.missions[&1].templates);
        assert_eq!(rule.targets.len(), 6);
        assert!(!rule.targets.contains_key(&109015766));
        assert!(!rule.targets.contains_key(&109015775));
        let boss = &rule.targets[&109015745];
        assert!(boss.boss && boss.minimum == maximum && boss.map == 100008773);
        assert_eq!(
            (
                rule.targets[&109015770].minimum,
                rule.targets[&109015770].map
            ),
            (limit, 100008772)
        );
        for actor in rule.targets.values().filter(|actor| !actor.boss) {
            assert_eq!(actor.scores, [score; 4]);
        }
    }
    assert!(loader.white_cloud_objectives(3).is_err());
    Ok(())
}
