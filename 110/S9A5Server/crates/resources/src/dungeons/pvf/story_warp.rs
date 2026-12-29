use super::{Archive, Monster, Token, cinematic, field, maps::SceneScripts, pair, positive, resource_path, sections, word};
use crate::dungeons::StoryWarp;
use std::sync::Arc;

type Field<'a> = (&'a str, &'a [Token]);

/// 仅在 DGN 已给出唯一剧情传送出口时核对动作链。缺少声明时仍按普通房间处理。
pub(super) fn read(
    scene: &mut SceneScripts<'_>, quest: u32, path: &str, map: u32, tokens: &[Token],
    actors: &[Monster], to: [u8; 2],
) -> Option<StoryWarp> {
    let [actor] = actors else { return None };
    if actor.nonblocking || actor.boss || actor.champion || actor.ai_character
        || !actor.cinematic_retirement || actor.deferred_parent.is_some()
    {
        return None;
    }
    let (_, [id, _, _, _, _, _, _, _, fixed, mode, rank]) =
        sections(tokens).find(|(tag, _)| *tag == "[monster]")? else { return None };
    if positive(id) != Some(actor.template) || word(fixed) != Some("[fixed]")
        || word(mode) != Some("[cinematic]") || word(rank) != Some("[normal]")
    {
        return None;
    }
    let quests = scene.archive.shared_list("list/quest.lst").ok()?;
    let qst = scene.read(&resource_path("quest", quests.get(&(quest as i32))?)).ok()?;
    if !sections(&qst).any(|row| matches!(row, ("[grade]", [g]) if word(g) == Some("[epic]"))) {
        return None;
    }
    let action = cinematic::map_action(scene, path, tokens).ok()?;
    let delay_ms = last_stage(&sections(&action).collect::<Vec<_>>())?;
    let monsters = scene.archive.shared_list("list/monster.lst").ok()?;
    let mob_path = resource_path("monster", monsters.get(&id.value)?);
    let mob = scene.read(&mob_path).ok()?;
    let dir = mob_path.rsplit_once('/')?.0;
    let load = |scene: &mut SceneScripts<'_>, name: &Token| -> Option<Arc<Vec<Token>>> {
        let name = word(name)?.replace('\\', "/").to_ascii_lowercase();
        scene.read(&format!("{dir}/{name}")).ok()
    };
    let fields = sections(&mob).collect::<Vec<_>>();
    let [proc] = field(&fields, "[proc action]") else { return None };
    let custom = field(&fields, "[etc action]");
    let proc = load(scene, proc)?;
    // 只跟进结束条件绑定的动作及其帧切换，不从其它动作中搜索相同目的格。
    let start = exit_action(scene.archive, &sections(&proc).collect::<Vec<_>>(), map)?;
    let intro = load(scene, custom.get(start)?)?;
    let intro = sections(&intro).collect::<Vec<_>>();
    let next = intro.windows(3).find_map(|row| match row {
        [("[FRAME]", [a, b]), ("[DO BEHAVIOR]", [owner, index]), ("[/TRIGGER]", [])]
            if positive(a).is_some() && positive(a) == positive(b) && word(owner) == Some("ME") => {
                let [("[SET CUSTOM ACTION]", [next])] = behavior(&intro, index)? else { return None };
                ordinal(next)
            }
        _ => None,
    })?;
    let exit = load(scene, custom.get(next)?)?;
    let rows = sections(&exit).collect::<Vec<_>>();
    forced_exit(&rows, to).then_some(StoryWarp { to, delay_ms })
}

fn ordinal(token: &Token) -> Option<usize> {
    (token.kind == 0).then_some(usize::try_from(token.value).ok()?)
}

fn behavior<'a, 'b>(rows: &'a [Field<'b>], index: &Token) -> Option<&'a [Field<'b>]> {
    let tail = rows.split(|(tag, _)| *tag == "[BEHAVIOR]").nth(ordinal(index)? + 1)?;
    Some(&tail[..tail.iter().position(|(tag, _)| *tag == "[/BEHAVIOR]")?])
}

