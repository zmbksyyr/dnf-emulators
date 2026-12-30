use super::{Monster, maps::SceneScripts, word};
use std::sync::Arc;
use crate::{pvf::tokens::{resource_path, sections}, pvf::Token};
use anyhow::{Context, Result, ensure};
use std::collections::{BTreeMap, BTreeSet};

pub(super) fn validate(
    scene: &mut SceneScripts<'_>, map_path: &str, map_id: u32, map: &[Token], actors: &[Monster],
) -> Result<()> {
    let movie = startup_movie(scene, map_path, map)?;
    validate_movie(&movie, map_id, actors, false, false).map(drop)
}

pub(super) fn validate_layer_entry(
    scene: &mut SceneScripts<'_>, map_path: &str, map_id: u32, map: &[Token], actors: &mut [Monster],
) -> Result<()> {
    // 带战斗触发器的分层与入图即切层不同，前者先在原图等死亡回执。
    if !sections(map).any(|(tag, _)| tag == "[basic action]") {
        return Ok(());
    }
    let action = map_action(scene, map_path, map)?;
    if sections(&action).filter(|(tag, _)| *tag == "[TRIGGER]").count() != 1
        || !sections(&action).any(|(tag, _)| tag == "[ON START MAP]") {
        return super::actions::story_encounter(scene, map_path, map, actors, true);
    }
    let Some(id) = sections(&action).find_map(|(tag,v)| match (tag,v) {
        ("[CINEMATIC]", [id]) => Some(id),
        _ => None,
    }) else { return super::actions::story_encounter(scene, map_path, map, actors, true) };
    let movie = read_movie(scene, id)?;
    if !sections(&movie).any(|(tag, _)| tag == "[CHANGE MAP]") {
        return super::actions::story_encounter(scene, map_path, map, actors, true);
    }
    let retired = validate_movie(&movie, map_id, actors, true, true)?;
    // 入图即切换的演出仅等待明确的撤场对象。未指定撤场的演出角色随地图卸载。
    for actor in actors.iter_mut().filter(|actor| actor.cinematic_retirement && !retired.contains_key(&actor.ordinal)) {
        actor.nonblocking = true;
    }
    for actor in actors.iter_mut().filter(|a| retired.contains_key(&a.ordinal)) {
        actor.cinematic_retirement = !retired[&actor.ordinal];
    }
    Ok(())
}

pub(super) fn preserve_confirmed_kills(movie: &[Token], map_id: u32, actors: &mut [Monster], story: bool) -> Result<bool> {
    let fields = sections(movie).collect::<Vec<_>>();
    let destroys = fields.windows(10).filter_map(|row| {
        if let [("[ACTOR]", []), ("[TYPE]", []), ("[MONSTER]", []), ("[INDEX]", [index]),
            ("[POS]", [_, _]), ("[/ACTOR]", []), ("[DESTROY]", []), ("[IS SHOW DIE]", [visible]),
            ("[IS REWARD]", [reward]), ("[/DESTROY]", [])] = row
        {
            Some((usize::try_from(integer(index)?).ok()?, integer(visible)?, integer(reward)?))
        } else {
            None
        }
    }).collect::<Vec<_>>();
    if !fields.iter().any(|(tag, row)| *tag == "[IS REWARD]" && matches!(row, [reward] if integer(reward) == Some(1))) {
        return Ok(false);
    }
    let maps = fields.iter().filter_map(|(tag, row)| (*tag == "[MAP]").then_some(*row)).collect::<Vec<_>>();
    if story {
        // 同一场景可混用被动对象、APC 和怪物，只有本房的怪物可以获得击杀奖励。
        if !maps.iter().any(|v| matches!(v, [id] if integer(id) == Some(map_id as i32))) {
            return Ok(false);
        }
        for (index, _, reward) in destroys {
            if reward == 1 && let Some(actor) = actors.get_mut(index)
                .filter(|a| !a.ai_character && !a.nonblocking && a.ordinal as usize == index)
            {
                actor.cinematic_retirement = false;
            }
        }
        return Ok(true);
    }
    ensure!(fields.iter().filter(|(tag, _)| *tag == "[DESTROY]").count() == destroys.len()
        && matches!(maps.as_slice(), [[id]] if integer(id) == i32::try_from(map_id).ok()),
        "带奖励的过场击杀没有明确的当前房间与怪物对象");
    let mut seen = BTreeSet::new();
    for (index, visible, reward) in destroys {
        let actor = actors.get_mut(index).filter(|actor| actor.ordinal as usize == index && !actor.boss)
            .context("过场击杀对象未在当前房间声明")?;
        ensure!(seen.insert(index), "过场重复声明击杀对象");
        match (visible, reward) {
            (1, 1) if actor.cinematic_retirement && !actor.nonblocking => actor.cinematic_retirement = false,
            (0, 0) if actor.nonblocking => actor.cinematic_retirement = true,
            _ => anyhow::bail!("带奖励的过场只能确认已登记的敌人击杀"),
        }
    }
    Ok(true)
}

