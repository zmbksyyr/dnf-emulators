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

// 白云溪谷该中间房的六名电影演员中，只有阵营100的普通演员需要确认退场。
pub(super) fn cloud_scene_exit(
    scene: &mut maps::SceneScripts<'_>, path: &str, map: &[Token], room: &super::Room,
) -> Result<bool> {
    let fields: Vec<_> = sections(map).collect();
    if room.map != 100009061 || !room.layers.is_empty()
        || super::field(&fields, "[monster team]").iter().map(|t| (t.kind, t.value))
            .ne([100, 100, 0, 0, 0, 0, 100].map(|v| (0, v)))
        || room.monsters.iter().map(|m| m.template).ne([
            109015765, 75099, 109016067, 109016061, 109016060, 109016168, 109015766,
        ])
        || room.monsters.iter().enumerate().any(|(i, m)| m.ordinal != i as u32 || m.ai_character
            || m.deferred_parent.is_some() || m.boss != (i < 2)
            || m.nonblocking != (i != 0) || m.cinematic_retirement != (i != 0))
    {
        return Ok(false);
    }
    let action = cinematic::map_action(scene, path, map)?;
    let steps: Vec<_> = sections(&action).collect();
    let blocks: Vec<_> = steps.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    let [start, intro, trigger, outro, ..] = blocks.as_slice() else { return Ok(false) };
    let Some(opening) = super::actions::movie(intro).filter(|_| super::actions::startup(start)) else { return Ok(false) };
    let Some(ending) = super::actions::movie(outro) else { return Ok(false) };
    let [
        ("[TRIGGER]", []), ("[LIMIT]", [limit]), ("[WHICH MONSTER]", []),
        ("[CHECKUP]", []), ("[IS INDEX]", [boss]), ("[/IS INDEX]", []), ("[/CHECKUP]", []),
        ("[CHECKED NO]", []), ("[==]", [remaining]), ("[DO BEHAVIOR]", [owner, first]),
        ("[DO BEHAVIOR]", [next_owner, next]), ("[/TRIGGER]", []),
    ] = *trigger else { return Ok(false) };
    let number = |token: &Token, value| token.kind == 0 && token.value == value;
    if positive(opening) != Some(16825) || positive(ending) != Some(16826)
        || positive(boss) != Some(109015765) || !number(limit, 1) || !number(remaining, 0)
        || word(owner) != Some("ME") || !number(first, 1)
        || word(next_owner) != Some("ME") || !number(next, 2)
    {
        return Ok(false);
    }
    let opening = cinematic::read_movie(scene, opening)?;
    let ending = cinematic::read_movie(scene, ending)?;
    Ok(cinematic::matches_sequence(&opening, room.map, &[])?
        && cinematic::matches_sequence(&ending, room.map, &[
            (1, false), (4, false), (5, false), (2, false), (3, false), (6, false),
        ])?)
}

// 只在已知任务和末图中按摆放顺序划分。首领之前的普通敌人各自结算，不能按模板合并。
pub(super) fn fixed_followers(quest: u32, dungeon: u32, map: &[Token], room: &super::Room) -> Option<u32> {
    let actors = &room.monsters;
    let (boss, total, kind) = match (quest, room.map) {
        (13115, 100004705) | (13121, 100004737) | (13130, 100004801) =>
            return plain_boss_room(dungeon, map, actors).then_some(0),
        (21172, 100009012) => return dummy_followers(dungeon, map, actors),
        (12954, 100005273) => (2, 5, "[normal]"),
        (12970, 100005401) => (1, 5, "[normal]"),
        (13140, 100004865) | (13150, 100004937) => (0, 6, "[boss]"),
        (13456, 100005689) => (1, 9, "[boss]"),
        (13467, 100005777) => (2, 8, "[boss]"),
        (13471, 100005809) => (0, 7, "[boss]"),
        (13477, 100005857) => (1, 4, "[boss]"),
        (13481, 100005889) => (0, 4, "[boss]"),
        _ => return None,
    };
    (actors.len() == total && actors[boss].boss && fixed_boss_group(dungeon, map, actors, kind))
        .then_some(boss as u32 + 1)
}

