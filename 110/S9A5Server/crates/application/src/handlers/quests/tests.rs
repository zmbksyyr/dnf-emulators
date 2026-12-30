use super::*;
use crate::{Config, PvfConfig, SoloConfig, tests::login};
use game::inventory::{BAG_QUEST_SLOTS, Container};
use resources::dungeons::{PvfDungeon, SoloDungeon};
use wire::a;

mod quest_book;

#[test]
fn batch_refresh_requires_a_committed_book_and_never_changes_it() -> Result<()> {
    let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
    app.resources.milestones = resources::quests::milestones::MilestoneCatalog::parse(
        br#"[{"id":19,"name":"Previous","track_practice":true,"target":1,"client_quest":35019,"gold":25},
             {"id":20,"name":"Next","track_practice":true,"target":1,"client_quest":35020,"requires":22,"gold":1},
             {"id":22,"name":"Last","track_practice":true,"target":1,"client_quest":35022,"requires":19,"gold":1},
             {"id":21,"name":"Other","track_practice":true,"target":1,"client_quest":35021,"gold":1}]"#,
        &app.resources.items,
    )?;
    app.resources.quests.client_quests = vec![19, 20, 21, 22];
    let (mut s, _) = login(&app, 11, 1);
    let character = s.selected.unwrap();
    app.db.accept_quest(character, 21, None)?;
    app.db.accept_quest(character, 19, None)?;
    let gold = app.db.assets(character)?.gold;
    assert!(app.dispatch(&mut s, 1449, &[], 1).is_err());
    assert!(app.dispatch(&mut s, 1422, &[0; 4], 2).is_err());
    // 第二行也写入后才发现后继不可接，两项都应撤回，重试从原在途任务开始。
    let keys = || vec![(19, None), (22, Some(0))];
    assert!(app.commit_quest_batch(&mut s, 1422, |_, _, _| Ok((keys(), 35021))).is_err());
    assert!(s.batch_offer.is_none());
    assert!(app.db.progress(character, 19)?.accepted);
    assert_eq!(app.db.progress(character, 22)?, Progress::default());
    assert!(app.commit_quest_batch(&mut s, 1422, |_, _, _| {
        Ok((vec![(19, Some(0)), (22, None)], 35020))
    }).is_err());
    assert!(app.db.progress(character, 19)?.accepted);
    let initial = app.commit_quest_batch(&mut s, 1422, |_, book, _| {
        assert!(book.active.contains(&35019));
        Ok((keys(), 35020))
    })?;
    for key in [19, 22] {
        let p = app.db.progress(character, key)?;
        assert!(p.claimed && !p.accepted);
    }
    let [done, active, available] = app.quest_snapshots(character)?;
    let permissions = app.solo_permissions(&s)?;
    let expected = [done, available, active, permissions];
    assert_eq!(initial[0], a(1422, [1]));
    assert_eq!(&initial[1..], &expected);
    for op in [1449, 1422] {
        let body = if op == 1422 { &[0; 4][..] } else { &[] };
        let reply = app.dispatch(&mut s, op, body, 3)?;
        assert_eq!(reply[0], a(op, [1]));
        assert_eq!(&reply[1..], &expected);
    }
    for (op, body) in [(1422, &[1, 0, 0, 0][..]), (1422, &[]), (1449, &[0])] {
        assert!(app.dispatch(&mut s, op, body, 4).is_err());
    }
    s.scene = Scene::Solo;
    assert!(app.dispatch(&mut s, 1449, &[], 5).is_err());
    let (mut rejoined, _) = login(&app, 11, 1);
    assert_eq!(rejoined.town_quests, s.town_quests);
    assert_eq!(app.db.progress(character, 22)?.completed, 1);
    assert!(app.dispatch(&mut rejoined, 1449, &[], 6).is_err());
    assert_eq!(app.db.assets(character)?.gold, gold);
    assert!(app.db.progress(character, 21)?.accepted);
    assert!(!app.db.progress(character, 20)?.accepted);
    s.scene = Scene::Town;
    let mut recent = crate::replay::RecentRequests::default();
    recent.dispatch(&app, &mut s, 1422, 10, &[0; 4], 7)?;
    let [lo, hi] = 35020u16.to_le_bytes();
    app.dispatch(&mut s, 31, &[31, 0, lo, hi], 8)?;
    assert_eq!(s.batch_offer, None);
    assert_eq!(recent.dispatch(&app, &mut s, 1422, 10, &[0; 4], 9)?, wire::rejected(1422, &[0; 4]));
    assert!(app.db.progress(character, 20)?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始资源"]
fn v50_level_batch_keeps_rewards_and_restores_the_next_offer() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into();
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        ..Config::default()
    })?;
    let accept = |s: &mut Session, id: u16| {
        let [lo, hi] = id.to_le_bytes();
        app.dispatch(s, 31, &[31, 0, lo, hi], 1).with_context(|| format!("接取任务 {id}"))
    };
    let previous_two = [
        6305, 6306, 6307, 6308, 6330, 6331, 6332, 6335, 6336, 6337, 6338, 6339,
        6340, 6344, 6345, 6346, 6347, 6348, 6349, 6350, 6351, 6352, 6356, 6357, 6358,
    ];
    let before_96 = [
        13595, 12122, 12123, 12124, 12125, 12126, 12128, 12129, 12130, 12131, 12132,
        12134, 12135, 12137, 12138, 12139, 12140, 12141, 12142, 12143, 12144, 12145,
    ];
    for (slot, level, prior, expected, offer) in [
        (1, 90, &[6303_u16][..], &previous_two[..], 13550),
        (0, 80, &[3779, 3861], &[3864, 3865, 3866, 3867, 3868, 3870], 3875),
        (2, 77, &[3753], &[3754, 3757, 3768, 3769], 3770),
        (3, 90, &[6303, 6380], &previous_two, 13550),
        (4, 96, &[13594], &before_96, 12147),
    ] {
        let (mut s, _) = login(&app, 11, slot);
        let character = s.selected.unwrap();
        s.refresh_role(app.db.change(character, |role| {
            role.created = true;
            role.level = level;
            role.grow = 1;
            role.stage = 2;
            role.experience = None;
            role.skills.clear();
            Ok(role.clone())
        })?);
        for &id in prior {
            app.db.record_progress(character, resources::quests::quest_progress_id(id), |p| {
                p.claimed = true;
                Ok(())
            })?;
        }
        let assets = app.db.assets(character)?;
        let before = app.db.get(character)?;
        // 即使上段已经交付，未接取下一段首项也不能直接补记主线。
        let pending = app.character_quests(&before)?;
        assert!(pending.active.is_empty());
        assert!(app.dispatch(&mut s, 1422, &[0; 4], 1).is_err());
        assert!(s.batch_offer.is_none());
        assert_eq!(app.character_quests(&before)?.states, pending.states);
        assert_eq!(app.db.assets(character)?, assets);
        accept(&mut s, expected[0])?;
        assert_eq!(app.entry_quest_states(character)?.1, [u32::from(expected[0])]);
        let initial = app.dispatch(&mut s, 1422, &[0; 4], 2).with_context(|| format!("等级 {level}"))?;
        assert_eq!(initial[0], a(1422, [1]));
        let mut done: Vec<_> = prior.iter().chain(expected).copied().map(u32::from).collect();
        let (mut completed, active) = app.entry_quest_states(character)?;
        completed.sort_unstable();
        done.sort_unstable();
        assert_eq!(completed, done);
        assert!(active.is_empty());
        assert_eq!(s.batch_offer, Some(offer));
        let [history, running, available] = app.quest_snapshots(character)?;
        assert_eq!(&initial[1..5], &[history, available, running, app.solo_permissions(&s)?]);
        for (op, body) in [(1449, &[][..]), (1422, &[0; 4])] {
            let reply = app.dispatch(&mut s, op, body, 3)?;
            assert_eq!(reply[0], a(op, [1]));
            assert_eq!(&reply[1..5], &initial[1..5]);
        }
        assert_eq!(app.db.assets(character)?, assets);
        let after = app.db.get(character)?;
        assert_eq!((after.level, after.experience, after.stage),
                   (before.level, before.experience, before.stage));
        let (mut rejoined, _) = login(&app, 11, slot);
        assert_eq!(rejoined.town_quests, s.town_quests);
        assert!(app.dispatch(&mut rejoined, 1449, &[], 4).is_err());
        assert!(app.dispatch(&mut rejoined, 1422, &[0; 4], 4).is_err());
        accept(&mut rejoined, offer)?;
        let (mut history, active) = app.entry_quest_states(character)?;
        history.sort_unstable();
        assert_eq!(history, done);
        assert_eq!(active, [u32::from(offer)]);
    }
    Ok(())
}

#[test]
fn unfinished_story_confirms_only_an_earlier_battle_layer() -> Result<()> {
    let mut room: resources::dungeons::Room = serde_json::from_str(
        r#"{"cell":[0,0],"map":101,"monsters":[{"ordinal":1,"template":201,"level":1}]}"#,
    )?;
    for map in [102, 103] {
        room.layers.push(resources::dungeons::Layer {
            map,
            monsters: room.monsters.clone(),
            key_offset: room.layers.len() + 1,
            object_rewards: vec![],
        });
    }
    assert!(!earlier_battle_layer(&room, 102, 102));
    assert!(!earlier_battle_layer(&room, 102, 103));
    assert!(!earlier_battle_layer(&room, 104, 102));
    assert!(earlier_battle_layer(&room, 103, 102));
    Ok(())
}