pub(super) fn classify_tutorial_objects(
    scene: &mut SceneScripts<'_>, map_path: &str, map: &[Token],
    catalog: &BTreeMap<i32, String>, actors: &mut [Monster],
) -> Result<()> {
    let is_dummy = |actor: &Monster| {
        catalog.get(&(actor.template as i32)).is_some_and(|path| {
            let path = resource_path("monster", path);
            path.strip_prefix("monster/newmonsters/cataclysm/questdummy/")
                .is_some_and(|file| !file.contains('/') && file.ends_with(".mob"))
        })
    };
    if !actors.iter().any(|actor| !actor.nonblocking && !actor.boss
        && !actor.cinematic_retirement && is_dummy(actor))
        || !sections(map).any(|(tag, _)| tag == "[basic action]")
    {
        return Ok(());
    }
    let action = map_action(scene, map_path, map)?;
    let fields = sections(&action).collect::<Vec<_>>();
    let behaviors = fields.iter().enumerate().filter_map(|(index, (tag, _))|
        (*tag == "[BEHAVIOR]").then_some(&fields[index..])).collect::<Vec<_>>();
    let clear_filters = fields.windows(11).filter_map(|trigger| {
        let [("[TRIGGER]", []), ("[LIMIT]", [limit]), ("[WHICH MONSTER]", []), ("[CHECKUP]", []),
            ("[IS INDEX]", templates), ("[/IS INDEX]", []), ("[/CHECKUP]", []), ("[CHECKED NO]", []),
            ("[==]", [count]), ("[DO BEHAVIOR]", [owner, behavior]), ("[/TRIGGER]", [])] = trigger
        else { return None; };
        if integer(limit) != Some(1) || integer(count) != Some(0) || word(owner) != Some("ME") {
            return None;
        }
        let index = usize::try_from(integer(behavior)?).ok()?;
        if !matches!(behaviors.get(index)?.get(..3)?,
            [("[BEHAVIOR]", []), ("[CINEMATIC]", [movie]), ("[/BEHAVIOR]", [])]
                if integer(movie).is_some_and(|id| id > 0))
        {
            return None;
        }
        templates.iter().map(|token| u32::try_from(integer(token)?).ok().filter(|id| *id > 0))
            .collect::<Option<BTreeSet<_>>>()
    }).collect::<Vec<_>>();
    let [combat] = clear_filters.as_slice() else { return Ok(()); };
    let ordinary = actors.iter().filter(|actor| !actor.nonblocking && !actor.cinematic_retirement
        && !is_dummy(actor)).map(|actor| actor.template).collect::<BTreeSet<_>>();
    if combat.is_empty() || *combat != ordinary { return Ok(()); }

    for trigger in fields.windows(10) {
        let [("[TRIGGER]", []), ("[ON SUCCESS TUTORIAL KEY]", [key]), ("[WHICH MONSTER]", []),
            ("[CHECKUP]", []), ("[IS INDEX]", [template]), ("[/IS INDEX]", []), ("[/CHECKUP]", []),
            ("[DO BEHAVIOR]", [owner, behavior]), ("[DO BEHAVIOR]", [second_owner, _]), ("[/TRIGGER]", [])]
            = trigger else { continue; };
        let Some(template) = integer(template).and_then(|id| u32::try_from(id).ok()) else { continue; };
        let Some(index) = integer(behavior).and_then(|id| usize::try_from(id).ok()) else { continue; };
        if integer(key).is_none_or(|id| id <= 0) || word(owner) != Some("CHECKUP OBJECT")
            || word(second_owner) != Some("ME") || combat.contains(&template)
            || !matches!(behaviors.get(index).and_then(|behavior| behavior.get(..3)),
                Some([("[BEHAVIOR]", []), ("[DESTROY]", []), ("[/BEHAVIOR]", [])]))
        {
            continue;
        }
        for actor in actors.iter_mut().filter(|actor| actor.template == template && !actor.boss
            && !actor.cinematic_retirement && is_dummy(actor))
        {
            actor.nonblocking = true;
        }
    }
    Ok(())
}

pub(super) fn validate_tutorial_retirements(
    scene: &mut SceneScripts<'_>, map_path: &str, map_id: u32, map: &[Token], actors: &mut [Monster],
    classify_neutral_display: bool,
) -> Result<()> {
    let required: BTreeSet<_> = actors.iter().filter(|actor| actor.cinematic_retirement).map(|actor| actor.ordinal).collect();
    if required.is_empty() && (!actors.iter().any(|actor| actor.nonblocking)
        || !sections(map).any(|(tag, _)| tag == "[basic action]"))
    {
        return Ok(());
    }
    let action = map_action(scene, map_path, map)?;
    let mut retired = BTreeSet::new();
    for (tag, values) in sections(&action) {
        if tag != "[CINEMATIC]" { continue; }
        let [movie] = values else { anyhow::bail!("教程动作缺少过场编号") };
        let movie = read_movie(scene, movie)?;
        let fields = sections(&movie).collect::<Vec<_>>();
        if !fields.iter().any(|(tag, values)| *tag == "[MAP]" && matches!(values, [id] if integer(id) == i32::try_from(map_id).ok())) {
            ensure!(required.is_empty(), "教程过场地图与当前房间不符");
            continue;
        }
        for row in fields.windows(10) {
            if let [("[ACTOR]", []), ("[TYPE]", []), ("[MONSTER]", []), ("[INDEX]", [index]),
                ("[POS]", [_, _]), ("[/ACTOR]", []), ("[DESTROY]", []), ("[IS SHOW DIE]", [visible]),
                ("[IS REWARD]", [reward]), ("[/DESTROY]", [])] = row
                && let Some(index) = integer(index).and_then(|index| u32::try_from(index).ok())
            {
                let without_reward = integer(visible) == Some(0) && integer(reward) == Some(0);
                if required.contains(&index) {
                    ensure!(without_reward, "过场撤场应无战斗奖励");
                    retired.insert(index);
                } else if classify_neutral_display && integer(reward) == Some(0)
                    && matches!(integer(visible), Some(0 | 1))
                    && let Some(actor) = actors.get_mut(index as usize)
                        .filter(|actor| actor.ordinal == index && actor.nonblocking)
                {
                    actor.cinematic_retirement = true;
                }
            }
        }
        for behavior in fields.split(|(tag, _)| *tag == "[BEHAVIOR]").skip(1) {
            let Some(end) = behavior.iter().position(|(tag, _)| *tag == "[/BEHAVIOR]") else { continue; };
            let Some((target, [("[DESTROY]", []), ("[IS SHOW DIE]", [visible]),
                ("[IS REWARD]", [reward]), ("[/DESTROY]", [])])) = behavior[..end].split_last_chunk::<4>()
            else { continue; };
            if integer(visible) != Some(0) || integer(reward) != Some(0) { continue; }
            let Some(group) = actor_group(target) else { continue; };
            let indices = group.iter().map(|entry| {
                let [("[ACTOR]", []), ("[TYPE]", []), ("[MONSTER]", []), ("[INDEX]", [index]),
                    ("[POS]", [_, _]), ("[/ACTOR]", [])] = entry else { return None; };
                let index = usize::try_from(integer(index)?).ok()?;
                let actor = actors.get(index)?;
                (actor.nonblocking && !actor.boss && actor.ordinal as usize == index).then_some(index)
            }).collect::<Option<BTreeSet<_>>>();
            if let Some(indices) = indices.filter(|indices| indices.len() == group.len()) {
                for index in indices {
                    actors[index].cinematic_retirement = true;
                }
            }
        }
    }
    ensure!(retired == required, "过场缺少对应角色的原始撤场动作");
    Ok(())
}