// 结束条件和实际传送分别由默认关闭的触发器控制。只有同一动作明确启用它才可使用。
fn has_trigger_enable(rows: &[Field<'_>], at: usize) -> bool {
    let Some(start) = rows[..at].iter().rposition(|(tag, _)| *tag == "[TRIGGER]") else { return false };
    let target = rows[..start].iter().filter(|(tag, _)| *tag == "[TRIGGER]").count();
    matches!(rows.get(start + 1), Some(("[ENABLE]", [state])) if word(state) == Some("OFF"))
        && rows.iter().any(|row| matches!(row, ("[SET TRIGGER ENABLE]", [index, state])
            if ordinal(index) == Some(target) && word(state) == Some("ON")))
}

// 取地图最后一次阶段更新的时间下界，不把后续动作帧数或动画延迟折算成通行时间。
fn last_stage(rows: &[Field<'_>]) -> Option<u32> {
    let i = rows.iter().rposition(|(tag, _)| *tag == "[CHECK TIME EX]")?;
    let [
        ("[CHECK TIME EX]", [time]), ("[REPEAT]", [once]), ("[/CHECK TIME EX]", []),
        ("[DO BEHAVIOR]", [owner, index]), ("[/TRIGGER]", []), ..
    ] = &rows[i..] else { return None };
    let delay = positive(time)?;
    if positive(once) != Some(1) || word(owner) != Some("ME")
        || rows[..i].iter().any(|row| matches!(row, ("[CHECK TIME EX]", [t]) if positive(t) >= Some(delay)))
    {
        return None;
    }
    let updates = behavior(rows, index)?;
    (updates.len() == 5 && updates.iter().enumerate().all(|(level, row)| {
        matches!(row, ("[DUNGEON SYMBOL SET]", [symbol, value])
            if word(symbol) == Some(format!("Chariot_Level_{level}").as_str()) && positive(value) == Some(99))
    })).then_some(delay)
}

fn exit_action(archive: &Archive, rows: &[Field<'_>], map: u32) -> Option<usize> {
    let mut sources = rows.windows(2).filter_map(|row| match row {
        [("[AUTO DASH COMMAND]", []), ("[MAP INDEX]", [id])] => positive(id),
        _ => None,
    });
    if sources.next() != Some(map) || sources.next().is_some() {
        return None;
    }
    let expression = |token: &Token| (token.kind == 10).then(|| archive.resolve_string(token.value).ok()).flatten();
    rows.windows(4).enumerate().find_map(|(at, row)| match row {
        [("[COMPARE VAR]", [symbol]), ("[==]", [end]), ("[DO BEHAVIOR]", [owner, index]), ("[/TRIGGER]", [])]
            if expression(symbol)?.trim() == "getDungeonSymbol(`Chariot_Level_4`)"
                && expression(end)?.trim() == "99" && word(owner) == Some("ME")
                && has_trigger_enable(rows, at) => {
            let [.., ("[SET CUSTOM ACTION]", [custom])] = behavior(rows, index)? else { return None };
            ordinal(custom)
        }
        _ => None,
    })
}

fn forced_exit(rows: &[Field<'_>], to: [u8; 2]) -> bool {
    if rows.iter().filter(|(tag, _)| *tag == "[MOVE MAP GRID]").count() != 1 {
        return false;
    }
    rows.windows(7).enumerate().any(|(at, row)| {
        let [
            ("[WHICH PLAYER]", []), ("[CHECKUP]", []), ("[CHECKED NO]", []), ("[>]", [n]),
            ("[/CHECKUP]", []), ("[DO BEHAVIOR]", [_, index]), ("[/TRIGGER]", []),
        ] = row else { return false };
        ordinal(n) == Some(0) && has_trigger_enable(rows, at) && matches!(behavior(rows, index), Some([
            ("[SET VISIBLITY]", [_]), ("[AUTO DASH COMMAND OFF]", []),
            ("[KICK OUT MAP CHARACTER]", []), ("[MOVE MAP GRID]", cell),
            ("[MOVE MAP START POS]", [_, _, _]), ("[MOVE MAP START POS RANDOM RANGE]", [_, _]),
            ("[INCLUDE DEAD]", []), ("[/KICK OUT MAP CHARACTER]", []),
        ]) if pair(cell) == Some(to))
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{dungeons::{PvfDungeon, SoloDungeon}, items::ItemCatalog};
    use anyhow::Result;

    #[test]
    fn story_warp_needs_its_own_trigger_enabled() {
        let state = |s: &str| Token { kind: 6, value: 0, text: Some(s.into()) };
        let off = [state("OFF")];
        let enable = |value| [Token { kind: 0, value, text: None }, state("ON")];
        let own = enable(0);
        let other = enable(1);
        let mut rows: [Field<'_>; 4] = [
            ("[TRIGGER]", &[]), ("[ENABLE]", &off), ("[/TRIGGER]", &[]),
            ("[SET TRIGGER ENABLE]", &own),
        ];
        assert!(has_trigger_enable(&rows, 2));
        assert!(!has_trigger_enable(&rows[..3], 2));
        rows[3].1 = &other;
        assert!(!has_trigger_enable(&rows, 2));
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT，核对剧情演出传送的来源、去向与阶段时长"]
    fn v50_story_warp_resolves_only_the_declared_exit() -> Result<()> {
        let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
        let dungeon = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
            id: 100002476, maze: 0, town: 97, area: 0, selection: 0,
            drops: Default::default(), clear_experience: None,
        }, &mut ItemCatalog::default(), None, None)?;
        assert_eq!(dungeon.story_quest(), Some(12415));
        let warps: Vec<_> = dungeon.rooms.iter().filter_map(|r| r.scripted_warp.map(|w| (r.map, w))).collect();
        assert_eq!(warps, [(100003288, StoryWarp {to: [6, 0], delay_ms: 15000})]);
        let room = dungeon.rooms.iter().find(|r| r.scripted_warp.is_some()).unwrap();
        let [actor] = room.monsters.as_slice() else { anyhow::bail!("源房对象数不符") };
        assert!(actor.cinematic_retirement && !actor.nonblocking);
        let path = crate::towns::map_path(&archive.shared_list("list/map.lst")?[&(room.map as i32)]);
        let mut scene = SceneScripts { archive: &mut archive, cache: &mut Default::default() };
        let map = scene.read(&path)?;
        let mut check = |source, to| read(&mut scene, 12415, &path, source, &map, &room.monsters, to);
        assert_eq!(check(room.map, [6, 0]), room.scripted_warp);
        assert_eq!(check(room.map, [5, 1]), None);
        assert_eq!(check(100003289, [6, 0]), None);

        let action = cinematic::map_action(&mut scene, &path, &map)?;
        let mut rows: Vec<_> = sections(&action).collect();
        let end = rows.iter_mut().rfind(|(tag, _)| *tag == "[DUNGEON SYMBOL SET]").unwrap();
        end.1 = &[];
        assert_eq!(last_stage(&rows), None);
        Ok(())
    }
}
