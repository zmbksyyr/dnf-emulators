use super::*;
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

#[test]
fn chat_scope_replaces_only_its_group_after_sql_commit() {
    let path = std::env::temp_dir().join(format!("s9a5-fast-chat-{}.sqlite", std::process::id()));
    let app = App::fixture(&path, None).unwrap();
    let mut session = Session::new(11, 33102);
    let save = |group, fill, account| {
        let mut body = vec![group];
        body.extend(300u32.to_le_bytes());
        body.extend([fill; 300]);
        body.push(account);
        body
    };
    dispatch(&app, &mut session, 1, b"\x05\0\0\x0010001");
    assert!(app.dispatch(&mut session, 368, &save(0, 12, 0), 0).is_err());
    dispatch(&app, &mut session, 368, &save(0, 20, 1));
    dispatch(&app, &mut session, 368, &save(1, 30, 1));
    dispatch(&app, &mut session, 4, &[1, 0]);
    dispatch(&app, &mut session, 368, &save(0, 40, 0));
    dispatch(&app, &mut session, 368, &save(1, 50, 0));
    let db = rusqlite::Connection::open(&path).unwrap();
    db.execute_batch(
        "CREATE TRIGGER fail_override_clear BEFORE DELETE ON character_quick_chat
       BEGIN SELECT RAISE(ABORT, 'test'); END;",
    )
    .unwrap();
    let replace_first_group = save(0, 60, 1);
    assert!(
        app.dispatch(&mut session, 368, &replace_first_group, 0)
            .is_err()
    );
    assert_eq!(
        app.db.quick_chat(2).unwrap(),
        [Some([40; 300]), Some([50; 300])]
    );
    assert_eq!(
        app.db.quick_chat(3).unwrap(),
        [Some([20; 300]), Some([30; 300])]
    );
    db.execute_batch("DROP TRIGGER fail_override_clear;")
        .unwrap();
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