pub(super) fn map_action(scene: &mut SceneScripts<'_>, map_path: &str, map: &[Token]) -> Result<Arc<Vec<Token>>> {
    scene.read(&action_path(map_path, map)?)
}

pub(super) fn action_path(map_path: &str, map: &[Token]) -> Result<String> {
    let actions: Vec<_> = sections(map).filter(|(tag, _)| *tag == "[basic action]").collect();
    let [(_, [action])] = actions.as_slice() else {
        anyhow::bail!("过场终房需要原始动作脚本");
    };
    let parent = map_path.rsplit_once('/').context("过场地图目录无效")?.0;
    let action = word(action).context("过场动作路径无效")?.replace('\\', "/").to_ascii_lowercase();
    Ok(if action.starts_with("map/") || action.starts_with("contents/") {
        action
    } else {
        format!("{parent}/{action}")
    })
}

fn startup_movie(scene: &mut SceneScripts<'_>, map_path: &str, map: &[Token]) -> Result<Arc<Vec<Token>>> {
    let action = map_action(scene, map_path, map)?;
    let mut action = sections(&action).collect::<Vec<_>>();
    if matches!(action.get(1), Some(("[LIMIT]", [limit])) if integer(limit) == Some(1)) {
        action.remove(1);
    }
    let [
        ("[TRIGGER]", []), ("[ON START MAP]", []),
        ("[DO BEHAVIOR]", [owner, behavior]), ("[/TRIGGER]", []),
        ("[BEHAVIOR]", []), ("[CINEMATIC]", [movie]), ("[/BEHAVIOR]", []),
    ] = action.as_slice() else {
        anyhow::bail!("不支持此过场触发规则");
    };
    ensure!(word(owner) == Some("ME") && integer(behavior) == Some(0),
        "过场需要唯一的进图触发");
    read_movie(scene, movie)
}

pub(super) fn read_movie(scene: &mut SceneScripts<'_>, movie: &Token) -> Result<Arc<Vec<Token>>> {
    let movies = scene.archive.shared_list("list/cinematic.lst")?;
    let path = movies.get(&integer(movie).context("过场编号无效")?).context("过场未登记")?;
    let mut path = path.replace('\\', "/").to_ascii_lowercase();
    if !scene.archive.contains(&path)? {
        path = resource_path("cinematic", &path);
    }
    scene.read(&path)
}

pub(super) fn changes_map(scene: &mut SceneScripts<'_>, path: &str, tokens: &[Token]) -> Result<bool> {
    if !sections(tokens).any(|(tag, _)| tag == "[basic action]") {
        return Ok(false);
    }
    let action = map_action(scene, path, tokens)?;
    for (tag, v) in sections(&action) {
        if tag == "[CHANGE MAP]" { return Ok(true); }
        if let ("[CINEMATIC]", [id]) = (tag, v) {
            let movie = read_movie(scene, id)?;
            if sections(&movie).any(|(tag, _)| tag == "[CHANGE MAP]") {
                return Ok(true);
            }
        }
    }
    Ok(false)
}

/// 途中原图指定进图立即回原位。保留空演出层，清完原图也可走相邻门。
pub(super) fn immediate_origin(
    scene: &mut SceneScripts<'_>, room: &crate::dungeons::Room,
    original: (&str, &[Token]), child: (&str, &[Token]), finish_map: u32,
) -> bool {
    let [layer] = room.layers.as_slice() else { return false };
    if layer.map == room.map || !layer.monsters.is_empty() || !layer.object_rewards.is_empty()
        || room.monsters.is_empty() || room.monsters.iter().any(|a| a.boss || a.champion || a.ai_character
            || a.deferred_parent.is_some() || a.nonblocking || a.cinematic_retirement)
    {
        return false;
    }
    let Ok(action) = map_action(scene, original.0, original.1) else { return false };
    if !bound_origin_action(original.1, layer.map, &action) {
        return false;
    }
    !sections(child.1).any(|(tag, _)| tag == "[basic action]")
        || startup_movie(scene, child.0, child.1).is_ok_and(|movie| origin_movie(&movie, finish_map))
}

// 有开场影片的空层仅接受绑定本迷宫末房的一次无奖励撤场。
pub(super) fn origin_movie(movie: &[Token], finish_map: u32) -> bool {
    let retirement = sections(movie).filter(|(tag, _)| matches!(*tag, "[DESTROY]" | "[IS REWARD]" | "[/DESTROY]"));
    matches!(retirement.collect::<Vec<_>>().as_slice(),
        [("[DESTROY]", []), ("[IS REWARD]", [reward]), ("[/DESTROY]", [])] if integer(reward) == Some(0))
        && validate_movie(movie, finish_map, &[], false, true).is_ok()
}

