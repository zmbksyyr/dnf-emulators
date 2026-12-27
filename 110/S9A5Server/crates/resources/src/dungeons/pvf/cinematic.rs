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
    let movie = startup_movie(scene, map_path, map)?;
    let retired = validate_movie(&movie, map_id, actors, true, false)?;
    let fields = sections(&movie).collect::<Vec<_>>();
    for actor in actors.iter_mut().filter(|actor| actor.cinematic_retirement && !retired.contains_key(&actor.ordinal)) {
        let controls_actor = fields.windows(4).any(|fields| match fields {
            [("[ACTOR]", []), ("[TYPE]", []), ("[MONSTER]", []), ("[INDEX]", [id])] => integer(id) == i32::try_from(actor.ordinal).ok(),
            _ => false,
        });
        ensure!(controls_actor && !actor.boss, "过场切层不得跳过未绑定的敌人");
        actor.cinematic_retirement = false;
        actor.nonblocking = true;
    }
    Ok(())
}

pub(super) fn preserve_confirmed_kills(movie: &[Token], map_id: u32, actors: &mut [Monster]) -> Result<bool> {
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

/// 同格剧情允许起始演出直接切层，或在真实首领死亡后由 ACT 触发切层。
pub(super) fn story_stage(
    scene: &mut SceneScripts<'_>, path: &str, map: u32, tokens: &[Token], actors: &mut [Monster], last: bool,
) -> Result<()> {
    let action = map_action(scene, path, tokens)?;
    let fields = sections(&action).collect::<Vec<_>>();
    let blocks = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]"))
        .collect::<Vec<_>>();
    if let [start, intro, trigger, finish] = blocks.as_slice() {
        let boss = actors.iter().find(|m| m.boss && !m.nonblocking && !m.cinematic_retirement)
            .context("切层缺少战斗首领")?;
        let copies = actors.iter().filter(|m| m.nonblocking && m.template == boss.template).count();
        ensure!(!last && super::actions::startup(start)
            && super::actions::defeated(trigger, 1, copies) == Some(boss.template), "切层首领触发条件不符");
        for (behavior, change) in [(intro, false), (finish, true)] {
            let id = super::actions::movie(behavior).context("切层过场未登记")?;
            let movie = read_movie(scene, id)?;
            ensure!(validate_movie(&movie, map, actors, change, true)?.is_empty(), "战斗切层不能额外撤场");
        }
        return Ok(());
    }
    ensure!(actors.iter().all(|a| a.nonblocking || a.cinematic_retirement), "演出层不能跳过普通敌人");
    let movie = startup_movie(scene, path, tokens)?;
    let destroyed = validate_movie(&movie, map, actors, !last, true)?;
    for actor in actors {
        let reward = destroyed.get(&actor.ordinal);
        actor.nonblocking = reward.is_none();
        actor.cinematic_retirement = reward != Some(&true);
        if actor.cinematic_retirement {
            actor.experience = 0;
        }
    }
    ensure!(!last || !destroyed.is_empty(), "剧情末层缺少清场对象");
    Ok(())
}

pub(super) fn validate_movie(movie: &[Token], map_id: u32, actors: &[Monster], layer: bool, story: bool) -> Result<BTreeMap<u32, bool>> {
    let fields = sections(&movie).collect::<Vec<_>>();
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
        ensure!([(x1, x2), (y1, y2), (z1, z2)].into_iter().all(|(lo, hi)|
            integer(lo).is_some_and(|v| (story || v == 0) && integer(hi) == Some(v)))
            && integer(visible) == Some(1)
            && !fields[*index..].iter().any(|(tag, _)| *tag == "[DESTROY]"), "过场切层顺序或位置无效");
    } else {
        ensure!(moves.is_empty(), "非分层过场不能切换地图");
    }
    let mut retired = BTreeMap::new();
    for behavior in fields.split(|(tag, _)| *tag == "[BEHAVIOR]").skip(1) {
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
        ensure!(rewarded || integer(visible) == Some(0) && integer(reward) == Some(0), "过场撤场奖励标记无效");
        let targets = if let Some(group) = actor_group(target) {
            group
        } else {
            std::slice::from_ref(<&[_; 6]>::try_from(target).context("不支持此过场撤场对象")?)
        };
        for target in targets {
            let [
                ("[ACTOR]", []), ("[TYPE]", []), (selector @ ("[MONSTER]" | "[MONSTER INDEX]"), []),
                ("[INDEX]", [index]), ("[POS]", [_, _]), ("[/ACTOR]", []),
            ] = target else {
                anyhow::bail!("过场撤场对象声明无效");
            };
            let index = u32::try_from(integer(index).context("过场对象编号无效")?)?;
            let mut matching = actors.iter().filter(|actor|
                if *selector == "[MONSTER]" { actor.ordinal == index } else { actor.template == index });
            let actor = matching.next().context("过场撤场对象未在房间登记")?;
            ensure!(matching.next().is_none() && (actor.nonblocking || actor.cinematic_retirement),
                "过场撤场不得跳过战斗对象");
            if story || layer || actor.cinematic_retirement {
                ensure!(!rewarded || !actor.boss, "不支持演出击杀奖励首领");
                retired.insert(actor.ordinal, rewarded);
            }
        }
    }
    if !story && layer {
        ensure!(!retired.is_empty(), "切层前需要原始过场撤场记录");
    } else if !story {
        ensure!(retired.len() == actors.iter().filter(|actor| actor.cinematic_retirement).count(),
            "过场必须覆盖所有需要撤场的对象");
    }
    Ok(retired)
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
