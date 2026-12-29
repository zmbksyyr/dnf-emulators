use super::{Archive, Monster, Token, cinematic, maps, positive, resource_path, sections, word};
use anyhow::Result;
use std::collections::BTreeMap;

/// 按 MAP 怪物序号查询死亡时可能播放的 CMT。只供路线按需读取，不代替战斗回执。
pub fn death_movies(
    archive: &mut Archive,
    map: u32,
    actors: &[Monster],
) -> Result<BTreeMap<u32, Vec<u32>>> {
    let mut movies = BTreeMap::new();
    let monsters = archive.shared_list("list/monster.lst")?;
    let list = archive.shared_list("list/cinematic.lst")?;
    let mut cache = maps::MapCache::default();
    let mut scene = maps::SceneScripts {
        archive,
        cache: &mut cache,
    };
    for actor in actors
        .iter()
        .filter(|m| !m.ai_character && m.deferred_parent.is_none())
    {
        let Some(name) = monsters.get(&(actor.template as i32)) else {
            continue;
        };
        let path = resource_path("monster", name);
        if !scene.archive.contains(&path)? {
            continue;
        }
        let mob = scene.read(&path)?;
        let mut ids = Vec::new();
        for token in sections(&mob)
            .filter(|(tag, _)| *tag == "[die cinematic]")
            .flat_map(|(_, values)| movie_ids(values))
        {
            let Some(id) = positive(token) else { continue };
            if ids.contains(&id) || !list.contains_key(&token.value) {
                continue;
            }
            let movie = cinematic::read_movie(&mut scene, token)?;
            // 多张地图能复用同一 MOB，但各自引用不同的死亡电影。
            if sections(&movie)
                .any(|row| matches!(row, ("[MAP]", [target]) if positive(target) == Some(map)))
            {
                ids.push(id);
            }
        }
        if !ids.is_empty() {
            movies.insert(actor.ordinal, ids);
        }
    }
    Ok(movies)
}

/// 仅从战斗首领自己的死亡演出识别关联的展示首领，不根据房内首领数量推断退场。
pub(super) fn display_retirement(
    scene: &mut maps::SceneScripts<'_>, map: u32, actors: &[Monster],
    monsters: &BTreeMap<i32, String>, empty_epilogue: bool,
) -> Result<Option<u32>> {
    let mut bosses = actors.iter().filter(|a| a.boss && !a.ai_character);
    let (Some(first), Some(second), None) = (bosses.next(), bosses.next(), bosses.next())
    else { return Ok(None) };
    let (boss, display) = if first.nonblocking { (second, first) } else { (first, second) };
    if boss.nonblocking || boss.cinematic_retirement || !display.nonblocking
        || !display.cinematic_retirement || actors.iter().any(|a| !a.nonblocking && !a.boss)
    {
        return Ok(None);
    }
    let Some(name) = monsters.get(&(boss.template as i32)) else { return Ok(None) };
    let path = resource_path("monster", name);
    if !scene.archive.contains(&path)? { return Ok(None) }
    let mob = scene.read(&path)?;
    let mut movies = sections(&mob).filter(|(tag, _)| *tag == "[die cinematic]")
        .flat_map(|(_, values)| movie_ids(values));
    // 同一死亡影片可以重复登记。出现不同引用时无法唯一确定退场对象。
    let Some(id) = movies.next().filter(|id| positive(id).is_some()) else { return Ok(None) };
    if movies.any(|other| positive(other) != positive(id))
        || !scene.archive.shared_list("list/cinematic.lst")?.contains_key(&id.value)
    {
        return Ok(None);
    }
    let movie = cinematic::read_movie(scene, id)?;
    let expected = if empty_epilogue {
        // 仅有空尾层时，本体由战斗击杀，影片只负责一次无奖励展示退场。
        if boss.deferred_parent.is_some() || display.deferred_parent.is_some()
            || actors.iter().filter(|a| !a.nonblocking).count() != 1
            || sections(&movie).filter(|(tag, _)| *tag == "[DESTROY]").count() != 1
        {
            return Ok(None);
        }
        BTreeMap::from([(display.ordinal, false)])
    } else {
        BTreeMap::from([(boss.ordinal, true), (display.ordinal, false)])
    };
    Ok(cinematic::validate_movie(&movie, map, actors, false, true)
        .is_ok_and(|retired| retired == expected).then_some(display.ordinal))
}

fn movie_ids(values: &[Token]) -> impl Iterator<Item = &Token> {
    // 单个编号或多组「编号、姿态」。custom / attack 的动作序号不属于下一个电影。
    let values = match values {
        [_, mode, _] if matches!(word(mode), Some("custom" | "attack")) => &values[..2],
        other => other,
    };
    values.iter().step_by(2)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT，核对死亡演出的地图、对象序号和多片引用"]
    fn v50_death_movies_follow_the_actor_and_current_map() -> Result<()> {
        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path)?;
        let mut actor: Monster =
            serde_json::from_str(r#"{"template":109015205,"ordinal":0,"level":30}"#)?;
        let read =
            |a: &mut Archive, map, m: &Monster| death_movies(a, map, std::slice::from_ref(m));
        assert_eq!(
            read(&mut archive, 91327, &actor)?,
            BTreeMap::from([(0, vec![302])])
        );
        actor.ai_character = true;
        assert!(read(&mut archive, 91327, &actor)?.is_empty());
        actor.ai_character = false;
        actor.deferred_parent = Some(0);
        assert!(read(&mut archive, 91327, &actor)?.is_empty());
        actor.deferred_parent = None;
        actor.template = 107000221;
        for (map, ordinal, id) in [(313098, 0, 2337), (313109, 4, 2339)] {
            actor.ordinal = ordinal;
            assert_eq!(
                read(&mut archive, map, &actor)?,
                BTreeMap::from([(ordinal, vec![id])])
            );
        }
        // 镜像引用的 2140 只属于 91697，另一关的 322 没有登记。
        for (template, map) in [(70160, 100008697), (107000193, 91470)] {
            actor.template = template;
            assert!(read(&mut archive, map, &actor)?.is_empty());
        }
        Ok(())
    }
}