/// 雾神剧情的中间房由首领归零切入影片，影片子图不参与战斗，结束后返回原图。
pub(super) fn asrahan_middle_return(
    scene: &mut SceneScripts<'_>, room: &super::Room,
    original: (&str, &[Token]), child: (&str, &[Token]),
) -> Result<bool> {
    let [layer] = room.layers.as_slice() else { return Ok(false) };
    if room.map != 100011616 || room.cell != [3, 0] || layer.map != 100012321
        || !layer.object_rewards.is_empty() || room.monsters.iter().map(|m| m.template).ne([
            109016719, 109016290, 109016531, 109016503, 109016535,
        ]) || room.monsters.iter().enumerate().any(|(i, actor)| actor.ordinal != i as u32
            || actor.boss != (i == 1) || actor.nonblocking != (i != 1) || actor.ai_character
            || actor.deferred_parent.is_some() || !actor.cinematic_retirement)
        || !matches!(layer.monsters.as_slice(), [actor] if actor.ordinal == 0 && actor.template == 109016724
            && actor.cinematic_retirement && !actor.boss && !actor.ai_character && actor.deferred_parent.is_none())
    {
        return Ok(false);
    }
    let map_fields = sections(original.1).collect::<Vec<_>>();
    if super::field(&map_fields, "[monster team]").iter().map(|v| (v.kind, v.value))
        .ne([0, 100, 0, 0, 0].map(|v| (0, v)))
    {
        return Ok(false);
    }

    let action = map_action(scene, original.0, original.1)?;
    let fields: Vec<_> = sections(&action).collect();
    let blocks: Vec<_> = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    let [_, _, intro, trigger, outro, ..] = blocks.as_slice() else { return Ok(false) };
    let Some(opening) = super::actions::movie(intro) else { return Ok(false) };
    let [
        ("[TRIGGER]", []), ("[LIMIT]", [limit]), ("[WHICH MONSTER]", []), ("[CHECKUP]", []),
        ("[IS INDEX]", [boss]), ("[/IS INDEX]", []), ("[/CHECKUP]", []), ("[CHECKED NO]", []),
        ("[<=]", [remaining]), ("[DO BEHAVIOR]", [owner, behavior]), ("[/TRIGGER]", []),
    ] = *trigger else { return Ok(false) };
    let [("[BEHAVIOR]", []), ("[CINEMATIC]", [exit]), ("[SET TRIGGER ENABLE]", [next, enabled]),
        ("[/BEHAVIOR]", [])] = *outro else { return Ok(false) };
    if integer(opening) != Some(17824) || integer(limit) != Some(1) || integer(boss) != Some(109016290)
        || integer(remaining) != Some(0) || word(owner) != Some("ME") || integer(behavior) != Some(2)
        || integer(exit) != Some(17825) || integer(next) != Some(2) || word(enabled) != Some("ON")
    {
        return Ok(false);
    }
    let action = map_action(scene, child.0, child.1)?;
    let fields: Vec<_> = sections(&action).collect();
    let blocks: Vec<_> = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    let [start, body] = blocks.as_slice() else { return Ok(false) };
    let Some(back) = super::actions::movie(body).filter(|_| super::actions::startup(start)) else { return Ok(false) };
    if integer(back) != Some(748) {
        return Ok(false);
    }
    let opening = read_movie(scene, opening)?;
    let exit = read_movie(scene, exit)?;
    let back = read_movie(scene, back)?;
    if !matches_sequence(&opening, room.map, &[])?
        || !unrewarded_movie(&exit) || !unrewarded_movie(&back)
        || !sections(&exit).any(|(tag, v)| tag == "[CHARACTER VIEW]" && matches!(v, [v] if integer(v) == Some(0)))
        || !sections(&back).any(|(tag, v)| tag == "[CHARACTER VIEW]" && matches!(v, [v] if integer(v) == Some(1)))
        || !sections(&back).any(|(tag, v)| tag == "[MONSTER NON TARGET STATE]" && matches!(v, [v] if integer(v) == Some(1)))
        || sections(&back).any(|(tag, _)| tag == "[DESTROY]")
    {
        return Ok(false);
    }
    let retired = validate_movie(&exit, room.map, &room.monsters, true, true)?;
    Ok(retired.into_iter().eq([(2, false), (3, false), (4, false)])
        && validate_movie(&back, layer.map, &layer.monsters, true, true)?.is_empty())
}

pub(super) fn bound_origin_action(map: &[Token], layer: u32, action: &[Token]) -> bool {
    let mut binding = sections(map).filter(|(tag, _)| matches!(*tag, "[map index]" | "[monster lock]"));
    matches!((binding.next(), binding.next(), binding.next()),
        (Some(("[map index]", [id])), Some(("[monster lock]", [lock])), None)
        if super::positive(id) == Some(layer) && word(lock) == Some("false"))
        && matches!(sections(action).collect::<Vec<_>>().as_slice(), [
            ("[TRIGGER]", []), ("[ON START MAP]", []), ("[DO BEHAVIOR]", [owner, behavior]), ("[/TRIGGER]", []),
            ("[BEHAVIOR]", []), ("[CHANGE MAP]", []), ("[TO ORIGIN]", []), ("[IMMEDIATELY]", []),
            ("[/CHANGE MAP]", []), ("[/BEHAVIOR]", []),
        ] if word(owner) == Some("ME") && integer(behavior) == Some(0))
}

/// 首格进图和返回必须是同一组原图、演出层的两段开场。仅认可明确的无奖励撤场。
pub(super) fn opening_return(
    scene: &mut SceneScripts<'_>, room: &mut crate::dungeons::Room,
    original: (&str, &[Token]), child: (&str, &[Token]),
) -> bool {
    let [layer] = room.layers.as_slice() else { return false };
    if room.map == layer.map || room.monsters.is_empty() || layer.monsters.is_empty() {
        return false;
    }
    let ordinary = |a: &Monster| !a.boss && !a.champion && !a.ai_character && a.deferred_parent.is_none();
    if !room.monsters.iter().all(|a| ordinary(a) && !a.nonblocking && !a.cinematic_retirement)
        || !layer.monsters.iter().all(|a| ordinary(a) && a.cinematic_retirement)
    {
        return false;
    }
    let mut switches = |(path, tokens): (&str, &[Token]), map, actors: &[Monster], view| {
        let movie = startup_movie(scene, path, tokens).ok()?;
        let mut views = sections(&movie).filter(|(tag, _)| *tag == "[CHARACTER VIEW]");
        if !matches!((views.next(), views.next()), (Some((_, [flag])), None) if integer(flag) == Some(view)) {
            return None;
        }
        let retired = validate_movie(&movie, map, actors, true, true).ok()?;
        let count = sections(&movie).filter(|(tag, _)| *tag == "[DESTROY]").count();
        (count == retired.len()).then_some(retired)
    };
    if !switches(original, room.map, &room.monsters, 0).is_some_and(|r| r.is_empty()) {
        return false;
    }
    let Some(retired) = switches(child, layer.map, &layer.monsters, 1) else { return false };
    if retired.is_empty() {
        return layer.monsters.iter().all(|a| a.nonblocking);
    }
    // 只忽略本次回访时随地图卸载的演员。保留子图原始阻塞标记，旧战局仍按原条件过门。
    let Some((&ordinal, &false)) = retired.first_key_value() else { return false };
    if retired.len() != 1 || !layer.object_rewards.is_empty()
        || layer.monsters.iter().filter(|a| !a.nonblocking).count() != 1
        || !layer.monsters.iter().any(|a| a.ordinal == ordinal && a.nonblocking)
    {
        return false;
    }
    room.scripted_retirements = Box::new([(layer.map, ordinal)]);
    true
}