#[test]
fn town_clear_map_claim_reports_only_new_experience() -> Result<()> {
    let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
    // 奖励超过剩余经验，确认应答使用实际入账值。
    app.resources.catalog.experience = vec![0, 1000, 2000];
    app.resources.milestones = resources::quests::milestones::MilestoneCatalog::parse(
        br#"[{"id":19,"name":"Clear courtyard","target":1,"client_quest":35019,
              "gold":25,"experience":357,"solo":{"kind":"clear_map","dungeon":990,"map":991}}]"#,
        &app.resources.items,
    )?;
    app.resources.quests.client_quests = vec![19];
    let (mut session, _) = login(&app, 11, 1);
    let character = session.selected.unwrap();
    session.refresh_role(app.db.change(character, |role| {
        role.level = 2;
        role.experience = Some(1800);
        role.skills.clear();
        Ok(role.clone())
    })?);
    let [lo, hi] = 35019u16.to_le_bytes();
    let accept = [31, 0, lo, hi];
    let claim = [34, 0, lo, hi, 0, 0, 0, 0, 0, 0];
    app.dispatch(&mut session, 31, &accept, 1)?;
    assert!(app.dispatch(&mut session, 34, &claim, 2).is_err());
    app.db.record_progress(character, 19, |progress| {
        progress.advance(1);
        Ok(())
    })?;
    app.dispatch(&mut session, 31, &accept, 3)?;
    let before = app.db.assets(character)?.gold;
    for (now, expected) in [(4, 200), (5, 0)] {
        let reply = app.dispatch(&mut session, 34, &claim, now)?;
        let ack = &reply[0];
        assert_eq!((ack.kind, ack.id), (1, 34));
        assert_eq!(&ack.body[..4], &[1, lo, hi, 0]);
        assert_eq!(wire::u32at(&ack.body, 4)?, expected);
        assert_eq!(&ack.body[8..], &[0, 0, 0]);
        assert_eq!(reply.iter().any(|p| p.kind == 0 && p.id == 37), expected != 0);
        assert_eq!(app.db.get(character)?.experience, Some(2000));
        let assets = app.db.assets(character)?;
        assert_eq!(assets.gold, before + 25);
        assert_eq!(reply[1].id, 13);
        if expected != 0 {
            assert_eq!(reply[2], inventory::gold_update(&assets));
            assert_eq!(reply[3].id, 37);
        } else {
            assert!(!reply.iter().any(|p| p.id == 14));
        }
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_clear_map_book_claim_is_scoped_to_the_story_entrance() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into();
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        solo_dungeon: Some(SoloConfig::Pvf(PvfDungeon {
            id: 152, maze: 4, town: 42, area: 3, selection: 0,
            drops: BTreeMap::new(), clear_experience: None,
        })),
        ..Config::default()
    })?;
    let history = app.wire.characters[0].town.iter_mut().find(|p| p.id == 342).unwrap();
    *history = quests::completed(&[3250, 3253])?;
    let (mut session, _) = login(&app, 11, 0);
    let character = session.selected.unwrap();
    let id = 3257u16;
    let quest = app.resources.quests.native_quests.get(id).context("缺少清图任务")?;
    let level = quest.level.0;
    session.refresh_role(app.db.change(character, |role| {
        role.level = level;
        role.experience = Some(app.resources.catalog.experience[usize::from(level - 1)]);
        role.skills.clear();
        Ok(role.clone())
    })?);
    let [lo, hi] = id.to_le_bytes();
    let claim = [34, 0, lo, hi, 255, 255, 1, 0, 255, 255];
    session.loc = wire::town::Location::new(42, 3, 1, 1);
    app.dispatch(&mut session, 31, &[31, 0, lo, hi], 1)?;
    assert!(app.dispatch(&mut session, 34, &claim, 2).is_err());
    app.db.record_progress(character, quest.progress.id, |p| {
        p.advance(quest.progress.target);
        Ok(())
    })?;
    let mut elsewhere = session.clone();
    elsewhere.loc.area = 2;
    assert!(app.dispatch(&mut elsewhere, 34, &claim, 3).is_err());
    assert!(!app.db.progress(character, quest.progress.id)?.claimed);
    app.dispatch(&mut session, 34, &claim, 4)?;
    assert!(app.db.progress(character, quest.progress.id)?.claimed);
    let assets = app.db.assets(character)?;
    app.dispatch(&mut session, 34, &claim, 5)?;
    assert_eq!(app.db.assets(character)?, assets);
    Ok(())
}

fn story_gate_fixture(case: &str) -> Result<(App, Session)> {
    let path = std::env::temp_dir().join(format!("s9a5-story-gate-{case}-{}.json", std::process::id()));
    std::fs::write(
        &path,
        br#"{"id":990,"town":39,"area":0,"rooms":[{"cell":[0,0],"map":991,
            "monsters":[{"ordinal":1,"template":992,"level":1,"boss":true}]}]}"#,
    )?;
    let next_path = path.with_extension("next.json");
    std::fs::write(
        &next_path,
        br#"{"id":993,"town":39,"area":0,"minimum_level":6,"rooms":[{"cell":[0,0],"map":994,
            "monsters":[{"ordinal":1,"template":995,"level":1,"boss":true}]}]}"#,
    )?;
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        solo_dungeon: Some(SoloConfig::Routes(vec![
            SoloConfig::File(path.clone()), SoloConfig::File(next_path.clone()),
        ])),
        ..Config::default()
    })?;
    std::fs::remove_file(path)?;
    std::fs::remove_file(next_path)?;
    app.resources.catalog.experience = (0..110).map(|n| n * 1000).collect();
    app.resources.milestones = resources::quests::milestones::MilestoneCatalog::parse(
        br#"[{"id":19,"name":"Courtyard","target":1,"client_quest":35019,"gold":32,
              "experience":87,"solo":{"kind":"clear_map","dungeon":990,"map":991}},
             {"id":20,"name":"Next","target":1,"client_quest":35020,"gold":1,"requires":19,"solo":{"kind":"clear","dungeon":993}}]"#,
        &app.resources.items,
    )?;
    app.resources.quests.client_quests = vec![19, 20];
    let (mut session, _) = login(&app, 11, 1);
    let character = session.selected.unwrap();
    session.refresh_role(app.db.change(character, |role| {
        role.level = 5;
        role.experience = Some(4950);
        role.skills.clear();
        Ok(role.clone())
    })?);
    session.loc = wire::town::Location::new(39, 0, 1, 1);
    let permissions = app.solo_permissions(&session)?;
    assert_eq!(wire::u16at(&permissions.body, 0)?, 2);
    app.db.accept_quest(character, 19, None)?;
    app.db.record_progress(character, 19, |p| {
        p.advance(1);
        Ok(())
    })?;
    let mut run = Run::new(1, 10, &app.resources.solo_dungeons[&990][0]);
    run.loaded = true;
    run.cleared = Some(11);
    session.scene = Scene::Solo;
    session.solo = Some(run);
    assert!(app.solo_routes_here(&session, None).is_empty());
    Ok((app, session))
}

#[test]
fn clear_level_up_refreshes_quests_and_entrance_before_claim() -> Result<()> {
    let (mut app, mut session) = story_gate_fixture("clear")?;
    let character = session.selected.unwrap();
    app.resources.solo_dungeons.get_mut(&990).unwrap()[0].clear_experience = 50;
    app.db.checkpoint_solo(character, None, session.solo.as_ref())?;
    let reply = app.dispatch(&mut session, 46, &[], 12)?;
    assert_eq!(session.level(), Some(6));
    assert_eq!(app.db.get(character)?.experience, Some(5000));
    let mut expected = app.quest_snapshots(character)?.to_vec();
    let allowed = app.solo_permissions(&session)?;
    assert_eq!(wire::u32at(&allowed.body, 12)?, 993);
    expected.push(allowed);
    let refresh = |packets: Vec<wire::Packet>| packets.into_iter()
        .filter(|p| p.kind == 0 && matches!(p.id, 342 | 291 | 21 | 5))
        .collect::<Vec<_>>();
    assert_eq!(refresh(reply), expected);
    assert!(refresh(app.dispatch(&mut session, 46, &[], 13)?).is_empty());
    assert_eq!(app.db.get(character)?.experience, Some(5000));
    Ok(())
}

#[test]
fn clear_level_up_refreshes_level_gate_without_a_quest_book() -> Result<()> {
    let (mut app, mut session) = story_gate_fixture("level")?;
    app.resources.quests.client_quests.clear();
    for template in &mut app.wire.characters {
        template.town.retain(|p| p.id != 342);
    }
    app.resources.solo_dungeons.get_mut(&990).unwrap()[0].clear_experience = 50;
    app.db.checkpoint_solo(session.selected.unwrap(), None, session.solo.as_ref())?;
    let reply = app.dispatch(&mut session, 46, &[], 12)?;
    let allowed = app.solo_permissions(&session)?;
    assert_eq!(wire::u32at(&allowed.body, 12)?, 993);
    assert!(reply.contains(&allowed));
    assert!(!reply.iter().any(|p| matches!(p.id, 342 | 291 | 21)));
    Ok(())
}

