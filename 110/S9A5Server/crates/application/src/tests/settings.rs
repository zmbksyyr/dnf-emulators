use super::*;

#[test]
fn account_hotkeys_persist_across_reselection_and_isolate_accounts() -> anyhow::Result<()> {
    use crate::tests::parties::{connect, local_config};
    use wire::settings::hotkey_options;
    const SAVE: u16 = wire::CmdPacketType::SAVE_GAME_OPTION_2 as u16;
    const NOTICE: u16 = wire::NotiPacketType::HOTKEY_OPTION as u16;
    let mut config = local_config();
    config.database = std::env::temp_dir().join(format!("s9a5-account-hotkeys-{}.sqlite", std::process::id()));
    let (primary, secondary) = App::local_accounts(&config, &mut |_| {})?;
    let secondary = secondary.unwrap();
    let port = config.secondary.unwrap().ordinary;
    drop(connect(&primary, config.ordinary, Some("First"))?);
    drop(connect(&primary, config.ordinary, Some("Second"))?);
    drop(connect(&secondary, port, Some("Other"))?);
    let login = |app: &App, channel, port| -> anyhow::Result<Session> {
        let mut session = Session::new(channel, port);
        let id = app.db.account_id().0.to_string();
        let mut body = (id.len() as u32).to_le_bytes().to_vec();
        body.extend(id.as_bytes());
        app.dispatch(&mut session, 1, &body, 0)?;
        Ok(session)
    };
    let request = |data: &[u8], tail: &[u8]| {
        let mut body = (data.len() as u32).to_le_bytes().to_vec();
        body.extend(data);
        body.extend(tail);
        body
    };
    let assert_restore = |packets: &[Packet], data: &[u8]| -> anyhow::Result<()> {
        let notice: Vec<_> = packets.iter().filter(|p| p.kind == 0 && p.id == NOTICE).collect();
        assert_eq!(notice, [&hotkey_options(data)?]);
        Ok(())
    };
    let first = [0x41, 0, 0x7f];
    let mut s = Session::new(11, config.ordinary);
    assert!(primary.dispatch(&mut s, SAVE, &request(&first, &[]), 0)?.is_empty());
    assert!(primary.db.hotkey_options()?.is_none());
    s = login(&primary, 11, config.ordinary)?;
    let empty = primary.dispatch(&mut s, 4, &[0, 0], 0)?;
    assert!(!empty.iter().any(|p| p.kind == 0 && p.id == NOTICE));
    let town = primary.dispatch(&mut s, 666, &[], 0)?;
    assert!(town.iter().filter(|p| p.kind == 0 && p.id == NOTICE).all(|p| p.body == [0; 5]));
    primary.dispatch(&mut s, 7, &[], 1)?;
    assert!(primary.dispatch(&mut s, SAVE, &request(&first, &[]), 1)?.is_empty());
    assert_eq!(primary.db.hotkey_options()?.as_deref(), Some(first.as_slice()));
    let (repeat, writes) = store::observe_writes(|| primary.dispatch(&mut s, SAVE, &request(&first, &[]), 1));
    assert!(repeat?.is_empty());
    assert_eq!(writes.commits, 0);
    let mut t = login(&secondary, 11, port)?;
    assert!(secondary.db.hotkey_options()?.is_none());
    assert!(secondary.dispatch(&mut s, SAVE, &request(&first, &[]), 1).is_err());
    assert!(secondary.db.hotkey_options()?.is_none());
    let foreign = [0x33, 0x12];
    assert!(secondary.dispatch(&mut t, SAVE, &request(&foreign, &[1, 0]), 2)?.is_empty());
    assert_eq!(secondary.db.hotkey_options()?.as_deref(), Some(foreign.as_slice()));

    let selected = primary.dispatch(&mut s, 4, &[0, 0], 3)?;
    assert_restore(&selected, &first)?;
    let ack = selected.iter().position(|p| p.kind == 1 && p.id == 4).unwrap();
    assert_eq!(selected[ack + 1].id, 376);
    assert_eq!(selected[ack + 2], hotkey_options(&first)?);
    let town = primary.dispatch(&mut s, 666, &[], 3)?;
    assert_restore(&town, &first)?;
    let index = town.iter().position(|p| p.kind == 0 && p.id == NOTICE).unwrap();
    assert!(town.iter().enumerate().all(|(i,p)| p.kind != 0 || !matches!(p.id, 2 | 19) || i < index));
    assert!(!primary.dispatch(&mut s, 666, &[], 3)?.iter().any(|p| p.kind == 0 && p.id == NOTICE));
    let id = s.selected.unwrap();
    primary.db.save_account_options(&[7; 510])?;
    primary.db.save_character_options(id, &[9; 1024])?;
    primary.db.save_quick_chat(None, 0, &[3; 300])?;
    let role = primary.db.get(id)?;
    let assets = primary.assets(id)?;
    let replacement = vec![0x63; 848];
    let body = request(&replacement, &[1, 0]);
    let raw = rusqlite::Connection::open(&config.database)?;
    raw.execute_batch("CREATE TRIGGER fail_hotkey_update BEFORE UPDATE ON account_hotkeys
        BEGIN SELECT RAISE(ABORT, 'test'); END;")?;
    assert!(primary.dispatch(&mut s, SAVE, &body, 4).is_err());
    assert_eq!(primary.db.hotkey_options()?.as_deref(), Some(first.as_slice()));
    raw.execute_batch("DROP TRIGGER fail_hotkey_update")?;
    drop(raw);
    assert!(primary.dispatch(&mut s, SAVE, &request(&replacement, &[0, 1]), 4).is_err());
    assert!(primary.dispatch(&mut s, SAVE, &request(&[], &[]), 4).is_err());
    assert_eq!(primary.db.hotkey_options()?.as_deref(), Some(first.as_slice()));
    assert!(primary.dispatch(&mut s, SAVE, &body, 5)?.is_empty());
    assert_eq!(primary.db.hotkey_options()?.as_deref(), Some(replacement.as_slice()));
    assert_eq!(primary.db.account_options()?, Some([7; 510]));
    assert_eq!(primary.db.character_options(id)?, [9; 1024]);
    assert_eq!(primary.db.quick_chat(id)?[0], Some([3; 300]));
    assert_eq!(serde_json::to_value(primary.db.get(id)?)?, serde_json::to_value(role)?);
    assert_eq!(primary.assets(id)?, assets);
    primary.dispatch(&mut s, 7, &[], 6)?;
    let selected = primary.dispatch(&mut s, 4, &[1, 0], 6)?;
    assert_restore(&selected, &replacement)?;
    assert_restore(&primary.dispatch(&mut s, 666, &[], 6)?, &replacement)?;
    assert_restore(&secondary.dispatch(&mut t, 4, &[0, 0], 6)?, &foreign)?;
    drop((s, t, primary, secondary));

    let (primary, secondary) = App::local_accounts(&config, &mut |_| {})?;
    let secondary = secondary.unwrap();
    let mut s = login(&primary, 91, config.island)?;
    assert_restore(&primary.dispatch(&mut s, 4, &[0, 0], 7)?, &replacement)?;
    let mut t = login(&secondary, 11, port)?;
    assert_restore(&secondary.dispatch(&mut t, 4, &[0, 0], 7)?, &foreign)?;
    assert_eq!(primary.db.account_options()?, Some([7; 510]));
    assert_eq!(primary.db.character_options(id)?, [9; 1024]);
    drop((s, t, primary, secondary));
    std::fs::remove_file(config.database)?;
    Ok(())
}

#[test]
fn story_digest_persists_actual_viewed_level_across_reselection() -> anyhow::Result<()> {
    const OP: u16 = wire::CmdPacketType::STORY_DIGEST_UPDATE as u16;
    let path = std::env::temp_dir().join(format!("s9a5-story-digest-{}.sqlite", std::process::id()));
    let mut app = App::fixture(&path, None)?;
    let id = app.db.role_at_slot(1)?.id;
    let other = app.db.role_at_slot(2)?.id;
    let same_id_ack = wire::a(1370, [7]);
    let template = &mut app.wire.characters[1];
    for packets in [&mut template.select, &mut template.town] {
        packets.insert(0, wire::n(1370, 90u32.to_le_bytes()));
        packets.push(wire::n(1370, 110u32.to_le_bytes()));
        packets.push(same_id_ack.clone());
    }
    let template = &mut app.wire.characters[2];
    template.select.retain(|p| !(p.kind == 0 && p.id == 1370));
    template.town.retain(|p| !(p.kind == 0 && p.id == 1370));
    let set_level = |level| app.db.change(id, |role| {
        role.level = level;
        role.stage = 0;
        role.experience = None;
        role.skills.clear();
        Ok(())
    });
    set_level(17)?;
    assert!(serde_json::to_value(app.db.get(id)?)?.get("story_digest_level").is_none());
    let assert_stage = |packets: &[Packet], ack: u16, expected: u32| {
        let digest: Vec<_> = packets.iter().enumerate().filter(|(_, p)| p.kind == 0 && p.id == 1370).collect();
        assert_eq!(digest.len(), 1);
        assert_eq!(digest[0].1.body, expected.to_le_bytes());
        let ack_index = packets.iter().position(|p| p.kind == 1 && p.id == ack).unwrap();
        assert!(ack_index < digest[0].0);
        if ack == 666 {
            let location = packets.iter().position(|p| p.kind == 0 && p.id == 23).unwrap();
            assert!(digest[0].0 < location);
        }
    };
    let select = |s: &mut Session, slot: u16, expected: u32| -> anyhow::Result<()> {
        let packets = app.dispatch(s, 4, &slot.to_le_bytes(), 1)?;
        assert_stage(&packets, 4, expected);
        if slot == 1 {
            assert!(packets.contains(&same_id_ack));
        }
        Ok(())
    };
    let enter = |s: &mut Session, expected: u32, at| -> anyhow::Result<()> {
        let packets = app.dispatch(s, 666, &[], at)?;
        assert_stage(&packets, 666, expected);
        if s.selected == Some(id) {
            assert!(packets.contains(&same_id_ack));
        }
        Ok(())
    };
    let mut s = Session::new(11, 33102);
    assert!(app.dispatch(&mut s, OP, &[], 1)?.is_empty());
    app.dispatch(&mut s, 1, b"\x05\0\0\x0010001", 1)?;
    assert!(app.dispatch(&mut s, OP, &[], 1)?.is_empty());
    select(&mut s, 1, 0)?;
    assert_eq!(app.db.get(id)?.story_digest_level, None);
    enter(&mut s, 0, 2)?;
    assert!(!app.dispatch(&mut s, 666, &[], 2)?.iter().any(|p| p.kind == 0 && p.id == 1370));
    let assets = app.assets(id)?;
    let quests = app.db.quest_progress(id, app.quest_progress_ids())?;
    let mut wrong = s.clone();
    wrong.scene = crate::session::Scene::SoloSelection;
    wrong.selected = Some(other);
    assert!(app.dispatch(&mut wrong, OP, &[], 2)?.is_empty());
    assert!(app.dispatch(&mut s, OP, &[0], 2).is_err());
    assert_eq!(app.db.get(id)?.story_digest_level, None);
    let db = rusqlite::Connection::open(&path)?;
    db.execute_batch("CREATE TRIGGER fail_story_digest BEFORE UPDATE ON characters
        BEGIN SELECT RAISE(ABORT, 'test'); END;")?;
    assert!(app.dispatch(&mut s, OP, &[], 2).is_err());
    assert_eq!(s.role.as_ref().unwrap().story_digest_level, None);
    assert_eq!(app.db.get(id)?.story_digest_level, None);
    db.execute_batch("DROP TRIGGER fail_story_digest")?;
    drop(db);
    s.scene = crate::session::Scene::SoloSelection;
    assert!(app.dispatch(&mut s, OP, &[], 3)?.is_empty());
    assert_eq!(app.db.get(id)?.story_digest_level, Some(17));
    let (reply, writes) = store::observe_writes(|| app.dispatch(&mut s, OP, &[], 3));
    assert!(reply?.is_empty());
    assert_eq!(writes.commits, 0);
    s.scene = crate::session::Scene::Town;

    set_level(19)?;
    app.dispatch(&mut s, 7, &[], 4)?;
    select(&mut s, 1, 17)?;
    assert!(app.dispatch(&mut s, OP, &[], 4)?.is_empty());
    assert_eq!(app.db.get(id)?.story_digest_level, Some(19));
    enter(&mut s, 19, 4)?;
    // 模拟角色已经升级但旧会话快照尚未更新，读取须使用持久角色实际等级。
    set_level(26)?;
    assert_eq!(s.role.as_ref().unwrap().level, 19);
    assert!(app.dispatch(&mut s, OP, &[], 5)?.is_empty());
    assert_eq!(app.db.get(id)?.story_digest_level, Some(26));
    assert_eq!(s.role.as_ref().unwrap().story_digest_level, Some(26));
    set_level(29)?;
    app.dispatch(&mut s, 7, &[], 6)?;
    select(&mut s, 1, 26)?;
    enter(&mut s, 26, 6)?;
    app.dispatch(&mut s, 7, &[], 6)?;
    select(&mut s, 2, 0)?;
    enter(&mut s, 0, 6)?;
    assert_eq!(app.db.get(other)?.story_digest_level, None);
    assert_eq!(app.assets(id)?, assets);
    assert_eq!(app.db.quest_progress(id, app.quest_progress_ids())?, quests);

    app.dispatch(&mut s, 7, &[], 6)?;
    let mut create = b"\x10\x06\0\0\0Digest".to_vec();
    create.extend([0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0]);
    let created = app.dispatch(&mut s, wire::character::CREATE, &create, 6)?;
    let slot = wire::u16at(&created[0].body, 1)?;
    let new = app.db.role_at_slot(slot)?;
    assert!(new.created);
    select(&mut s, slot, 0)?;
    enter(&mut s, 0, 7)?;
    assert!(app.dispatch(&mut s, OP, &[], 7)?.is_empty());
    assert_eq!(app.db.get(new.id)?.story_digest_level, Some(1));
    app.dispatch(&mut s, 7, &[], 8)?;
    select(&mut s, slot, 1)?;
    enter(&mut s, 1, 8)?;
    drop(app);

    let app = App::fixture(&path, None)?;
    assert_eq!(app.db.get(id)?.story_digest_level, Some(26));
    assert_eq!(app.db.get(other)?.story_digest_level, None);
    let (s, town) = login(&app, 11, 1);
    assert_stage(&town, 666, 26);
    assert_eq!(s.role.as_ref().unwrap().story_digest_level, Some(26));
    let (s, town) = login(&app, 11, 2);
    assert_stage(&town, 666, 0);
    assert_eq!(s.role.as_ref().unwrap().story_digest_level, None);
    drop(app);
    std::fs::remove_file(path)?;
    Ok(())
}

#[test]
fn dungeon_life_opening_persists_only_the_reported_character_and_step() -> anyhow::Result<()> {
    use game::inventory::AssetRepository;
    const OP: u16 = 1908;
    const NOTICE: u16 = 2082;
    let path =
        std::env::temp_dir().join(format!("s9a5-life-opening-{}.sqlite", std::process::id()));
    let mut app = App::fixture(&path, None)?;
    // 历史模板即使意外含有引导状态，也只能投影当前角色的权威标记一次。
    app.wire.characters[1]
        .select
        .extend([wire::n(NOTICE, [0]), wire::n(NOTICE, [0])]);
    for slot in [1, 2] {
        app.wire.characters[slot]
            .town
            .extend([wire::n(NOTICE, [0]), wire::n(NOTICE, [0])]);
    }
    let mut request = 400001302u32.to_le_bytes().to_vec();
    request.push(1);
    let mut expected_body = vec![1];
    expected_body.extend(400001302u32.to_le_bytes());
    expected_body.extend([0; 19]);
    expected_body.push(1);
    let expected_notice = wire::n(NOTICE, expected_body);
    let mut client = crate::ClientSession::new(11, 33102);
    assert!(client.dispatch(&app, OP, 1, &request, 100)?.is_empty());
    client.dispatch(&app, 1, 2, b"\x05\0\0\x0010001", 100)?;
    assert!(client.dispatch(&app, OP, 3, &request, 100)?.is_empty());
    let selected = client.dispatch(&app, 4, 4, &1u16.to_le_bytes(), 100)?;
    let id = client.session.selected.unwrap();
    assert!(!selected.iter().any(|p| p.id == NOTICE));
    assert!(client.dispatch(&app, OP, 5, &request, 100)?.is_empty());
    let entered = client.dispatch(&app, 666, 6, &[], 100)?;
    assert!(!entered.iter().any(|p| p.id == NOTICE));
    let before = app.db.get(id)?;
    assert!(!before.dungeon_life_opening_seen);
    assert!(
        serde_json::to_value(&before)?
            .get("dungeon_life_opening_seen")
            .is_none()
    );
    let assets = app.db.assets(id)?;
    let quests = app.entry_quest_states(id)?;
    for malformed in [
        vec![],
        request[..4].to_vec(),
        [request.as_slice(), &[0]].concat(),
        [400001303u32.to_le_bytes().as_slice(), &[1]].concat(),
        [400001302u32.to_le_bytes().as_slice(), &[2]].concat(),
    ] {
        assert!(client.dispatch(&app, OP, 7, &malformed, 101).is_err());
    }
    let db = rusqlite::Connection::open(&path)?;
    db.execute_batch(
        "CREATE TRIGGER fail_life_opening BEFORE UPDATE ON characters
        BEGIN SELECT RAISE(ABORT, 'test'); END;",
    )?;
    assert!(client.dispatch(&app, OP, 8, &request, 101).is_err());
    assert!(
        !client
            .session
            .role
            .as_ref()
            .unwrap()
            .dungeon_life_opening_seen
    );
    assert_eq!(
        serde_json::to_value(app.db.get(id)?)?,
        serde_json::to_value(&before)?
    );
    db.execute_batch("DROP TRIGGER fail_life_opening;")?;
    drop(db);

    let (saved, writes) = store::observe_writes(|| client.dispatch(&app, OP, 8, &request, 102));
    assert_eq!(saved?, [wire::a(OP, [1]), expected_notice.clone()]);
    assert_eq!(writes.commits, 1);
    assert!(
        client
            .session
            .role
            .as_ref()
            .unwrap()
            .dungeon_life_opening_seen
    );
    let mut after = before.clone();
    after.dungeon_life_opening_seen = true;
    assert_eq!(
        serde_json::to_value(app.db.get(id)?)?,
        serde_json::to_value(&after)?
    );
    let (again, writes) = store::observe_writes(|| client.dispatch(&app, OP, 8, &request, 103));
    assert_eq!(again?, [wire::a(OP, [1]), expected_notice.clone()]);
    assert_eq!(
        (writes.commits, writes.rollbacks, writes.failures),
        (0, 0, 0)
    );
    assert_eq!(app.db.assets(id)?, assets);
    assert_eq!(app.entry_quest_states(id)?, quests);

    client.dispatch(&app, 7, 9, &[], 104)?;
    let selected_again = client.dispatch(&app, 4, 10, &1u16.to_le_bytes(), 104)?;
    assert!(!selected_again.iter().any(|p| p.id == NOTICE));
    let town = client.dispatch(&app, 666, 11, &[], 104)?;
    assert_eq!(
        town.iter().filter(|p| p.id == NOTICE).collect::<Vec<_>>(),
        [&expected_notice]
    );
    let position = town.iter().position(|p| p.kind == 0 && p.id == 23).unwrap();
    assert!(town[position + 1..].contains(&expected_notice));
    assert!(
        selected_again
            .iter()
            .filter(|p| p.id == 715)
            .eq(selected.iter().filter(|p| p.id == 715))
    );
    client.dispatch(&app, 7, 12, &[], 105)?;
    let sibling = client.dispatch(&app, 4, 13, &2u16.to_le_bytes(), 105)?;
    assert!(!sibling.iter().any(|p| p.id == NOTICE));
    let other_town = client.dispatch(&app, 666, 14, &[], 105)?;
    assert!(!other_town.iter().any(|p| p.id == NOTICE));
    assert!(
        !app.db
            .get(client.session.selected.unwrap())?
            .dungeon_life_opening_seen
    );
    drop((app, client));

    let app = App::fixture(&path, None)?;
    let mut client = crate::ClientSession::new(11, 33102);
    client.dispatch(&app, 1, 1, b"\x05\0\0\x0010001", 106)?;
    let reopened = client.dispatch(&app, 4, 2, &1u16.to_le_bytes(), 106)?;
    assert!(!reopened.iter().any(|p| p.id == NOTICE));
    let entered = client.dispatch(&app, 666, 3, &[], 106)?;
    assert_eq!(
        entered.iter().filter(|p| p.id == NOTICE).collect::<Vec<_>>(),
        [&expected_notice]
    );
    assert_eq!(
        serde_json::to_value(app.db.get(id)?)?,
        serde_json::to_value(&after)?
    );
    assert_eq!(app.db.assets(id)?, assets);
    assert_eq!(app.entry_quest_states(id)?, quests);
    drop((app, client));
    std::fs::remove_file(path)?;
    Ok(())
}

#[test]
fn offer_skill_guide_empty_projection_follows_observed_growth_and_town_order() -> anyhow::Result<()> {
    let mut app = app();
    let skills = &mut app.resources.catalog.jobs.get_mut(&16).unwrap().skills;
    for id in [45, 54] {
        skills.get_mut(&id).unwrap().offer_skill_guide = true;
    }
    let who = app.db.role_at_slot(1)?.id;
    let catalog = &app.resources.catalog;
    let position = |packets: &[Packet], kind, id| {
        packets.iter()
            .position(|packet| (packet.kind, packet.id) == (kind, id))
            .unwrap()
    };
    for (level, visible) in [
        (20, false), (38, false), (39, false), (42, false), (43, true), (50, true),
    ] {
        let before = app.db.change(who, |role| {
            role.stage = 0;
            role.level = level;
            role.skills.clear();
            role.refresh(catalog, false)?;
            Ok(role.clone())
        })?;
        assert_eq!((before.job, before.grow, before.stage, before.level), (16, 1, 0, level));
        // 低等级已经有原生候选，仍不能提前同步首次空集合。
        assert!(before.offer_skill_guide_candidates(catalog).any(|id| id == 45));
        let (_, entered) = login(&app, 11, 1);
        assert!(!entered.iter().any(|p| (p.kind, p.id) == (0, 402)));
        let ack = position(&entered, 1, 666);
        let book = position(&entered, 0, 19);
        let town = position(&entered, 0, 23);
        assert!(ack < book && ack < town);
        assert_eq!(
            entered.iter().filter(|p| (p.kind, p.id) == (0, 1485)).count(),
            usize::from(visible),
        );
        if visible {
            let guide = position(&entered, 0, 1485);
            assert_eq!(entered[guide], wire::n(1485, [0]));
            assert!(book < guide && town < guide);
        }
        let saved = app.db.get(who)?;
        assert_eq!(saved.skills, before.skills);
        assert_eq!(saved.points(catalog)?, before.points(catalog)?);
        assert!(saved.offer_skill_guides.is_empty());
    }

    // 兼容低等级旧档只限制首次空投影，原有记录仍可回读。
    let (mut session, _) = login(&app, 11, 1);
    assert!(app.dispatch(
        &mut session, wire::settings::OFFER_SKILL_GUIDE_CHANGE, &[1, 0, 45, 0, 2], 1,
    )?.is_empty());
    app.db.change(who, |role| {
        role.level = 38;
        role.refresh(catalog, false)
    })?;
    let (_, entered) = login(&app, 11, 1);
    let guide = position(&entered, 0, 1485);
    assert_eq!(entered[guide], wire::n(1485, [1, 45, 0, 5]));
    assert!(position(&entered, 0, 19) < guide);
    assert!(position(&entered, 0, 23) < guide);
    assert_eq!(entered.iter().filter(|p| (p.kind, p.id) == (0, 1485)).count(), 1);
    assert_eq!(app.db.get(who)?.offer_skill_guides, std::collections::BTreeSet::from([45]));
    Ok(())
}

#[test]
fn offer_skill_guide_records_only_current_branch_and_restores_on_town_entry() -> anyhow::Result<()> {
    use game::inventory::AssetRepository;
    use std::collections::BTreeSet;
    use wire::settings::{OFFER_SKILL_GUIDE_CHANGE, offer_skill_guides};

    let path = std::env::temp_dir().join(format!("s9a5-offer-guide-{}.sqlite", std::process::id()));
    let mut app = App::fixture(&path, None)?;
    let career = app.resources.catalog.jobs.get_mut(&16).unwrap();
    for id in [45, 54, 77] {
        career.skills.get_mut(&id).unwrap().offer_skill_guide = true;
    }
    let who = app.db.role_at_slot(1)?.id;
    let catalog = &app.resources.catalog;
    let before = app.db.change(who, |role| {
        role.stage = 0;
        role.level = 50;
        role.skills.clear();
        role.refresh(catalog, false)?;
        role.learn(catalog, &[(69, 1), (45, 6)])?;
        Ok(role.clone())
    })?;
    assert!(!before.skills.iter().any(|row| row.id == 54));
    let points = before.points(catalog)?;
    let assets = app.db.assets(who)?;
    let request = |app: &App, s: &mut Session, skill: u16, interaction: u8| {
        let [lo, hi] = skill.to_le_bytes();
        app.dispatch(s, OFFER_SKILL_GUIDE_CHANGE, &[1, 0, lo, hi, interaction], 1)
    };

    // 合成通知锚点，只检查入城插入位置。实际模板缺锚点时仍能读回。
    app.wire.characters[usize::from(who - 1)].town.push(wire::n(402, []));
    let mut s = Session::new(11, 33102);
    dispatch(&app, &mut s, 1, b"\x05\0\0\x0010001");
    dispatch(&app, &mut s, 8, &[]);
    let selected = dispatch(&app, &mut s, 4, &[1, 0]);
    assert!(!selected.iter().any(|p| p.id == 1485));
    let initial = dispatch(&app, &mut s, 666, &[]);
    let anchor = initial.iter().position(|packet| packet.id == 402).unwrap();
    assert_eq!(initial[anchor + 1], wire::n(1485, [0]));
    assert!(serde_json::to_value(&before)?.get("offer_skill_guides").is_none());
    let db = rusqlite::Connection::open(&path)?;
    db.execute_batch("CREATE TRIGGER fail_offer_guide BEFORE UPDATE ON characters
        BEGIN SELECT RAISE(ABORT, 'test'); END;")?;
    assert!(request(&app, &mut s, 54, 1).is_err());
    assert!(app.db.get(who)?.offer_skill_guides.is_empty());
    assert!(s.role.as_ref().unwrap().offer_skill_guides.is_empty());
    db.execute_batch("DROP TRIGGER fail_offer_guide;")?;
    drop(db);

    assert!(request(&app, &mut s, 54, 1)?.is_empty());
    let (mut s, entered) = login(&app, 11, 1);
    assert!(entered.contains(&wire::n(1485, [1, 54, 0, 5])));
    assert!(request(&app, &mut s, 45, 2)?.is_empty());
    let both = BTreeSet::from([45, 54]);
    let (reply, writes) = store::observe_writes(|| request(&app, &mut s, 45, 2));
    assert!(reply?.is_empty());
    assert_eq!(writes.commits, 0);
    assert!(request(&app, &mut s, 69, 1).is_err());
    assert!(request(&app, &mut s, 77, 1).is_err());
    assert!(request(&app, &mut s, 45, 3).is_err());
    assert!(app.dispatch(&mut s, OFFER_SKILL_GUIDE_CHANGE, &[1, 0, 45, 0], 1).is_err());
    let mut wrong = s.clone();
    wrong.scene = crate::session::Scene::Solo;
    assert!(request(&app, &mut wrong, 45, 2).is_err());
    let sibling = app.db.role_at_slot(2)?.id;
    app.db.change(sibling, |role| {
        role.grow = 1;
        role.stage = 0;
        role.level = 50;
        role.skills.clear();
        role.refresh(&app.resources.catalog, false)
    })?;
    let (_, entered) = login(&app, 11, 2);
    assert!(entered.contains(&wire::n(1485, [0])));
    let other_id = app.db.role_at_slot(3)?.id;
    app.db.change(other_id, |role| {
        role.stage = 0;
        role.level = 50;
        role.skills.clear();
        role.refresh(&app.resources.catalog, false)
    })?;
    let (mut other, entered) = login(&app, 11, 3);
    assert!(!entered.iter().any(|p| p.id == 1485));
    assert!(request(&app, &mut other, 77, 1).is_err());
    assert!(app.db.get(other.selected.unwrap())?.offer_skill_guides.is_empty());
    let saved = app.db.get(who)?;
    assert_eq!(saved.offer_skill_guides, both);
    assert_eq!(saved.skills, before.skills);
    assert_eq!(saved.points(&app.resources.catalog)?, points);
    assert_eq!(app.db.assets(who)?, assets);

    // 后续觉醒继续保存原引导选择，独立于技能赠予变化。
    app.db.change(who, |role| role.set_awakening(&app.resources.catalog, 1))?;
    drop(app);
    let app = App::fixture(&path, None)?;
    let (_, entered) = login(&app, 11, 1);
    assert!(entered.contains(&offer_skill_guides(&both)?));
    assert_eq!(entered.iter().filter(|p| p.id == 1485).count(), 1);
    assert!(!entered.iter().any(|p| p.id == 402));
    let guide = entered.iter().position(|p| (p.kind, p.id) == (0, 1485)).unwrap();
    for (kind, id) in [(1, 666), (0, 19), (0, 23)] {
        assert!(entered.iter().position(|p| (p.kind, p.id) == (kind, id)).unwrap() < guide);
    }
    drop(app);
    std::fs::remove_file(path)?;
    Ok(())
}

#[test]
fn skipped_cinematics_reopen_for_only_the_reporting_character() -> anyhow::Result<()> {
    let path = std::env::temp_dir().join(format!("s9a5-cinematics-{}.sqlite", std::process::id()));
    let app = App::fixture(&path, None)?;
    let (mut s, initial) = login(&app, 11, 1);
    assert!(!initial.iter().any(|p| p.id == 1352));
    let db = rusqlite::Connection::open(&path)?;
    db.execute_batch(
        "CREATE TRIGGER fail_skip BEFORE UPDATE ON characters
         BEGIN SELECT RAISE(ABORT, 'test'); END;",
    )?;
    assert!(app.dispatch(&mut s, 1417, &9u16.to_le_bytes(), 1).is_err());
    db.execute_batch("DROP TRIGGER fail_skip;")?;
    drop(db);
    assert!(app.dispatch(&mut s, 1417, &[9], 2).is_err());
    assert!(
        app.dispatch(&mut s, 1417, &40000u16.to_le_bytes(), 2)
            .is_err()
    );
    for scene in [9u16, 15, 16, 39999] {
        assert!(
            app.dispatch(&mut s, 1417, &scene.to_le_bytes(), 3)?
                .is_empty()
        );
    }
    let (reply, writes) =
        store::observe_writes(|| app.dispatch(&mut s, 1417, &9u16.to_le_bytes(), 4));
    assert!(reply?.is_empty());
    assert_eq!(writes.commits, 0);
    drop(app);

    let app = App::fixture(&path, None)?;
    assert!(!login(&app, 11, 2).1.iter().any(|p| p.id == 1352));
    let (_, town) = login(&app, 11, 1);
    let mut body = 5000u32.to_le_bytes().to_vec();
    body.resize(5004, 0);
    body[5] = 0x82;
    body[6] = 1;
    body[5003] = 0x80;
    assert_eq!(town[1], wire::n(1352, body));
    assert_eq!(town.iter().filter(|p| p.id == 1352).count(), 1);
    drop(app);
    std::fs::remove_file(path)?;
    Ok(())
}

#[test]
fn character_options_save_and_recover_for_each_slot() {
    let path = std::env::temp_dir().join(format!("s9a5-settings-{}.sqlite", std::process::id()));
    let app = App::fixture(&path, None).unwrap();
    let mut session = Session::new(11, 33102);
    let mut settings = 1024u32.to_le_bytes().to_vec();
    settings.extend((0..1024).map(|i| ((i * 17 + i / 5) % 256) as u8));
    let pristine = wire::settings::character_options(&[255; 1024]);
    assert!(dispatch(&app, &mut session, 439, &settings).is_empty());
    dispatch(&app, &mut session, 1, b"\x05\0\0\x0010001");
    let selected = dispatch(&app, &mut session, 4, &[1, 0]);
    let select_ack = selected
        .iter()
        .position(|p| p.kind == 1 && p.id == 4)
        .unwrap();
    assert_eq!(selected[select_ack + 1], pristine);
    let malformed = &settings[..1027];
    assert!(app.dispatch(&mut session, 439, malformed, 0).is_err());
    let db = rusqlite::Connection::open(&path).unwrap();
    db.execute_batch(
        "CREATE TRIGGER fail_options BEFORE INSERT ON character_options
       BEGIN SELECT RAISE(ABORT, 'test'); END;",
    )
    .unwrap();
    assert!(app.dispatch(&mut session, 439, &settings, 0).is_err());
    assert_eq!(app.db.character_options(2).unwrap(), [255; 1024]);
    db.execute_batch("DROP TRIGGER fail_options;").unwrap();
    assert!(dispatch(&app, &mut session, 439, &settings).is_empty());
    db.execute_batch(
        "CREATE TRIGGER fail_repeat BEFORE UPDATE ON character_options
       BEGIN SELECT RAISE(ABORT, 'test'); END;",
    )
    .unwrap();
    let (reply, writes) = store::observe_writes(|| dispatch(&app, &mut session, 439, &settings));
    assert!(reply.is_empty());
    assert_eq!(
        (writes.commits, writes.rollbacks, writes.failures),
        (0, 0, 0)
    );
    dispatch(&app, &mut session, 7, &[]);
    assert!(dispatch(&app, &mut session, 4, &[2, 0]).contains(&pristine));
    drop(db);
    drop(app);

    let app = App::fixture(&path, None).unwrap();
    let mut session = Session::new(91, 33104);
    dispatch(&app, &mut session, 1, b"\x05\0\0\x0010001");
    assert!(dispatch(&app, &mut session, 4, &[1, 0]).contains(&wire::n(376, settings)));
    drop(app);
    std::fs::remove_file(path).unwrap();
}

#[test]
fn account_options_use_v50_length_and_are_shared_before_and_after_select() {
    let path = std::env::temp_dir().join(format!(
        "s9a5-account-options-{}.sqlite",
        std::process::id()
    ));
    let app = App::fixture(&path, None).unwrap();
    let mut session = Session::new(11, 33102);
    let mut options = 510u32.to_le_bytes().to_vec();
    options.extend((0..510).map(|i| (i * 3 % 254) as u8));
    dispatch(&app, &mut session, 197, &options);
    assert!(app.db.account_options().unwrap().is_none());
    dispatch(&app, &mut session, 1, b"\x05\0\0\x0010001");
    let mut short = 500u32.to_le_bytes().to_vec();
    short.extend([0; 500]);
    assert!(app.dispatch(&mut session, 197, &short, 1).is_err());
    let selected = dispatch(&app, &mut session, 4, &[1, 0]);
    let defaults = &selected
        .iter()
        .find(|p| p.kind == 0 && p.id == 173)
        .unwrap()
        .body;
    assert_eq!(defaults.len(), 1122);
    assert_eq!(
        &defaults[504..514],
        &[255, 127, 255, 127, 255, 127, 255, 127, 255, 127]
    );
    assert_eq!(wire::u32at(defaults, 514).unwrap(), 300);
    assert_eq!(wire::u32at(defaults, 818).unwrap(), 300);
    dispatch(&app, &mut session, 7, &[]);
    assert!(dispatch(&app, &mut session, 197, &options).is_empty());
    let (reply, writes) = store::observe_writes(|| dispatch(&app, &mut session, 197, &options));
    assert!(reply.is_empty());
    assert_eq!(
        (writes.commits, writes.rollbacks, writes.failures),
        (0, 0, 0)
    );
    drop(app);

    let app = App::fixture(&path, None).unwrap();
    let mut session = Session::new(91, 33104);
    dispatch(&app, &mut session, 1, b"\x05\0\0\x0010001");
    let selected = dispatch(&app, &mut session, 4, &[3, 0]);
    let restored = &selected
        .iter()
        .find(|p| p.kind == 0 && p.id == 173)
        .unwrap()
        .body;
    assert_eq!(&restored[..514], &options);
    assert_eq!(&restored[514..], &defaults[514..]);
    drop(app);
    std::fs::remove_file(path).unwrap();
}

fn chat_request(group: u8, fill: u8, account: bool) -> Vec<u8> {
    let mut body = vec![group];
    body.extend(300u32.to_le_bytes());
    body.extend([fill; 300]);
    body.push(u8::from(account));
    body
}

#[test]
fn chat_scope_skips_only_unchanged_content_and_scope() {
    let app = app();
    let (mut session, _) = login(&app, 11, 1);
    let save = |session: &mut Session, fill, account, commits| {
        let request = chat_request(0, fill, account);
        let (reply, writes) = store::observe_writes(|| dispatch(&app, session, 368, &request));
        assert!(reply.is_empty());
        assert_eq!(
            (writes.commits, writes.rollbacks, writes.failures),
            (commits, 0, 0)
        );
    };
    save(&mut session, 20, true, 1);
    save(&mut session, 20, true, 0);
    // 内容与账号相同，首次写入仍需建立角色覆盖。
    save(&mut session, 20, false, 1);
    save(&mut session, 20, false, 0);
    save(&mut session, 40, false, 1);
    dispatch(&app, &mut session, 7, &[]);
    dispatch(&app, &mut session, 4, &[2, 0]);
    // 当前角色已显示账号值，但同账号的另一角色仍有覆盖。
    assert_eq!(app.db.quick_chat(3).unwrap()[0], Some([20; 300]));
    assert_eq!(app.db.quick_chat(2).unwrap()[0], Some([40; 300]));
    save(&mut session, 20, true, 1);
    assert_eq!(app.db.quick_chat(2).unwrap()[0], Some([20; 300]));
    save(&mut session, 20, true, 0);
}

#[test]
fn chat_scope_replaces_only_its_group_after_sql_commit() {
    let path = std::env::temp_dir().join(format!("s9a5-fast-chat-{}.sqlite", std::process::id()));
    let app = App::fixture(&path, None).unwrap();
    let mut session = Session::new(11, 33102);
    dispatch(&app, &mut session, 1, b"\x05\0\0\x0010001");
    assert!(
        app.dispatch(&mut session, 368, &chat_request(0, 12, false), 0)
            .is_err()
    );
    dispatch(&app, &mut session, 368, &chat_request(0, 20, true));
    dispatch(&app, &mut session, 368, &chat_request(1, 30, true));
    dispatch(&app, &mut session, 4, &[1, 0]);
    dispatch(&app, &mut session, 368, &chat_request(0, 40, false));
    dispatch(&app, &mut session, 368, &chat_request(1, 50, false));
    let db = rusqlite::Connection::open(&path).unwrap();
    let replace_first_group = chat_request(0, 60, true);
    let same_as_account = chat_request(0, 20, false);
    for (request, trigger) in [
        (&replace_first_group, "CREATE TRIGGER fail_chat BEFORE DELETE ON character_quick_chat
         BEGIN SELECT RAISE(ABORT, 'test'); END;"),
        (&replace_first_group, "CREATE TRIGGER fail_chat BEFORE UPDATE ON account_quick_chat
         BEGIN SELECT RAISE(IGNORE); END;"),
        (&replace_first_group, "CREATE TRIGGER fail_chat BEFORE DELETE ON character_quick_chat
         BEGIN SELECT RAISE(IGNORE); END;"),
        (&same_as_account, "CREATE TRIGGER fail_chat AFTER UPDATE ON character_quick_chat
         BEGIN DELETE FROM character_quick_chat WHERE character_id=NEW.character_id AND slot=NEW.slot; END;"),
    ] {
        db.execute_batch(trigger).unwrap();
        let (reply, writes) = store::observe_writes(|| app.dispatch(&mut session, 368, request, 0));
        assert!(reply.is_err());
        assert_eq!(
            (writes.commits, writes.rollbacks, writes.failures),
            (0, 1, 0)
        );
        assert_eq!(
            app.db.quick_chat(2).unwrap(),
            [Some([40; 300]), Some([50; 300])]
        );
        assert_eq!(
            app.db.quick_chat(3).unwrap(),
            [Some([20; 300]), Some([30; 300])]
        );
        db.execute_batch("DROP TRIGGER fail_chat;").unwrap();
    }
    drop(db);
    dispatch(&app, &mut session, 368, &replace_first_group);
    drop(app);

    let app = App::fixture(&path, None).unwrap();
    let mut session = Session::new(91, 33104);
    dispatch(&app, &mut session, 1, b"\x05\0\0\x0010001");
    for (slot, second) in [(1, 50), (2, 30)] {
        let selected = dispatch(&app, &mut session, 4, &[slot, 0]);
        let body = &selected
            .iter()
            .find(|p| p.kind == 0 && p.id == 173)
            .unwrap()
            .body;
        assert_eq!(&body[518..818], &[60; 300]);
        assert_eq!(&body[822..1122], &[second; 300]);
        dispatch(&app, &mut session, 7, &[]);
    }
    drop(app);
    std::fs::remove_file(path).unwrap();
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
fn town_history_and_collection_choice_restore_in_order_for_each_role() -> anyhow::Result<()> {
    use resources::{collection_box::Catalog, pvf::Archive};
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let catalog = Catalog::load(&mut archive)?.unwrap();
    let path = std::env::temp_dir().join(format!("s9a5-town-history-{}.sqlite", std::process::id()));
    let open = || -> anyhow::Result<App> {
        let mut app = App::fixture(&path, None)?;
        app.resources.collection_boxes = Some(catalog.clone());
        app.resources.synopses.insert(37, 700);
        for template in &mut app.wire.characters {
            for packets in [&mut template.select, &mut template.town] {
                for id in [1370, 2318, 2082, 1018] {
                    packets.extend([wire::n(id, [99]), wire::n(id, [98])]);
                }
            }
        }
        Ok(app)
    };
    let log_in = |app: &App| -> anyhow::Result<Session> {
        let mut s = Session::new(11, 33102);
        let id = app.db.account_id().0.to_string();
        let mut login = (id.len() as u32).to_le_bytes().to_vec();
        login.extend(id.as_bytes());
        app.dispatch(&mut s, 1, &login, 1)?;
        Ok(s)
    };
    let enter = |app: &App, s: &mut Session, slot: u16, seen: bool, active: u8| -> anyhow::Result<()> {
        if s.selected.is_some() {
            app.dispatch(s, 7, &[], 2)?;
        }
        let select = app.dispatch(s, 4, &slot.to_le_bytes(), 3)?;
        let level = if seen { u32::from(app.db.role_at_slot(slot)?.level) } else { 0 };
        let digest = wire::n(1370, level.to_le_bytes());
        let notices: Vec<_> = select.iter()
            .filter(|p| p.kind == 0 && matches!(p.id, 1370 | 2318 | 2082 | 1018))
            .collect();
        assert_eq!(notices, [&digest]);
        let packets = app.dispatch(s, 666, &[], 4)?;
        let index = |kind, id| packets.iter().position(|p| p.kind == kind && p.id == id).unwrap();
        assert!(index(1, 666) < index(0, 1370));
        assert_eq!(packets[index(0, 1370)], digest);
        assert!(index(0, 1370) < index(0, 23));
        for (id, count) in [(1370, 1), (2318, usize::from(seen)), (2082, usize::from(seen)), (1018, 17)] {
            assert_eq!(packets.iter().filter(|p| (p.kind, p.id) == (0, id)).count(), count);
        }
        if seen {
            assert_eq!(index(0, 2318), index(0, 1370) + 1);
            assert!(index(0, 2318) < index(0, 23));
            assert!(index(0, 23) < index(0, 2082));
            assert!(index(0, 2082) < index(0, 1018));
            assert_eq!(packets[index(0, 2318)], wire::settings::read_synopses(&[37].into())?);
        }
        let boxes: Vec<_> = packets.iter().filter(|p| (p.kind, p.id) == (0, 1018)).collect();
        assert_eq!(boxes.iter().filter(|p| p.body[1] != 0).count(), 1);
        assert_eq!(&boxes.last().unwrap().body[..2], &[active, 1]);
        Ok(())
    };

    let app = open()?;
    let mut s = log_in(&app)?;
    enter(&app, &mut s, 1, false, 17)?;
    let id = s.selected.unwrap();
    let assets = app.assets(id)?;
    let mut read = [0; 17];
    read[13..].copy_from_slice(&37u32.to_le_bytes());
    let mut step = 400001302u32.to_le_bytes().to_vec();
    step.push(1);
    app.dispatch(&mut s, 2079, &read, 5)?;
    app.dispatch(&mut s, 1438, &[], 6)?;
    app.dispatch(&mut s, 1908, &step, 7)?;
    app.dispatch(&mut s, 1015, &[15], 8)?;
    let before = serde_json::to_value(app.db.get(id)?)?;
    let db = rusqlite::Connection::open(&path)?;
    db.execute_batch("CREATE TRIGGER hold_choice BEFORE UPDATE ON characters
        BEGIN SELECT RAISE(ABORT, 'hold'); END;")?;
    assert!(app.dispatch(&mut s, 1015, &[14], 9).is_err());
    assert_eq!(serde_json::to_value(app.db.get(id)?)?, before);
    assert_eq!(serde_json::to_value(s.role.as_deref().unwrap())?, before);
    db.execute_batch("DROP TRIGGER hold_choice")?;
    drop(db);
    app.dispatch(&mut s, 1015, &[14], 10)?;
    enter(&app, &mut s, 2, false, 17)?;
    app.dispatch(&mut s, 1015, &[16], 11)?;
    enter(&app, &mut s, 1, true, 14)?;
    assert_eq!(app.assets(id)?, assets);
    drop((s, app));

    let app = open()?;
    let mut s = log_in(&app)?;
    enter(&app, &mut s, 2, false, 16)?;
    enter(&app, &mut s, 1, true, 14)?;
    drop((s, app));
    std::fs::remove_file(path)?;
    Ok(())
}