// 只允许单个怪物序号。群组与重复动作在归并后可能掩盖先前的奖励标记。
fn direct_retirements(movie: &[Token], expected: usize) -> bool {
    let fields: Vec<_> = sections(movie).collect();
    fields.iter().filter(|(tag, _)| *tag == "[DESTROY]").count() == expected
        && fields.windows(8).filter(|row| matches!(*row, [
            ("[BEHAVIOR]", []), ("[ACTOR]", []), ("[TYPE]", []), ("[MONSTER]", []),
            ("[INDEX]", [_]), ("[POS]", [_, _]), ("[/ACTOR]", []), ("[DESTROY]", []),
        ])).count() == expected
}

/// 原图首领清零才切层。只忽略换图前已被影片移除、在下一层重新登记的同模板演员。
pub(super) fn retiring_before_switch(
    scene: &mut SceneScripts<'_>, dungeon: u32, room: &crate::dungeons::Room,
    original: (&str, &[Token]), child: (&str, &[Token]),
) -> Option<(usize, u32)> {
    let [layer] = room.battle_layers() else { return None };
    if room.return_to_original || room.post_clear_scenes || room.map == layer.map
        || !room.object_rewards.is_empty() || !layer.object_rewards.is_empty()
        || room.monsters.iter().chain(&layer.monsters).any(|m| m.ai_character || m.deferred_parent.is_some())
        || ![original.1, child.1].into_iter().all(|tokens| {
            let fields: Vec<_> = sections(tokens).collect();
            matches!(super::field(&fields, "[dungeon]"), [owner] if super::positive(owner) == Some(dungeon))
        })
    {
        return None;
    }
    let action = map_action(scene, original.0, original.1).ok()?;
    let (template, intro, exit) = super::actions::frame_movies(&action)?;
    let fields: Vec<_> = sections(original.1).collect();
    if !super::field(&fields, "[monster]").windows(11).any(|row|
        super::positive(&row[0]) == Some(template) && row[8..].iter().filter_map(word)
            .eq(["[fixed]", "[displayhuntdummy]", "[boss]"]))
    {
        return None;
    }
    let mut enemies = room.monsters.iter().enumerate().filter(|(_, m)| !m.nonblocking);
    let (index, gate) = enemies.next()?;
    if !gate.boss || !gate.cinematic_retirement || gate.template != template || enemies.next().is_some()
        || room.monsters.iter().filter(|m| m.template == template).count() != 1
    {
        return None;
    }
    let opening = read_movie(scene, intro).ok()?;
    if sections(&opening).any(|(tag, _)| tag == "[DESTROY]")
        || !validate_movie(&opening, room.map, &room.monsters, false, true).ok()?.is_empty()
    {
        return None;
    }
    let movie = read_movie(scene, exit).ok()?;
    let retired = validate_movie(&movie, room.map, &room.monsters, true, true).ok()?;
    let (&ordinal, &false) = retired.first_key_value()? else { return None };
    if retired.len() != 1 || !unrewarded_movie(&movie) || !direct_retirements(&movie, 1) {
        return None;
    }
    let actor = room.monsters.iter().find(|m| m.ordinal == ordinal && m.nonblocking && m.cinematic_retirement && !m.boss)?;
    let ending = startup_movie(scene, child.0, child.1).ok()?;
    let last = validate_movie(&ending, layer.map, &layer.monsters, false, true).ok()?;
    let mut required = layer.monsters.iter().filter(|m| !m.nonblocking);
    let (Some(next), Some(boss), None) = (required.next(), required.next(), required.next()) else { return None };
    (last.len() == 2 && direct_retirements(&ending, 2)
        && next.template == actor.template && !next.boss && next.cinematic_retirement
        && boss.boss && !boss.cinematic_retirement && last.get(&next.ordinal) == Some(&false)
        && last.get(&boss.ordinal) == Some(&true)).then_some((index, ordinal))
}

/// 进入镜像层和返回原图都由 ACT 判断指定对象离场后播放的 CMT 决定。
pub(super) fn cycle_gate(
    scene: &mut SceneScripts<'_>, path: &str, map: u32, tokens: &[Token], actors: &mut [Monster],
) -> Result<Option<(u32, Arc<Vec<Token>>)>> {
    if !sections(tokens).any(|(tag, _)| tag == "[basic action]") {
        return Ok(None);
    }
    let action = map_action(scene, path, tokens)?;
    let fields: Vec<_> = sections(&action).collect();
    let blocks: Vec<_> = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    let [start, intro, trigger, finish] = blocks.as_slice() else { return Ok(None) };
    let Some(template) = super::actions::defeated(trigger, 1, 0) else { return Ok(None) };
    ensure!(super::actions::startup(start), "回访层起始动作不符");
    let id = super::actions::movie(intro).context("回访层缺少起始过场")?;
    let opening = read_movie(scene, id)?;
    ensure!(sections(&opening).any(|(tag, v)| tag == "[MAP]" && matches!(v, [m] if m.value == map as i32))
        && !sections(&opening).any(|(tag, _)| matches!(tag, "[CHANGE MAP]" | "[CREATE MONSTER]")),
        "回访层起始过场地图不符");
    let id = super::actions::movie(finish).context("回访层缺少切换过场")?;
    let movie = read_movie(scene, id)?;
    ensure!(validate_movie(&movie, map, actors, true, true)?.is_empty(), "回访切层不能额外撤场");
    let mut matches = actors.iter_mut().filter(|m| m.template == template && !m.ai_character);
    let gate = matches.next().context("回访层触发演员未登记")?;
    ensure!(matches.next().is_none(), "回访层触发演员不唯一");
    // ACT 在指定模板清零后才播放切层电影。仅有 displayhuntdummy 标签不能当作已安排撤场。
    gate.nonblocking = false;
    gate.cinematic_retirement = false;
    Ok(Some((gate.ordinal, movie)))
}

