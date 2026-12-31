use super::{Monster, cinematic, resource_path, sections, word};
use crate::pvf::{Archive, Token};
use anyhow::{Context, Result, bail, ensure};
use std::collections::BTreeSet;

type Field<'a> = (&'a str, &'a [Token]);

// 旧普通图的单个场景友军已由地图生成，仍不分配战局对象键。
pub(super) fn ordinary_actor_rows(archive: &mut Archive, map: &[Token], validated: &mut BTreeSet<i32>) -> Result<bool> {
    let mut emit = false;
    for (_, values) in
        sections(map).filter(|(tag, values)| *tag == "[ai character]" && !values.is_empty())
    {
        ensure!(values.len().is_multiple_of(8), "普通地图角色摆放行不完整");
        let [id, x, y, z, kind, mode, a, b] = values else {
            emit = true;
            continue;
        };
        if word(kind) == Some("[monster]") {
            emit = true;
            continue;
        }
        ensure!(
            word(kind) == Some("[character]")
                && word(mode) == Some("[normal]")
                && [id, x, y, z, a, b]
                    .into_iter()
                    .all(|value| integer(value).is_some()),
            "地图协助角色字段无效"
        );
        if validated.contains(&id.value) {
            continue;
        }
        let list = archive.shared_list("list/aicharacter.lst")?;
        let path = resource_path(
            "aicharacter",
            list.get(&id.value).context("协助角色未登记")?,
        );
        let tokens = archive.read_tokens(&path)?;
        let mut conditions = sections(&tokens).filter(|(tag, _)| *tag == "[hp destroy]").peekable();
        if conditions.peek().is_none() {
            emit = true;
            continue;
        }
        ensure!(conditions.all(|(_, row)| matches!(row, [hp] if integer(hp) == Some(0))),
            "地图协助角色具有未支持的清场条件");
        validated.insert(id.value);
    }
    Ok(emit)
}

// MAP 的 APC 和普通怪物各自从序号 0 开始，房内对象键则由战局统一分配。
pub(super) fn characters(
    scene: &mut super::maps::SceneScripts<'_>, map: &[Token], actors: &mut Vec<Monster>, tutorial: bool,
) -> Result<()> {
    let mut ordinal = 0;
    for (_, values) in sections(map).filter(|(tag, values)| *tag == "[ai character]" && !values.is_empty()) {
        let list = scene.archive.shared_list("list/aicharacter.lst")?;
        let mut rows = values;
        while !rows.is_empty() {
            let [id, x, y, z, faction, tail @ ..] = rows else { bail!("地图角色摆放行不完整") };
            let cinematic = tail.first().and_then(word) == Some("[cinematic]");
            let [rank, a, b, rest @ ..] = &tail[usize::from(cinematic)..] else { bail!("地图角色摆放行不完整") };
            rows = rest;
            ensure!([id, x, y, z, a, b].into_iter().all(|t| integer(t).is_some())
                && (matches!(a.value, 0 | 2) || a.value == 5 && !cinematic && word(rank) == Some("[normal]"))
                && b.value == 0, "地图角色摆放字段无效");
            let (nonblocking, boss) = match (word(faction), word(rank)) {
                (Some("[character]"), Some("[normal]")) => (true, false),
                (Some("[character]"), Some("[boss]")) if cinematic => (true, true),
                (Some("[monster]"), Some("[normal]")) => (false, false),
                (Some("[monster]"), Some("[boss]")) => (false, true),
                _ => bail!("未知的地图角色阵营或品质"),
            };
            let path = list.get(&id.value).context("地图角色未登记")?;
            let data = scene.read(&resource_path("aicharacter", path))?;
            ensure!(tutorial || sections(&data).all(|(tag, v)| tag != "[hp destroy]"
                || matches!(v, [hp] if integer(hp) == Some(0))), "协助角色含独立死亡条件");
            let info = sections(&data).find(|(tag, _)| *tag == "[minimum info]")
                .context("地图角色缺少基础信息")?.1;
            let [name, job, grow, stage, team, level, ..] = info else { bail!("地图角色基础字段不完整") };
            ensure!(matches!(name.kind, 6 | 8)
                && [job, grow, stage, team, level].into_iter().all(|t| t.kind == 0)
                && level.value > 0, "地图角色基础信息无效");
            let level = u8::try_from(level.value)?;
            actors.push(Monster {
                ordinal,
                template: u32::try_from(id.value)?,
                level,
                boss,
                champion: false,
                ai_character: true,
                nonblocking,
                cinematic_retirement: cinematic && nonblocking,
                experience: 0,
                deferred_parent: None,
                drops: Box::default(),
            });
            ordinal += 1;
        }
    }
    Ok(())
}

