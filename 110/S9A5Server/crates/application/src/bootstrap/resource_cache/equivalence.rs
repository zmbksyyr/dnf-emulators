use super::{Cache, Config};
use crate::App;
use anyhow::{Result, ensure};
use resources::items::ItemCatalog;
use serde_json::json;
use std::{env, fs, path::PathBuf};

fn item_digest(items: &ItemCatalog) -> Result<blake3::Hash> {
    let mut digest = blake3::Hasher::new();
    items.write_snapshot(&mut digest)?;
    Ok(digest.finalize())
}

fn rewards(app: &App) -> Vec<serde_json::Value> {
    let mut output = Vec::new();
    for dungeon in app.resources.solo_dungeons.values().flatten() {
        for room in &dungeon.rooms {
            for m in room.enemies() {
                for draw in [0, 1, 2] {
                    let roll = |total: u64| match draw {
                        0 => 0,
                        1 => total / 2,
                        _ => total.saturating_sub(1),
                    };
                    let gold = dungeon
                        .gold_drops
                        .as_ref()
                        .and_then(|t| t.select(m.template, m.level, m.boss, roll));
                    let items = dungeon
                        .material_drops
                        .as_ref()
                        .map(|t| t.select(m.template, m.level, m.boss, roll));
                    let gear = dungeon
                        .equipment_drops
                        .as_ref()
                        .and_then(|t| t.select(m.template, m.level, m.boss, roll))
                        .map(|g| (g.template, g.durability, g.fixed_growth, g.growth_exp));
                    output.push(json!([
                        dungeon.id, room.map, m.template, m.drops, gold, items, gear
                    ]));
                }
            }
        }
    }
    output
}

#[test]
#[ignore = "needs the local ordinary PVF fixture and a fresh cache directory"]
fn v50_cold_and_hot_catalogs_agree() -> Result<()> {
    let dir = PathBuf::from(env::var("DNF_RESOURCE_CACHE")?);
    ensure!(dir.is_absolute(), "an absolute, new cache path is required");
    let mut config = Config::load(&PathBuf::from(env::var("S9A5_PVF_ACCEPTANCE_CONFIG")?))?;
    ensure!(config.catalog.is_none() && config.pvf.is_some());
    config.database = ":memory:".into();
    fs::create_dir(&dir)?;
    let cold = App::from_config(&config)?;
    {
        // 用独立整文件摘要核对归档打开时分段累计的缓存身份。
        let mut hash = blake3::Hasher::new();
        hash.update_reader(fs::File::open(&config.pvf.as_ref().unwrap().path)?)?;
        let cache = Cache::open(Some(dir.clone()), Some(hash.finalize()));
        ensure!(
            [&cache.index, &cache.base, &cache.gear]
                .iter()
                .all(|entry| entry.path.as_ref().is_some_and(|path| path.is_file())),
            "missing published cache"
        );
    }
    let hot = App::from_config(&config)?;
    ensure!(
        serde_json::to_vec(&cold.resources.catalog)? == serde_json::to_vec(&hot.resources.catalog)?,
        "catalog"
    );
    ensure!(
        item_digest(&cold.resources.items)? == item_digest(&hot.resources.items)?,
        "equipment and private metadata"
    );
    for item in cold.resources.items.definitions() {
        let restored = hot.resources.items.get(item.template)?;
        ensure!(
            item.transferable_stack() == restored.transferable_stack(),
            "stack transfer {}",
            item.template
        );
        for &job in cold.resources.catalog.jobs.keys() {
            for (level, grow, skill) in [(1, 0, false), (110, 1, true)] {
                ensure!(
                    item.can_wear(level, job, grow, |_| skill)
                        == restored.can_wear(level, job, grow, |_| skill),
                    "wear {}",
                    item.template
                );
            }
        }
        ensure!(
            cold.resources.items.option_growth_fame(item, 100_000)
                == hot.resources.items.option_growth_fame(restored, 100_000),
            "growth {}",
            item.template
        );
    }
    let quests = &cold.resources.quests.native_quests;
    let quest_count = quests.definitions().count();
    ensure!(
        quest_count > 0 && quests == &hot.resources.quests.native_quests,
        "quest eligibility, progression and rewards"
    );
    ensure!(
        cold.resources.solo_dungeons == hot.resources.solo_dungeons,
        "dungeon layouts, entry conditions and drops"
    );
    let draws = rewards(&cold);
    ensure!(
        draws.iter().any(|v| v[0] == 100003221) && draws == rewards(&hot),
        "ordinary drops"
    );
    eprintln!(
        "jobs={} skills={} items={} quests={} drop_samples={}",
        cold.resources.catalog.jobs.len(),
        cold.resources
            .catalog
            .jobs
            .values()
            .map(|j| j.skills.len())
            .sum::<usize>(),
        cold.resources.items.definitions().count(),
        quest_count,
        draws.len()
    );
    Ok(())
}
