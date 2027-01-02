use super::*;
#[test]
fn ordinary_discard_commits_the_requested_quantity_and_deduplicates_replay() {
    let database = std::env::temp_dir().join(format!("s9a5-discard-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    let dungeon = database.with_extension("dungeon.json");
    std::fs::write(
        &items,
        br#"[
          {"template":11,"name":"Material","max_stack":20,"client_material":5001},
          {"template":12,"name":"Protected","max_stack":20,"client_material":5002,"discard_blocked":true}
        ]"#,
    ).unwrap();
    std::fs::write(&dungeon, br#"{"id":990,"town":39,"area":0,"rooms":[{"cell":[0,0],"map":991,
        "monsters":[{"ordinal":1,"template":993,"level":12,"boss":true}]}]}"#).unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        solo_dungeon: Some(crate::SoloConfig::File(dungeon.clone())),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    request(
        &app,
        2,
        0,
        json!({"action":"grant","template":11,"quantity":25}),
    )
    .unwrap();
    request(
        &app,
        2,
        1,
        json!({"action":"grant","template":12,"quantity":1}),
    )
    .unwrap();
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let make_body = |other_slot, other_template, other_quantity| {
        let payload = [
            16,
            0,
            26,
            9,
            8,
            1,
            16,
            9,
            24,
            137,
            39,
            32,
            3,
            26,
            9,
            8,
            0,
            16,
            other_slot,
            24,
            other_template,
            39,
            32,
            other_quantity,
            32,
            0,
        ];
        let mut body = (payload.len() as u32).to_le_bytes().to_vec();
        body.extend(payload);
        body.push(0);
        body
    };
    let before = app.db.assets(2).unwrap();
    for invalid in [
        make_body(11, 138, 1),
        make_body(10, 137, 6),
        make_body(9, 137, 1),
    ] {
        assert!(app.dispatch(&mut session, 18, &invalid, 0).is_err());
        assert_eq!(app.db.assets(2).unwrap(), before);
    }
    let valid = make_body(10, 137, 5);
    let mut recent = crate::replay::RecentRequests::default();
    app.dispatch(&mut session, 15, &[0; 4], 1).unwrap();
    assert_eq!(session.scene, crate::session::Scene::SoloSelection);
    assert!(app.dispatch(&mut session, 18, &make_body(11, 138, 1), 1).is_err());
    assert_eq!(app.db.assets(2).unwrap(), before);
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER fail_discard AFTER UPDATE ON character_assets
         BEGIN SELECT RAISE(ABORT, 'discard rollback'); END;",
    )
    .unwrap();
    let error = recent
        .dispatch(&app, &mut session, 18, 23, &valid, 0)
        .unwrap_err();
    assert!(error.to_string().contains("discard rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER fail_discard;").unwrap();
    let replies = recent
        .dispatch(&app, &mut session, 18, 23, &valid, 0)
        .unwrap();
    assert_eq!(
        replies[0],
        wire::a(
            18,
            [
                1, 20, 0, 0, 0, 8, 0, 18, 6, 8, 9, 16, 3, 24, 1, 18, 6, 8, 10, 16, 5, 24, 0, 24, 0,
            ]
        )
    );
    assert_eq!(replies[1].id, 13);
    let saved = app.db.assets(2).unwrap();
    assert_eq!(
        saved
            .items
            .iter()
            .filter(|item| item.template == 11)
            .count(),
        1
    );
    let original = before
        .items
        .iter()
        .find(|item| item.template == 11)
        .unwrap();
    let remaining = saved
        .items
        .iter()
        .find(|item| item.id == original.id)
        .unwrap();
    assert_eq!(remaining.quantity, 17);
    assert_eq!(saved.gold, before.gold);
    assert_eq!(saved.next_item_id, before.next_item_id);
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&990u32.to_le_bytes());
    app.dispatch(&mut session, 16, &entry, 2).unwrap();
    app.dispatch(&mut session, 37, &[], 3).unwrap();
    app.dispatch(&mut session, 40, &[], 4).unwrap();
    let dead = session.solo.clone();
    assert!(dead.as_ref().is_some_and(|run| run.dead));
    let mut replay = valid.clone();
    *replay.last_mut().unwrap() = 1;
    let repeated = recent
        .dispatch(&app, &mut session, 18, 23, &replay, 4)
        .unwrap();
    assert_eq!(repeated.len(), 2);
    assert_eq!(repeated[0].body[0], 0);
    assert_eq!(repeated[1], replies[1]);
    assert_eq!(app.db.assets(2).unwrap(), saved);
    // 倒地后的普通删除仍走本人实物事务，晶块消耗的战斗判定不参与这次删除。
    let payload = [26, 9, 8, 1, 16, 9, 24, 137, 39, 32, 1];
    let mut single = (payload.len() as u32).to_le_bytes().to_vec();
    single.extend(payload);
    let deleted = recent.dispatch(&app, &mut session, 18, 25, &single, 5).unwrap();
    assert_eq!(deleted[0], wire::discard::DiscardRequest::parse(&single).unwrap().ack());
    let after = app.db.assets(2).unwrap();
    assert_eq!(after.items.iter().find(|item| item.id == original.id).unwrap().quantity, 16);
    assert_eq!(after.revision, saved.revision + 1);
    assert_eq!(session.solo, dead);
    assert_eq!(app.db.solo_run(2, 990).unwrap(), dead);
    assert_eq!(recent.dispatch(&app, &mut session, 18, 25, &single, 5).unwrap()[1..], deleted[1..]);
    assert_eq!(app.db.assets(2).unwrap(), after);
    app.dispatch(&mut session, 42, &[], 6).unwrap();

    recent.dispatch(&app, &mut session, 7, 24, &[], 0).unwrap();
    let (mut second, _) = crate::tests::login(&app, 11, 2);
    request(
        &app,
        3,
        0,
        json!({"action":"grant","template":11,"quantity":25}),
    )
    .unwrap();
    let other_before = app.db.assets(3).unwrap();
    let replay_other_role = recent
        .dispatch(&app, &mut second, 18, 23, &valid, 0)
        .unwrap();
    assert_eq!(replay_other_role[0].body[0], 0);
    assert_eq!(app.db.assets(3).unwrap(), other_before);
    drop(sql);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), after);
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
    std::fs::remove_file(dungeon).unwrap();
}

