use super::*;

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
    assert!(app.dispatch(&mut s, 1417, &40000u16.to_le_bytes(), 2).is_err());
    for scene in [9u16, 15, 16, 39999] {
        assert!(app.dispatch(&mut s, 1417, &scene.to_le_bytes(), 3)?.is_empty());
    }
    let (reply, writes) = store::observe_writes(|| app.dispatch(&mut s, 1417, &9u16.to_le_bytes(), 4));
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