// 只接受原图直接摆放的普通随从。解析后同为战斗目标的精英和演出替身不能混入名单。
pub(super) fn plain_boss_room(dungeon: u32, map: &[Token], actors: &[Monster]) -> bool {
    fixed_boss_group(dungeon, map, actors, "[boss]")
}

// 迷宫里的固定首领格也可能引用普通类型地图，类型须与对应剧情相符。
pub(super) fn fixed_boss_group(dungeon: u32, map: &[Token], actors: &[Monster], expected: &str) -> bool {
    if actors.len() < 2 || actors.iter().filter(|m| m.boss).count() != 1
        || actors.iter().any(|m| m.ai_character || m.nonblocking || m.cinematic_retirement
            || m.deferred_parent.is_some())
    {
        return false;
    }
    fixed_rows(dungeon, map, expected).is_some_and(|rows| matches_placement(rows, actors))
}

fn fixed_rows<'a>(dungeon: u32, map: &'a [Token], expected: &str) -> Option<&'a [Token]> {
    let fields: Vec<_> = sections(map).collect();
    if fields.iter().any(|(tag, _)| matches!(*tag, "[basic action]" | "[monster team]" | "[ai character]"))
        || !matches!(super::field(&fields, "[dungeon]"), [id] if positive(id) == Some(dungeon))
        || !matches!(super::field(&fields, "[type]"), [kind] if word(kind) == Some(expected))
    {
        return None;
    }
    Some(super::field(&fields, "[monster]"))
}

fn matches_placement(tokens: &[Token], actors: &[Monster]) -> bool {
    let (rows, rest) = tokens.as_chunks::<10>();
    rest.is_empty() && rows.len() == actors.len() && rows.iter().zip(actors).all(|(row, actor)|
        positive(&row[0]) == Some(actor.template) && word(&row[8]) == Some("[fixed]")
            && word(&row[9]) == Some(if actor.boss { "[boss]" } else { "[normal]" }))
}

// 21172 的第四行多一个演出标记。仅略过这个场景对象，保留两侧战斗目标的原序号。
fn dummy_followers(dungeon: u32, map: &[Token], actors: &[Monster]) -> Option<u32> {
    let templates = [109016182, 109015779, 109015779, 75099, 109015779, 109015779, 109015780, 109015780];
    if dungeon != 100003343 || !actors.iter().map(|m| m.template).eq(templates)
        || actors.iter().enumerate().any(|(i, m)| m.ordinal != i as u32 || m.boss != (i == 0)
            || m.nonblocking != (i == 3) || m.cinematic_retirement || m.champion
            || m.ai_character || m.deferred_parent.is_some())
    {
        return None;
    }
    let rows = fixed_rows(dungeon, map, "[boss]")?;
    let (first, rest) = rows.split_at_checked(30)?;
    let (dummy, last) = rest.split_at_checked(11)?;
    (positive(&dummy[0]) == Some(actors[3].template)
        && dummy[8..].iter().filter_map(word).eq(["[fixed]", "[cinematic]", "[normal]"])
        && matches_placement(first, &actors[..3]) && matches_placement(last, &actors[4..])).then_some(1)
}

// 战斗首领和演出首领各有自己的退场条件。影片只用于核对演员，不能把它们计入随从。
pub(super) fn staged_boss_room(
    scene: &mut maps::SceneScripts<'_>, dungeon: u32, path: &str, map: &[Token], room: &super::Room,
) -> Result<bool> {
    let actors = &room.monsters;
    let fields: Vec<_> = sections(map).collect();
    let placements = super::field(&fields, "[monster]");
    if !matches!(super::field(&fields, "[dungeon]"), [id] if positive(id) == Some(dungeon))
        || !matches!(super::field(&fields, "[type]"), [kind] if word(kind) == Some("[boss]"))
        || placements.iter().any(|t| matches!(word(t), Some("[named]" | "[NPC]")))
        || !placements.windows(3).any(|row| row.iter().filter_map(word).eq(["[cinematic]", "[displayhuntdummy]", "[boss]"]))
        || actors.iter().any(|m| m.ai_character || m.champion || m.deferred_parent.is_some()
            || m.nonblocking != m.cinematic_retirement)
        || room.enemies().filter(|m| m.boss).count() != 1
        || !room.enemies().any(|m| !m.boss)
    {
        return Ok(false);
    }
    let action = cinematic::map_action(scene, path, map)?;
    let Some((target, opening, ending)) = super::actions::frame_movies(&action) else { return Ok(false) };
    let mut matched = actors.iter().filter(|m| m.template == target);
    let (Some(display), None) = (matched.next(), matched.next()) else { return Ok(false) };
    if !display.boss || !display.nonblocking {
        return Ok(false);
    }
    let opening = cinematic::read_movie(scene, opening)?;
    let ending = cinematic::read_movie(scene, ending)?;
    if sections(&opening).any(|(tag, _)| tag == "[DESTROY]") || !cinematic::unrewarded_movie(&ending) {
        return Ok(false);
    }
    cinematic::validate_movie(&opening, room.map, actors, false, true)?;
    let retired = cinematic::validate_movie(&ending, room.map, actors, false, true)?;
    Ok(actors.iter().filter(|m| m.boss && m.nonblocking).all(|m| retired.contains_key(&m.ordinal)))
}

