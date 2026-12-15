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
pub(super) fn tutorial_characters(
    scene: &mut super::maps::SceneScripts<'_>, map: &[Token], actors: &mut Vec<Monster>,
) -> Result<()> {
    let mut ordinal = 0;
    for (_, values) in sections(map).filter(|(tag, values)| *tag == "[ai character]" && !values.is_empty()) {
        let list = scene.archive.shared_list("list/aicharacter.lst")?;
        let (rows, rest) = values.as_chunks::<8>();
        ensure!(rest.is_empty(), "教程角色摆放行不完整");
        for [id, x, y, z, faction, rank, a, b] in rows {
            ensure!([id, x, y, z, a, b].into_iter().all(|t| integer(t).is_some())
                && a.value == 0 && b.value == 0, "教程角色摆放字段无效");
            let (nonblocking, boss) = match (word(faction), word(rank)) {
                (Some("[character]"), Some("[normal]")) => (true, false),
                (Some("[monster]"), Some("[normal]")) => (false, false),
                (Some("[monster]"), Some("[boss]")) => (false, true),
                _ => bail!("未知的教程角色阵营或品质"),
            };
            let path = list.get(&id.value).context("教程角色未登记")?;
            let data = scene.read(&resource_path("aicharacter", path))?;
            let info = sections(&data).find(|(tag, _)| *tag == "[minimum info]")
                .context("教程角色缺少基础信息")?.1;
            let [name, job, grow, stage, team, level, ..] = info else { bail!("教程角色基础字段不完整") };
            ensure!(matches!(name.kind, 6 | 8)
                && [job, grow, stage, team, level].into_iter().all(|t| t.kind == 0)
                && level.value > 0, "教程角色基础信息无效");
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
) -> Result<Vec<u32>> {
    if !sections(tokens).any(|(tag, _)| tag == "[basic action]") {
        ensure!(
            !actors.iter().any(|actor| actor.cinematic_retirement),
            "撤场对象没有原始动作脚本"
        );
        return Ok(Vec::new());
    }
    let action_path = cinematic::action_path(path, tokens)?;
    if !scene.archive.contains(&action_path)? && !actors.iter().any(|actor| actor.cinematic_retirement) {
        // A MAP can reference a client-only action without assigning any of its actors
        // to the script. The server still requires normal C39/C45 for these rooms.
        return Ok(Vec::new());
    }
    let action = scene.read(&action_path)?;
    let fields = sections(&action).collect::<Vec<_>>();
    let blocks = fields
        .split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]"))
        .collect::<Vec<_>>();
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
    if let Some((death, tail)) = fight.split_first()
        && let Some(boss) = death_boss(death, behavior_offset)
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
    } else if let [start, body] = blocks.as_slice()
        && startup(start)
        && let Some(id) = movie(body)
    {
        let movie = cinematic::read_movie(scene, id)?;
        if !cinematic::preserve_confirmed_kills(&movie, map, actors)?
            && actors.iter().any(|actor| actor.cinematic_retirement)
        {
            cinematic::validate(scene, path, map, tokens, actors)?;
            return Ok(retirements);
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
    Ok(retirements)
}

fn startup(trigger: &[Field<'_>]) -> bool {
    matches!(trigger, [
        ("[TRIGGER]", []), ("[LIMIT]", [limit]), ("[ON START MAP]", []),
        ("[DO BEHAVIOR]", [owner, index]), ("[/TRIGGER]", []),
    ] if integer(limit) == Some(1) && word(owner) == Some("ME") && integer(index) == Some(0))
        || matches!(trigger, [
        ("[TRIGGER]", []), ("[ON START MAP]", []), ("[DO BEHAVIOR]", [owner, index]), ("[/TRIGGER]", []),
    ] if word(owner) == Some("ME") && integer(index) == Some(0))
}

fn movie<'a>(behavior: &[Field<'a>]) -> Option<&'a Token> {
    match behavior {
        [
            ("[BEHAVIOR]", []),
            ("[CINEMATIC]", [movie]),
            ("[/BEHAVIOR]", []),
        ] => Some(movie),
        _ => None,
    }
}

fn death_boss(trigger: &[Field<'_>], action: i32) -> Option<u32> {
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
        ] if integer(health) == Some(0) && matches!(word(unit), Some("%" | "POINT")) => id,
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
        ] if matches!(
            (*operator, integer(count)),
            ("[==]", Some(0)) | ("[<]", Some(1))
        ) =>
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