/// 原图和尾层可各放置同模板演出首领。两段电影都明确无奖励撤场时，只等原图的回执。
pub(super) fn story_epilogue(
    scene: &mut SceneScripts<'_>, path: &str, map: u32, tokens: &[Token],
    actors: &mut [Monster], layer: &mut super::Layer, ending: (&str, &[Token]),
) -> Result<Option<u32>> {
    if !sections(tokens).any(|(tag, _)| tag == "[basic action]")
        || !sections(ending.1).any(|(tag, _)| tag == "[basic action]")
    {
        return Ok(None);
    }
    let action = map_action(scene, path, tokens)?;
    let fields: Vec<_> = sections(&action).collect();
    let blocks: Vec<_> = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    let [start, intro, death, exit, ..] = blocks.as_slice() else { return Ok(None) };
    let Some(boss) = super::actions::defeated(death, 1, 0) else { return Ok(None) };
    if !super::actions::startup(start) || super::actions::movie(intro).is_none()
        || !actors.iter().filter(|a| !a.nonblocking).map(|a| (a.boss, a.template)).eq([(true, boss)])
    {
        return Ok(None);
    }
    let [("[BEHAVIOR]", []), ("[CINEMATIC]", [id]), ("[SET TRIGGER ENABLE]", [_, on]),
        ("[/BEHAVIOR]", [])] = *exit else { return Ok(None) };
    if word(on) != Some("ON") { return Ok(None) }
    let movie = read_movie(scene, id)?;
    let Ok(tail) = startup_movie(scene, ending.0, ending.1) else { return Ok(None) };
    Ok(bind_epilogue(map, actors, &movie, layer, &tail))
}

pub(super) fn bind_epilogue(
    map: u32, actors: &mut [Monster], movie: &[Token], layer: &mut super::Layer, tail: &[Token],
) -> Option<u32> {
    let before = validate_movie(movie, map, actors, false, true).ok()?;
    let after = validate_movie(tail, layer.map, &layer.monsters, false, true).ok()?;
    let mut blockers = layer.monsters.iter_mut().filter(|a| !a.nonblocking);
    let last = blockers.next()?;
    if blockers.next().is_some() || !last.boss || last.ai_character || !last.cinematic_retirement
        || after.len() != 1 || after.get(&last.ordinal) != Some(&false) || before.len() != 1
    {
        return None;
    }
    let actor = actors.iter_mut().find(|a| a.nonblocking && !a.ai_character && a.boss
        && a.template == last.template && before.get(&a.ordinal) == Some(&false))?;
    actor.nonblocking = false;
    actor.cinematic_retirement = true;
    actor.experience = 0;
    last.nonblocking = true;
    last.experience = 0;
    Some(actor.ordinal)
}

/// 同格剧情允许起始演出直接切层，或在真实首领死亡后由 ACT 触发切层。
pub(super) fn story_stage(
    scene: &mut SceneScripts<'_>, path: &str, map: u32, tokens: &[Token], actors: &mut [Monster], last: bool,
) -> Result<()> {
    // 带实际战斗（含敌方 APC）的层继续按 MAP 登记死亡，切层由客户端发起。
    // 仅纯演出且入图只播放一段电影时，按 CMT 的 DESTROY 名单确定待撤场演员。
    if actors.iter().any(|a| !a.nonblocking && !a.cinematic_retirement)
        || !sections(tokens).any(|(tag, _)| tag == "[basic action]")
        || sections(map_action(scene, path, tokens)?.as_slice()).filter(|(tag, _)| *tag == "[TRIGGER]").count() != 1 {
        return super::actions::story_encounter(scene, path, tokens, actors, true);
    }
    let movie = startup_movie(scene, path, tokens)?;
    let destroyed = validate_movie(&movie, map, actors, !last, true)?;
    if last && destroyed.is_empty() {
        // 末层占位首领也可能由 MOB 自身退场，仍须 MAP 的真实死亡回执。
        return Ok(());
    }
    for actor in actors.iter_mut().filter(|a| !a.ai_character) {
        let reward = destroyed.get(&actor.ordinal);
        actor.nonblocking = reward.is_none();
        actor.cinematic_retirement = reward != Some(&true);
    }
    Ok(())
}