// 首领退场只联动普通随从。开场影片的退场者和战后影片中的替身都不参与战斗。
pub(super) fn escort_room(
    scene: &mut maps::SceneScripts<'_>, dungeon: u32, path: &str, map: &[Token], room: &super::Room,
    result_actors: &mut Vec<(u32, u32)>,
) -> Result<bool> {
    let fields: Vec<_> = sections(map).collect();
    let actors = &room.monsters;
    let mut bosses = room.enemies().filter(|m| m.boss);
    let (Some(boss), None) = (bosses.next(), bosses.next()) else { return Ok(false) };
    if !matches!(super::field(&fields, "[dungeon]"), [id] if positive(id) == Some(dungeon))
        || !matches!(super::field(&fields, "[type]"), [kind] if word(kind) == Some("[boss]"))
        || super::field(&fields, "[monster]").iter().any(|v| matches!(word(v), Some("[named]" | "[NPC]")))
        || actors.iter().any(|m| m.ai_character || m.champion || m.deferred_parent.is_some()
            || m.nonblocking != m.cinematic_retirement)
        || !matches!((room.map, actors.len(), room.enemies().count(), boss.ordinal),
            (100004817, 10, 8, 6) | (100004825, 7, 4, 0) | (100004833, 5, 4, 0)
            | (100004913, 10, 7, 1) | (100005577, 14, 6, 13)
            | (100004921, 8, 5, 4) | (100004969, 10, 5, 4)
            | (100005569, 11, 4, 5) | (100005593, 28, 10, 19)
            | (100005737, 18, 7, 2) | (100005881, 19, 18, 4)
            | (100005825, 18, 7, 5) | (100005905, 19, 7, 5))
    {
        return Ok(false);
    }
    let action = cinematic::map_action(scene, path, map)?;
    let steps = sections(&action).collect::<Vec<_>>();
    let blocks: Vec<_> = steps.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    // 没有开场影片。首领倒下后播放战后影片，影片中已经结算的目标不能再次发奖。
    if matches!(room.map, 100004913 | 100005577 | 100005825 | 100005905) {
        let [trigger, outro] = blocks.as_slice() else { return Ok(false) };
        if super::actions::frame_trigger(trigger, 0) != Some((boss.template, 0))
            || actors.iter().filter(|m| m.template == boss.template).count() != 1
            || actors.iter().filter(|m| m.boss && m.nonblocking).count() != 1
        {
            return Ok(false);
        }
        let Some(ending) = super::actions::movie(outro) else { return Ok(false) };
        let ending = cinematic::read_movie(scene, ending)?;
        if matches!(room.map, 100005825 | 100005905) {
            if !airship_ending(room, &ending)? { return Ok(false); }
            // 演出中出现的其他角色仍可正常确认，只登记结算后已自行离场的对象。
            if room.map == 100005825 {
                result_actors.extend((8..=11).map(|ordinal| (room.map, ordinal)));
            } else {
                result_actors.push((room.map, 6));
            }
            return Ok(true);
        }
        cinematic::escort_ending(&ending, room, boss.ordinal, true)?;
        return Ok(true);
    }
    let [start, intro, tail @ ..] = blocks.as_slice() else { return Ok(false) };
    let Some(opening) = super::actions::movie(intro).filter(|_| super::actions::startup(start)) else { return Ok(false) };
    let opening = cinematic::read_movie(scene, opening)?;
    if matches!(room.map, 100005569 | 100005593) {
        let [trigger, outro] = tail else { return Ok(false) };
        let Some((targets, 0)) = super::actions::frame_condition(trigger, 1) else { return Ok(false) };
        let Some(ending) = super::actions::movie(outro) else { return Ok(false) };
        let ending = cinematic::read_movie(scene, ending)?;
        return paired_actors(room, boss, targets, &opening, &ending);
    }
    // 开场影片先撤下演出首领。首领前后的战斗目标可能同模板，按原图的固定位置区分。
    if matches!(room.map, 100005737 | 100005881) {
        if !tail.is_empty() || boss.template != 109013614 || !cinematic::unrewarded_movie(&opening)
            || actors.iter().filter(|m| m.nonblocking && m.boss).count() != 1
        {
            return Ok(false);
        }
        let normal = room.enemies().filter(|m| !m.boss).map(|m| (m.ordinal, m.template));
        if room.map == 100005737 {
            return Ok(actors[14].boss && actors[14].nonblocking && actors[14].template == 109013612
                && normal.eq([1, 3, 4, 15, 16, 17].map(|i| (i, 109013589)))
                && cinematic::matches_cast(&opening, room, boss.ordinal, &[
                    (0, false), (10, false), (11, false), (12, false), (13, false), (14, false),
                ])?);
        }
        return Ok(actors[0].boss && actors[0].nonblocking && actors[0].template == 109013599
            && normal.eq((1..=3).chain(5..=18).map(|i|
                (i, if matches!(i, 1 | 2 | 10..=16) { 109013589 } else { 109013590 })))
            && cinematic::matches_cast(&opening, room, boss.ordinal, &[(0, false)])?);
    }
    let entered = cinematic::validate_movie(&opening, room.map, actors, false, true)?;
    if room.map == 100004833 {
        let mut extras = actors.iter().filter(|m| m.nonblocking);
        return Ok(tail.is_empty() && cinematic::unrewarded_movie(&opening)
            && matches!((extras.next(), extras.next()), (Some(m), None)
                if !m.boss && entered.get(&m.ordinal) == Some(&false)));
    }
    let [trigger, outro] = tail else { return Ok(false) };
    let Some(ending) = super::actions::movie(outro) else { return Ok(false) };
    if sections(&opening).any(|(tag, _)| tag == "[DESTROY]")
        || actors.iter().filter(|m| m.boss && m.nonblocking).count() != 1
    {
        return Ok(false);
    }
    let matching = actors.iter().filter(|m| m.template == boss.template).count();
    let triggered = match room.map {
        // 13147 的演员 6 与首领同模板。首领倒下后，影片等待的剩余数量为一。
        100004921 => matching == 2 && actors[6].nonblocking && !actors[6].boss
            && actors[6].template == boss.template && actors[7].boss
            && super::actions::frame_trigger(trigger, 1) == Some((boss.template, 1)),
        100004969 => matching == 1 && actors[6].boss && actors[7].nonblocking && !actors[7].boss
            && super::actions::frame_trigger(trigger, 1) == Some((boss.template, 0)),
        _ => matching == 1 && super::actions::escort_trigger(trigger) == Some(boss.template),
    };
    if !triggered { return Ok(false); }
    let ending = cinematic::read_movie(scene, ending)?;
    let retired = cinematic::escort_ending(&ending, room, boss.ordinal, false)?;
    if matches!(room.map, 100004921 | 100004969) {
        return Ok(retired.get(&6) == Some(&false) && retired.get(&7) == Some(&false));
    }
    // 演员未被影片移除时保留普通确认，不影响战斗首领的随从联动。
    if room.map == 100004825 && retired.get(&3) == Some(&false)
        && actors.iter().any(|m| m.ordinal == 3 && m.nonblocking && !m.boss)
    {
        result_actors.push((room.map, 3));
    }
    Ok(true)
}