#[test]
fn settled_story_claim_and_successor_refresh_the_entrance_without_leaving() -> Result<()> {
    let (app, mut session) = story_gate_fixture("claim")?;
    let character = session.selected.unwrap();
    session.solo.as_mut().unwrap().settled = true;
    assert!(app.solo_routes_here(&session, Some(0)).is_empty());
    let checkpoint = session.solo.clone();
    // 合成定义只验证通过剧情资格检查以后的事务和投影。
    for (op, id, first) in [(34u16, 35019u16, true), (31, 35020, false), (34, 35019, false)] {
        let mut body = op.to_le_bytes().to_vec();
        body.extend(id.to_le_bytes());
        if op == 34 {
            body.resize(10, 0);
        }
        let entry = app.resources.milestones.quest(id).unwrap();
        let reply = app.quest_request(&mut session, character, op, &body, entry, None)?;
        let refreshed = reply.last().unwrap();
        assert_eq!(refreshed.id, 5);
        assert_eq!(wire::u16at(&refreshed.body, 0)?, 3);
        assert_eq!(wire::u32at(&refreshed.body, 12)?, 993);
        assert_eq!(session.scene, Scene::Solo);
        assert_eq!(session.solo, checkpoint);
        if op == 34 {
            assert_eq!(reply.iter().any(|p| p.id == 37), first);
            assert_eq!(reply[0].body[3], 0);
            assert_eq!(wire::u32at(&reply[0].body, 4)?, if first { 87 } else { 0 });
            assert_eq!(reply.iter().any(|p| p.id == 14), first);
        }
    }
    assert!(app.db.progress(character, 20)?.accepted);
    assert_eq!(app.db.get(character)?.experience, Some(5037));
    Ok(())
}

#[test]
fn quest_gate_refresh_skips_empty_catalog_and_nonordinary_channel() -> Result<()> {
    let (mut app, mut session) = story_gate_fixture("no-refresh")?;
    let character = session.selected.unwrap();
    session.scene = Scene::Town;
    session.solo = None;
    let routes = std::mem::take(&mut app.resources.solo_dungeons);
    assert!(!routes.is_empty() && app.resources.arbitrator_menu.is_none());
    let [lo, hi] = 35019u16.to_le_bytes();
    let claim = app.dispatch(&mut session, 34, &[34, 0, lo, hi, 0, 0, 0, 0, 0, 0], 12)?;
    assert_eq!((claim[0].kind, claim[0].id), (1, 34));
    assert!(app.db.progress(character, 19)?.claimed);
    for id in [342, 291, 21] {
        assert!(claim.iter().any(|p| (p.kind, p.id) == (0, id)));
    }
    assert!(!claim.iter().any(|p| (p.kind, p.id) == (0, 5)));

    app.resources.solo_dungeons = routes;
    let (mut island, _) = login(&app, 91, 1);
    assert_eq!(island.selected, Some(character));
    assert_eq!(island.scene, Scene::Town);
    let [lo, hi] = 35020u16.to_le_bytes();
    let accepted = app.dispatch(&mut island, 31, &[31, 0, lo, hi], 13)?;
    assert_eq!((accepted[0].kind, accepted[0].id), (1, 31));
    assert!(app.db.progress(character, 20)?.accepted);
    for id in [342, 291, 21] {
        assert!(accepted.iter().any(|p| (p.kind, p.id) == (0, id)));
    }
    assert!(!accepted.iter().any(|p| (p.kind, p.id) == (0, 5)));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始资源"]
fn quest_gate_refresh_projects_the_native_arbitrator_menu_without_solo_routes() -> Result<()> {
    use resources::dungeons::{DungeonLoader, arbitrator};

    let path = std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?;
    let mut archive = resources::pvf::Archive::open(std::path::Path::new(&path))?;
    let menu = DungeonLoader::new(&mut archive, None, None).arbitrator_menu()?;
    let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
    assert!(app.resources.solo_dungeons.is_empty());
    app.resources.arbitrator_menu = Some(menu);
    app.resources.catalog.fame = 40047;
    // 以合成进度模拟菜单已证的完成条件，原生入口与档位仍直接读 PVF。
    app.resources.milestones = resources::quests::milestones::MilestoneCatalog::parse(
        br#"[{"id":19,"name":"Menu prerequisite","target":1,"track_practice":true,"client_quest":21237,"gold":1}]"#,
        &app.resources.items,
    )?;
    app.resources.quests.client_quests = vec![19];
    let history = app.wire.characters[1].town.iter_mut().find(|p| p.id == 342).unwrap();
    let mut completed = wire::quests::known_completed(&history.body)?;
    completed.retain(|id| !matches!(*id, 12122 | 21237));
    completed.push(12122);
    history.body = (completed.len() as u32).to_le_bytes().to_vec();
    history.body.extend(completed.into_iter().flat_map(u32::to_le_bytes));

    let (mut session, _) = login(&app, 11, 1);
    let character = session.selected.unwrap();
    assert_eq!(session.level(), Some(110));
    let (town, area) = arbitrator::MENU_REGION;
    session.loc = wire::town::Location::new(town, area, 1, 1);
    assert_eq!(session.town_region(), Some(arbitrator::MENU_REGION));
    let base = wire::n(5, [1, 0, 136, 19, 0, 0, 0]);
    assert_eq!(app.solo_permissions(&session)?, base);
    let [lo, hi] = 21237u16.to_le_bytes();
    let accepted = app.dispatch(&mut session, 31, &[31, 0, lo, hi], 1)?;
    assert_eq!(accepted.last(), Some(&base));
    assert!(app.db.progress(character, 19)?.accepted);
    app.db.record_progress(character, 19, |progress| {
        progress.advance(1);
        Ok(())
    })?;
    let claimed = app.dispatch(&mut session, 34, &[34, 0, lo, hi, 0, 0, 0, 0, 0, 0], 2)?;
    let mut body = vec![2, 0, 136, 19, 0, 0, 0];
    body.extend(arbitrator::MENU_DUNGEON.to_le_bytes());
    body.push(1);
    let expected = wire::n(5, body);
    assert_eq!(claimed.last(), Some(&expected));
    assert_eq!(claimed.iter().filter(|p| (p.kind, p.id) == (0, 5)).count(), 1);
    assert_eq!(app.solo_permissions(&session)?, expected);
    assert!(app.db.progress(character, 19)?.claimed);
    assert_eq!(session.scene, Scene::Town);
    assert!(session.solo.is_none() && session.solo_choices().is_empty());
    Ok(())
}

#[test]
fn town_clear_map_equipment_claim_uses_the_freed_slot_once() -> Result<()> {
    use game::inventory::BAG_EQUIPMENT_PAGE;
    let (mut app, mut session) = story_gate_fixture("gear")?;
    let character = session.selected.unwrap();
    session.solo = None;
    session.scene = Scene::Town;
    app.resources.items.append_debug_items(br#"[{
        "template":501,"name":"Shoes","max_stack":1,"equipment_slot":5,
        "client_equipment":{"template":810501,"durability":30}
    }]"#)?;
    let mut entry: Milestone = serde_json::from_value(serde_json::to_value(
        app.resources.milestones.quest(35019).unwrap(),
    )?)?;
    entry.items.push(RewardItem { template: 501, quantity: 1 });
    let [lo, hi] = 35019u16.to_le_bytes();
    let claim = |session: &mut Session| {
        app.quest_request(session, character, 34, &[34, 0, lo, hi, 0, 0, 0, 0, 0, 0], &entry, None)
    };
    let full = app.db.edit_assets(character, app.db.asset_revision(character)?, |assets, _| {
        let used = assets.items.iter().filter(|item| {
            item.position.container == Container::Bag && item.position.slot < BAG_EQUIPMENT_PAGE
        }).count();
        for _ in used..usize::from(BAG_EQUIPMENT_PAGE) {
            assets.grant(app.resources.items.get(501)?, 1, serde_json::Value::Null)?;
        }
        Ok(())
    })?;
    let original = app.db.progress(character, entry.id)?;
    let error = claim(&mut session).unwrap_err();
    assert!(error.is::<game::inventory::BagFull>());
    assert_eq!(error.root_cause().to_string(), "背包空间不足");
    assert_eq!(app.db.assets(character)?, full);
    assert_eq!(app.db.progress(character, entry.id)?, original);
    let freed = full.items.iter().rev().find(|item| item.template == 501).unwrap();
    let slot = inventory::client_bag_slot(freed).unwrap();
    app.db.edit_assets(character, full.revision, |assets, _| {
        let index = assets.items.iter().position(|item| item.position == freed.position).unwrap();
        assets.take(index, 1)?;
        Ok(())
    })?;
    let reply = claim(&mut session)?;
    let saved = app.db.assets(character)?;
    assert_eq!(saved.gold, full.gold + entry.gold);
    let added = saved.items.iter().find(|item| item.position == freed.position).unwrap();
    assert_ne!(added.id, freed.id);
    assert_eq!(added.template, 501);
    assert_eq!(reply[1].id, 14);
    assert_eq!(reply[1], inventory::bag_slot_update(slot, freed.position, &saved, &app.resources.items)?);
    assert_eq!(reply[2], inventory::gold_update(&saved));
    assert_eq!(reply[3].id, 37);
    assert!(!reply.iter().any(|p| p.id == 13));
    let retry = claim(&mut session)?;
    assert_eq!(retry[1].id, 13);
    assert!(!retry.iter().any(|p| matches!(p.id, 14 | 37)));
    assert_eq!(app.db.assets(character)?, saved);
    Ok(())
}