// 明确指定另一格为清图目标的职业迷宫，途中 boss 格和职业演出都不结算。
// [cinematic] 仅标记演出控制，未声明 DESTROY 的敌人也要等实际死亡回执。
pub(super) fn story_encounter(
    scene: &mut super::maps::SceneScripts<'_>, path: &str, tokens: &[Token],
    actors: &mut [Monster], layered: bool,
) -> Result<()> {
    if !sections(tokens).any(|(tag, _)| tag == "[basic action]") {
        return Ok(());
    }
    let action = cinematic::map_action(scene, path, tokens)?;
    for (tag, values) in sections(&action) {
        ensure!(tag != "[CREATE MONSTER]", "途中演出含额外战斗对象");
        if let ("[CINEMATIC]", [id]) = (tag, values) {
            let movie = cinematic::read_movie(scene, id)?;
            ensure!(!sections(&movie).any(|(tag, _)| tag == "[CREATE MONSTER]" || !layered && tag == "[CHANGE MAP]"),
                "途中演出含额外战斗对象或切图");
        }
    }
    for actor in actors.iter_mut().filter(|actor| actor.nonblocking && !actor.ai_character) {
        actor.cinematic_retirement = true;
    }
    Ok(())
}

// Q3292 的末房只由首领清零触发第二段影片，且三个战斗随从明确带任务奖励标志。
pub(super) fn quest_3292_collection_retirements(
    scene: &mut super::maps::SceneScripts<'_>,
    path: &str,
    tokens: &[Token],
    room: &super::Room,
) -> bool {
    if !room.monsters.iter().map(|actor| (
        actor.ordinal, actor.template, actor.boss, actor.nonblocking, actor.cinematic_retirement,
    )).eq([
        (0, 109015047, false, false, false),
        (1, 109015214, true, false, false),
        (2, 109015211, false, false, false),
        (3, 109015048, false, false, false),
        (4, 63821, true, true, true),
        (5, 109015679, true, true, true),
    ]) || room.monsters.iter().any(|actor| actor.ai_character || actor.deferred_parent.is_some())
    {
        return false;
    }
    let Ok(action) = cinematic::map_action(scene, path, tokens) else { return false };
    let fields: Vec<_> = sections(&action).collect();
    let blocks: Vec<_> = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    let [start, intro, death, outro] = blocks.as_slice() else { return false };
    let Some(outro_movie) = movie(outro) else { return false };
    // 该 ACT 的计数条件在 CHECKUP 内，并显式启用一次性触发器。
    let boss_dead = matches!(*death, [
        ("[TRIGGER]", []), ("[LIMIT]", [limit]), ("[ENABLE]", [enabled]),
        ("[WHICH MONSTER]", []), ("[CHECKUP]", []), ("[IS INDEX]", [target]),
        ("[/IS INDEX]", []), ("[CHECKED NO]", []), ("[==]", [count]),
        ("[/CHECKUP]", []), ("[DO BEHAVIOR]", [owner, behavior]), ("[/TRIGGER]", []),
    ] if integer(limit) == Some(1) && word(enabled) == Some("ON")
        && integer(target) == Some(109015214) && integer(count) == Some(0)
        && word(owner) == Some("ME") && integer(behavior) == Some(1));
    if !startup(start) || movie(intro).and_then(integer) != Some(523)
        || !boss_dead || integer(outro_movie) != Some(524)
    {
        return false;
    }
    let Ok(movie) = cinematic::read_movie(scene, outro_movie) else { return false };
    let expected = [(0, true), (2, true), (3, true), (4, false), (5, false)];
    cinematic::matches_cast(&movie, room, 1, &expected).unwrap_or(false)
        && cinematic::matches_sequence(&movie, room.map,
            &[(0, true), (2, true), (3, true), (5, false), (4, false)]).unwrap_or(false)
}

