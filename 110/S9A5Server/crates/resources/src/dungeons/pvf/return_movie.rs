use super::{
    Archive, Monster, Token, actions, cinematic, maps::SceneScripts, positive, resource_path,
    sections, word,
};
use crate::dungeons::ReturnMovie;
use anyhow::Result;

/// 末层 CMT 在切图前改变被动对象动作。原图复用同一模板，但两张图的摆放序号独立。
pub(super) fn read(
    scene: &mut SceneScripts<'_>,
    exit: &[Token],
    layer: &[Token],
    map: u32,
    original: &[Token],
    actors: &mut [Monster],
) -> Result<Option<Box<ReturnMovie>>> {
    let fields: Vec<_> = sections(exit)
        .take_while(|(tag, _)| *tag != "[CHANGE MAP]")
        .collect();
    for row in fields.windows(9) {
        let [
            ("[ACTOR]", []),
            ("[TYPE]", []),
            ("[PASSIVE OBJECT]", []),
            ("[INDEX]", [index]),
            ("[POS]", [_, _]),
            ("[/ACTOR]", []),
            ("[SET ACTION]", []),
            ("[CUSTOM]", [custom]),
            ("[NOW]", []),
        ] = row
        else {
            continue;
        };
        let Some(template) = ordinal(index).and_then(|n| passive_objects(layer).nth(n)) else {
            continue;
        };
        if !passive_objects(original).any(|id| id == template) {
            continue;
        }
        let objects = scene.archive.shared_list("list/passiveobject.lst")?;
        let Some(path) = objects.get(&template) else {
            continue;
        };
        let path = resource_path("passiveobject", path);
        let object = scene.read(&path)?;
        let Some((_, names)) = sections(&object).find(|(tag, _)| *tag == "[etc action]") else {
            continue;
        };
        let Some(name) = ordinal(custom).and_then(|n| names.get(n)).and_then(word) else {
            continue;
        };
        let Some((dir, _)) = path.rsplit_once('/') else {
            continue;
        };
        let custom = scene.read(&format!(
            "{dir}/{}",
            name.replace('\\', "/").to_ascii_lowercase()
        ))?;
        let basic = scene.read(&cinematic::action_path(&path, &object)?)?;
        let Some(id) = triggered_movie(scene.archive, &object, &custom, &basic, map) else {
            continue;
        };
        let movie = cinematic::read_movie(scene, id)?;
        let monsters = cinematic::validate_movie(&movie, map, actors, false, true)?;
        for actor in actors
            .iter_mut()
            .filter(|a| !a.ai_character && a.nonblocking)
        {
            if monsters.get(&actor.ordinal) == Some(&false) {
                actor.cinematic_retirement = true;
            }
        }
        return Ok(Some(Box::new(ReturnMovie {
            id: id.value as u32,
            monsters,
        })));
    }
    Ok(None)
}

fn passive_objects(map: &[Token]) -> impl Iterator<Item = i32> {
    sections(map)
        .filter(|(tag, _)| *tag == "[passive object]")
        .flat_map(|(_, values)| values.chunks_exact(4))
        .map(|row| row[0].value)
}

fn ordinal(token: &Token) -> Option<usize> {
    (token.kind == 0)
        .then(|| usize::try_from(token.value).ok())
        .flatten()
}

/// 仅解释同一个计数器的初始化、切图前累加、回访比较与复位。未匹配的动作不推断演出。
fn triggered_movie<'a>(
    archive: &Archive,
    object: &[Token],
    custom: &[Token],
    basic: &'a [Token],
    map: u32,
) -> Option<&'a Token> {
    let expression = |t: &Token| {
        (t.kind == 10)
            .then(|| archive.resolve_string(t.value).ok())
            .flatten()
    };
    let custom: Vec<_> = sections(custom).collect();
    let update = custom.windows(3).find_map(|row| match row {
        [
            ("[TRIGGER]", []),
            ("[ON SET ACTION]", []),
            ("[UPDATE VAR]", [name]),
        ] => word(name),
        _ => None,
    })?;
    let (var, increment) = custom.iter().find_map(|field| match field {
        ("[UPDATE VAR]", [name, var, expr]) if word(name) == Some(update) => {
            Some((word(var)?, expression(expr)?))
        }
        _ => None,
    })?;
    let (left, step) = increment.split_once('+')?;
    if left.trim() != var {
        return None;
    }
    let initial = sections(object).find_map(|field| match field {
        ("[create var]", [name, value]) if word(name) == Some(var) => {
            expression(value)?.parse::<i32>().ok()
        }
        _ => None,
    })?;
    let count = initial.checked_add(step.trim().parse().ok()?)?;
    let fields: Vec<_> = sections(basic).collect();
    let behavior = fields.windows(8).find_map(|row| {
        let [
            ("[BEGIN IF]", []),
            ("[MAP INDEX]", [target]),
            ("[/MAP INDEX]", []),
            ("[COMPARE VAR]", [counter]),
            ("[==]", [value]),
            ("[UPDATE VAR]", [reset]),
            ("[DO BEHAVIOR]", [who, index]),
            ("[END IF]", []),
        ] = row
        else {
            return None;
        };
        if positive(target) != Some(map)
            || expression(counter)? != var
            || count == initial
            || expression(value)?.parse::<i32>().ok()? != count
            || word(who)? != "ME"
        {
            return None;
        }
        let reset = word(reset)?;
        fields.iter().find_map(|field| match field {
            ("[UPDATE VAR]", [name, variable, value])
                if word(name) == Some(reset)
                    && word(variable) == Some(var)
                    && expression(value)?.parse::<i32>().ok()? == initial =>
            {
                ordinal(index)
            }
            _ => None,
        })
    })?;
    fields
        .split_inclusive(|(tag, _)| *tag == "[/BEHAVIOR]")
        .filter_map(|block| {
            block
                .iter()
                .position(|(tag, _)| *tag == "[BEHAVIOR]")
                .map(|n| &block[n..])
        })
        .nth(behavior)
        .and_then(actions::movie)
}