// 开场演出可一起撤走 APC 和中立怪物。条件触发的演出仍需战斗，奖励以实际回执为准。
pub(super) fn opening_retirements(
    scene: &mut SceneScripts<'_>, path: &str, map: u32, tokens: &[Token], actors: &mut [Monster],
) -> Result<()> {
    if !actors.iter().any(|a| a.ai_character || a.nonblocking) || !sections(tokens).any(|(tag, _)| tag == "[basic action]") {
        return Ok(());
    }
    let path = action_path(path, tokens)?;
    if !scene.archive.contains(&path)? {
        return Ok(());
    }
    let action = scene.read(&path)?;
    let fields = sections(&action).collect::<Vec<_>>();
    let mut blocks = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]"));
    let (Some(trigger), Some(behavior)) = (blocks.next(), blocks.next()) else { return Ok(()) };
    let on_character = matches!(trigger, [
        ("[TRIGGER]", []), ("[ON START MAP]", []), ("[LIMIT]", [limit]),
        ("[WHICH]", []), ("[CHARACTER]", []), ("[/WHICH]", []),
        ("[DO BEHAVIOR]", [owner, index]), ("[/TRIGGER]", []),
    ] if integer(limit) == Some(1) && word(owner) == Some("ME") && integer(index) == Some(0));
    if !on_character && !super::actions::startup(trigger) {
        return Ok(());
    }
    let Some(id) = super::actions::movie(behavior) else { return Ok(()) };
    if !scene.archive.shared_list("list/cinematic.lst")?.contains_key(&id.value) {
        return Ok(());
    }
    let movie = read_movie(scene, id)?;
    let fields = sections(&movie).collect::<Vec<_>>();
    if !fields.iter().any(|f| matches!(f, ("[MAP]", [id]) if integer(id) == Some(map as i32))) {
        return Ok(());
    }
    for behavior in fields.split(|(tag, _)| *tag == "[BEHAVIOR]").skip(1) {
        let Some(end) = behavior.iter().position(|(tag, _)| *tag == "[/BEHAVIOR]") else { continue };
        if behavior[..end].iter().any(|(tag, _)| *tag == "[CHANGE MAP]") {
            break;
        }
        let Some((target, [
            ("[DESTROY]", []), ("[IS SHOW DIE]", [_]), ("[IS REWARD]", [reward]), ("[/DESTROY]", []),
        ])) = behavior[..end].split_last_chunk::<4>() else { continue };
        if integer(reward) != Some(0) {
            continue;
        }
        let Some(targets) = actor_targets(target) else { continue };
        for target in targets {
            let [("[ACTOR]", []), ("[TYPE]", []), (kind, []),
                ("[INDEX]", [index]), ("[POS]", [_, _]), ("[/ACTOR]", [])] = target else { continue };
            let Some(index) = integer(index).and_then(|n| u32::try_from(n).ok()) else { continue };
            for actor in actors.iter_mut() {
                let matches = match *kind {
                    "[APC]" => actor.ai_character && actor.ordinal == index,
                    "[APC INDEX]" => actor.ai_character && actor.template == index,
                    "[MONSTER]" => !actor.ai_character && actor.nonblocking && actor.ordinal == index,
                    "[MONSTER INDEX]" => !actor.ai_character && actor.nonblocking && actor.template == index,
                    _ => false,
                };
                if matches {
                    actor.cinematic_retirement = true;
                }
            }
        }
    }
    Ok(())
}

// 同一演员可能同时被单独引用和分组引用，按序号归并前逐项核对奖励。
pub(super) fn unrewarded_movie(movie: &[Token]) -> bool {
    sections(movie).all(|(tag, values)| tag != "[IS REWARD]"
        || matches!(values, [flag] if integer(flag) == Some(0)))
}

/// 任务物件所在原图只拒绝进图影片实际移除的非阻塞演员。保留展示首领身份供状态查询。
pub(super) fn quest_scene_retirements(
    scene: &mut SceneScripts<'_>, path: &str, tokens: &[Token], room: &mut super::Room,
) {
    if room.monsters.iter().any(|a| a.ai_character || a.deferred_parent.is_some() || !a.cinematic_retirement) {
        return;
    }
    let Ok(movie) = startup_movie(scene, path, tokens) else { return };
    if !unrewarded_movie(&movie) {
        return;
    }
    let Ok(retired) = validate_movie(&movie, room.map, &room.monsters, false, true) else { return };
    room.scripted_retirements = room.monsters.iter()
        .filter(|a| a.nonblocking && retired.get(&a.ordinal) == Some(&false))
        .map(|a| (room.map, a.ordinal))
        .collect();
}

pub(super) fn validate_movie(movie: &[Token], map_id: u32, actors: &[Monster], layer: bool, story: bool) -> Result<BTreeMap<u32, bool>> {
    validate_retirements(movie, map_id, actors, layer, story, None)
}

// 首领已倒下，允许清理它的模型。逐项核对随从和演员的标记，避免同一序号后写覆盖前写。
pub(super) fn escort_ending(
    movie: &[Token], room: &super::Room, boss: u32, boss_in_group: bool,
) -> Result<BTreeMap<u32, bool>> {
    let retired = validate_retirements(movie, room.map, &room.monsters, false, true, Some((boss, boss_in_group)))?;
    ensure!(!boss_in_group || retired.get(&boss) == Some(&true), "战后影片缺少战斗首领");
    ensure!(room.monsters.iter().all(|m| m.ordinal == boss || (m.nonblocking && !m.boss)
        || retired.contains_key(&m.ordinal)), "战后影片缺少随从或演出首领");
    Ok(retired)
}

// 影片只列出演出涉及的对象时，逐项核对这段影片的名单，不用它代替战斗随从名单。
pub(super) fn matches_cast(
    movie: &[Token], room: &super::Room, boss: u32, expected: &[(u32, bool)],
) -> Result<bool> {
    let retired = validate_retirements(movie, room.map, &room.monsters, false, true, Some((boss, true)))?;
    Ok(retired.into_iter().eq(expected.iter().copied()))
}

fn validate_retirements(
    movie: &[Token], map_id: u32, actors: &[Monster], layer: bool, story: bool, defeated: Option<(u32, bool)>,
) -> Result<BTreeMap<u32, bool>> {
    let mut retired = BTreeMap::new();
    visit_retirements(movie, map_id, layer, story, |selector, index, rewarded| {
        let mut matching = actors.iter().filter(|actor| !actor.ai_character).filter(|actor|
            if selector == "[MONSTER]" { actor.ordinal == index } else { actor.template == index });
        let Some(actor) = matching.next() else {
            if defeated.is_none() && (story || layer) && !rewarded { return Ok(()); }
            anyhow::bail!("过场撤场对象未在房间登记");
        };
        if let Some((boss, boss_in_group)) = defeated {
            let expected = if actor.ordinal == boss { boss_in_group } else { !actor.boss && !actor.nonblocking };
            ensure!(rewarded == expected, "首领、随从与演出对象撤场标记不符");
        }
        ensure!(matching.next().is_none() && (layer || rewarded || actor.nonblocking
            || actor.cinematic_retirement || defeated.is_some_and(|(boss, _)| boss == actor.ordinal)),
            "过场撤场不得跳过战斗对象");
        if story || layer || actor.cinematic_retirement {
            retired.insert(actor.ordinal, rewarded);
        }
        Ok(())
    })?;
    if !story && !layer {
        ensure!(retired.len() == actors.iter().filter(|actor| actor.cinematic_retirement).count(),
            "过场必须覆盖所有需要撤场的对象");
    }
    Ok(retired)
}