// Q5945 的地图动作在唯一战斗首领归零后撤场七名随从；演出演员仍各自确认。
pub(super) fn quest_5945_retirements(
    scene: &mut super::maps::SceneScripts<'_>, path: &str, tokens: &[Token], room: &super::Room,
) -> bool {
    let fields: Vec<_> = sections(tokens).collect();
    if room.map != 292105319 || room.cell != [3, 0]
        || !matches!(super::field(&fields, "[dungeon]"), [id] if integer(id) == Some(291100293))
        || !matches!(super::field(&fields, "[type]"), [kind] if word(kind) == Some("[boss]"))
        || super::field(&fields, "[monster team]").iter().map(integer).ne([100; 9].into_iter().chain([0; 2]).map(Some))
        || !room.monsters.iter().map(|m| m.template).eq([
            107009940, 107009940, 107010498, 107010498, 107001892, 107001892,
            107001892, 107009939, 63821, 107009948, 107002751,
        ]) || room.monsters.iter().enumerate().any(|(i, m)| m.ordinal != i as u32
            || m.boss != matches!(i, 7 | 8) || m.nonblocking != (i >= 8)
            || m.ai_character || m.champion || m.deferred_parent.is_some())
        || !room.monsters[8].cinematic_retirement || !room.monsters[9].cinematic_retirement
    {
        return false;
    }
    let Ok(action) = cinematic::map_action(scene, path, tokens) else { return false };
    let fields: Vec<_> = sections(&action).collect();
    let blocks: Vec<_> = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    let [start, intro, trigger, outro] = blocks.as_slice() else { return false };
    let (Some(opening), Some(ending)) = (movie(intro), movie(outro)) else { return false };
    if !startup(start) || integer(opening) != Some(14835) || integer(ending) != Some(14836)
        || defeated(trigger, 1, 0) != Some(107009939)
    {
        return false;
    }
    let Ok(opening) = cinematic::read_movie(scene, opening) else { return false };
    let Ok(ending) = cinematic::read_movie(scene, ending) else { return false };
    cinematic::matches_sequence(&opening, room.map, &[]).unwrap_or(false)
        && quest_5945_movie_matches(room, &ending)
}

pub(super) fn quest_5945_movie_matches(room: &super::Room, ending: &[Token]) -> bool {
    cinematic::matches_cast(ending, room, 7,
            &[(0, true), (1, true), (2, true), (3, true), (4, true), (5, true), (6, true), (8, false), (9, false)]).unwrap_or(false)
        && cinematic::matches_sequence(ending, room.map,
            &[(0, true), (1, true), (3, true), (2, true), (6, true), (5, true), (4, true), (9, false), (8, false)]).unwrap_or(false)
}