#[test]
fn mixed_discard_rolls_back_locked_gear_and_replays_current_quest_progress() -> anyhow::Result<()> {
    const QUEST: u16 = 35019;
    let dir = std::env::temp_dir();
    let stem = format!("s9a5-discard-quest-{}", std::process::id());
    let paths = ["items.json", "quest.json", "dungeon.json"]
        .map(|suffix| dir.join(format!("{stem}.{suffix}")));
    let [items, milestones, dungeon] = &paths;
    std::fs::write(
        items,
        br#"[
          {"template":91,"name":"Seal","max_stack":10,"client_material":91,"bag_page":"quest"},
          {"template":92,"name":"Ore","max_stack":20,"client_material":92,"bag_page":"materials"},
          {"template":93,"name":"Blade","max_stack":1,"equipment_slot":0,
           "client_equipment":{"template":93,"durability":20}}
        ]"#,
    )?;
    std::fs::write(
        milestones,
        br#"[{"id":19,"name":"Recover the seal","target":1,"client_quest":35019,"gold":45,
            "collection":{"required":[{"template":91,"quantity":1}],"sources":[
                {"dungeon":990,"monster":995,"template":91,"quantity":1,"percent":100}
            ]}}]"#,
    )?;
    std::fs::write(
        dungeon,
        br#"{"id":990,"town":39,"area":0,"rooms":[{"cell":[0,0],"map":991,
            "monsters":[{"ordinal":1,"template":995,"level":12,"boss":true}]}]}"#,
    )?;
    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        items: Some(items.clone()),
        milestones: Some(milestones.clone()),
        solo_dungeon: Some(crate::SoloConfig::File(dungeon.clone())),
        ..Default::default()
    })?;
    for path in paths {
        std::fs::remove_file(path)?;
    }

    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let start = 1_800_000_000;
    let [lo, hi] = QUEST.to_le_bytes();
    app.dispatch(&mut session, 31, &[31, 0, lo, hi], start)?;
    let progress = app.db.progress(2, 19)?;
    app.db
        .edit_assets(2, app.db.asset_revision(2)?, |assets, _| {
            assets.credit(100)?;
            assets.grant(app.resources.items.get(91)?, 1, Value::Null)?;
            assets.grant(app.resources.items.get(92)?, 4, Value::Null)?;
            assets.grant(app.resources.items.get(93)?, 1, Value::Null)
        })?;
    let blade = [0, 9, 0];
    app.dispatch(&mut session, wire::trade_locks::LOCK, &blade, start)?;
    app.dispatch(
        &mut session,
        wire::trade_locks::REQUEST_UNLOCK,
        &blade,
        start,
    )?;
    let deadline = start + 72 * 3600;
    let before = app.db.assets(2)?;

    let payload = [
        26, 8, 8, 1, 16, 121, 24, 92, 32, 1, // 材料
        26, 9, 8, 1, 16, 177, 1, 24, 91, 32, 1, // 任务道具
        26, 8, 8, 1, 16, 9, 24, 93, 32, 1, // 最后一项仍在等待解锁
    ];
    let mut body = (payload.len() as u32).to_le_bytes().to_vec();
    body.extend(payload);
    body.push(0);
    let mut recent = crate::replay::RecentRequests::default();
    let error = recent
        .dispatch(&app, &mut session, 18, 23, &body, deadline - 1)
        .unwrap_err();
    assert!(error.to_string().contains("交易保护"));
    assert_eq!(app.db.assets(2)?, before);
    assert_eq!(app.db.progress(2, 19)?, progress);

    let first = recent.dispatch(&app, &mut session, 18, 23, &body, deadline)?;
    let missing = wire::quests::active_progress(&[(QUEST, 1)])?;
    assert_eq!(first[0], wire::discard::DiscardRequest::parse(&body)?.ack());
    assert_eq!(first[1].id, 13);
    assert_eq!(first[2..], [wire::n(252, blade), missing.clone()]);
    let mut saved = before;
    saved.revision += 1;
    saved.items.retain(|item| !matches!(item.template, 91 | 93));
    saved
        .items
        .iter_mut()
        .find(|i| i.template == 92)
        .unwrap()
        .quantity = 3;
    assert_eq!(app.db.assets(2)?, saved);

    *body.last_mut().unwrap() = 1;
    let replay = recent.dispatch(&app, &mut session, 18, 23, &body, deadline + 1)?;
    assert_eq!(replay[0].body[0], 0);
    assert_eq!(replay[1..], [first[1].clone(), missing]);
    assert_eq!(app.db.assets(2)?, saved);
    assert_eq!(app.db.progress(2, 19)?, progress);

    let restored = app.db.edit_assets(2, saved.revision, |assets, _| {
        assets.grant(app.resources.items.get(91)?, 1, Value::Null)
    })?;
    let current = recent.dispatch(&app, &mut session, 18, 23, &body, deadline + 2)?;
    assert_ne!(current[1], first[1]);
    assert_eq!(
        current[2..],
        [wire::quests::active_progress(&[(QUEST, 0)])?]
    );
    assert_eq!(app.db.assets(2)?, restored);
    app.dispatch(&mut session, 32, &[32, 0, lo, hi], deadline + 3)?;
    let abandoned = recent.dispatch(&app, &mut session, 18, 23, &body, deadline + 4)?;
    assert_eq!(
        abandoned[1..],
        [current[1].clone(), wire::quests::active_progress(&[])?]
    );
    assert_eq!(app.db.assets(2)?, restored);
    assert!(!app.db.progress(2, 19)?.accepted);
    Ok(())
}

