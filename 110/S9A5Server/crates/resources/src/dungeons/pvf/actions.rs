use super::{Monster, cinematic, resource_path, sections, word};
use crate::pvf::{Archive, Token};
use anyhow::{Context, Result, bail, ensure};
use std::collections::BTreeSet;

type Field<'a> = (&'a str, &'a [Token]);

pub(super) fn validate_allies(archive: &mut Archive, map: &[Token], validated: &mut BTreeSet<i32>) -> Result<()> {
    for (_, values) in
        sections(map).filter(|(tag, values)| *tag == "[ai character]" && !values.is_empty())
    {
        let [id, x, y, z, kind, mode, a, b] = values else {
            bail!("未支持的地图协助角色")
        };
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
        ensure!(
            sections(&tokens).any(|(tag, values)| tag == "[hp destroy]"
                && matches!(values, [hp] if integer(hp) == Some(0))),
            "地图协助角色具有未支持的清场条件"
        );
        validated.insert(id.value);
    }
    Ok(())
}

// MAP 的 APC 和普通怪物各自从序号 0 开始，房内对象键则由战局统一分配。
pub(super) fn characters(
    scene: &mut super::maps::SceneScripts<'_>, map: &[Token], actors: &mut Vec<Monster>, tutorial: bool,
) -> Result<()> {
    let mut ordinal = 0;
    for (_, values) in sections(map).filter(|(tag, values)| *tag == "[ai character]" && !values.is_empty()) {
        let list = scene.archive.shared_list("list/aicharacter.lst")?;
        let (rows, rest) = values.as_chunks::<8>();
        ensure!(rest.is_empty(), "地图角色摆放行不完整");
        for [id, x, y, z, faction, rank, a, b] in rows {
            ensure!([id, x, y, z, a, b].into_iter().all(|t| integer(t).is_some())
                && a.value == 0 && b.value == 0, "地图角色摆放字段无效");
            let (nonblocking, boss) = match (word(faction), word(rank)) {
                (Some("[character]"), Some("[normal]")) => (true, false),
                (Some("[monster]"), Some("[normal]")) if tutorial => (false, false),
                (Some("[monster]"), Some("[boss]")) if tutorial => (false, true),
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
                ai_character: true,
                nonblocking,
                cinematic_retirement: false,
                experience: 0,
                deferred_parent: None,
                drops: Box::default(),
            });
            ordinal += 1;
        }
    }
    Ok(())
}

pub(super) fn interpret(
    scene: &mut super::maps::SceneScripts<'_>,
    path: &str,
    map: u32,
    tokens: &[Token],
    actors: &mut [Monster],
    final_room: bool,
) -> Result<(Vec<u32>, usize)> {
    if !sections(tokens).any(|(tag, _)| tag == "[basic action]") {
        ensure!(
            !actors.iter().any(|actor| actor.cinematic_retirement),
            "撤场对象没有原始动作脚本"
        );
        return Ok((Vec::new(), 0));
    }
    let action_path = cinematic::action_path(path, tokens)?;
    if !scene.archive.contains(&action_path)? && !actors.iter().any(|actor| actor.cinematic_retirement) {
        // A MAP can reference a client-only action without assigning any of its actors
        // to the script. The server still requires normal C39/C45 for these rooms.
        return Ok((Vec::new(), 0));
    }
    let action = scene.read(&action_path)?;
    let fields = sections(&action).collect::<Vec<_>>();
    let blocks = fields
        .split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]"))
        .collect::<Vec<_>>();
    // 普通战斗房的延时播放由客户端执行。索引缺项时不推断任何撤场或切图。
    if !final_room && !actors.is_empty()
        && actors.iter().all(|a| !a.nonblocking && !a.cinematic_retirement && !a.boss)
        && let [[("[TRIGGER]", []), ("[LIMIT]", [limit]), ("[DELAY DO BEHAVIOR]", [owner, index, delay]),
            ("[/TRIGGER]", [])], behavior] = blocks.as_slice()
        && integer(limit) == Some(1) && word(owner) == Some("ME") && integer(index) == Some(0)
        && integer(delay).is_some_and(|ms| ms > 0)
        && let Some(id) = movie(behavior).and_then(integer)
        && !scene.archive.shared_list("list/cinematic.lst")?.contains_key(&id)
    {
        return Ok((Vec::new(), 0));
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
    if let Some((death, tail)) = fight.split_first()
        && let Some(boss) = defeated(death, behavior_offset, 0)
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
            actor.experience = 0;
        }
    } else if let [start, body] = blocks.as_slice()
        && startup(start)
        && let Some(id) = movie(body)
    {
        let movie = cinematic::read_movie(scene, id)?;
        if !cinematic::preserve_confirmed_kills(&movie, map, actors)?
            && actors.iter().any(|actor| actor.cinematic_retirement)
        {
            cinematic::validate(scene, path, map, tokens, actors)?;
            return Ok((retirements, threshold));
        }
    } else {
        ensure!(
            !fields
                .iter()
                .any(|(tag, _)| matches!(*tag, "[CREATE MONSTER]" | "[CHANGE MAP]" | "[DESTROY]")),
            "地图动作需要未支持的战局行为"
        );
    }
    for (tag, values) in &fields {
        if *tag == "[CINEMATIC]" {
            let [id] = values else {
                bail!("地图动作缺少过场编号")
            };
            let movie = cinematic::read_movie(scene, id)?;
            ensure!(
                !sections(&movie)
                    .any(|(tag, _)| matches!(tag, "[CHANGE MAP]" | "[CREATE MONSTER]")),
                "非分层过场含未支持的切图或新增怪物"
            );
        }
    }
    cinematic::validate_tutorial_retirements(scene, path, map, tokens, actors, true)?;
    Ok((retirements, threshold))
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