// 两场战斗使用同一对战斗首领和演出首领。场景影片只列出参与演出的对象。
fn paired_actors(
    room: &super::Room, boss: &Monster, targets: &[Token], opening: &[Token], ending: &[Token],
) -> Result<bool> {
    let mut displays = room.monsters.iter().filter(|m| m.nonblocking && m.boss);
    let (Some(display), None) = (displays.next(), displays.next()) else { return Ok(false) };
    if boss.template != 109013620 || display.template != 109013623
        || room.monsters.iter().filter(|m| m.template == display.template).count() != 1
    {
        return Ok(false);
    }
    let followers = room.enemies().filter(|m| !m.boss).map(|m| (m.ordinal, m.template));
    if room.map == 100005569 {
        return Ok(display.ordinal == 1 && matches!(targets, [t] if positive(t) == Some(display.template))
            && followers.eq((2..=4).map(|i| (i, 109013616)))
            && cinematic::matches_cast(opening, room, boss.ordinal, &[(6, false), (7, false)])?
            && cinematic::matches_cast(ending, room, boss.ordinal, &[(2, true), (3, true), (4, true), (5, true)])?);
    }
    // 13441 的影片没有列出随从。只接受这九个固定战斗位置，不把其他同模板演员当作随从。
    Ok(display.ordinal == 18 && matches!(targets, [a, b]
            if positive(a) == Some(109013616) && positive(b) == Some(display.template))
        && !room.monsters.iter().any(|m| m.nonblocking && m.template == 109013616)
        && followers.eq((9..=17).map(|i| (i, if matches!(i, 15 | 16) { 109013618 } else { 109013616 })))
        && cinematic::matches_cast(opening, room, boss.ordinal, &[])?
        && cinematic::matches_cast(ending, room, boss.ordinal, &[
            (19, true), (23, false), (24, false), (25, false), (26, false), (27, false),
        ])?)
}