#[test]
fn timed_story_book_discard_is_atomic_and_replay_keeps_replacement() -> anyhow::Result<()> {
    let database =
        std::env::temp_dir().join(format!("s9a5-book-discard-{}.sqlite", std::process::id()));
    let mut app = App::fixture(&database, None)?;
    app.resources.items.append_debug_items(
        br#"[
          {"template":91,"name":"Book","max_stack":1,"client_material":91,
           "bag_page":"consumables","epic_period_days":14},
          {"template":92,"name":"Protected book","max_stack":1,"client_material":92,
           "bag_page":"consumables","epic_period_days":14,"discard_blocked":true},
          {"template":93,"name":"Ore","max_stack":20,"client_material":93,"bag_page":"materials"}
        ]"#,
    )?;
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let now = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)?
        .as_secs();
    let end = now + 14 * 86400;
    let timed = json!({"quest_expires_at":end});
    let catalog = &app.resources.items;
    app.db
        .edit_assets(2, app.db.asset_revision(2)?, |assets, _| {
            for template in [91, 92, 91] {
                assets.grant(catalog.get(template)?, 1, timed.clone())?;
            }
            assets.grant(
                catalog.get(91)?,
                1,
                json!({"quest_expires_at":end,"extra":1}),
            )?;
            assets.grant(catalog.get(93)?, 3, Value::Null)
        })?;
    // 仓储按真实 UTC 过滤旧行，模拟上次存档后已到期的第三本书。
    let sql = rusqlite::Connection::open(&database)?;
    assert_eq!(
        sql.execute(
            r#"UPDATE character_items SET metadata='{"quest_expires_at":1}'
               WHERE character_id=2 AND container=0 AND slot=66 AND template=91"#,
            [],
        )?,
        1
    );
    let before = app.db.assets(2)?;
    let batch = |slot, template| {
        let payload = [
            26, 8, 8, 1, 16, 121, 24, 93, 32, 1, // 先丢一份材料
            26, 8, 8, 1, 16, slot, 24, template, 32, 1,
        ];
        let mut body = (payload.len() as u32).to_le_bytes().to_vec();
        body.extend(payload);
        body.push(0);
        body
    };
    let mut recent = crate::replay::RecentRequests::default();
    for (slot, template, reason) in [
        (66, 92, "该物品无法丢弃"),
        (67, 91, "丢弃来源槽为空"),
        (68, 91, "丢弃来源物品已变更"),
    ] {
        let error = recent
            .dispatch(&app, &mut session, 18, 23, &batch(slot, template), now)
            .unwrap_err();
        assert!(error.to_string().contains(reason), "{error}");
        assert_eq!(app.db.assets(2)?, before);
    }
    let mut expired = sql.prepare(
        "SELECT 1 FROM character_items WHERE character_id=2 AND container=0 AND slot=66",
    )?;
    assert!(expired.exists([])?);
    let body = batch(65, 91);
    let first = recent.dispatch(&app, &mut session, 18, 23, &body, now)?;
    assert_eq!(first[0], wire::discard::DiscardRequest::parse(&body)?.ack());
    assert_eq!(first[1].id, 13);
    assert!(!expired.exists([])?);
    drop(expired);
    drop(sql);
    let source = wire::inventory::position(0, 65)?;
    let mut saved = before;
    saved.revision += 1;
    saved.items.retain(|i| i.position != source);
    saved
        .items
        .iter_mut()
        .find(|i| i.template == 93)
        .unwrap()
        .quantity -= 1;
    assert_eq!(app.db.assets(2)?, saved);

    let restored = app.db.edit_assets(2, saved.revision, |assets, _| {
        assets.grant(catalog.get(91)?, 1, timed)
    })?;
    assert!(
        restored
            .items
            .iter()
            .any(|i| i.position == source && i.identity() == (2, saved.next_item_id))
    );
    let replay = recent.dispatch(&app, &mut session, 18, 23, &body, now + 1)?;
    assert_eq!(replay[0].body[0], 0);
    let base = app.main_bag_template_for(&app.db.get(2)?)?;
    assert_eq!(
        replay[1..],
        [wire::inventory::main_inventory(base, &restored, catalog)?]
    );
    assert_ne!(replay[1], first[1]);
    assert_eq!(app.db.assets(2)?, restored);
    drop(app);
    std::fs::remove_file(database)?;
    Ok(())
}