pub(super) fn interpret(
    scene: &mut super::maps::SceneScripts<'_>,
    path: &str,
    map: u32,
    tokens: &[Token],
    actors: &mut [Monster],
    final_room: bool,
    story: bool,
) -> Result<(Vec<u32>, usize)> {
    if !sections(tokens).any(|(tag, _)| tag == "[basic action]") {
        ensure!(
            story || !actors.iter().any(|actor| actor.cinematic_retirement),
            "撤场对象没有原始动作脚本"
        );
        return Ok((Vec::new(), 0));
    }
    let action_path = cinematic::action_path(path, tokens)?;
    if !scene.archive.contains(&action_path)? && (story || !actors.iter().any(|actor| actor.cinematic_retirement)) {
        // A MAP can reference a client-only action without assigning any of its actors
        // to the script. The server still requires normal C39/C45 for these rooms.
        return Ok((Vec::new(), 0));
    }
    let action = scene.read(&action_path)?;
    let fields = sections(&action).collect::<Vec<_>>();
    let blocks = fields
        .split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]"))
        .collect::<Vec<_>>();
    // 无脚本演员的普通战斗房，客户端播放的过场可能未收入电影索引。
    if !final_room && !actors.is_empty()
        && actors.iter().all(|a| !a.nonblocking && !a.cinematic_retirement && !a.boss)
        && fields.iter().any(|(tag, _)| *tag == "[CINEMATIC]")
        && !fields.iter().any(|(tag, _)| matches!(*tag, "[CREATE MONSTER]" | "[CHANGE MAP]" | "[DESTROY]" | "[KILL ALL MONSTER NOT BOSS]"))
    {
        let movies = scene.archive.shared_list("list/cinematic.lst")?;
        if fields.iter().filter(|(tag, _)| *tag == "[CINEMATIC]").all(|(_, values)|
            matches!(values, [id] if integer(id).is_some_and(|id| !movies.contains_key(&id))))
        {
            return Ok((Vec::new(), 0));
        }
    }
    let (fight, trigger_offset, behavior_offset) = if let [start, opening, tail @ ..] =
        blocks.as_slice()
        && startup(start)
        && movie(opening).is_some()
    {
        (tail, 1, 1)
    } else {
        (blocks.as_slice(), 0, 0)
    };
    let mut retirements = Vec::new();
    let mut threshold = 0;
    if story && !final_room {
        encounter_sweep(tokens, &blocks, actors);
    }
    if story && final_room && fields.iter().any(|(tag, _)| *tag == "[DESTROY]")
        && !fields.iter().any(|(tag, _)| *tag == "[KILL ALL MONSTER NOT BOSS]")
        && let Some((targets, remaining)) = death_sweep(&blocks, actors)
    {
        retirements = targets;
        threshold = remaining;
    } else if (final_room || !story) && let Some((death, tail)) = fight.split_first()
        && let Some(boss) = defeated(death, behavior_offset, 0)
        && (!story || actors.iter().any(|a| a.boss && !a.nonblocking && !a.cinematic_retirement && a.template == boss))
    {
        ensure!(
            final_room
                && actors
                    .iter()
                    .filter(|actor| actor.boss && !actor.nonblocking)
                    .map(|actor| (actor.template, actor.cinematic_retirement))
                    .eq([(boss, false)]),
            "首领死亡动作与战局首领不符"
        );
        match tail {
            [last] if movie(last).is_some() => (),
            [second, first_movie, second_movie] if movie(first_movie).is_some()
                && movie(second_movie).is_some() && defeated(second, behavior_offset + 1, 1)
                    .is_some_and(|id| actors.iter().filter(|a| a.nonblocking && a.template == id).count() == 2
                        && actors.iter().any(|a| a.boss && a.nonblocking && a.template == id)) => {
                // 真首领死亡后再由演出分身的数量触发第二段电影，不生成第二份击杀。
            }
            [enable, sweep, destroy] if enables_sweep(enable, trigger_offset + 1) && matches!(*destroy,
                [("[BEHAVIOR]", []), ("[DESTROY]", []), ("[/BEHAVIOR]", [])]) => {
                let [("[TRIGGER]", []), ("[ENABLE]", [off]), ("[WHICH MONSTER]", []),
                    ("[CHECKUP]", []), ("[IS INDEX]", [id]), ("[/IS INDEX]", []), ("[/CHECKUP]", []),
                    ("[CHECKED NO]", []), ("[>]", [count]), ("[DO BEHAVIOR]", [owner, action]),
                    ("[/TRIGGER]", [])] = *sweep else { bail!("未知的首领清场动作") };
                ensure!(word(off) == Some("OFF") && word(owner) == Some("CHECKUP OBJECT")
                    && integer(action) == Some(behavior_offset + 1),
                    "首领清场条件不符");
                threshold = usize::try_from(integer(count).context("清场数量无效")?)?;
                let template = u32::try_from(integer(id).context("清场怪物无效")?)?;
                for actor in actors.iter().filter(|m| !m.boss && !m.nonblocking && m.template == template) {
                    retirements.push(actor.ordinal);
                }
                ensure!(!retirements.is_empty(), "首领清场缺少目标");
            }
            [last] if matches!(*last, [
                ("[BEHAVIOR]", []), ("[CINEMATIC]", [_]),
                ("[KILL ALL MONSTER NOT BOSS]", []), ("[/BEHAVIOR]", []),
            ]) => {
                // 过场清场只撤下仍存活的普通敌人，不产生额外击杀、经验或任务进度。
                for actor in actors.iter().filter(|actor| !actor.boss && !actor.nonblocking) {
                    ensure!(!actor.cinematic_retirement && actor.deferred_parent.is_none(),
                        "首领清场含独立撤场或延迟生成的敌人");
                    retirements.push(actor.ordinal);
                }
            }
            [enable, sweep, destroy, finish] => {
                ensure!(
                    enables_sweep(enable, trigger_offset + 1)
                        && matches!(
                            *destroy,
                            [("[BEHAVIOR]", []), ("[DESTROY]", []), ("[/BEHAVIOR]", [])]
                        )
                        && (movie(finish).is_some()
                            || matches!(*finish, [("[BEHAVIOR]", []), ("[/BEHAVIOR]", [])])),
                    "首领撤场动作链缺少对应的行为"
                );
                let templates = sweep_targets(sweep, behavior_offset + 1, behavior_offset + 2)
                    .context("首领撤场名单需要按资源模板登记")?;
                let group = actors
                    .iter()
                    .filter(|actor| !actor.boss && !actor.nonblocking)
                    .collect::<Vec<_>>();
                ensure!(
                    !group.is_empty()
                        && group
                            .iter()
                            .all(|actor| !actor.cinematic_retirement
                                && actor.deferred_parent.is_none())
                        && group
                            .iter()
                            .map(|actor| actor.template)
                            .collect::<BTreeSet<_>>()
                            == templates,
                    "首领撤场名单与战局敌人不符"
                );
                // When the same behavior starts a movie after an opening movie,
                // keep the regular actors eligible for the client's kill reports.
                if trigger_offset == 0 || !enable.iter().any(|(tag, _)| *tag == "[CINEMATIC]") {
                    retirements.extend(group.into_iter().map(|actor| actor.ordinal));
                }
            }
            // 剧情 ACT 还可附带动画、被动对象等触发器，未绑定的离场仍然逐个等待客户端上报。
            _ if story && !fields.iter().any(|(tag, _)| *tag == "[CREATE MONSTER]") => (),
            _ => bail!("未支持的首领死亡动作链"),
        }
    } else if final_room && let [trigger, body] = blocks.as_slice()
        && let Some(template) = defeated(trigger, 0, 1)
        && let Some(id) = movie(body)
    {
        // 同模板的普通怪全部击杀后，余下一个演出分身，等原片撤场回执。
        ensure!(actors.iter().filter(|m| m.nonblocking && m.template == template).count() == 1
            && actors.iter().any(|m| m.boss && m.nonblocking && m.template == template)
            && actors.iter().any(|m| !m.nonblocking && m.template == template),
            "过场触发名单与末房怪物不符");
        let movie = cinematic::read_movie(scene, id)?;
        let retired = cinematic::validate_movie(&movie, map, actors, false, true)?;
        ensure!(!retired.is_empty() && retired.values().all(|reward| !reward), "演出首领应无奖励撤场");
        for actor in actors.iter_mut().filter(|m| retired.contains_key(&m.ordinal)) {
            actor.nonblocking = false;
            actor.cinematic_retirement = true;
        }
    } else if let [start, body] = blocks.as_slice()
        && startup(start)
        && let Some(id) = movie(body)
    {
        if story && !scene.archive.shared_list("list/cinematic.lst")?.contains_key(&id.value) {
            return Ok((retirements, threshold));
        }
        let movie = cinematic::read_movie(scene, id)?;
        if actors.iter().any(|a| a.cinematic_retirement)
            && !cinematic::preserve_confirmed_kills(&movie, map, actors, story)?
            && !story
        {
            cinematic::validate(scene, path, map, tokens, actors)?;
            return Ok((retirements, threshold));
        }
    } else {
        ensure!(
            !fields
                .iter()
                .any(|(tag, _)| *tag == "[CREATE MONSTER]" || !story && matches!(*tag, "[CHANGE MAP]" | "[DESTROY]")),
            "地图动作需要未支持的战局行为"
        );
    }
    for (tag, values) in &fields {
        if *tag == "[CINEMATIC]" {
            let [id] = values else {
                bail!("地图动作缺少过场编号")
            };
            // 缺失电影索引不能作为击杀或撤场证据，MAP 上的敌人仍需客户端逐个上报。
            if story && !scene.archive.shared_list("list/cinematic.lst")?.contains_key(&id.value) {
                continue;
            }
            let movie = cinematic::read_movie(scene, id)?;
            ensure!(
                !sections(&movie)
                    .any(|(tag, _)| tag == "[CREATE MONSTER]" || !story && tag == "[CHANGE MAP]"),
                "非分层过场含未支持的切图或新增怪物"
            );
        }
    }
    if story {
        // ACT 可以使用 GET OUT，或由 MOB 自身移除。未声明 CMT DESTROY 时仍须等待真实回执。
        for actor in actors.iter_mut().filter(|a| a.nonblocking) {
            actor.cinematic_retirement = true;
        }
    } else {
        cinematic::validate_tutorial_retirements(scene, path, map, tokens, actors, true)?;
    }
    Ok((retirements, threshold))
}