// 两段飞船演出都使用序号 6 作为替身。影片的撤场名单包含已击败目标，不能直接当作随从名单。
pub(super) fn airship_ending(room: &super::Room, movie: &[Token]) -> Result<bool> {
    let actors = &room.monsters;
    if !matches!((room.map, actors.len()), (100005825, 18) | (100005905, 19))
        || !actors[6].boss || !actors[6].nonblocking || actors[6].template != 75099
        || actors.iter().enumerate().any(|(i, m)| m.ordinal != i as u32)
    {
        return Ok(false);
    }
    let combat = room.enemies().map(|m| (m.ordinal, m.template));
    if room.map == 100005825 {
        // 0 与 17 同模板。0–4 各自结算，只有 17 跟随首领离场。
        return Ok(combat.eq([
            (0, 109014496), (1, 109014497), (2, 109014498), (3, 109014498), (4, 109014497),
            (5, 109014546), (17, 109014496),
        ]) && actors[8..=11].iter().map(|m| m.template).eq([109013589, 109013590, 109013589, 109013590])
            && cinematic::matches_sequence(movie, room.map, &[
                (0, true), (2, true), (1, true), (3, true), (5, true), (4, true),
                (17, false), (10, false), (9, false), (8, false), (11, false), (4, false), (6, false), (6, false),
            ])?);
    }
    Ok(combat.eq([
        (5, 109014545), (13, 109013588), (14, 109013588), (15, 109013588),
        (16, 109013587), (17, 109013587), (18, 109013587),
    ]) && actors[7..=12].iter().all(|m| m.template == 109013588)
        && cinematic::matches_sequence(movie, room.map, &[
            (16, true), (17, true), (15, true), (13, true), (18, true), (14, true),
            (11, false), (10, false), (9, false), (8, false), (7, false), (12, false), (6, true),
        ])?)
}

pub(super) fn no_death_movies(
    scene: &mut maps::SceneScripts<'_>, actors: &[Monster], monsters: &BTreeMap<i32, String>,
) -> Result<bool> {
    for actor in actors.iter().filter(|m| !m.nonblocking) {
        let Some(name) = monsters.get(&(actor.template as i32)) else { return Ok(false) };
        let path = resource_path("monster", name);
        if !scene.archive.contains(&path)? || sections(&scene.read(&path)?).any(|(tag, _)| tag == "[die cinematic]") {
            return Ok(false);
        }
    }
    Ok(true)
}

