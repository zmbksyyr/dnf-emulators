use super::*;
use game::Repository;
use resources::quests::quest_progress_id;

#[test]
#[ignore = "需要本版 S9A5_PVF_INPUT，回放已绑定的频道95会话"]
fn v50_borderline_buff_rejects_without_writes_before_join_quest() -> anyhow::Result<()> {
    const OP: u16 = wire::CmdPacketType::SELECT_HIGHER_DUNGEON_BUFF as u16;
    const DUNGEON: u32 = 100003694;
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })?;
    let admission = app.resources.borderline_admission.as_ref().unwrap();
    assert_eq!((admission.channel, admission.dungeon), (95, DUNGEON));
    assert_eq!((admission.guide_level, admission.guide_quest, admission.join_quest), (110, 22599, 22600));
    // 旧样本角色按真实任务读取链核对完成名单。使用合成前置，未伪造频道登录模板。
    let history = app.wire.characters[1].town.iter_mut().find(|p| p.id == 342).unwrap();
    let mut completed = wire::quests::known_completed(&history.body)?;
    completed.retain(|id| !matches!(*id, 21194 | 21237 | 22599 | 22600 | 22601));
    completed.extend([21194, 21237, 22599]);
    history.body = (completed.len() as u32).to_le_bytes().to_vec();
    history.body.extend(completed.into_iter().flat_map(u32::to_le_bytes));
    assert!(!app.wire.channels.contains_key(&95));
    let mut client = crate::ClientSession::new(95, 33102);
    client.session.account = Some(app.db.account_id());
    client.session.instance = Some(app.instance.clone());
    client.dispatch(&app, 4, 1, &1u16.to_le_bytes(), 100)?;
    let entered = client.dispatch(&app, 666, 2, &[], 100)?;
    let done = entered.iter().find(|p| p.kind == 0 && p.id == 342).unwrap();
    let known = wire::quests::known_completed(&done.body)?;
    assert!([21194, 21237, 22599].iter().all(|id| known.contains(id)));
    assert!(!known.contains(&22600) && !known.contains(&22601));
    assert!(entered.contains(&wire::town::permission(&app.resources.catalog, false)));
    let id = client.session.selected.unwrap();
    let mut travel = [0; 25];
    travel[..4].copy_from_slice(&199u32.to_le_bytes());
    let entered = client.dispatch(&app, 36, 3, &travel, 101)?;
    assert!(entered.contains(&a(36, [1])));
    assert_eq!(client.session.town_region(), Some((199, 0)));
    assert!(entered.contains(&client.session.loc.area_update(id)));

    let before = client.session.clone();
    let role = serde_json::to_vec(&app.db.get(id)?)?;
    let assets = app.db.assets(id)?;
    let quests = app.db.quest_progress(id, app.quest_progress_ids())?;
    let mut body = [0; 21];
    for (seq, last) in (4..8u16).zip([3u32, 1, 1, 1]) {
        body[17..].copy_from_slice(&last.to_le_bytes());
        let (packets, facts) = crate::diagnostics::observe(|| client.dispatch(&app, OP, seq, &body, 102));
        assert_eq!(packets?, [a(OP, [0, 19, 0])]);
        assert_eq!(facts.operation, Some("borderline_buff"));
        assert_eq!((facts.stage, facts.reason), (Some("validate"), Some("borderline_buff_precondition")));
        assert_eq!((facts.commits, facts.rollbacks, facts.transaction_failures), (0, 0, 0));
        assert_eq!(serde_json::to_vec(&app.db.get(id)?)?, role);
        assert_eq!(app.db.assets(id)?, assets);
        assert_eq!(app.db.quest_progress(id, app.quest_progress_ids())?, quests);
        assert_eq!(client.session.scene, before.scene);
        assert_eq!(client.session.town_position(), before.town_position());
        assert_eq!(client.session.selected, before.selected);
        assert!(std::sync::Arc::ptr_eq(client.session.role.as_ref().unwrap(), before.role.as_ref().unwrap()));
        assert_eq!(client.session.town_quests, before.town_quests);
        assert_eq!(client.session.island, before.island);
        assert!(client.session.solo.is_none() && app.db.solo_run(id, DUNGEON)?.is_none());
        assert!(app.db.resume(id)?.is_none());
    }

    // 断线尚未恢复的原局不能落回增益拒绝模板。只使用原生路线预置独立测试库。
    let mut archive = resources::pvf::Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = resources::dungeons::DungeonLoader::new(&mut archive, None, None);
    let route = loader.borderline(0, 1, &mut resources::items::ItemCatalog::default())?;
    let run = game::dungeons::Run::start(1, 102, &route, 0)?;
    app.db.checkpoint_solo(id, None, Some(&run))?;
    assert!(client.session.solo.is_none());
    let (packets, facts) = crate::diagnostics::observe(|| client.dispatch(&app, OP, 7, &body, 102));
    assert!(packets?.is_empty() && !facts.replayed);
    assert_eq!((facts.commits, facts.rollbacks, facts.transaction_failures), (0, 0, 0));
    assert_eq!(app.db.solo_run(id, DUNGEON)?.as_ref(), Some(&run));
    assert_eq!(app.db.assets(id)?, assets);
    app.db.checkpoint_solo(id, Some(&run), None)?;
    assert_eq!(client.dispatch(&app, OP, 7, &body, 102)?, [a(OP, [0, 19, 0])]);

    // 相同命令和正文在其他频道、其他场景以及不受支持的长度保留既有分派语义。
    let mut different = client.session.clone();
    different.channel = 11;
    assert!(app.dispatch(&mut different, OP, &body, 102)?.is_empty());
    let mut different = client.session.clone();
    different.scene = Scene::SoloSelection;
    assert!(app.dispatch(&mut different, OP, &body, 102)?.is_empty());
    assert!(client.dispatch(&app, OP, 8, &body[..17], 102)?.is_empty());
    travel[4..8].copy_from_slice(&1u32.to_le_bytes());
    let moved = client.dispatch(&app, 36, 9, &travel, 103)?;
    assert!(moved.contains(&a(36, [1])) && moved.contains(&client.session.loc.area_update(id)));
    assert_eq!(client.session.town_region(), Some((199, 1)));
    assert!(client.dispatch(&app, OP, 10, &body, 103)?.is_empty());
    let party = super::party_mismatch::request(4, 0, 20);
    assert_eq!(party.len(), 35);
    assert!(app.dispatch(&mut client.session, 12, &party, 103)?.is_empty());
    // 通过既有任务仓储预置后继的已交状态，再回到原区域核对。未模拟交付协议的未知条件。
    app.db.record_progress(id, quest_progress_id(22600), |state| {
        state.claimed = true;
        Ok(())
    })?;
    let (done, _) = app.entry_quest_states(id)?;
    assert!(done.contains(&22600) && !done.contains(&22601));
    travel[4..8].copy_from_slice(&0u32.to_le_bytes());
    client.dispatch(&app, 36, 11, &travel, 104)?;
    assert_eq!(client.session.town_region(), Some((199, 0)));
    assert!(client.dispatch(&app, OP, 12, &body, 104)?.is_empty());
    assert!(client.session.solo.is_none() && app.db.solo_run(id, DUNGEON)?.is_none());
    assert_eq!(app.db.assets(id)?, assets);

    // 交付组队任务后，招募区的同版建队拒绝独立于前面的增益拒绝。
    let follow = app.db.record_progress(id, quest_progress_id(22601), |state| {
        state.accepted = true;
        Ok(())
    })?;
    assert!(follow.accepted && !follow.claimed);
    assert!(app.dispatch(&mut client.session, 12, &party, 104)?.is_empty());
    travel[4..8].copy_from_slice(&1u32.to_le_bytes());
    let moved = client.dispatch(&app, 36, 13, &travel, 105)?;
    assert!(moved.contains(&a(36, [1])) && moved.contains(&client.session.loc.area_update(id)));
    assert_eq!(client.session.town_region(), Some((199, 1)));
    let (done, _) = app.entry_quest_states(id)?;
    assert!(done.contains(&22599) && done.contains(&22600) && !done.contains(&22601));
    let before = client.session.clone();
    let role = serde_json::to_vec(&app.db.get(id)?)?;
    let assets = app.db.assets(id)?;
    let quests = app.db.quest_progress(id, app.quest_progress_ids())?;
    let mut expected = None;
    for seq in [14, 14, 15] {
        let (packets, facts) = crate::diagnostics::observe(|| client.dispatch(&app, 12, seq, &party, 106));
        let packets = packets?;
        assert_eq!(expected.get_or_insert_with(|| packets.clone()).as_slice(), packets.as_slice());
        assert_eq!(packets.len(), 2);
        assert_eq!(packets[0], a(12, [0, 19, 0]));
        let prompt = &packets[1];
        assert_eq!((prompt.kind, prompt.id, prompt.body.len()), (0, 488, 38));
        assert_eq!(prompt.body[0], 0);
        assert_eq!(u32at(&prompt.body, 1)?, 33);
        assert_eq!((facts.commits, facts.rollbacks, facts.transaction_failures), (0, 0, 0));
        assert!(!facts.replayed);
        assert_eq!(client.session.scene, before.scene);
        assert_eq!(client.session.town_position(), before.town_position());
        assert_eq!(client.session.selected, before.selected);
        assert!(std::sync::Arc::ptr_eq(client.session.role.as_ref().unwrap(), before.role.as_ref().unwrap()));
        assert_eq!(client.session.town_quests, before.town_quests);
        assert_eq!(client.session.island, before.island);
        assert!(client.session.solo.is_none() && client.session.pending_island.is_none());
    }
    // 原序号重发不能继承已经失效的招募区拒绝回执。
    client.session.channel = 11;
    assert!(client.dispatch(&app, 12, 14, &party, 106)?.is_empty());
    client.session.channel = 95;
    travel[4..8].copy_from_slice(&0u32.to_le_bytes());
    let moved = client.dispatch(&app, 36, 16, &travel, 107)?;
    assert!(moved.contains(&a(36, [1])));
    assert_eq!(client.session.town_region(), Some((199, 0)));
    assert!(client.dispatch(&app, 12, 15, &party, 107)?.is_empty());
    travel[4..8].copy_from_slice(&1u32.to_le_bytes());
    let moved = client.dispatch(&app, 36, 17, &travel, 108)?;
    assert!(moved.contains(&a(36, [1])));
    assert_eq!(client.session.town_region(), Some((199, 1)));
    for seq in [15, 14] {
        let (out, facts) = crate::diagnostics::observe(|| client.dispatch(&app, 12, seq, &party, 108));
        assert_eq!(out?, *expected.as_ref().unwrap());
        assert!(!facts.replayed);
        assert_eq!((facts.commits, facts.rollbacks, facts.transaction_failures), (0, 0, 0));
    }
    let mut different = client.session.clone();
    different.channel = 11;
    assert!(app.dispatch(&mut different, 12, &party, 106)?.is_empty());
    let mut different = client.session.clone();
    different.scene = Scene::SoloSelection;
    assert!(app.dispatch(&mut different, 12, &party, 106)?.is_empty());
    let mut occupied = client.session.clone();
    occupied.island.recruit()?;
    let existing = occupied.island.clone();
    assert!(app.dispatch(&mut occupied, 12, &party, 106)?.is_empty());
    assert_eq!(occupied.island, existing);
    for invalid in [&party[..34], &party[..10]] {
        assert!(app.dispatch(&mut client.session, 12, invalid, 106)?.is_empty());
    }
    let mut invalid = party.clone();
    invalid[6 + 4 + 5] = 1;
    assert!(app.dispatch(&mut client.session, 12, &invalid, 106)?.is_empty());
    assert_eq!(client.session.town_position(), before.town_position());
    assert_eq!(client.session.island, before.island);
    assert!(client.session.solo.is_none() && app.db.solo_run(id, DUNGEON)?.is_none());
    assert!(app.db.resume(id)?.is_none());
    assert_eq!(serde_json::to_vec(&app.db.get(id)?)?, role);
    assert_eq!(app.db.assets(id)?, assets);
    assert_eq!(app.db.quest_progress(id, app.quest_progress_ids())?, quests);
    assert_eq!(app.db.progress(id, quest_progress_id(22601))?, follow);
    Ok(())
}