#[test]
fn protected_collection_stack_is_not_ready_or_consumed_after_reselection() -> Result<()> {
    let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
    app.resources.items.append_debug_items(
        br#"[{"template":904,"name":"Seal","max_stack":10,"client_material":904,"bag_page":"quest"}]"#,
    )?;
    app.resources.milestones = resources::quests::milestones::MilestoneCatalog::parse(
        br#"[{"id":19,"name":"Recover seal","target":1,"client_quest":35019,"gold":32,
            "collection":{"required":[{"template":904,"quantity":1}],"sources":[
                {"dungeon":990,"monster":992,"template":904,"quantity":1,"percent":100}
            ]}}]"#,
        &app.resources.items,
    )?;
    app.resources.quests.client_quests = vec![19];
    let (mut session, _) = login(&app, 11, 1);
    let character = session.selected.unwrap();
    let seal = app.resources.items.get(904)?;
    app.db.edit_assets(character, 0, |assets, _| {
        assets.grant(seal, 1, serde_json::Value::Null)?;
        assets.items.last_mut().unwrap().trade_lock_until = Some(0);
        Ok(())
    })?;
    let before = app.db.assets(character)?;
    let [lo, hi] = 35019u16.to_le_bytes();
    let accept = app.dispatch(&mut session, 31, &[31, 0, lo, hi], 1)?;
    assert_eq!(wire::u32at(&accept[0].body, 3)?, 1);
    let (mut session, town) = login(&app, 11, 1);
    assert!(town.contains(&quests::active_progress(&[(35019, 1)])?));
    let claim = [34, 0, lo, hi, 0, 0, 0, 0, 0, 0];
    assert!(app.dispatch(&mut session, 34, &claim, 2).is_err());
    assert_eq!(app.db.assets(character)?, before);
    assert!(!app.db.progress(character, 19)?.claimed);
    app.db.edit_assets(character, before.revision, |assets, _| {
        assets.grant(seal, 1, serde_json::Value::Null)
    })?;
    let reply = app.dispatch(&mut session, 34, &claim, 3)?;
    assert_eq!(reply[0], quests::collection_claim(35019, &[(BAG_QUEST_SLOTS.start + 1, 1)])?);
    let saved = app.db.assets(character)?;
    assert_eq!(saved.items, before.items);
    assert_eq!(saved.gold, before.gold + 32);
    Ok(())
}

#[test]
fn settled_collection_updates_consumed_slots_without_a_bag_snapshot() -> Result<()> {
    let (mut app, mut session) = story_gate_fixture("collection")?;
    let character = session.selected.unwrap();
    session.solo.as_mut().unwrap().settled = true;
    // 合成收集定义仅验证通过剧情资格检查后的交付，不开放配置任务的副本入口。
    app.resources.items.append_debug_items(
        br#"[{"template":904,"name":"Seal","max_stack":10,"client_material":904,"bag_page":"quest"}]"#,
    )?;
    app.resources.milestones = resources::quests::milestones::MilestoneCatalog::parse(
        br#"[{"id":19,"name":"Recover seal","target":1,"client_quest":35019,"gold":32,"experience":10,
            "collection":{"required":[{"template":904,"quantity":1}],"sources":[
                {"dungeon":990,"monster":992,"template":904,"quantity":1,"percent":100}
            ]}}]"#,
        &app.resources.items,
    )?;
    app.resources.quests.client_quests = vec![19];
    app.db.edit_assets(character, 0, |assets, _| {
        assets.grant(app.resources.items.get(904)?, 1, serde_json::Value::Null)
    })?;
    let before = app.db.assets(character)?;
    let entry = app.resources.milestones.quest(35019).unwrap();
    let [lo, hi] = 35019u16.to_le_bytes();
    let body = [34, 0, lo, hi, 0, 0, 0, 0, 0, 0];
    let reply = app.quest_request(&mut session, character, 34, &body, entry, None)?;
    let saved = app.db.assets(character)?;
    assert_eq!(saved.gold, before.gold + 32);
    assert!(!saved.items.iter().any(|item| item.template == 904));
    assert_eq!(reply[0], wire::quests::collection_claim(35019, &[(BAG_QUEST_SLOTS.start, 1)])?);
    assert_eq!(reply[1].id, 14);
    assert_eq!(wire::u16at(&reply[1].body, 3)?, BAG_QUEST_SLOTS.start + 1);
    assert_eq!(wire::u32at(&reply[1].body, 5)?, u32::MAX);
    assert_eq!(reply[2], wire::inventory::gold_update(&saved));
    assert_eq!(reply[3].id, 37);
    assert!(!reply.iter().any(|packet| packet.id == 13));
    let retry = app.quest_request(&mut session, character, 34, &body, entry, None)?;
    assert_eq!(retry[1].id, 13);
    assert!(!retry.iter().any(|packet| packet.id == 14));
    assert_eq!(app.db.assets(character)?, saved);
    Ok(())
}

#[test]
fn pending_answer_only_applies_to_its_own_claim_preview() {
    let id = 3868;
    let key = resources::quests::quest_progress_id(id);
    let pending = Progress {
        accepted: true,
        completed: 2,
        claimed: false,
    };
    let mut states = BTreeMap::from([(key, pending)]);
    assert_eq!(progress::question_answer(&states, id, None), None);
    assert_eq!(progress::question_answer(&states, id, Some(3871)), None);
    assert_eq!(progress::question_answer(&states, id, Some(id)), Some(1));
    states.get_mut(&key).unwrap().claimed = true;
    assert_eq!(progress::question_answer(&states, id, None), Some(1));
}

#[test]
fn quest_progress_batch_filters_rows_and_preserves_defaults() -> Result<()> {
    let app = App::fixture(std::path::Path::new(":memory:"), None)?;
    let saved = app.db.accept_quest(1, 17, None)?;
    app.db.accept_quest(1, 18, None)?;
    app.db.accept_quest(2, 19, None)?;
    let states = app.db.quest_progress(1, [17, 19, 17, 20])?;
    assert_eq!(
        states,
        BTreeMap::from([
            (17, saved),
            (19, Progress::default()),
            (20, Progress::default()),
        ])
    );
    assert!(app.db.quest_progress(1, [])?.is_empty());
    assert!(app.db.quest_progress(u16::MAX, []).is_err());
    assert!(app.db.quest_progress(u16::MAX, [17]).is_err());
    Ok(())
}

