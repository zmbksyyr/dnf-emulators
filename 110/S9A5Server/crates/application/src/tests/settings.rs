use super::*;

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