// 途中演出以展示首领归零开门，随后逐个报告同组目标。保留掉落，不预先代杀。
pub(super) fn encounter_sweep(map: &[Token], blocks: &[&[Field<'_>]], actors: &mut [Monster]) {
    let [start, intro, death, exit, sweep, destroy] = blocks else { return };
    let Some(boss) = defeated(death, 1, 0) else { return };
    let [
        ("[BEHAVIOR]", []), ("[SET TRIGGER ENABLE]", [trigger, on]),
        ("[CINEMATIC]", [_]), ("[/BEHAVIOR]", []),
    ] = *exit else { return };
    let [
        ("[TRIGGER]", []), ("[LIMIT]", [limit]), ("[ENABLE]", [off]),
        ("[WHICH MONSTER]", []), ("[CHECKUP]", []), ("[IS INDEX]", [target]),
        ("[/IS INDEX]", []), ("[/CHECKUP]", []),
        ("[DO BEHAVIOR]", [owner, command]), ("[/TRIGGER]", []),
    ] = *sweep else { return };
    if !startup(start) || movie(intro).is_none()
        || integer(trigger) != Some(2) || word(on) != Some("ON")
        || integer(limit) != Some(1) || word(off) != Some("OFF")
        || word(owner) != Some("CHECKUP OBJECT") || integer(command) != Some(2)
        || !matches!(*destroy, [("[BEHAVIOR]", []), ("[DESTROY]", []), ("[/BEHAVIOR]", [])])
    {
        return;
    }
    let Some(target) = super::positive(target) else { return };
    let mut leaders = actors.iter().filter(|a| a.boss);
    let Some(leader) = leaders.next() else { return };
    let fields: Vec<_> = sections(map).collect();
    let teams = super::field(&fields, "[monster team]");
    if leaders.next().is_some() || !leader.nonblocking || leader.template != boss || leader.ai_character
        || teams.get(leader.ordinal as usize).and_then(super::positive).is_none()
        || !super::field(&fields, "[monster]").windows(3).any(|row|
            row.iter().filter_map(word).eq(["[cinematic]", "[displayhuntdummy]", "[boss]"]))
        || !actors.iter().any(|a| !a.nonblocking)
        || actors.iter().any(|a| !a.nonblocking && (a.template != target || a.ai_character
            || a.cinematic_retirement || a.deferred_parent.is_some()))
    {
        return;
    }
    for actor in actors.iter_mut().filter(|a| a.boss || !a.nonblocking) {
        actor.nonblocking = false;
        actor.cinematic_retirement = false;
        actor.experience = 0;
    }
}

/// FRAME / CHECK TIME 在首领死亡后启用另一个触发器，用模板清除残余敌人。
fn death_sweep(blocks: &[&[Field<'_>]], actors: &[Monster]) -> Option<(Vec<u32>, usize)> {
    let triggers: Vec<_> = blocks.iter().filter(|b| b.first().is_some_and(|t| t.0 == "[TRIGGER]")).collect();
    let behaviors: Vec<_> = blocks.iter().filter(|b| b.first().is_some_and(|t| t.0 == "[BEHAVIOR]")).collect();
    let boss = actors.iter().find(|a| a.boss && !a.nonblocking)?;
    let first = **triggers.iter().find(|trigger|
        trigger.iter().any(|(tag,v)| *tag == "[IS INDEX]" && matches!(v, [id] if id.value == boss.template as i32))
        && trigger.iter().any(|(tag,v)| match (*tag, *v) {
            ("[==]" | "[<=]", [n]) => integer(n) == Some(0),
            ("[<]", [n]) => integer(n) == Some(1),
            _ => false,
        }))?;
    for (tag, values) in first {
        let ("[DO BEHAVIOR]", [owner, index]) = (*tag, *values) else { continue; };
        if word(owner) != Some("ME") { continue; }
        let body = behaviors.get(usize::try_from(integer(index)?).ok()?)?;
        let Some(index) = body.iter().find_map(|(tag, v)| match (*tag, *v) {
            ("[SET TRIGGER ENABLE]", [idx, on]) if word(on) == Some("ON") => integer(idx),
            _ => None,
        }) else { continue };
        let trigger = triggers.get(usize::try_from(index).ok()?)?;
        let target = trigger.iter().find(|(tag, _)| *tag == "[IS INDEX]")?.1;
        // 取撤场触发器自身的剩余数量条件，不能沿用首领死亡的零计数。
        let threshold = match trigger.iter().position(|(tag, _)| *tag == "[CHECKED NO]") {
            None => 0,
            Some(at) => match trigger.get(at + 1)? {
                ("[>]", [count]) => usize::try_from(integer(count)?).ok()?,
                ("[>=]", [count]) => usize::try_from(integer(count)?).ok()?.saturating_sub(1),
                _ => return None,
            },
        };
        let [owner, command] = trigger.iter().find(|(tag, _)| *tag == "[DO BEHAVIOR]")?.1 else { return None };
        let destroy = behaviors.get(usize::try_from(integer(command)?).ok()?)?;
        if word(owner) == Some("CHECKUP OBJECT") && destroy.iter().any(|(tag, _)| *tag == "[DESTROY]") {
            let ids = actors.iter().filter(|a| !a.boss && !a.nonblocking && target.iter().any(|t| t.value == a.template as i32))
                .map(|a| a.ordinal).collect::<Vec<_>>();
            return (!ids.is_empty()).then_some((ids, threshold));
        }
    }
    None
}

// Q6209 两个相邻房的同版清场电影，严格核对怪物队伍清零的启用与关闭动作。
pub(super) fn adjacent_hunt_movie(
    scene: &mut super::maps::SceneScripts<'_>, path: &str, tokens: &[Token], opening: Option<i32>, ending: i32,
) -> Result<()> {
    let action = cinematic::map_action(scene, path, tokens)?;
    let fields: Vec<_> = sections(&action).collect();
    let blocks: Vec<_> = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    let (trigger, behavior, index) = match (opening, blocks.as_slice()) {
        (None, [trigger, behavior]) => (*trigger, *behavior, 0),
        (Some(id), [start, intro, trigger, behavior])
            if startup(start) && movie(intro).and_then(integer) == Some(id) => (*trigger, *behavior, 1),
        _ => bail!("剧情回访清场电影链不符"),
    };
    ensure!(matches!(trigger, [
        ("[TRIGGER]", []), ("[ENABLE]", [on]), ("[CHECK TIME]", [time]), ("[WHICH MONSTER]", []),
        ("[CHECKUP]", []), ("[IS TEAM]", [team]), ("[/IS TEAM]", []), ("[/CHECKUP]", []),
        ("[CHECKED NO]", []), ("[<=]", [count]), ("[DO BEHAVIOR]", [owner, command]), ("[/TRIGGER]", []),
    ] if word(on) == Some("ON") && integer(time) == Some(100) && word(team) == Some("MONSTER TEAM")
        && integer(count) == Some(0) && word(owner) == Some("ME") && integer(command) == Some(index))
        && matches!(behavior, [("[BEHAVIOR]", []), ("[SET TRIGGER ENABLE]", [trigger, off]),
            ("[CINEMATIC]", [id]), ("[/BEHAVIOR]", [])] if integer(trigger) == Some(index)
                && word(off) == Some("OFF") && integer(id) == Some(ending)),
        "剧情回访怪物队伍清零动作不符");
    Ok(())
}

pub(super) fn startup(trigger: &[Field<'_>]) -> bool {
    matches!(trigger, [
        ("[TRIGGER]", []), ("[LIMIT]", [limit]), ("[ON START MAP]", []),
        ("[DO BEHAVIOR]", [owner, index]), ("[/TRIGGER]", []),
    ] if integer(limit) == Some(1) && word(owner) == Some("ME") && integer(index) == Some(0))
        || matches!(trigger, [
        ("[TRIGGER]", []), ("[ON START MAP]", []), ("[DO BEHAVIOR]", [owner, index]), ("[/TRIGGER]", []),
    ] if word(owner) == Some("ME") && integer(index) == Some(0))
}

pub(super) fn movie<'a>(behavior: &[Field<'a>]) -> Option<&'a Token> {
    match behavior {
        [
            ("[BEHAVIOR]", []),
            ("[CINEMATIC]", [movie]),
            ("[/BEHAVIOR]", []),
        ] => Some(movie),
        _ => None,
    }
}

// 开场后逐帧检查指定模板的剩余数量，清零时由地图自身播放第二段影片。
pub(super) fn frame_movies(action: &[Token]) -> Option<(u32, &Token, &Token)> {
    let fields: Vec<_> = sections(action).collect();
    let blocks: Vec<_> = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    let [start, intro, trigger, outro] = blocks.as_slice() else { return None };
    let (target, 0) = frame_trigger(trigger, 1)? else { return None };
    if !startup(start) { return None; }
    Some((target, movie(intro)?, movie(outro)?))
}

pub(super) fn frame_trigger(trigger: &[Field<'_>], behavior: i32) -> Option<(u32, u32)> {
    let ([target], count) = frame_condition(trigger, behavior)? else { return None };
    Some((super::positive(target)?, count))
}

pub(super) fn frame_condition<'a>(trigger: &[Field<'a>], behavior: i32) -> Option<(&'a [Token], u32)> {
    let [
        ("[TRIGGER]", []), ("[FRAME]", [a, b]), ("[WHICH MONSTER]", []), ("[CHECKUP]", []),
        ("[IS INDEX]", targets), ("[/IS INDEX]", []), ("[/CHECKUP]", []), ("[CHECKED NO]", []),
        ("[==]", [count]), ("[DO BEHAVIOR]", [owner, command]), ("[/TRIGGER]", []),
    ] = trigger else { return None };
    if integer(a) != Some(0) || integer(b) != Some(0)
        || word(owner) != Some("ME") || integer(command) != Some(behavior)
    {
        return None;
    }
    Some((*targets, u32::try_from(integer(count)?).ok()?))
}

// 计数比较位于 CHECKUP 内，不能套用普通死亡触发器。
pub(super) fn escort_trigger(trigger: &[Field<'_>]) -> Option<u32> {
    let [
        ("[TRIGGER]", []), ("[LIMIT]", [limit]), ("[WHICH MONSTER]", []),
        ("[CHECKUP]", []), ("[IS INDEX]", [id]), ("[/IS INDEX]", []),
        ("[CHECKED NO]", []), (op, [n]), ("[/CHECKUP]", []),
        ("[DO BEHAVIOR]", [owner, action]), ("[/TRIGGER]", []),
    ] = trigger else { return None };
    if integer(limit)? != 1 || word(owner)? != "ME" || integer(action)? != 1
        || !matches!((*op, integer(n)?), ("[==]", 0) | ("[<]", 1))
    {
        return None;
    }
    super::positive(id)
}

pub(super) fn defeated(trigger: &[Field<'_>], action: i32, remaining: usize) -> Option<u32> {
    let [
        ("[TRIGGER]", []),
        ("[LIMIT]", [limit]),
        ("[WHICH MONSTER]", []),
        body @ ..,
        ("[DO BEHAVIOR]", [owner, index]),
        ("[/TRIGGER]", []),
    ] = trigger
    else {
        return None;
    };
    if integer(limit)? != 1 || word(owner)? != "ME" || integer(index)? != action {
        return None;
    }
    let template = match body {
        [
            ("[CHECKUP]", []),
            ("[IS INDEX]", [id]),
            ("[/IS INDEX]", []),
            ("[HP]", []),
            ("[==]", [health, unit]),
            ("[/CHECKUP]", []),
        ] if remaining == 0 && integer(health) == Some(0) && matches!(word(unit), Some("%" | "POINT")) => id,
        [
            ("[CHECKUP]", []),
            ("[IS INDEX]", [id]),
            ("[/IS INDEX]", []),
            ("[/CHECKUP]", []),
            ("[CHECKED NO]", []),
            (operator, [count]),
        ]
        | [
            ("[IS INDEX]", [id]),
            ("[/IS INDEX]", []),
            ("[CHECKED NO]", []),
            (operator, [count]),
        ] if (*operator == "[==]" && integer(count)? == i32::try_from(remaining).ok()?)
            || (*operator == "[<]" && remaining == 0 && integer(count)? == 1) =>
        {
            id
        }
        _ => return None,
    };
    u32::try_from(integer(template)?).ok()
}

fn enables_sweep(behavior: &[Field<'_>], trigger: i32) -> bool {
    let body = match behavior {
        [("[BEHAVIOR]", []), body @ .., ("[/BEHAVIOR]", [])] => body,
        _ => return false,
    };
    match body {
        [("[SET TRIGGER ENABLE]", [index, enabled])]
        | [
            ("[CINEMATIC]", [_]),
            ("[SET TRIGGER ENABLE]", [index, enabled]),
        ] => integer(index) == Some(trigger) && word(enabled) == Some("ON"),
        _ => false,
    }
}

fn sweep_targets(trigger: &[Field<'_>], destroy: i32, finish: i32) -> Option<BTreeSet<u32>> {
    let [
        ("[TRIGGER]", []),
        ("[LIMIT]", [limit]),
        ("[ENABLE]", [off]),
        ("[WHICH MONSTER]", []),
        ("[CHECKUP]", []),
        ("[IS INDEX]", templates),
        ("[/IS INDEX]", []),
        ("[/CHECKUP]", []),
        condition @ ..,
        ("[DO BEHAVIOR]", [object, retire]),
        ("[DO BEHAVIOR]", [owner, after]),
        ("[/TRIGGER]", []),
    ] = trigger
    else {
        return None;
    };
    if integer(limit)? != 1
        || word(off)? != "OFF"
        || word(object)? != "CHECKUP OBJECT"
        || word(owner)? != "ME"
        || integer(retire)? != destroy
        || integer(after)? != finish
        || !(condition.is_empty()
            || matches!(condition, [("[CHECKED NO]", []), ("[>=]", [count])] if integer(count) == Some(0)))
    {
        return None;
    }
    let ids = templates
        .iter()
        .map(|token| u32::try_from(integer(token)?).ok())
        .collect::<Option<BTreeSet<_>>>()?;
    (ids.len() == templates.len()).then_some(ids)
}

fn integer(token: &Token) -> Option<i32> {
    (token.kind == 0).then_some(token.value)
}