// 影片可多次操作同一个角色。按动作先后核对序号和奖励标记，不合并成最终状态。
pub(super) fn matches_sequence(movie: &[Token], map: u32, expected: &[(u32, bool)]) -> Result<bool> {
    let mut expected = expected.iter();
    let mut matched = true;
    visit_retirements(movie, map, false, true, |selector, index, rewarded| {
        matched &= selector == "[MONSTER]" && expected.next() == Some(&(index, rewarded));
        Ok(())
    })?;
    Ok(matched && expected.next().is_none())
}

fn visit_retirements(
    movie: &[Token], map_id: u32, layer: bool, story: bool,
    mut visit: impl FnMut(&str, u32, bool) -> Result<()>,
) -> Result<()> {
    let fields = sections(movie).collect::<Vec<_>>();
    let maps: Vec<_> = fields.iter().filter_map(|(tag, values)| (*tag == "[MAP]").then_some(*values)).collect();
    ensure!(matches!(maps.as_slice(), [[id]] if integer(id) == i32::try_from(map_id).ok())
        && !fields.iter().any(|(tag, _)| *tag == "[CREATE MONSTER]"),
        "过场地图或场景切换不受支持");
    let moves: Vec<_> = fields.iter().enumerate().filter_map(|(index, (tag, _))| (*tag == "[CHANGE MAP]").then_some(index)).collect();
    if layer {
        let [index] = moves.as_slice() else { anyhow::bail!("过场仅能切换到一个分层") };
        let change = fields.get(*index..*index + 9).context("过场切层字段截断")?;
        let [("[CHANGE MAP]", []), ("[X MIN]", [x1]), ("[X MAX]", [x2]), ("[Y MIN]", [y1]),
            ("[Y MAX]", [y2]), ("[Z MIN]", [z1]), ("[Z MAX]", [z2]), ("[CHARACTER VIEW]", [visible]),
            ("[/CHANGE MAP]", [])] = change else { anyhow::bail!("过场切层参数无效") };
        // 剧情落点由客户端计算，V50 资源中既有反向区间，也有最大值为零的偏移写法。
        ensure!([x1,x2,y1,y2,z1,z2].into_iter().all(|n| integer(n).is_some())
            && matches!(integer(visible), Some(0 | 1)), "过场切层顺序或位置无效");
    } else {
        ensure!(moves.is_empty(), "非分层过场不能切换地图");
    }
    for behavior in fields.split(|(tag, _)| *tag == "[BEHAVIOR]").skip(1) {
        if layer && behavior.iter().any(|(tag, _)| *tag == "[CHANGE MAP]") {
            // 切换后的撤场使用下一张地图的序号空间。
            break;
        }
        let end = behavior.iter().position(|(tag, _)| *tag == "[/BEHAVIOR]").context("过场动作缺少结束标签")?;
        let behavior = &behavior[..end];
        if !behavior.iter().any(|(tag, _)| *tag == "[DESTROY]") {
            continue;
        }
        let Some((target, [
            ("[DESTROY]", []), ("[IS SHOW DIE]", [visible]), ("[IS REWARD]", [reward]),
            ("[/DESTROY]", []),
        ])) = behavior.split_last_chunk::<4>() else {
            anyhow::bail!("不支持此过场对象撤场动作");
        };
        let rewarded = story && integer(visible) == Some(1) && integer(reward) == Some(1);
        ensure!(rewarded || matches!(integer(visible), Some(0 | 1)) && integer(reward) == Some(0), "过场撤场奖励标记无效");
        let targets = actor_targets(target).context("不支持此过场撤场对象")?;
        for target in targets {
            // 被动对象和 APC 有各自的序号空间，不可用它们的序号撤销同号怪物。
            if matches!(target, [_, _, ("[PASSIVE OBJECT]" | "[PASSIVE OBJECT INDEX]" | "[APC]" | "[APC INDEX]", []), ..]) {
                continue;
            }
            let [
                ("[ACTOR]", []), ("[TYPE]", []), (selector @ ("[MONSTER]" | "[MONSTER INDEX]"), []),
                ("[INDEX]", [index]), ("[POS]", [_, _]), ("[/ACTOR]", []),
            ] = target else {
                anyhow::bail!("过场撤场对象声明无效");
            };
            let index = u32::try_from(integer(index).context("过场对象编号无效")?)?;
            visit(selector, index, rewarded)?;
        }
    }
    Ok(())
}

fn actor_targets<'a, 'b>(target: &'a [(&'b str, &'b [Token])]) -> Option<&'a [[(&'b str, &'b [Token]); 6]]> {
    if let Ok(single) = <&[_; 6]>::try_from(target) {
        return Some(std::slice::from_ref(single));
    }
    actor_group(target)
}

fn actor_group<'a, 'b>(target: &'a [(&'b str, &'b [Token])]) -> Option<&'a [[(&'b str, &'b [Token]); 6]]> {
    let [
        ("[ACTOR]", []), ("[TYPE]", []), ("[GROUP]", []), ("[INDEX]", [_]),
        ("[POS]", [_, _]), ("[GROUP INFO]", []), group @ .., ("[/GROUP INFO]", []), ("[/ACTOR]", []),
    ] = target else { return None; };
    let (targets, tail) = group.as_chunks::<6>();
    (tail.is_empty() && !targets.is_empty()).then_some(targets)
}

fn integer(token: &Token) -> Option<i32> {
    (token.kind == 0).then_some(token.value)
}