#[test]
fn practice_return_rolls_back_when_quest_projection_fails() {
    let mut app = App::fixture(std::path::Path::new(":memory:"), None).unwrap();
    app.resources.quests.client_quests.push(1);
    let (mut session, _) = login(&app, 11, 1);
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&5000u32.to_le_bytes());
    app.dispatch(&mut session, 15, &5000u32.to_le_bytes(), 1)
        .unwrap();
    app.dispatch(&mut session, 16, &entry, 1).unwrap();
    app.dispatch(&mut session, 37, &[], 1).unwrap();

    let town = &mut app.wire.characters[1].town;
    let index = town
        .iter()
        .position(|packet| (packet.kind, packet.id) == (0, 342))
        .unwrap();
    let saved = town.remove(index);
    let error = app.dispatch(&mut session, 42, &[], 2).unwrap_err();
    assert_eq!(error.to_string(), "缺少基础任务完成列表");
    assert_eq!(session.scene, Scene::Training);
    assert_eq!(app.db.progress(2, 1).unwrap().completed, 0);

    app.wire.characters[1].town.insert(index, saved);
    assert!(
        app.dispatch(&mut session, 42, &[], 2)
            .unwrap()
            .contains(&a(42, [1]))
    );
    assert_eq!(session.scene, Scene::Town);
    app.dispatch(&mut session, 42, &[], 2).unwrap();
    assert_eq!(app.db.progress(2, 1).unwrap().completed, 1);
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_epic_cascade_claim_records_skip_without_changing_awakening() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        ..Config::default()
    })?;
    app.debug_epic_level_top_up = true;
    // 预置两种联动旧档。正常领取也可能留下 accepted，已交行须完整保留。
    let pending = Progress {
        completed: 1,
        accepted: true,
        claimed: false,
    };
    let claimed = Progress { claimed: true, ..pending };
    for (slot, parent, prior, skip, next, town, area, stage, old) in [
        (0, 3678_u16, 3677, 22212_u16, 3697, 40, 2, 0, Progress::default()),
        (1, 12422, 12421, 22473, 12876, 89, 0, 1, Progress::default()),
        (2, 3678, 3677, 22212, 3697, 40, 2, 0, pending),
        (3, 12422, 12421, 22473, 12876, 89, 0, 1, claimed),
    ] {
        let catalog = &app.resources.quests.native_quests;
        let definition = catalog.get(parent).unwrap();
        let level = definition.level.0;
        let history = app.wire.characters[slot].town.iter_mut().find(|p| p.id == 342).unwrap();
        *history = quests::completed(&[3156, prior])?;
        let character = app.db.role_at_slot(slot as u16)?.id;
        let linked = resources::quests::quest_progress_id(skip);
        if old != Progress::default() {
            app.db.record_progress(character, linked, |progress| {
                *progress = old;
                Ok(())
            })?;
        }
        let (mut session, initial) = login(&app, 11, slot as u16);
        assert!(initial.contains(&quests::active_progress(&[])?));
        assert_eq!(app.completed_quests(character)?.contains(&u32::from(skip)), old.claimed);
        session.refresh_role(app.db.change(character, |role| {
            role.level = level;
            role.stage = stage;
            role.grow = 1;
            role.experience = Some(app.resources.catalog.experience[usize::from(level - 1)]);
            role.skills.clear();
            Ok(role.clone())
        })?);
        let location = wire::town::Location::new(town, area, 1, 1);
        session.loc = location;
        let send = |session: &mut Session, op: u16, tail: &[u8]| {
            let mut body = op.to_le_bytes().to_vec();
            body.extend(parent.to_le_bytes());
            body.extend(tail);
            app.dispatch(session, op, &body, 105)
        };
        let claim = [255, 255, 1, 0, 255, 255];
        send(&mut session, 31, &[])?;
        let before = app.db.assets(character)?;
        let accepted = app.db.progress(character, definition.progress.id)?;
        assert!(send(&mut session, 34, &claim).is_err());
        assert_eq!(app.db.progress(character, definition.progress.id)?, accepted);
        assert_eq!(app.db.progress(character, linked)?, old);
        assert_eq!(app.db.assets(character)?, before);
        send(&mut session, 33, &[0; 5])?;
        assert_eq!(app.db.progress(character, linked)?, old);
        let first = send(&mut session, 34, &claim)?;
        let role = app.db.get(character)?;
        let assets = app.db.assets(character)?;
        assert_eq!(assets.gold - before.gold, catalog.gold(definition, level).unwrap());
        assert_eq!((role.grow, role.stage), (1, stage));
        let threshold = catalog.get(next).unwrap().level.0;
        assert!(role.level >= threshold, "槽位 {slot} 交付 {parent} 后等级 {}，后继 {next} 需要 {threshold}", role.level);
        let state = app.character_quests(&role)?;
        let available = app.available_quests(&role, &state, Some(&assets))?;
        assert!(available.contains(&next) && !available.contains(&skip));
        let completed = quests::completed(&[3156, prior, parent.into(), skip.into()])?;
        let saved = app.db.progress(character, definition.progress.id)?;
        assert!(saved.claimed);
        let expected = if old.claimed {
            old
        } else {
            Progress { claimed: true, accepted: false, ..old }
        };
        let verify = |packets: &[Packet]| -> Result<()> {
            assert!(packets.contains(&completed));
            assert!(packets.contains(&quests::active_progress(&[])?));
            assert_eq!(app.db.progress(character, definition.progress.id)?, saved);
            assert_eq!(app.db.progress(character, linked)?, expected);
            assert_eq!(app.db.assets(character)?, assets);
            let loaded = app.db.get(character)?;
            assert_eq!((loaded.grow, loaded.stage), (1, stage));
            assert_eq!((loaded.level, loaded.experience), (role.level, role.experience));
            assert_eq!(loaded.skills, role.skills);
            Ok(())
        };
        verify(&first)?;
        verify(&send(&mut session, 34, &claim)?)?;
        let (mut resumed, packets) = login(&app, 11, slot as u16);
        verify(&packets)?;
        resumed.loc = location;
        verify(&send(&mut resumed, 34, &claim)?)?;
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_epic_timed_story_book_uses_pvf_period_and_survives_replay() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        ..Config::default()
    })?;
    let quest = app.resources.quests.native_quests.get(13559).unwrap();
    let entry = &quest.progress;
    let rewards = quest.rewards_for_character(16, 1).collect::<Vec<_>>();
    let item = rewards.iter().find(|r| r.template == 10160467).unwrap();
    let days = app.resources.items.get(item.template)?.epic_period_days.unwrap().get();
    let character = 1;
    app.db.accept_quest(character, entry.id, None)?;
    app.db.record_progress(character, entry.id, |progress| {
        progress.completed = entry.target;
        Ok(())
    })?;
    let claim = |revision| app.db.with_quest(character, |tx| {
        let now = tx.now_secs();
        let (_, assets, _) = tx.claim_progress(
            entry.id, revision,
            |progress, assets| app.grant_quest_reward(entry, progress, assets, 0, &rewards, false, now),
            None::<fn(&mut game::Role, &Assets) -> Result<()>>,
        )?;
        Ok((now, assets))
    });
    let (now, first) = claim(app.db.asset_revision(character)?)?;
    let book = first.items.iter().find(|row| row.template == item.template).unwrap();
    assert_eq!(inventory::client_material(&app.resources.items, book), Some(item.template));
    assert_eq!(book.metadata["quest_expires_at"], now + u64::from(days) * 86_400);
    assert_eq!(claim(first.revision)?.1, first);
    assert_eq!(app.db.assets(character)?, first);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_epic_question_rehydrates_only_the_claimed_branch() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        ..Config::default()
    })?;
    let history = app.wire.characters[0].town.iter_mut().find(|p| p.id == 342).unwrap();
    *history = quests::completed(&[3779, 3867])?;
    let (mut session, _) = login(&app, 11, 0);
    let character = session.selected.unwrap();
    session.refresh_role(app.db.change(character, |role| {
        role.level = 79;
        role.experience = None;
        role.skills.clear();
        Ok(role.clone())
    })?);
    let location = wire::town::Location::new(22, 3, 1369, 223);
    session.loc = location;
    let send = |session: &mut Session, op: u16, id: u16, tail: &[u8]| {
        let mut body = op.to_le_bytes().to_vec();
        body.extend(id.to_le_bytes());
        body.extend(tail);
        app.dispatch(session, op, &body, 105)
    };
    let available = || -> Result<Vec<u16>> {
        let role = app.db.get(character)?;
        let state = app.character_quests(&role)?;
        let assets = app.db.assets(character)?;
        let available = app.available_quests(&role, &state, Some(&assets))?;
        Ok(available.into_iter().filter(|id| (3870..=3874).contains(id)).collect())
    };
    send(&mut session, 31, 3868, &[])?;
    assert!(send(&mut session, 33, 3868, &[0, 0, 0, 0, 3]).is_err());
    send(&mut session, 33, 3868, &[0; 5])?;
    assert!(available()?.is_empty());
    send(&mut session, 32, 3868, &[])?;
    send(&mut session, 31, 3868, &[])?;
    send(&mut session, 33, 3868, &[0, 0, 0, 0, 2])?;
    let (mut resumed, town) = login(&app, 11, 0);
    assert!(town.contains(&quests::active_progress(&[(3868, 0)])?));
    resumed.loc = location;
    assert!(send(&mut resumed, 33, 3868, &[0; 5]).is_err());
    send(&mut resumed, 33, 3868, &[0, 0, 0, 0, 2])?;
    assert!(available()?.is_empty());
    let claim = [255, 255, 1, 0, 255, 255];
    assert!(send(&mut resumed, 34, 3868, &claim)?.contains(&quests::question_claim(3868)));
    let experience = app.db.get(character)?.experience;
    assert_eq!(available()?, [3873]);
    let (mut rejoined, town) = login(&app, 11, 0);
    assert!(town.contains(&quests::completed(&[3779, 3867, 3868])?));
    assert!(town.contains(&quests::active_progress(&[])?));
    assert!(town.contains(&app.quest_snapshots(character)?[2]));
    rejoined.loc = location;
    send(&mut rejoined, 34, 3868, &claim)?;
    assert_eq!(app.db.get(character)?.experience, experience);
    assert_eq!(available()?, [3873]);
    assert!(send(&mut rejoined, 31, 3870, &[]).is_err());
    send(&mut rejoined, 31, 3873, &[])?;
    let (_, town) = login(&app, 11, 0);
    assert!(town.contains(&quests::active_progress(&[(3873, 1)])?));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_debug_epic_level_top_up_on_claim() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
    let mut config = Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        ..Config::default()
    };
    config.features.debug_epic_level_top_up = true;
    let mut app = App::fixture_from_config(&config)?;
    assert!(app.debug_epic_level_top_up);
    let catalog = &app.resources.quests.native_quests;
    for (parent, successor) in [(3145, 4873), (3156, 3160), (3201, 3204)] {
        let level = catalog.scripts()[&successor].level.unwrap().0;
        assert_eq!(
            catalog.next_epic_level(parent, 16, 0, 0, &[parent.into()], &[]),
            Some(u8::try_from(level)?)
        );
    }
    let current = catalog.get(3196).unwrap();
    let level = current.level.0;
    let next = catalog.get(3197).unwrap().level.0;
    let thresholds = &app.resources.catalog.experience;
    let start = thresholds[usize::from(level - 1)];
    let target = thresholds[usize::from(next - 1)];
    let reward = u64::from(catalog.experience(current, level).unwrap());
    assert!(start + reward < target && reward > 1);
    for (slot, enabled, before, expected) in [
        (0, false, start, start + reward),
        (1, true, start, target),
        (2, true, target - 1, target - 1 + reward),
    ] {
        app.debug_epic_level_top_up = enabled;
        let history = app.wire.characters[slot]
            .town
            .iter_mut()
            .find(|p| p.id == 342)
            .unwrap();
        *history = quests::completed(&[3156, 3160, 3195])?;
        let (mut s, _) = login(&app, 11, slot as u16);
        let character = s.selected.unwrap();
        s.refresh_role(app.db.change(character, |role| {
            role.level = level;
            role.experience = Some(before);
            role.skills.clear();
            Ok(role.clone())
        })?);
        s.loc = wire::town::Location::new(40, 1, 1, 1);
        let mut send = |op: u16, id: u16, tail: &[u8]| {
            let mut body = op.to_le_bytes().to_vec();
            body.extend(id.to_le_bytes());
            body.extend(tail);
            app.dispatch(&mut s, op, &body, 105)
        };
        send(31, 3196, &[])?;
        send(33, 3196, &[0; 5])?;
        assert_eq!(app.db.get(character)?.experience, Some(before));
        let claim = [255, 255, 1, 0, 255, 255];
        let reply = send(34, 3196, &claim)?;
        let role = app.db.get(character)?;
        assert_eq!(role.experience, Some(expected));
        assert_eq!(role.level, if enabled { next } else { level });
        assert!(reply.contains(&wire::character::experience(&role, &app.resources.catalog)?));
        assert_eq!(
            reply.contains(&wire::character::skill_book(&role, &app.resources.catalog)?),
            enabled
        );
        let available = app.available_quests(&role, &app.character_quests(&role)?, None)?;
        assert_eq!(available.contains(&3197), enabled);
        assert!(reply.contains(&quests::available(role.level, &available)?));
        send(34, 3196, &claim)?;
        assert_eq!(app.db.get(character)?.experience, Some(expected));
        assert_eq!(send(31, 3197, &[]).is_ok(), enabled);
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn v50_solo_clear_quest_ack_uses_persisted_progress() {
    let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
    let database =
        std::env::temp_dir().join(format!("s9a5-solo-clear-ack-{}.sqlite", std::process::id()));
    let app = App::fixture_from_config(&Config {
        database: database.clone(),
        pvf: Some(PvfConfig { path }),
        solo_dungeon: Some(SoloConfig::Pvf(PvfDungeon {
            id: 3,
            town: 38,
            area: 2,
            selection: 0,
            maze: 1,
            drops: BTreeMap::new(),
            clear_experience: None,
        })),
        ..Config::default()
    })
    .unwrap();
    let quest = app.resources.quests.native_quests.get(3145).unwrap();
    let (mut session, _) = login(&app, 11, 0);
    let run_at = |map| {
        let dungeon: SoloDungeon = serde_json::from_value(serde_json::json!({
            "id": 3, "town": 38, "area": 2, "rooms": [{"cell": [0, 0], "map": map}]
        }))
        .unwrap();
        let mut run = Run::new(7, 100, &dungeon);
        run.loaded = true;
        run
    };
    session.scene = Scene::Solo;
    session.solo = Some(run_at(76126));
    let body = [33, 0, 0x49, 0x0c, 0, 0, 0, 0, 0];
    assert!(app.dispatch(&mut session, 33, &body, 101).is_err());
    session.solo.as_mut().unwrap().cleared = Some(102);
    assert!(app.dispatch(&mut session, 33, &body, 103).is_err());
    app.db.accept_quest(1, quest.progress.id, None).unwrap();
    let progress = app
        .db
        .record_progress(1, quest.progress.id, |progress| {
            progress.completed = quest.progress.target;
            Ok(())
        })
        .unwrap();
    let mut wrong_map = run_at(76125);
    wrong_map.cleared = Some(102);
    let mut wrong = session.clone();
    wrong.solo = Some(wrong_map);
    assert!(app.dispatch(&mut wrong, 33, &body, 104).is_err());
    let checkpoint = session.solo.clone();
    for now in [105, 106] {
        assert_eq!(
            app.dispatch(&mut session, 33, &body, now).unwrap(),
            [a(33, [1, 0x49, 0x0c, 0, 0, 0, 0])]
        );
    }
    assert_eq!(session.solo, checkpoint);
    assert_eq!(app.db.progress(1, quest.progress.id).unwrap(), progress);
    drop(app);
    std::fs::remove_file(database).unwrap();
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始资源"]
fn v50_settled_story_payout_uses_new_gear_and_wallet_once() -> Result<()> {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into(),
        }),
        ..Config::default()
    })?;
    let catalog = &app.resources.quests.native_quests;
    let prepare = |id: u16, slot| -> Result<_> {
        let (mut s, _) = login(&app, 11, slot);
        let character = s.selected.unwrap();
        let q = catalog.get(id).with_context(|| format!("缺少任务 {id}"))?;
        let (dungeon, _) = app.resources.quests.story_room(q).with_context(|| format!("缺少剧情入口 {id}"))?;
        let route = app.resources.solo_dungeons[&dungeon].iter()
            .find(|route| route.story_quest() == Some(id.into())).unwrap();
        let ending: SoloDungeon = serde_json::from_value(serde_json::json!({
            "id":dungeon, "town":route.town, "area":route.area, "maze":route.maze,
            "rooms":[{"cell":[0,0],"map":route.rooms.last().unwrap().final_map()}],
        }))?;
        let mut run = Run::new(7, 100, &ending);
        run.loaded = true;
        run.cleared = Some(102);
        run.settled = true;
        s.scene = Scene::Solo;
        s.solo = Some(run);
        let level = q.level.0;
        s.refresh_role(app.db.change(character, |role| {
            role.level = level;
            role.experience = Some(app.resources.catalog.experience[usize::from(level - 1)]);
            role.skills.clear();
            Ok(role.clone())
        })?);
        for &prior in &catalog.scripts()[&id].prerequisites[0] {
            app.db.record_progress(character, resources::quests::quest_progress_id(prior.try_into()?), |p| {
                p.claimed = true;
                Ok(())
            })?;
        }
        app.db.record_progress(character, q.progress.id, |p| {
            p.accepted = true;
            p.completed = q.progress.target;
            Ok(())
        })?;
        let [lo, hi] = id.to_le_bytes();
        Ok((s, character, q, [34, 0, lo, hi, 255, 255, 1, 0, 255, 255]))
    };
    for (id, gear) in [(3526, 0), (3543, 3), (3571, 0), (3596, 1), (3598, 0), (3599, 0), (4861, 0)] {
        let (mut s, character, q, body) = prepare(id, 1)?;
        let role = app.db.get(character)?;
        let templates: Vec<_> = q.progress.items.iter().chain(q.rewards_for_character(role.job, role.grow))
            .flat_map(|item| std::iter::repeat_n(item.template, item.quantity as usize)).collect();
        assert_eq!(templates.len(), gear, "Q{id}");
        let before = if gear > 0 {
            // 固定装备和职业装备均预置同款，发奖时不能同步到旧格。
            app.db.edit_assets(character, app.db.asset_revision(character)?, |assets, _| {
                for &template in &templates {
                    assets.grant(app.resources.items.get(template)?, 1, serde_json::Value::Null)?;
                }
                Ok(())
            })?
        } else {
            app.db.assets(character)?
        };
        let reply = app.dispatch(&mut s, 34, &body, 103).with_context(|| format!("交付 {id}"))?;
        let saved = app.db.assets(character)?;
        assert_eq!(saved.gold - before.gold, catalog.gold(q, q.level.0).unwrap());
        assert_eq!(saved.next_item_id - before.next_item_id, gear as i64, "Q{id}");
        let mut updates = Vec::new();
        for (index, template) in templates.into_iter().enumerate() {
            let old = before.items.iter().find(|it| it.template == template).unwrap();
            assert!(saved.items.contains(old));
            let serial = before.next_item_id + index as i64;
            let item = saved.items.iter().find(|it| it.identity() == (character, serial)).unwrap();
            assert_eq!(item.template, template);
            assert_ne!(item.position, old.position);
            updates.push(inventory::bag_slot_update(
                inventory::client_bag_slot(item).unwrap(), item.position, &saved, &app.resources.items,
            )?);
        }
        updates.push(inventory::gold_update(&saved));
        let ack = match id {
            3599 | 4861 => quests::cinematic_claim(id),
            3543 => quests::acknowledgment(34, id, 0),
            _ => quests::hunt_claim(id, id != 3571),
        };
        assert_eq!(reply[0], ack);
        assert_eq!(reply[1].id, 14, "Q{id}");
        assert_eq!(reply[1..=updates.len()], updates);
        assert_eq!(reply[updates.len() + 1].id, 37);
        assert!(!reply.iter().any(|p| p.id == 13));
        let retry = app.dispatch(&mut s, 34, &body, 104)?;
        assert_eq!(retry[0], reply[0]);
        assert_eq!(retry[1].id, 13);
        assert!(!retry.iter().any(|p| matches!(p.id, 14 | 37)));
        assert_eq!(app.db.assets(character)?, saved);
    }
    // 未结算、另有过图次数要求或普通清图都保留快照。
    let (mut s, _, _, body) = prepare(3526, 3)?;
    s.solo.as_mut().unwrap().settled = false;
    assert_eq!(app.dispatch(&mut s, 34, &body, 103)?[1].id, 13);
    let (mut s, character, _, body) = prepare(13130, 3)?;
    let balance = app.db.assets(character)?.gold;
    let conditional = app.dispatch(&mut s, 34, &body, 103)?;
    assert_eq!(conditional[1].id, 13);
    assert!(!conditional.iter().any(|p| p.id == 14));
    assert_eq!(app.db.assets(character)?.gold, balance);
    let (mut s, character, _, body) = prepare(3170, 2)?;
    let plain = app.dispatch(&mut s, 34, &body, 103)?;
    assert_eq!(plain[1].id, 13);
    assert_eq!(plain[2], inventory::gold_update(&app.db.assets(character)?));
    // 混合奖励即使已定位前几件装备，也不能只推送部分槽位。
    let (mut s, character, q, body) = prepare(3543, 2)?;
    let mut mixed: Milestone = serde_json::from_value(serde_json::to_value(&q.progress)?)?;
    mixed.items.push(catalog.get(3169).unwrap().progress.items[0].clone());
    let reply = app.quest_request(&mut s, character, 34, &body, &mixed, Some(q))?;
    assert_eq!(reply[1].id, 13);
    assert!(!reply.iter().any(|p| p.id == 14));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对城镇到达与会面任务的多件装备交付"]
