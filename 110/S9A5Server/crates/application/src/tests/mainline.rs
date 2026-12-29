//! 匹配本机 PVF 的离线主线审计。清场模拟不等于已接取或已交付。
mod flow;
mod sweep;
use crate::{App, Config, PvfConfig};
use anyhow::{Context, Result, ensure};
pub(super) use flow::{
    first_job::{sell_for_3259, sell_for_reward},
    play, play_step,
};
use game::dungeons::Run;
use resources::{
    dungeons::SoloDungeon,
    pvf::Archive,
    quests::{Catalog, Objective, milestones::SoloObjective},
};
use serde_json::json;
use std::{
    collections::{BTreeMap, BTreeSet, VecDeque},
    fs,
    path::PathBuf,
};

pub(super) fn path(d: &SoloDungeon) -> Result<Vec<usize>> {
    let mut parent = vec![None; d.rooms.len()];
    parent[0] = Some(0);
    let mut queue = VecDeque::from([0]);
    while let Some(i) = queue.pop_front() {
        for (j, room) in d.rooms.iter().enumerate() {
            if parent[j].is_none() && d.destination(i, room.cell) == Some(j) {
                parent[j] = Some(i);
                queue.push_back(j);
            }
        }
    }
    let mut i = d.rooms.len() - 1;
    let mut path = vec![i];
    while i != 0 {
        i = parent[i].context("首房无法到达末房")?;
        path.push(i);
    }
    path.reverse();
    Ok(path)
}

fn simulate(d: &SoloDungeon, target: u32) -> Result<Vec<u32>> {
    let mut run = Run::new(1, 1, d);
    let mut maps = Vec::new();
    let mut reached = false;
    for i in path(d)? {
        let room = &d.rooms[i];
        if i != 0 {
            run.walk(d, room.cell)?;
        }
        for layer in 0..=room.battle_layers().len() + usize::from(room.return_to_original) {
            if layer != 0 {
                ensure!(run.switch_layer(d, room.cell)?, "未完成剧情切层");
            }
            ensure!(run.confirm_loaded(), "房间未加载");
            maps.push(run.current_map());
            let actors = run.current_monsters(room);
            for (key, actor) in run.keys().to_vec().into_iter().zip(actors) {
                if actor.nonblocking
                    || run.defeated_actor(key)
                    || layer == 0 && !room.awaits_before_return(actor)
                {
                    continue;
                }
                let retire = actor.cinematic_retirement;
                if let Some(event) = run.kill(d, key, 2, !retire, retire)? {
                    reached |= event.cleared_map == Some(target);
                }
            }
            run.validate_route(d)?;
        }
    }
    ensure!(reached, "目标地图未产生清场事件");
    ensure!(run.cleared.is_some(), "未清场");
    Ok(maps)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 与独立输出目录 S9A5_MAINLINE_AUDIT"]
fn v50_mainline_inventory() -> Result<()> {
    let input = PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?);
    let dir = PathBuf::from(std::env::var_os("S9A5_MAINLINE_AUDIT").context("缺少输出目录")?);
    ensure!(dir.is_absolute(), "审计使用独立的绝对路径");
    fs::create_dir_all(&dir)?;
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: input.clone(),
        }),
        ..Config::default()
    })?;
    let res = &app.resources;
    let registered = &res.quests.native_quests;
    let raw = Catalog::load(&mut Archive::open(&input)?, &res.items)?;
    let mut pending: Vec<_> = raw
        .scripts()
        .iter()
        .filter_map(|(&id, s)| (s.grade == "[epic]").then_some(id))
        .collect();
    let mut ids = BTreeSet::new();
    while let Some(id) = pending.pop() {
        if ids.insert(id)
            && let Some(s) = raw.scripts().get(&id)
        {
            pending.extend(s.required_answers.iter().map(|&(parent, _)| parent));
            pending.extend(
                s.prerequisites
                    .iter()
                    .flatten()
                    .filter_map(|&p| u16::try_from(p).ok()),
            );
        }
    }
    let mut rows = Vec::new();
    let mut totals = BTreeMap::<String, usize>::new();
    for &id in &ids {
        let Some(s) = raw.scripts().get(&id) else {
            rows.push(json!({"id":id,"missing_script":true}));
            continue;
        };
        let parsed = raw.get(id);
        let live = registered.get(id);
        let mut routes = Vec::new();
        let mut clear = false;
        let binding = live.and_then(|q| res.quests.story_room(q));
        let goal = binding.or_else(|| match parsed.map(|q| &q.objective) {
            Some(Objective::Battle(SoloObjective::ClearMap { dungeon, map })) => {
                Some((*dungeon, *map))
            }
            _ => None,
        });
        if let Some((dungeon, map)) = &goal {
            for d in res.solo_dungeons.get(dungeon).into_iter().flatten() {
                let bound = d.story_quest() == Some(u32::from(id));
                let has_target = d.rooms.iter().any(|r| r.can_clear_map(*map));
                if !bound && !has_target {
                    continue;
                }
                let result = simulate(d, *map);
                clear |= bound && result.is_ok();
                routes.push(
                    json!({"dungeon":d.id,"maze":d.maze,"gate":[d.town,d.area,d.selection],
                    "bound":bound,"target":map,"has_target":has_target,"maps":result.as_ref().ok(),
                    "error":result.as_ref().err().map(ToString::to_string)}),
                );
            }
        }
        let story = binding.is_some();
        let reason = match parsed {
            None => "unparsed",
            Some(_) if live.is_none() => "unregistered_target_or_region",
            Some(_) if s.condition == "[clear map]" && !story => "no_story_binding",
            Some(_) if story && !clear => "simulation_incomplete",
            _ => "registered",
        };
        if s.grade == "[epic]" {
            for (key, ok) in [
                ("epic", true),
                ("parsed", parsed.is_some()),
                ("registered", live.is_some()),
                ("story", story),
                ("simulated_clear", clear && story),
            ] {
                *totals.entry(key.to_string()).or_default() += usize::from(ok);
            }
        }
        rows.push(json!({"id":id,"grade":s.grade,"type":s.condition,"level":s.level,
            "prerequisites":s.prerequisites,"answer_dependencies":s.required_answers,"choices":s.question_choices,
            "successors":raw.successors(id),"npc":s.npc,"complete_npc":s.complete_npc,
            "job":s.job,"stage":s.stage,"grow":s.grow,"objective":s.objective,"dungeons":s.dungeons,
            "parsed":parsed.is_some(),"registered":live.is_some(),"story":story,"routes":routes,"result":reason}));
    }
    ensure!(totals.get("epic").copied().unwrap_or_default() > 0 && rows.len() == ids.len());
    fs::write(dir.join("inventory.json"), serde_json::to_vec(&rows)?)?;
    fs::write(
        dir.join("summary.json"),
        serde_json::to_vec_pretty(&totals)?,
    )?;
    eprintln!("主线离线资源审计 {totals:?}");
    Ok(())
}