/// 仅从战斗首领自己的死亡演出识别关联的展示首领，不根据房内首领数量推断退场。
pub(super) fn link_display_retirement(
    scene: &mut maps::SceneScripts<'_>, room: &mut super::Room, monsters: &BTreeMap<i32, String>,
) -> Result<()> {
    let map = room.map;
    let actors = &room.monsters;
    let empty_epilogue = room.post_clear_scenes && room.epilogue_retirement.is_none()
        && matches!(room.layers.as_slice(), [layer] if layer.map != map
            && layer.monsters.is_empty() && layer.object_rewards.is_empty());
    if !room.layers.is_empty() && !empty_epilogue {
        return Ok(());
    }
    let mut bosses = actors.iter().filter(|a| a.boss && !a.ai_character);
    let (Some(first), Some(second), None) = (bosses.next(), bosses.next(), bosses.next())
    else { return Ok(()) };
    let (boss, display) = if first.nonblocking { (second, first) } else { (first, second) };
    if boss.nonblocking || boss.cinematic_retirement || !display.nonblocking
        || !display.cinematic_retirement || actors.iter().any(|a| !a.nonblocking && !a.boss)
    {
        return Ok(());
    }
    let Some(name) = monsters.get(&(boss.template as i32)) else { return Ok(()) };
    let path = resource_path("monster", name);
    if !scene.archive.contains(&path)? { return Ok(()) }
    let mob = scene.read(&path)?;
    let Some(id) = unique_death_movie(&mob) else { return Ok(()) };
    if !scene.archive.shared_list("list/cinematic.lst")?.contains_key(&id.value) {
        return Ok(());
    }
    let movie = cinematic::read_movie(scene, id)?;
    let Ok(retired) = cinematic::validate_movie(&movie, map, actors, false, true) else { return Ok(()) };
    if retired.get(&display.ordinal) != Some(&false) {
        return Ok(());
    }
    if !empty_epilogue && retired.len() == 2 && retired.get(&boss.ordinal) == Some(&true) {
        room.boss_display_retirement = Some(display.ordinal);
        return Ok(());
    }
    // 本体由战斗击败。空尾层只退展示首领，无分层的双目标影片另行移除一名普通演员。
    let count = if empty_epilogue { 1 } else { 2 };
    if boss.deferred_parent.is_some() || display.deferred_parent.is_some()
        || actors.iter().filter(|a| !a.nonblocking).count() != 1
        || retired.len() != count || retired.values().any(|&reward| reward)
        || sections(&movie).filter(|(tag, _)| *tag == "[DESTROY]").count() != count
        // 分组动作可能重复引用同一对象，不能只看按序号归并后的奖励标记。
        || sections(&movie).any(|(tag, v)| tag == "[IS REWARD]" && !matches!(v, [flag] if flag.value == 0))
    {
        return Ok(());
    }
    if !empty_epilogue {
        let Some(actor) = actors.iter().find(|a| !a.boss && !a.ai_character && a.nonblocking
            && a.cinematic_retirement && a.deferred_parent.is_none() && retired.contains_key(&a.ordinal))
        else { return Ok(()) };
        room.scripted_retirements = Box::new([(map, actor.ordinal)]);
    }
    room.boss_display_retirement = Some(display.ordinal);
    Ok(())
}

fn unique_death_movie(mob: &[Token]) -> Option<&Token> {
    let mut movies = sections(mob).filter(|(tag, _)| *tag == "[die cinematic]")
        .flat_map(|(_, values)| movie_ids(values));
    let id = movies.next()?;
    let first = positive(id)?;
    movies.all(|other| positive(other) == Some(first)).then_some(id)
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
    fn display_movie_requires_one_distinct_positive_reference() {
        let tag = || Token { kind: 3, value: 0, text: Some("[die cinematic]".into()) };
        let id = |value| Token { kind: 0, value, text: None };
        let read = |a, b| unique_death_movie(&[tag(), id(a), tag(), id(b)]).map(|m| m.value);
        assert_eq!(read(7, 7), Some(7));
        assert_eq!(read(7, 8), None);
        assert_eq!(read(0, 0), None);
        assert_eq!(read(7, -1), None);
    }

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