fn v50_town_quest_equipment_updates_only_new_instances_once() -> Result<()> {
    use game::inventory::BAG_EQUIPMENT_PAGE;
    use serde_json::{Value, json};

    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into(),
        }),
        ..Config::default()
    })?;
    // 仅预置区域开放、地图阶段和缪斯三觉历史，两项任务均实际接取、达标和交付。
    let history = app.wire.characters[1].town.iter_mut().find(|p| p.id == 342).unwrap();
    *history = quests::completed(&[12124, 12384, 22468])?;
    let (mut s, _) = login(&app, 11, 1);
    let character = s.selected.unwrap();
    s.refresh_role(app.db.change(character, |role| {
        role.level = 101;
        role.stage = 3;
        role.experience = None;
        role.skills.clear();
        Ok(role.clone())
    })?);
    let catalog = &app.resources.quests.native_quests;
    for (id, now) in [(12876u16, 100), (12877, 105)] {
        let q = catalog.get(id).with_context(|| format!("缺少任务 {id}"))?;
        let [lo, hi] = id.to_le_bytes();
        app.dispatch(&mut s, 31, &[31, 0, lo, hi], now)?;
        let role = app.db.get(character)?;
        assert_eq!((role.job, role.grow, role.stage), (16, 1, 3));
        let state = app.character_quests(&role)?;
        let npc = q.npc(q.complete_npc.context("缺少交付人")?, &state.completed);
        let [x, y] = app.resources.town_shops
            .quest_npc_positions((80, 0), npc, role.level, &state.completed, &state.active)
            .next().context("当前阶段缺少交付人")?;
        s.loc = wire::town::Location::new(80, 0, x.try_into()?, y.try_into()?);
        app.dispatch(&mut s, 33, &[33, 0, lo, hi, 0, 0, 0, 0, 0], now + 1)?;
        let ready = app.db.progress(character, q.progress.id)?;
        assert!(ready.accepted && !ready.claimed && ready.completed == q.progress.target);
        let claim = [34, 0, lo, hi, 255, 255, 1, 0, 255, 255];
        let rewards: Vec<_> = q.progress.items.iter()
            .chain(q.rewards_for_character(role.job, role.grow)).collect();
        assert_eq!(rewards.len(), 6, "任务 {id}");

        // 只留比本次奖励少一格的空间，失败不能留下部分装备、成长或交付记录。
        let initial = app.db.assets(character)?;
        let used = initial.items.iter().filter(|item| {
            item.position.container == Container::Bag && item.position.slot < BAG_EQUIPMENT_PAGE
        }).count();
        let filler = app.resources.items.get(rewards[0].template)?;
        let count = usize::from(BAG_EQUIPMENT_PAGE) - used - rewards.len() + 1;
        let packed = app.db.edit_assets(character, initial.revision, |assets, _| {
            assets.grant(filler, count.try_into()?, Value::Null)
        })?;
        let error = app.dispatch(&mut s, 34, &claim, now + 2).unwrap_err();
        assert_eq!(error.root_cause().to_string(), "背包空间不足");
        assert_eq!(app.db.assets(character)?, packed);
        assert_eq!(json!(app.db.get(character)?), json!(role));
        assert_eq!(app.db.progress(character, q.progress.id)?, ready);
        let mut client = crate::ClientSession::new(s.channel, s.port);
        client.session = s.clone();
        let full = app.db.edit_assets(character, packed.revision, |assets, _| {
            assets.grant(filler, (rewards.len() - 1).try_into()?, Value::Null)
        })?;
        let (rejection, facts) = crate::diagnostics::observe(|| client.dispatch(&app, 34, 1, &claim, now + 2));
        if id == 12876 {
            assert_eq!(rejection?, [wire::a(34, [0, 4, 0])]);
            assert_eq!(facts.reason, Some("quest_equipment_bag_full"));
        } else {
            // 会面后给固定六件的任务仍走原拒绝路径。
            assert!(rejection.unwrap_err().is::<game::inventory::BagFull>());
        }
        assert_eq!((facts.commits, facts.rollbacks, facts.transaction_failures), (0, 1, 0));
        assert_eq!(app.db.assets(character)?, full);
        assert_eq!(json!(app.db.get(character)?), json!(role));
        assert_eq!(app.db.progress(character, q.progress.id)?, ready);
        // 移除占位物，再给每个模板预置一件同款，首交只能同步新实例。
        let before = app.db.edit_assets(character, full.revision, |assets, _| {
            assets.items.retain(|item| initial.items.contains(item));
            for reward in &rewards {
                let item = app.resources.items.get(reward.template)?;
                assert!(item.ordinary_shop_equipment() && reward.quantity == 1);
                assets.grant(item, 1, Value::Null)?;
            }
            Ok(())
        })?;
        let reply = client.dispatch(&app, 34, 1, &claim, now + 3)?;
        let saved = app.db.assets(character)?;
        let grown = app.db.get(character)?;
        let xp = catalog.experience(q, role.level).unwrap();
        assert_eq!(grown.cumulative_experience(&app.resources.catalog)?
            - role.cumulative_experience(&app.resources.catalog)?, u64::from(xp));
        let ack = if matches!(q.objective, Objective::ReachTown(_)) {
            quests::range_claim
        } else {
            quests::ordinary_claim
        };
        assert_eq!(reply[0], ack(id, xp));
        assert_eq!(reply[1].id, 14, "任务 {id}");
        assert_eq!(saved.next_item_id - before.next_item_id, rewards.len() as i64);
        assert!(before.items.iter().all(|old| saved.items.contains(old)));
        let mut packets = reply.iter().skip(1);
        for (index, reward) in rewards.iter().enumerate() {
            let serial = before.next_item_id + index as i64;
            let item = saved.items.iter().find(|it| it.identity() == (character, serial)).unwrap();
            assert_eq!(item.template, reward.template);
            let slot = inventory::client_bag_slot(item).unwrap();
            let update = inventory::bag_slot_update(slot, item.position, &saved, &app.resources.items)?;
            assert_eq!(packets.next(), Some(&update));
        }
        assert_eq!(catalog.gold(q, role.level), Some(0));
        assert_eq!(saved.gold, before.gold);
        assert_eq!(packets.next(), Some(&wire::character::experience(&grown, &app.resources.catalog)?));
        assert!(!packets.clone().any(|p| p.id == 14));
        let completed = packets.find(|p| p.id == 342).context("缺少完成列表")?;
        assert!(quests::known_completed(&completed.body)?.contains(&u32::from(id)));
        assert!(!reply.iter().any(|p| p.id == 13));
        let repeat = client.dispatch(&app, 34, 1, &claim, now + 4)?;
        assert!(!repeat.iter().any(|p| matches!(p.id, 14 | 37)));
        s = client.session;
        let retry = app.dispatch(&mut s, 34, &claim, now + 4)?;
        assert_eq!(retry[0], ack(id, 0));
        assert_eq!(retry[1].id, 13);
        assert!(!retry.iter().any(|p| matches!(p.id, 14 | 37)));
        assert_eq!(app.db.assets(character)?, saved);
        assert_eq!(json!(app.db.get(character)?), json!(grown));
        assert!(app.db.progress(character, q.progress.id)?.claimed);

        // 固定奖励只给一件或混有材料时，保留整包更新，不追加未声明的金币。
        if id == 12877 {
            let mut entry: Milestone = serde_json::from_value(json!(q.progress))?;
            entry.items.truncate(1);
            for mixed in [false, true] {
                if mixed {
                    entry.items.push(catalog.get(3169).unwrap().progress.items[0].clone());
                }
                app.db.record_progress(character, q.progress.id, |p| {
                    *p = ready;
                    Ok(())
                })?;
                let reply = app.quest_request(&mut s, character, 34, &claim, &entry, Some(q))?;
                assert_eq!(reply[1].id, 13);
                assert!(!reply.iter().any(|p| p.id == 14));
                assert_eq!(app.db.assets(character)?.gold, saved.gold);
            }
        }
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 104 级城镇主线 12911 至 12931 的交接与逐格奖励"]
fn v50_town_handoff_12911_to_12931_grants_rewards_once() -> Result<()> {
    verify_town_handoff(false)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对 12930 物品分到两个格时保留背包快照"]
fn v50_town_handoff_split_stack_keeps_the_inventory_snapshot() -> Result<()> {
    verify_town_handoff(true)
}

fn verify_town_handoff(split: bool) -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into();
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        ..Config::default()
    })?;
    let history = app.wire.characters[1].town.iter_mut().find(|p| p.id == 342).unwrap();
    *history = quests::completed(&[3156, 3514, 3616, 12124, 12384, 12909, 22468])?;
    let (mut s, _) = login(&app, 11, 1);
    let character = s.selected.unwrap();
    s.refresh_role(app.db.change(character, |role| {
        role.level = 104;
        role.stage = 3;
        role.experience = None;
        role.skills.clear();
        Ok(role.clone())
    })?);
    let catalog = &app.resources.quests.native_quests;
    for (id, town, area, now) in [(12911u16, 80, 0, 100), (12930, 11, 0, 105), (12931, 40, 2, 110)] {
        let q = catalog.get(id).with_context(|| format!("缺少任务 {id}"))?;
        let [lo, hi] = id.to_le_bytes();
        // 12930 在前一任务的交付地接取，接取成功后才切换到目标城镇。
        if id == 12930 {
            assert_eq!(s.town_region(), Some((80, 0)));
        }
        app.dispatch(&mut s, 31, &[31, 0, lo, hi], now).with_context(|| format!("接取 {id}"))?;
        let role = app.db.get(character)?;
        let state = app.character_quests(&role)?;
        assert!(state.active.contains(&u32::from(id)));
        let npc = q.npc(q.complete_npc.context("缺少交付人")?, &state.completed);
        let [x, y] = app.resources.town_shops
            .quest_npc_positions((town, area), npc, role.level, &state.completed, &state.active)
            .next().with_context(|| format!("任务 {id} 在 {town}/{area} 缺少 NPC {npc}"))?;
        s.loc = wire::town::Location::new(town, area, x.try_into()?, y.try_into()?);
        app.dispatch(&mut s, 33, &[33, 0, lo, hi, 0, 0, 0, 0, 0], now + 1)?;
        let ready = app.db.progress(character, q.progress.id)?;
        assert!(ready.accepted && !ready.claimed && ready.completed == q.progress.target);


        if id == 12930 {
            // 两种消耗品叠入旧格，新模板另开一格。原背包顺序与任务声明顺序不同。
            app.db.edit_assets(character, app.db.asset_revision(character)?, |assets, _| {
                for template in [10000048, 10000049] {
                    let item = app.resources.items.get(template)?;
                    let count = if split && template == 10000049 { item.max_stack - 1 } else { 20 };
                    assets.grant(item, count, serde_json::Value::Null)?;
                }
                Ok(())
            })?;
        }
        let before = app.db.assets(character)?;
        let claim = [34, 0, lo, hi, 255, 255, 1, 0, 255, 255];
        let reply = app.dispatch(&mut s, 34, &claim, now + 2)?;
        let saved = app.db.assets(character)?;
        let grown = app.db.get(character)?;
        assert!(app.db.progress(character, q.progress.id)?.claimed);
        let earned = if id == 12931 { 11664 } else { 0 };
        assert_eq!(saved.gold - before.gold, earned, "任务 {id}");
        assert_eq!(catalog.gold(q, role.level), Some(earned));
        let updates: Vec<_> = reply.iter().filter(|p| p.kind == 0 && p.id == 14).collect();
        let repeat = app.dispatch(&mut s, 34, &claim, now + 3)?;
        assert!(repeat.iter().any(|p| p.kind == 0 && p.id == 13));
        assert!(!repeat.iter().any(|p| matches!(p.id, 14 | 37)));
        assert_eq!(app.db.assets(character)?, saved);
        assert_eq!(serde_json::json!(app.db.get(character)?), serde_json::json!(grown));
        if split && id == 12930 {
            assert!(updates.is_empty() && reply.iter().any(|p| p.kind == 0 && p.id == 13));
            assert_eq!(saved.next_item_id - before.next_item_id, 2);
            for (template, amount) in [(10000048, 10), (10000049, 10), (10343633, 1)] {
                let quantity = |assets: &Assets| inventory::visible_bag_quantity(assets, &app.resources.items, template);
                assert_eq!(quantity(&saved), quantity(&before) + amount);
            }
            return Ok(());
        }
        let expected: &[(u32, u32)] = match id {
            12911 => &[(100090752, 1), (100140731, 1), (100190674, 1), (100240678, 1), (100290714, 1)],
            12930 => &[(10000048, 30), (10000049, 30), (10343633, 1)],
            _ => &[],
        };
        if earned == 0 {
            assert_eq!(updates.len(), expected.len(), "任务 {id} 的物品通知");
            assert!(!reply.iter().any(|p| p.id == 13));
            for (packet, &(template, quantity)) in updates.iter().zip(expected) {
                let item = saved.items.iter().find(|i| i.template == template).context("缺少奖励物品")?;
                assert_eq!(item.quantity, quantity);
                let slot = inventory::client_bag_slot(item).context("奖励缺少背包位置")?;
                assert_eq!(**packet, inventory::bag_slot_update(slot, item.position, &saved, &app.resources.items)?);
                if quantity == 30 {
                    let old = before.items.iter().find(|it| it.identity() == item.identity()).unwrap();
                    assert_eq!((old.position, old.quantity), (item.position, 20));
                }
            }
            assert_eq!(saved.next_item_id - before.next_item_id, if id == 12911 { 5 } else { 1 });
        } else {
            assert_eq!(updates, [&inventory::gold_update(&saved)]);
        }
        assert!(reply.iter().any(|p| p.kind == 0 && p.id == 37));
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn v50_solo_quest_claim_is_scoped_and_replay_safe() {
    let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        solo_dungeon: Some(SoloConfig::Routes(
            [
                (5, 0, 38, 2),
                (6, 1, 38, 2),
                (1000, 1, 38, 2),
                (1000, 2, 38, 2),
                (11, 3, 40, 7),
                (12, 4, 40, 7),
                (13, 2, 40, 7),
            ]
            .into_iter()
            .map(|(id, maze, town, area)| {
                SoloConfig::Pvf(PvfDungeon {
                    id,
                    maze,
                    town,
                    area,
                    selection: 0,
                    drops: BTreeMap::new(),
                    clear_experience: None,
                })
            })
            .collect(),
        )),
        ..Config::default()
    })
    .unwrap();
    assert_eq!(
        app.resources
            .quests
            .native_quests
            .get(3169)
            .unwrap()
            .complete_npc,
        Some(1250)
    );
    let followup = app.resources.quests.native_quests.get(3170).unwrap();
    assert_eq!(followup.accept_npc, 1250);
    for (slot, previous_id, id, dungeon_id, maze, map) in [
        (0, 3146, 3147, 6, 1, 76146),
        (1, 3151, 3154, 1000, 2, 76196),
        (2, 3160, 3168, 11, 3, 57894),
        (3, 21094, 3169, 12, 4, 57911),
    ] {
        let preceding = app.resources.quests.native_quests.get(previous_id).unwrap();
        let quest = app.resources.quests.native_quests.get(id).unwrap();
        let (mut session, _) = login(&app, 11, slot);
        let character = session.selected.unwrap();
        let role = app
            .db
            .change(character, |role| {
                role.level = if id == 3169 {
                    quest.level.0.max(followup.level.0)
                } else {
                    quest.level.0
                };
                role.experience =
                    Some(app.resources.catalog.experience[usize::from(role.level - 1)]);
                role.skills.clear();
                Ok(role.clone())
            })
            .unwrap();
        session.refresh_role(role);
        app.db
            .record_progress(character, preceding.progress.id, |progress| {
                progress.accepted = true;
                progress.completed = preceding.progress.target;
                Ok(())
            })
            .unwrap();
        let ending = |maze, map| {
            let dungeon: SoloDungeon = serde_json::from_value(serde_json::json!({
                "id":dungeon_id, "town":38, "area":2, "maze":maze,
                "rooms":[{"cell":[0,0],"map":map}],
            }))
            .unwrap();
            let mut run = Run::new(7, 100, &dungeon);
            run.loaded = true;
            run
        };
        let [low, high] = id.to_le_bytes();
        let body = [34, 0, low, high, 0xff, 0xff, 1, 0, 0xff, 0xff];
        session.scene = Scene::Solo;
        session.solo = Some(ending(maze, map));
        assert!(app.dispatch(&mut session, 34, &body, 101).is_err());
        session.solo.as_mut().unwrap().cleared = Some(102);
        assert!(app.dispatch(&mut session, 34, &body, 103).is_err());
        app.db
            .record_progress(character, quest.progress.id, |progress| {
                progress.accepted = true;
                progress.completed = quest.progress.target;
                Ok(())
            })
            .unwrap();
        assert!(app.dispatch(&mut session, 34, &body, 104).is_err());
        app.db
            .record_progress(character, preceding.progress.id, |progress| {
                progress.claimed = true;
                Ok(())
            })
            .unwrap();
        for (wrong_maze, wrong_map) in [(maze, map - 1), (0, map)] {
            let mut wrong = session.clone();
            let mut wrong_room = ending(wrong_maze, wrong_map);
            wrong_room.cleared = Some(102);
            wrong.solo = Some(wrong_room);
            assert!(app.dispatch(&mut wrong, 34, &body, 104).is_err());
        }
        let mut unavailable = session.clone();
        unavailable.solo.as_mut().unwrap().loaded = false;
        assert!(app.dispatch(&mut unavailable, 34, &body, 104).is_err());
        unavailable.solo.as_mut().unwrap().loaded = true;
        unavailable.solo.as_mut().unwrap().dead = true;
        assert!(app.dispatch(&mut unavailable, 34, &body, 104).is_err());
        let can_follow = |session: &Session| {
            let role = app.db.get(character).unwrap();
            let states = app.character_quests(&role).unwrap().states;
            app.validate_quest_request(
                session,
                &role,
                31,
                &[31, 0, 0x62, 0x0c],
                3170,
                followup,
                &states,
            )
        };
        if id == 3169 {
            let mut settled = session.clone();
            settled.solo.as_mut().unwrap().settled = true;
            assert!(can_follow(&settled).is_err());
        }
        let before = app.db.assets(character).unwrap();
        let response = app.dispatch(&mut session, 34, &body, 105).unwrap();
        assert_eq!(response[0], quests::acknowledgment(34, id, 0));
        assert!(
            app.db
                .progress(character, quest.progress.id)
                .unwrap()
                .claimed
        );
        let assets = app.db.assets(character).unwrap();
        if id == 3168 {
            for template in [100310840, 100310581, 100320649] {
                assert_eq!(
                    inventory::visible_bag_quantity(&assets, &app.resources.items, template),
                    inventory::visible_bag_quantity(&before, &app.resources.items, template) + 1
                );
            }
        } else if id == 3169 {
            let heart_quantity = |assets: &Assets| {
                assets
                    .items
                    .iter()
                    .filter(|item| {
                        item.template == 10164787
                            && item.position.container == Container::Bag
                            && BAG_QUEST_SLOTS.contains(&item.position.slot)
                    })
                    .map(|item| item.quantity)
                    .sum::<u32>()
            };
            assert_eq!(heart_quantity(&assets), heart_quantity(&before) + 1);
            let packet = |id| {
                &response
                    .iter()
                    .find(|p| p.kind == 0 && p.id == id)
                    .unwrap()
                    .body
            };
            assert!(
                quests::known_completed(packet(342))
                    .unwrap()
                    .contains(&3169)
            );
            // N21 的可接列表采用变长整数编码，3170 编码为 E2 18。
            assert!(
                packet(21)[4..]
                    .split_inclusive(|b| b & 0x80 == 0)
                    .any(|v| v == [0xe2, 0x18])
            );
            let active = packet(291);
            assert!(
                active[2..active.len() - 8]
                    .chunks_exact(6)
                    .all(|row| row[..2] != 3170u16.to_le_bytes())
            );
            assert!(can_follow(&session).is_err());
            session.solo.as_mut().unwrap().settled = true;
            can_follow(&session).unwrap();
            assert_eq!(
                app.db.progress(character, followup.progress.id).unwrap(),
                Progress::default()
            );
        }
        let role = app.db.get(character).unwrap();
        let response = app.dispatch(&mut session, 34, &body, 106).unwrap();
        if id == 3169 && matches!(quest.progress.solo, Some(SoloObjective::ClearMap { .. })) {
            assert_eq!(response[0], quests::ordinary_claim(id, 0));
            assert_eq!(response.last().unwrap().id, 5);
        } else {
            assert_eq!(response[0], quests::acknowledgment(34, id, 0));
        }
        assert_eq!(app.db.assets(character).unwrap(), assets);
        assert_eq!(app.db.get(character).unwrap().experience, role.experience);
    }
}
