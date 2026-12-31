use super::*;

fn skill_command_pages(packet: &Packet) -> anyhow::Result<Vec<std::collections::BTreeMap<u16, Vec<u8>>>> {
    use anyhow::{Context, ensure};

    fn var(bytes: &mut &[u8]) -> anyhow::Result<u32> {
        let mut value = 0;
        for shift in (0..=28).step_by(7) {
            let (&byte, rest) = bytes.split_first().context("技能页字段截断")?;
            *bytes = rest;
            value |= u32::from(byte & 127) << shift;
            if byte < 128 { return Ok(value) }
        }
        anyhow::bail!("技能页字段无效")
    }

    fn field<'a>(bytes: &mut &'a [u8], key: u32) -> anyhow::Result<&'a [u8]> {
        ensure!(var(bytes)? == key, "技能页字段类型不符");
        let length = var(bytes)? as usize;
        let (value, rest) = bytes.split_at_checked(length).context("技能页内容截断")?;
        *bytes = rest;
        Ok(value)
    }

    ensure!((packet.kind, packet.id) == (0, 19), "缺少 N19");
    let mut pages = packet.body.get(4..).context("技能页长度字段截断")?;
    ensure!(wire::u32at(&packet.body, 0)? as usize == pages.len(), "技能页长度不符");
    let mut result = Vec::new();
    while !pages.is_empty() {
        let mut page = field(&mut pages, 18)?;
        for key in [8, 16] {
            ensure!(var(&mut page)? == key, "技能页点数字段不符");
            var(&mut page)?;
        }
        let mut commands = std::collections::BTreeMap::new();
        while !page.is_empty() {
            let mut row = field(&mut page, 26)?;
            ensure!(var(&mut row)? == 8, "缺少技能槽");
            var(&mut row)?;
            ensure!(var(&mut row)? == 16, "缺少技能编号");
            let id = u16::try_from(var(&mut row)?)?;
            ensure!(var(&mut row)? == 24, "缺少技能等级");
            var(&mut row)?;
            let keys = if row.is_empty() { Vec::new() } else { field(&mut row, 34)?.to_vec() };
            ensure!(row.is_empty() && commands.insert(id, keys).is_none(), "技能行重复或字段多余");
        }
        result.push(commands);
    }
    ensure!(result.len() == 2, "技能页数量不符");
    Ok(result)
}

#[test]
fn skill_commands_save_clear_replay_reselect_and_reopen() -> anyhow::Result<()> {
    let temp = std::env::var_os("S9A5_TEST_TEMP")
        .map(std::path::PathBuf::from).unwrap_or_else(std::env::temp_dir);
    let path = temp.join(format!("skill-commands-{}.sqlite", std::process::id()));
    let mut app = App::fixture(&path, None)?;
    app.resources.catalog.experience = (0..110).map(|i| i * 100).collect();
    let (mut s, town) = login(&app, 11, 1);
    let id = s.selected.unwrap();
    let original = app.db.get(id)?;
    let assets = app.assets(id)?;
    let book = town.iter().find(|p| p.id == 19).unwrap();
    let defaults = skill_command_pages(book)?;
    let legacy = serde_json::to_value(&original)?;
    assert!(legacy.get("skill_commands").is_none());
    assert!(serde_json::from_value::<game::Role>(legacy)?.skill_commands.is_empty());
    assert_eq!(defaults[0][&36], [3, 1, 4]);
    assert_eq!(defaults[0][&57], [0, 0, 1, 1, 4]);
    let mut recent = crate::replay::RecentRequests::default();
    let initial = [2, 57, 0, 2, 2, 4, 36, 0, 2, 0, 8];
    assert_eq!(recent.dispatch(&app, &mut s, 331, 1, &initial, 1)?,
        [wire::a(331, [1, 2, 36, 0, 2, 0, 8, 57, 0, 2, 2, 4])]);
    let changed = app.db.get(id)?;
    assert_eq!(changed.skill_commands[&36], [0, 8]);
    assert_eq!(changed.skill_commands[&57], [2, 4]);
    let mut expected = defaults.clone();
    expected[0].insert(36, vec![0, 8]);
    expected[0].insert(57, vec![2, 4]);
    assert_eq!(skill_command_pages(&wire::town::book(&changed, &app.resources.catalog)?)?, expected);

    let revised = [1, 36, 0, 2, 1, 4];
    let newest = recent.dispatch(&app, &mut s, 331, 2, &revised, 2)?;
    assert_eq!(newest, [wire::a(331, [1, 2, 36, 0, 2, 1, 4, 57, 0, 2, 2, 4])]);
    let (repeated, writes) = store::observe_writes(|| recent.dispatch(&app, &mut s, 331, 1, &initial, 3));
    assert_eq!(repeated?, newest);
    assert_eq!(writes.commits, 0);
    let (empty, writes) = store::observe_writes(|| recent.dispatch(&app, &mut s, 331, 5, &[0], 3));
    assert_eq!(empty?, newest);
    assert_eq!(writes.commits, 0);
    let current = app.db.get(id)?;
    for invalid in [
        &[2, 36, 0, 1, 4, 61, 0, 1, 4][..], // 被动技能导致整笔失败。
        &[1, 48, 0, 1, 4], // 未学习的主动技能。
        &[1, 255, 255, 1, 4],
        &[2, 36, 0, 1, 4, 36, 0, 0],
        &[1, 36, 0, 2, 4, 4],
        &[1, 36, 0, 2, 0],
    ] {
        assert!(recent.dispatch(&app, &mut s, 331, 3, invalid, 4).is_err());
        assert_eq!(app.db.get(id)?.skill_commands, current.skill_commands);
        assert_eq!(s.role.as_ref().unwrap().skill_commands, current.skill_commands);
    }
    // 写入被拒绝时仍保持原覆盖；同序号在失败解除后可正常执行。
    let sql = rusqlite::Connection::open(&path)?;
    sql.execute_batch("CREATE TRIGGER fail_command BEFORE UPDATE ON characters BEGIN SELECT RAISE(ABORT,'test rollback'); END;")?;
    let clear = [1, 57, 0, 0];
    assert!(recent.dispatch(&app, &mut s, 331, 4, &clear, 5).is_err());
    assert_eq!(app.db.get(id)?.skill_commands, current.skill_commands);
    sql.execute_batch("DROP TRIGGER fail_command")?;
    drop(sql);
    let retained = [wire::a(331, [1, 1, 36, 0, 2, 1, 4])];
    assert_eq!(recent.dispatch(&app, &mut s, 331, 4, &clear, 6)?, retained);
    let (empty, writes) = store::observe_writes(|| recent.dispatch(&app, &mut s, 331, 5, &[0], 7));
    assert_eq!(empty?, retained);
    assert_eq!(writes.commits, 0);
    expected[0].insert(36, vec![1, 4]);
    expected[0].insert(57, defaults[0][&57].clone());
    let saved = app.db.get(id)?;
    assert_eq!(saved.skills, original.skills);
    assert_eq!(saved.points(&app.resources.catalog)?, original.points(&app.resources.catalog)?);
    assert_eq!(app.assets(id)?, assets);
    assert_eq!(skill_command_pages(&wire::town::book(&saved, &app.resources.catalog)?)?, expected);
    let reset = recent.dispatch(&app, &mut s, 483, 6, &[0, 1], 8)?;
    assert_eq!(skill_command_pages(reset.iter().find(|p| p.id == 19).unwrap())?, expected);

    recent.dispatch(&app, &mut s, 7, 7, &[], 9)?;
    recent.dispatch(&app, &mut s, 4, 8, &[3, 0], 9)?;
    recent.dispatch(&app, &mut s, 666, 9, &[], 9)?;
    let other = s.selected.unwrap();
    assert_ne!(id, other);
    assert!(recent.dispatch(&app, &mut s, 331, 2, &revised, 10)?.is_empty());
    assert!(app.db.get(other)?.skill_commands.is_empty());
    let (empty, writes) = store::observe_writes(|| recent.dispatch(&app, &mut s, 331, 5, &[0], 10));
    assert_eq!(empty?, [wire::a(331, [1, 0])]);
    assert_eq!(writes.commits, 0);
    assert_eq!(app.db.get(id)?.skill_commands, saved.skill_commands);
    recent.dispatch(&app, &mut s, 7, 10, &[], 11)?;
    recent.dispatch(&app, &mut s, 4, 11, &[1, 0], 11)?;
    let town = recent.dispatch(&app, &mut s, 666, 12, &[], 11)?;
    assert_eq!(skill_command_pages(town.iter().find(|p| p.id == 19).unwrap())?, expected);
    let (empty, writes) = store::observe_writes(|| recent.dispatch(&app, &mut s, 331, 5, &[0], 11));
    assert_eq!(empty?, retained);
    assert_eq!(writes.commits, 0);

    drop(app);
    let app = App::fixture(&path, None)?;
    let (mut s, town) = login(&app, 11, 1);
    assert_eq!(skill_command_pages(town.iter().find(|p| p.id == 19).unwrap())?, expected);
    assert_eq!(app.db.get(id)?.skill_commands, saved.skill_commands);
    // 恢复原生默认序列也会移除稀疏覆盖。
    assert_eq!(app.dispatch(&mut s, 331, &[1, 36, 0, 3, 3, 1, 4], 12)?, [wire::a(331, [1, 0])]);
    assert!(app.db.get(id)?.skill_commands.is_empty());
    assert_eq!(skill_command_pages(&wire::town::book(&app.db.get(id)?, &app.resources.catalog)?)?, defaults);
    drop(app);
    std::fs::remove_file(path)?;
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源，配置独立原生缓存时复核冷热读取"]
fn v50_skill_command_native_definition_and_readback() -> anyhow::Result<()> {
    use anyhow::Context;

    let config = crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into() }),
        ..Default::default()
    };
    let mut previous = None;
    for _ in 0..2 {
        let app = App::fixture_from_config(&config)?;
        let (mut s, town) = login(&app, 11, 1);
        let original = app.db.get(s.selected.unwrap())?;
        let career = original.career(&app.resources.catalog)?;
        assert!(career.skills.values().all(|d| resources::skills::valid_command_keys(&d.command)));
        let definition = original.skills.iter().filter(|row| row.level > 0)
            .filter_map(|row| career.skills.get(&row.id))
            .find(|d| d.command_customizing == Some(true) && d.can_customize_command()
                && d.limit(original.grow, original.stage) > 0)
            .context("缺少原生已学可编辑技能")?;
        let snapshot = (definition.id, definition.command.clone(), definition.command_customizing);
        if let Some(previous) = &previous { assert_eq!(previous, &snapshot); }
        previous = Some(snapshot);
        let defaults = skill_command_pages(town.iter().find(|p| p.id == 19).unwrap())?;
        let mut keys = vec![0, 4];
        if keys == definition.command { keys[0] = 1; }
        let mut request = vec![1];
        request.extend(definition.id.to_le_bytes());
        request.push(keys.len() as u8);
        request.extend(&keys);
        let ack = app.dispatch(&mut s, 331, &request, 1)?;
        assert_eq!(ack, [wire::a(331, [vec![1], request].concat())]);
        let (_, town) = login(&app, 11, 1);
        let mut expected = defaults.clone();
        expected[0].insert(definition.id, keys);
        assert_eq!(skill_command_pages(town.iter().find(|p| p.id == 19).unwrap())?, expected);
        let mut clear = vec![1];
        clear.extend(definition.id.to_le_bytes());
        clear.push(0);
        assert_eq!(app.dispatch(&mut s, 331, &clear, 2)?, [wire::a(331, [1, 0])]);
        assert_eq!(skill_command_pages(&wire::town::book(&app.db.get(original.id)?, &app.resources.catalog)?)?, defaults);
    }
    Ok(())
}

#[test]
fn skill_switch_selection_requires_current_learned_skill_and_refreshes_empty_list() -> anyhow::Result<()> {
    const OP: u16 = wire::CmdPacketType::SKILL_SWITCH_INVENTORY as u16;
    const REQUEST: [u8; 6] = [48, 0, 38, 50, 255, 255];
    let mut app = app();
    app.resources.catalog.experience = (0..110).map(|n| n * 100).collect();
    let (mut s, _) = login(&app, 11, 1);
    let id = s.selected.unwrap();
    let mut recent = crate::replay::RecentRequests::default();
    let original = app.db.get(id)?;
    assert_eq!((original.job, original.grow), (16, 1));
    assert!(!original.skills.iter().any(|row| row.id == 48));
    let assets = app.assets(id)?;
    let check = |packets: &[Packet], success| -> anyhow::Result<()> {
        assert_eq!(packets.len(), if success { 4 } else { 3 });
        assert_eq!(packets[0], wire::a(OP, if success { vec![1] } else { vec![0, 0, 0] }));
        let list = packets.last().unwrap();
        assert_eq!((list.kind, list.id, list.body.len(), list.body[0]), (0, 1360, 191, 38));
        for (part, row) in list.body[1..].chunks_exact(5).enumerate() {
            assert_eq!(row, [0, part as u8, 50, 255, 255]);
        }
        for (packet, &head) in packets[1..packets.len() - 1].iter().zip([0u16, 48].iter()) {
            assert_eq!((packet.kind, packet.id, packet.body.len()), (0, 1361, 193));
            assert_eq!(wire::u16at(&packet.body, 0)?, head);
            assert_eq!(&packet.body[2..], &list.body);
        }
        Ok(())
    };
    let choose = |recent: &mut crate::replay::RecentRequests, session: &mut Session, at, success| -> anyhow::Result<()> {
        let id = session.selected.unwrap();
        let before = serde_json::to_vec(&app.db.get(id)?)?;
        let assets = app.assets(id)?;
        let (packets, facts) = crate::diagnostics::observe(|| recent.dispatch(&app, session, OP, 40, &REQUEST, at));
        check(&packets?, success)?;
        assert!(!facts.replayed);
        assert_eq!((facts.commits, facts.rollbacks, facts.transaction_failures), (0, 0, 0));
        assert_eq!(serde_json::to_vec(&app.db.get(id)?)?, before);
        assert_eq!(app.assets(id)?, assets);
        assert_eq!(session.switch_skill, success.then_some(48));
        Ok(())
    };
    choose(&mut recent, &mut s, 1, false)?;
    // 同版学习前置与目标技能使用真实 C29，不预先登记任何换装技能。
    if !original.skills.iter().any(|row| row.id == 44 && row.level > 0) {
        recent.dispatch(&app, &mut s, 29, 41, &[0, 1, 44, 0, 0, 1, 0], 2)?;
    }
    let learn = [0, 1, 48, 0, 0, 1, 0];
    assert_eq!(recent.dispatch(&app, &mut s, 29, 42, &learn, 2)?[0].body[0], 1);
    let learned = app.db.get(id)?;
    assert!(learned.skills.iter().any(|row| row.id == 48 && row.level == 1));
    let mut wrong_branch = learned.clone();
    wrong_branch.grow = 2;
    assert!(!wrong_branch.allows_switch_skill(&app.resources.catalog, 48));
    assert_eq!(s.switch_skill, None);
    choose(&mut recent, &mut s, 3, true)?;
    choose(&mut recent, &mut s, 4, true)?;

    for (index, value) in [(0, 0), (0, 49), (2, 37), (3, 49), (4, 0), (5, 0)] {
        let mut invalid = REQUEST;
        invalid[index] = value;
        assert!(recent.dispatch(&app, &mut s, OP, 40, &invalid, 4).is_err());
    }
    assert!(recent.dispatch(&app, &mut s, OP, 40, &REQUEST[..5], 4).is_err());
    let mut extra = REQUEST.to_vec();
    extra.push(0);
    assert!(recent.dispatch(&app, &mut s, OP, 40, &extra, 4).is_err());
    assert_eq!(s.switch_skill, Some(48));
    let mut wrong = s.clone();
    wrong.scene = crate::session::Scene::SoloSelection;
    check(&app.dispatch(&mut wrong, OP, &REQUEST, 4)?, true)?;
    assert_eq!(wrong.switch_skill, Some(48));
    assert!(app.dispatch(&mut wrong, 483, &[0, 1], 4)?.is_empty());
    wrong.role = Some(app.db.get(3)?.into());
    assert!(app.dispatch(&mut wrong, OP, &REQUEST, 4)?.is_empty());
    check_skill_state(&app, &s, &learned)?;

    // 重选清除旧连接绑定选择；其他分支不能使用同号技能的旧选择。
    recent.dispatch(&app, &mut s, 7, 47, &[], 5)?;
    assert_eq!(s.switch_skill, None);
    assert!(app.dispatch(&mut s, OP, &REQUEST, 5)?.is_empty());
    recent.dispatch(&app, &mut s, 4, 48, &2u16.to_le_bytes(), 5)?;
    assert!(app.dispatch(&mut s, OP, &REQUEST, 5)?.is_empty());
    recent.dispatch(&app, &mut s, 666, 49, &[], 5)?;
    choose(&mut recent, &mut s, 5, false)?;
    recent.dispatch(&app, &mut s, 7, 50, &[], 6)?;
    recent.dispatch(&app, &mut s, 4, 51, &1u16.to_le_bytes(), 6)?;
    recent.dispatch(&app, &mut s, 666, 52, &[], 6)?;
    assert_eq!(s.switch_skill, None);
    choose(&mut recent, &mut s, 6, true)?;

    // 退还及重置后清理失去资格的选择，原回复仍按各自技能协议返回。
    let unlearn = [0, 1, 48, 0, 1, 1, 0];
    recent.dispatch(&app, &mut s, 29, 43, &unlearn, 7)?;
    assert_eq!(s.switch_skill, None);
    choose(&mut recent, &mut s, 7, false)?;
    recent.dispatch(&app, &mut s, 29, 44, &learn, 8)?;
    choose(&mut recent, &mut s, 8, true)?;
    // 旧会话仍记录已学技能时，持久角色已失去该技能也不得继续选择。
    app.db.change(id, |role| { role.skills.retain(|row| row.id != 48); Ok(()) })?;
    assert!(s.role.as_ref().unwrap().skills.iter().any(|row| row.id == 48));
    choose(&mut recent, &mut s, 9, false)?;
    recent.dispatch(&app, &mut s, 29, 45, &learn, 10)?;
    choose(&mut recent, &mut s, 10, true)?;
    let reset = recent.dispatch(&app, &mut s, 483, 46, &[0, 1], 11)?;
    assert!(reset.contains(&wire::a(483, [1, 0, 1])));
    assert_eq!(s.switch_skill, None);
    choose(&mut recent, &mut s, 11, false)?;
    assert_eq!(app.assets(id)?, assets);
    Ok(())
}

fn set_hunter_discount_quest(app: &mut App) {
    let skills = &mut app.resources.catalog.jobs.get_mut(&16).unwrap().skills;
    for id in [94, 98, 101] {
        skills.get_mut(&id).unwrap().discount_quest = Some(22619);
    }
    app.db
        .set_skill_milestones(game::skills::discount_milestones(&app.resources.catalog));
}

#[test]
fn hunter_discount_import_uses_target_stage_and_committed_claims() -> anyhow::Result<()> {
    use game::quests::ProgressRepository;
    use resources::quests::quest_progress_id;
    use std::fs;

    let root = std::env::temp_dir().join(format!("s9-skill-import-{}", std::process::id()));
    fs::create_dir(&root)?;
    let catalog = root.join("catalog.json");
    let page = root.join("character-4-skills.json");
    let mut fixture = app();
    set_hunter_discount_quest(&mut fixture);
    fs::write(&catalog, serde_json::to_vec(&fixture.resources.catalog)?)?;
    let mut hunter = fixture.db.get(4)?;
    hunter.skills.clear();
    hunter.edit(&fixture.resources.catalog, 2, 1000, 20)?;
    let quest = quest_progress_id(22619);
    for claimed in [true, false] {
        let database = root.join(format!("{claimed}.sqlite"));
        let config = || crate::Config {
            database: database.clone(),
            catalog: Some(catalog.clone()),
            ..Default::default()
        };
        let initial = App::load(&config(), |_, _| Ok(vec![(hunter.clone(), None)]), false)?;
        initial.db.accept_quest(4, quest, None)?;
        initial.db.record_progress(4, quest, |progress| {
            progress.completed = 1;
            progress.claimed = claimed;
            Ok(())
        })?;
        let before = initial.db.get(4)?;
        assert_eq!(before.stage, 2);
        assert!(before.claimed_milestones.is_empty());
        drop(initial);

        let mut legacy = serde_json::json!({
            "Stage":3, "BonusSP":hunter.bonus_sp, "BonusTP":hunter.bonus_tp,
            "Pages":[{"Context":0, "Skills":[{"ID":98,"Level":2,"GrantedLevel":1,"Slot":11}]}]
        });
        let import = || App::import_legacy(config(), &root);
        if claimed {
            let original = fs::read(&database)?;
            legacy["BonusSP"] = i32::MIN.into();
            fs::write(&page, serde_json::to_vec(&legacy)?)?;
            assert!(import().is_err());
            assert_eq!(fs::read(&database)?, original);
            legacy["BonusSP"] = hunter.bonus_sp.into();
        }
        fs::write(&page, serde_json::to_vec(&legacy)?)?;
        assert_eq!(import()?, 1);
        assert_eq!(import()?, 0);
        let reopened = App::from_config(&config())?;
        let c = &reopened.resources.catalog;
        let role = reopened.db.get(4)?;
        assert_eq!(role.stage, 3);
        assert_eq!(role.claimed_milestones.contains(&quest), claimed);
        // 二觉时已赠送一级。旧页第二级才是按任务交付情况结算的已购等级。
        let learned = role.skills.iter().find(|r| r.id == 98).unwrap();
        assert_eq!((learned.slot, learned.floor, learned.level), (11, 1, 2));
        let free = role.skills.iter().find(|r| r.id == 101);
        assert_eq!(free.map(|r| (r.floor, r.level)), claimed.then_some((6, 6)));
        let remaining = if claimed { 955 } else { 920 };
        assert_eq!(role.points(c)?, (remaining, 20));
        let (mut session, town) = login(&reopened, 11, 0);
        assert!(town.contains(&wire::town::book(&role, c)?));
        let mut change = |body: &[u8]| -> anyhow::Result<_> {
            let reply = reopened.dispatch(&mut session, 29, body, 100)?;
            Ok((wire::u16at(&reply[0].body, 2)?, wire::u16at(&reply[0].body, 4)?))
        };
        assert_eq!(change(&[0, 1, 98, 0, 1, 1, 0])?, (1000, 20));
        assert_eq!(change(&[0, 1, 98, 0, 0, 1, 0])?, (remaining, 20));
        if !claimed {
            reopened.db.record_progress(4, quest, |progress| {
                progress.claimed = true;
                Ok(())
            })?;
            assert_eq!(change(&[0, 1, 94, 0, 0, 1, 0])?, (925, 20));
            let updated = reopened.db.get(4)?;
            assert!(updated.skills.iter().any(|r| r.id == 101 && r.floor == 6));
        }
        drop(reopened);
        fs::remove_file(database)?;
    }
    fs::remove_file(page)?;
    fs::remove_file(catalog)?;
    fs::remove_dir(root)?;
    Ok(())
}

#[test]
fn hunter_discount_requires_third_awakening_and_matching_claim() -> anyhow::Result<()> {
    use game::quests::ProgressRepository;
    use resources::quests::quest_progress_id;

    let mut app = app();
    set_hunter_discount_quest(&mut app);
    let catalog = &app.resources.catalog;
    let quest = quest_progress_id(22619);
    for (character, id) in [(3, quest), (4, quest_progress_id(22618))] {
        app.db.record_progress(character, id, |p| {
            p.claimed = true;
            Ok(())
        })?;
    }
    app.db.accept_quest(4, quest, None)?;
    app.db.record_progress(4, quest, |p| {
        p.completed = 1;
        Ok(())
    })?;

    let select = |stage| -> anyhow::Result<Session> {
        app.db.change(4, |r| {
            r.skills.clear();
            r.edit(catalog, stage, 1000, 20)
        })?;
        Ok(login(&app, 11, 3).0)
    };
    let change = |s: &mut Session, body: &[u8]| -> anyhow::Result<_> {
        let reply = dispatch(&app, s, 29, body);
        let ack = &reply[0].body;
        Ok((wire::u16at(ack, 2)?, wire::u16at(ack, 4)?))
    };
    let buy = [0, 2, 94, 0, 0, 1, 98, 0, 0, 1, 0];
    let refund = [0, 2, 94, 0, 1, 1, 98, 0, 1, 1, 0];
    let mut first = select(1)?;
    assert!(app.dispatch(&mut first, 29, &buy, 0).is_err());
    assert_eq!(app.db.get(4)?.points(catalog)?, (1000, 20));
    for stage in [2, 3] {
        let mut s = select(stage)?;
        assert_eq!(change(&mut s, &buy)?, (875, 20));
        assert!(!app.db.get(4)?.skills.iter().any(|r| r.id == 101));
        assert_eq!(change(&mut s, &refund)?, (1000, 20));
    }

    // 登录后才写入交付记录，验证学习事务读取当前角色的已交任务。
    let mut s = select(3)?;
    app.db.record_progress(4, quest, |p| {
        p.claimed = true;
        Ok(())
    })?;
    assert_eq!(change(&mut s, &buy)?, (925, 20));
    let paid = app.db.get(4)?;
    assert_eq!(paid.claimed_milestones, [quest]);
    let free = paid.skills.iter().find(|r| r.id == 101).unwrap();
    assert_eq!((free.floor, free.level), (6, 6));
    let (mut fresh, town) = login(&app, 11, 3);
    assert!(town.contains(&wire::town::book(&paid, catalog)?));
    let invalid = [0, 2, 94, 0, 1, 1, 101, 0, 1, 1, 0];
    assert!(app.dispatch(&mut fresh, 29, &invalid, 0).is_err());
    assert_eq!(app.db.get(4)?.skills, paid.skills);
    assert_eq!(change(&mut fresh, &refund)?, (1000, 20));
    assert_eq!(app.db.get(4)?.points(catalog)?, (1000, 20));

    app.db.change(4, |r| r.set_awakening(catalog, 2))?;
    let (mut lowered, _) = login(&app, 11, 3);
    assert_eq!(change(&mut lowered, &buy)?, (875, 20));
    assert!(!app.db.get(4)?.skills.iter().any(|r| r.id == 101));
    app.db.change(4, |r| r.edit(catalog, 3, 500, 20))?;
    let restored = app.db.get(4)?;
    assert_eq!(restored.points(catalog)?, (500, 20));
    assert!(restored.skills.iter().any(|r| r.id == 101 && r.floor == 6));
    Ok(())
}

#[test]
fn hunter_discount_preserves_grants_from_legacy_catalog() -> anyhow::Result<()> {
    let path = std::env::temp_dir().join(format!("hunter-discount-{}.sqlite", std::process::id()));
    let app = App::fixture(&path, None)?;
    let (mut s, _) = login(&app, 11, 3);
    let before = app.db.get(4)?;
    let points = before.points(&app.resources.catalog)?;
    let buy = dispatch(&app, &mut s, 29, &[0, 1, 98, 0, 0, 1, 0]);
    assert_eq!(wire::u16at(&buy[0].body, 2)?, points.0 - 45);
    drop(app);

    // 旧目录没有折扣任务号。换入带任务号的目录后，原赠予等级和槽位仍保留。
    let mut app = App::fixture(&path, None)?;
    set_hunter_discount_quest(&mut app);
    let catalog = &app.resources.catalog;
    let (mut fresh, town) = login(&app, 11, 3);
    let loaded = app.db.get(4)?;
    assert_eq!(loaded.points(catalog)?, (points.0 - 80, points.1));
    assert!(town.contains(&wire::town::book(&loaded, catalog)?));
    let refund = dispatch(&app, &mut fresh, 29, &[0, 1, 98, 0, 1, 1, 0]);
    assert_eq!(wire::u16at(&refund[0].body, 2)?, points.0);
    assert_eq!(app.db.get(4)?.skills, before.skills);
    drop(app);
    std::fs::remove_file(path)?;
    Ok(())
}

#[test]
fn hunter_discount_exhausted_legacy_balance_allows_only_recovery() -> anyhow::Result<()> {
    let mut app = app();
    app.db.change(4, |role| role.edit(&app.resources.catalog, 3, 135, 20))?;
    let (mut s, _) = login(&app, 11, 3);
    let buy = [0, 1, 98, 0, 0, 3, 0];
    assert_eq!(wire::u16at(&dispatch(&app, &mut s, 29, &buy)[0].body, 2)?, 0);
    let saved = app.db.get(4)?;

    set_hunter_discount_quest(&mut app);
    let (mut fresh, _) = login(&app, 11, 3);
    assert_eq!(app.db.get(4)?.points(&app.resources.catalog)?, (0, 20));
    assert!(app.dispatch(&mut fresh, 29, &buy, 0).is_err());
    assert_eq!(app.db.get(4)?.skills, saved.skills);
    for remaining in [0, 55, 135] {
        let refund = dispatch(&app, &mut fresh, 29, &[0, 1, 98, 0, 1, 1, 0]);
        assert_eq!(wire::u16at(&refund[0].body, 2)?, remaining);
    }
    assert_eq!(app.db.get(4)?.bonus_sp, saved.bonus_sp);
    // 没有任务资格，三次原价购买不能用历史兼容规则放行。
    assert!(app.dispatch(&mut fresh, 29, &buy, 0).is_err());
    assert_eq!(app.db.get(4)?.points(&app.resources.catalog)?, (135, 20));
    Ok(())
}

#[test]
fn management_awakening_matches_grants_and_preserves_stage_on_point_edit() -> anyhow::Result<()> {
    use crate::management::RoleEdit;

    let mut app = app();
    let edit = |stage, sp, tp| RoleEdit { id: 1, stage, sp, tp };
    let rows = app.roles()?;
    assert_eq!(rows[0].stages, [0]);
    assert_eq!(rows[1].stages, [0, 1, 2, 3]);
    assert!(app.edit_role(edit(1, 100, 10)).is_err());
    assert_eq!(app.db.get(1)?.stage, 0);

    // 基础分支只声明二觉。通用赠予不能把一觉变为可选阶段。
    let grants = &mut app.resources.catalog.jobs.get_mut(&0).unwrap().grants;
    let (_, _, skill, rank, level) = grants[0];
    grants.extend([(255, 1, skill, rank, level), (0, 2, skill, rank, level)]);
    app.edit_role(edit(2, 100, 10))?;
    let rows = app.roles()?;
    let role = &rows[0];
    assert_eq!(role.stages, [0, 2]);
    assert_eq!((role.stage, role.max_stage), (2, 2));
    assert!(app.edit_role(edit(1, 200, 20)).is_err());
    let before = app.db.get(1)?;
    assert_eq!(before.stage, 2);
    assert_eq!(before.points(&app.resources.catalog)?, (100, 10));
    app.edit_role(edit(role.stage, 150, 15))?;
    let after = app.db.get(1)?;
    assert_eq!(after.stage, 2);
    assert_eq!(after.skills, before.skills);
    assert_eq!(after.points(&app.resources.catalog)?, (150, 15));
    Ok(())
}

#[test]
fn gm_learning_rollback_and_reopen() {
    let app = app();
    let (mut s, _) = login(&app, 11, 4);
    app.edit_role(crate::management::RoleEdit {
        id: 5,
        stage: 3,
        sp: 500,
        tp: 13,
    })
    .unwrap();
    let v = dispatch(&app, &mut s, 29, &[0, 1, 109, 0, 0, 1, 0, 0]);
    assert_eq!(v[0].body[0], 1);
    assert_eq!(wire::u16at(&v[0].body, 2).unwrap(), 485);
    assert_eq!(wire::u16at(&v[0].body, 8).unwrap(), 109);
    let before = serde_json::to_vec(&app.db.get(5).unwrap()).unwrap();
    assert!(
        app.dispatch(&mut s, 29, &[0, 1, 109, 0, 0, 255, 0, 0], 0)
            .is_err()
    );
    assert_eq!(before, serde_json::to_vec(&app.db.get(5).unwrap()).unwrap());
    let v = dispatch(&app, &mut s, 29, &[0, 1, 109, 0, 1, 1, 0, 0]);
    assert_eq!(wire::u16at(&v[0].body, 2).unwrap(), 500);
    app.edit_role(crate::management::RoleEdit {
        id: 5,
        stage: 0,
        sp: 122,
        tp: 7,
    })
    .unwrap();
    let r = app.db.get(5).unwrap();
    assert_eq!(r.points(&app.resources.catalog).unwrap(), (122, 7));
    assert_eq!(r.stage, 0);
}
#[test]
fn skill_refresh_failure_rolls_back_learning() {
    let mut app = app();
    let (mut session, _) = login(&app, 11, 3);
    let original = app.db.get(4).unwrap();
    let request = [0, 1, 82, 0, 0, 1, 0];
    app.resources.catalog.experience = vec![0];
    assert!(app.dispatch(&mut session, 29, &request, 0).is_err());
    assert_eq!(app.db.get(4).unwrap().skills, original.skills);
    assert_eq!(session.role.as_ref().unwrap().skills, original.skills);

    app.resources.catalog.experience.clear();
    let reply = dispatch(&app, &mut session, 29, &request);
    assert_eq!(reply.iter().map(|p| p.id).collect::<Vec<_>>(), [29, 19]);
    assert_eq!(reply[1], wire::town::book(&app.db.get(4).unwrap(), &app.resources.catalog).unwrap());
}

#[test]
fn skill_retries_after_town_entry_commit_once() -> anyhow::Result<()> {
    let mut app = app();
    app.resources.catalog.experience = (0..110).map(|i| i * 100).collect();
    let catalog = &app.resources.catalog;
    let (mut session, _) = login(&app, 11, 3);
    let mut recent = crate::replay::RecentRequests::default();
    recent.dispatch(&app, &mut session, 7, 3, &[], 1)?;
    recent.dispatch(&app, &mut session, 4, 4, &[3, 0], 1)?;

    let before = app.db.get(4)?;
    let (sp, tp) = before.points(catalog)?;
    let mut expected = before.clone();
    expected.learn(catalog, &[(82, 1)])?;
    let from = u8::try_from(expected.skills.iter().find(|r| r.id == 82).unwrap().slot)?;
    let to = if from == 0 { 1 } else { 0 };
    let learn = [0, 1, 82, 0, 0, 1, 0];
    let shortcut = [0, from, to, 255, 255, 255, 255];
    assert!(recent.dispatch(&app, &mut session, 29, 5, &learn, 1)?.is_empty());
    assert!(recent.dispatch(&app, &mut session, 28, 6, &shortcut, 2)?.is_empty());
    assert_eq!(app.db.get(4)?.skills, before.skills);

    recent.dispatch(&app, &mut session, 666, 7, &[], 3)?;
    let learned = recent.dispatch(&app, &mut session, 29, 5, &learn, 4)?;
    assert_eq!(learned.iter().map(|p| p.id).collect::<Vec<_>>(), [29, 19, 37]);
    assert_eq!(app.db.get(4)?.skills, expected.skills);
    let moved = recent.dispatch(&app, &mut session, 28, 6, &shortcut, 5)?;
    assert_eq!(moved, [wire::a(28, [1, 0, from, to])]);
    let saved = app.db.get(4)?;
    assert_eq!(saved.skills.iter().find(|r| r.id == 82).unwrap().slot, u16::from(to));
    assert_eq!(saved.points(catalog)?, (sp - 50, tp));

    assert_eq!(recent.dispatch(&app, &mut session, 29, 5, &learn, 6)?, &learned[..1]);
    assert_eq!(recent.dispatch(&app, &mut session, 28, 6, &shortcut, 7)?, moved);
    let after = app.db.get(4)?;
    assert_eq!(after.skills, saved.skills);
    assert_eq!(after.points(catalog)?, (sp - 50, tp));
    assert_eq!(session.role.as_ref().unwrap().skills, saved.skills);
    Ok(())
}

#[test]
fn hunter_learning_requests() {
    let mut frames = Vec::new();
    for ids in [&[6u16, 7, 78, 80, 83, 85, 90, 91][..], &[82]] {
        let mut body = vec![0, ids.len() as u8];
        for id in ids {
            body.extend(id.to_le_bytes());
            body.extend([0, 1]); // raise one rank
        }
        body.push(0);
        frames.extend(request_frame(29, ids.len() as u16, &body));
    }
    let mut history = Cursor::new(frames);
    for (count, spent) in [(8, 195), (1, 50)] {
        let mut a = app();
        a.resources.catalog.experience = (0..110).map(|i| i * 100).collect();
        let (mut s, _) = login(&a, 11, 3);
        let (op, _, request) = wire::read_request(&mut history).unwrap();
        let original = a.db.get(4).unwrap();
        let catalog = &a.resources.catalog;
        let before = original.points(catalog).unwrap().0;
        let result = dispatch(&a, &mut s, op, &request);
        let learned = a.db.get(4).unwrap();
        assert_eq!(result.len(), 3);
        assert_eq!((result[0].kind, result[0].id), (1, 29));
        assert_eq!(result[1], wire::town::book(&learned, catalog).unwrap());
        assert_eq!((result[2].kind, result[2].id), (0, 37));
        let growth = &result[2].body;
        assert_eq!(growth[0], original.level);
        assert_eq!(&growth[1..9], &original.cumulative_experience(catalog).unwrap().to_le_bytes());
        assert_eq!(wire::u16at(growth, 13).unwrap(), before - spent);
        let total = catalog.sp[usize::from(original.level)] + original.bonus_sp;
        assert_eq!(i32::from(wire::u16at(growth, 15).unwrap()), total);
        let ack = &result[0].body;
        assert_eq!((ack[0], ack[6], ack.last()), (1, count, Some(&0)));
        assert_eq!(wire::u16at(ack, 2).unwrap(), before - spent);
        let target = if count == 1 {
            assert_eq!(wire::u16at(ack, 8).unwrap(), 82);
            let from = ack[7];
            let to = if from == 0 { 1 } else { 0 };
            let moved = dispatch(&a, &mut s, 28, &[0, from, to, 255, 255, 255, 255]);
            assert_eq!(moved, [wire::a(28, [1, 0, from, to])]);
            Some(to)
        } else {
            None
        };
        dispatch(&a, &mut s, 7, &[]);
        let (mut fresh, town) = login(&a, 11, 3);
        if let Some(to) = target {
            let role = a.db.get(4).unwrap();
            let skill = role.skills.iter().find(|row| row.id == 82).unwrap();
            assert_eq!((skill.level, skill.slot), (ack[10], u16::from(to)));
            assert!(town.contains(&wire::town::book(&role, &a.resources.catalog).unwrap()));
        }
        assert_eq!(
            a.db.get(4).unwrap().points(&a.resources.catalog).unwrap().0,
            before - spent
        );
        dispatch(&a, &mut fresh, 7, &[]);
    }
    assert_eq!(history.position(), history.get_ref().len() as u64);
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，首次转职覆盖已购技能并保留换槽结果"]
fn v50_first_job_grants_replace_paid_rank_after_shortcut_move() -> anyhow::Result<()> {
    use anyhow::Context;

    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Default::default()
    })?;
    let catalog = &app.resources.catalog;
    let id = app.db.role_at_slot(0)?.id;
    let points = app.db.change(id, |role| {
        let gap = catalog.experience[4] - role.cumulative_experience(catalog)?;
        role.gain_experience(catalog, gap)?;
        assert_eq!((role.job, role.grow, role.level), (0, 0, 5));
        role.points(catalog)
    })?;
    let (mut session, _) = login(&app, 11, 0);
    let skill = &catalog.jobs[&0].skills[&25];
    let price = u16::try_from(skill.price(1, false)?)?;
    assert!(price > 0);
    let bought = app.dispatch(&mut session, 29, &[0, 1, 25, 0, 0, 1, 0], 1)?;
    let ack = &bought[0].body;
    assert_eq!(wire::u16at(ack, 2)?, points.0 - price);
    assert_eq!((wire::u16at(ack, 8)?, ack[10]), (25, 1));
    let from = ack[7];
    let to = if from == 13 { 12 } else { 13 };
    let moved = app.dispatch(&mut session, 28, &[0, from, to, 255, 255, 255, 255], 2)?;
    assert_eq!(moved, [wire::a(28, [1, 0, from, to])]);
    let paid = app.db.get(id)?;
    let row = paid.skills.iter().find(|r| r.id == 25).unwrap();
    assert_eq!((row.floor, row.level, row.slot), (0, 1, u16::from(to)));
    assert_eq!(paid.points(catalog)?, (points.0 - price, points.1));

    let mut request = [0; 14];
    request[13] = 1;
    let changed = app.dispatch(&mut session, 1881, &request, 3)?;
    assert_eq!(changed.last(), Some(&wire::a(1881, [1])));
    let saved = app.db.get(id)?;
    assert_eq!((saved.grow, saved.stage, saved.level), (1, 0, 5));
    let row = saved.skills.iter().find(|r| r.id == 25).unwrap();
    assert_eq!((row.floor, row.level, row.slot), (1, 1, u16::from(to)));
    assert_eq!(saved.points(catalog)?, points);
    assert_eq!(session.role.as_deref().unwrap().skills, saved.skills);
    let book = wire::character::skill_book(&saved, catalog)?;
    assert!(changed.contains(&book));

    let (mut fresh, town) = login(&app, 11, 0);
    let loaded = fresh.role.as_deref().unwrap();
    assert_eq!((loaded.id, loaded.grow), (id, 1));
    assert_eq!(loaded.skills, saved.skills);
    assert_eq!(loaded.points(catalog)?, points);
    assert!(town.contains(&book));
    // 已赠的一级不可退还，角色等级也尚不足以学习第二级。
    assert!(skill.required + skill.step > i32::from(saved.level));
    for direction in [1, 0] {
        let body = [0, 1, 25, 0, direction, 1, 0];
        assert!(app.dispatch(&mut fresh, 29, &body, 4).is_err());
        let unchanged = app.db.get(id)?;
        assert_eq!(unchanged.skills, saved.skills);
        assert_eq!(unchanged.points(catalog)?, points);
        assert_eq!(fresh.role.as_deref().unwrap().skills, saved.skills);
    }
    Ok(())
}

#[test]
fn old_awakening_rank_is_saved_once_after_entry_succeeds() -> anyhow::Result<()> {
    let path = std::env::temp_dir().join(format!("s9-awakening-{}.sqlite", Session::serial()));
    let app = App::fixture(&path, None)?;
    let (mut session, _) = login(&app, 11, 1);
    dispatch(&app, &mut session, 7, &[]);
    let original = app.db.get(2)?;
    let old = app.db.change(2, |role| {
        let r = role.skills.iter_mut().find(|r| r.id == 57).unwrap();
        assert_eq!((r.floor, r.level), (13, 13));
        r.floor = 1;
        r.level = 1;
        Ok(role.skills.clone())
    })?;
    dispatch(&app, &mut session, 4, &[1, 0]);
    let sql = rusqlite::Connection::open(&path)?;
    let fail = "CREATE TRIGGER reject_rank AFTER UPDATE OF state ON characters
                BEGIN SELECT RAISE(ABORT,'rank rollback'); END;";
    sql.execute_batch(fail)?;
    // 其他频道沿用自身的入场及战局恢复事务。
    let (other, _) = login(&app, 91, 1);
    assert_eq!(other.role.as_ref().unwrap().skills, old);
    let error = app.dispatch(&mut session, 666, &[], 1).unwrap_err();
    assert!(format!("{error:#}").contains("rank rollback"));
    assert_eq!(session.role.as_ref().unwrap().skills, old);
    assert_eq!(app.db.get(2)?.skills, old);
    sql.execute_batch("DROP TRIGGER reject_rank")?;
    let town = app.dispatch(&mut session, 666, &[], 2)?;
    assert!(town.contains(&wire::character::skill_book(&original, &app.resources.catalog)?));
    assert_eq!(app.db.get(2)?.skills, original.skills);
    sql.execute_batch(fail)?;
    let (fresh, _) = login(&app, 11, 1);
    assert_eq!(fresh.role.as_ref().unwrap().skills, original.skills);
    drop(sql);
    drop(app);
    std::fs::remove_file(path)?;
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对缪斯一觉主动技能随等级成长并保留快捷栏"]
fn v50_muse_first_awakening_skill_grows_with_level() -> anyhow::Result<()> {
    use anyhow::Context;
    use game::quests::ProgressRepository;

    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into(),
        }),
        ..Default::default()
    })?;
    let catalog = &app.resources.catalog;
    let id = app.db.role_at_slot(1)?.id;
    let active = |role: &game::Role| {
        let row = role.skills.iter().find(|r| r.id == 57).unwrap();
        (row.floor, row.level, row.slot)
    };
    let slot = app.db.change(id, |role| {
        assert_eq!((role.job, role.grow), (16, 1));
        role.level = 54;
        role.skills.clear();
        role.set_awakening(catalog, 1)?;
        let (floor, rank, from) = active(role);
        assert_eq!((floor, rank), (1, 1));
        let to = if from == 13 { 12 } else { 13 };
        role.bind(catalog, from.try_into()?, to)?;
        let gap = catalog.experience[54] - role.cumulative_experience(catalog)?;
        role.gain_experience(catalog, gap)?;
        assert_eq!(role.level, 55);
        assert_eq!(active(role), (2, 2, u16::from(to)));
        Ok(u16::from(to))
    })?;
    for (level, stage, rank, count, points) in [
        (68, 1, 4, 13, (7110, 21)),
        (95, 2, 10, 14, (13320, 48)),
        (101, 3, 11, 16, (14970, 54)),
    ] {
        if stage == 3 {
            app.db.record_progress(id, resources::quests::quest_progress_id(22468), |p| {
                p.claimed = true;
                Ok(())
            })?;
        }
        app.db.change(id, |role| {
            role.level = level;
            role.experience = None;
            role.set_awakening(catalog, stage)
        })?;
        let saved = app.db.get(id)?;
        assert_eq!(active(&saved), (rank, rank, slot));
        assert_eq!(saved.skills.len(), count);
        assert!(saved.skills.iter().all(|r| r.level == r.floor));
        assert!(saved.skills.iter().any(|r| r.id == 56 && r.floor == 1));
        let second = saved.skills.iter().find(|r| r.id == 65);
        assert_eq!(second.map(|r| r.floor), (stage == 3).then_some(4));
        assert_eq!(saved.points(catalog)?, points);
        // 旧存档只有一觉首级。入城应补齐该行，不能重置其它赠予或移动快捷栏。
        app.db.change(id, |role| {
            let row = role.skills.iter_mut().find(|r| r.id == 57).unwrap();
            row.floor = 1;
            row.level = 1;
            Ok(())
        })?;
        let (mut s, town) = login(&app, 11, 1);
        assert!(town.contains(&wire::character::skill_book(&saved, catalog)?));
        assert_eq!(s.role.as_ref().unwrap().skills, saved.skills);
        assert_eq!(app.db.get(id)?.skills, saved.skills);
        for direction in [0, 1] {
            assert!(app.dispatch(&mut s, 29, &[0, 1, 57, 0, direction, 1, 0], 1).is_err());
            assert_eq!(app.db.get(id)?.skills, saved.skills);
        }
        // 在同一角色的三段觉醒分别学习 SP、TP 技能，重置后仍应保留刚核对的赠予和槽位。
        app.dispatch(&mut s, 29, &[0, 2, 56, 0, 0, 1, 210, 0, 0, 1, 0], 2)?;
        let (sp, tp) = app.db.get(id)?.points(catalog)?;
        assert!(sp < points.0 && tp < points.1);
        assert_eq!(app.dispatch(&mut s, 483, &[0, 1], 3)?, [
            wire::character::skill_book(&saved, catalog)?,
            wire::character::experience(&saved, catalog)?,
            wire::a(483, [1, 0, 1]),
        ]);
        check_skill_state(&app, &s, &saved)?;
    }
    Ok(())
}

fn check_skill_state(app: &App, s: &Session, expected: &game::Role) -> anyhow::Result<()> {
    let saved = app.db.get(expected.id)?;
    let catalog = &app.resources.catalog;
    for role in [&saved, s.role.as_deref().unwrap()] {
        assert_eq!(role.id, expected.id);
        assert_eq!(role.skills, expected.skills);
        assert_eq!((role.bonus_sp, role.bonus_tp), (expected.bonus_sp, expected.bonus_tp));
        assert_eq!(role.points(catalog)?, expected.points(catalog)?);
    }
    Ok(())
}

#[test]
fn skill_batch_learning_checks_the_whole_request_and_commits_once() -> anyhow::Result<()> {
    let mut app = app();
    app.resources.catalog.experience = (0..110).map(|i| i * 100).collect();
    let (mut s, _) = login(&app, 11, 3);
    let mut recent = crate::replay::RecentRequests::default();
    let before = app.db.get(4)?;
    let body = [0, 2, 6, 0, 0, 1, 82, 0, 0, 1, 1, 0];
    for (at, value) in [(6, 6), (9, 255), (8, 1)] {
        let mut invalid = body;
        invalid[at] = value;
        assert!(recent.dispatch(&app, &mut s, 29, 8, &invalid, 1).is_err());
        check_skill_state(&app, &s, &before)?;
    }

    let mut frame = Cursor::new(request_frame(29, 8, &body));
    let (op, seq, request) = wire::read_request(&mut frame)?;
    let level = usize::from(before.level);
    let available = i32::from(before.points(&app.resources.catalog)?.0);
    app.resources.catalog.sp[level] -= available;
    assert!(recent.dispatch(&app, &mut s, op, seq, &request, 2).is_err());
    check_skill_state(&app, &s, &before)?;
    app.resources.catalog.sp[level] += available;
    let experience = std::mem::replace(&mut app.resources.catalog.experience, vec![0]);
    assert!(recent.dispatch(&app, &mut s, op, seq, &request, 2).is_err());
    check_skill_state(&app, &s, &before)?;
    app.resources.catalog.experience = experience;
    let catalog = &app.resources.catalog;
    let mut expected = before.clone();
    expected.learn(catalog, &[(6, 1), (82, 1)])?;
    let reply = recent.dispatch(&app, &mut s, op, seq, &request, 3)?;
    assert_eq!(reply.iter().map(|p| p.id).collect::<Vec<_>>(), [29, 19, 37]);
    assert_eq!(reply[1], wire::town::book(&expected, catalog)?);
    let ack = &reply[0].body;
    assert_eq!((ack[0], ack[6], ack.len(), ack.last()), (1, 2, 18, Some(&1)));
    assert_eq!((wire::u16at(ack, 2)?, wire::u16at(ack, 4)?), expected.points(catalog)?);
    for (offset, id) in [(7, 6), (12, 82)] {
        let row = expected.skills.iter().find(|row| row.id == id).unwrap();
        assert_eq!((ack[offset] as u16, wire::u16at(ack, offset + 1)?, ack[offset + 3]), (row.slot, id, row.level));
    }
    assert_eq!(recent.dispatch(&app, &mut s, op, seq, &request, 4)?, &reply[..1]);
    check_skill_state(&app, &s, &expected)?;
    app.dispatch(&mut s, 7, &[], 5)?;
    let (fresh, town) = login(&app, 11, 3);
    check_skill_state(&app, &fresh, &expected)?;
    assert!(town.contains(&reply[1]));
    Ok(())
}

#[test]
fn skill_reset_preserves_grants_and_protects_later_learning() -> anyhow::Result<()> {
    let mut app = app();
    app.resources.catalog.experience = (0..110).map(|n| n * 100).collect();
    let catalog = &app.resources.catalog;
    app.db.change(2, |role| {
        role.bonus_sp = 37;
        role.bonus_tp = 2;
        Ok(())
    })?;
    let (mut s, _) = login(&app, 11, 1);
    let from = s.role.as_ref().unwrap().skills.iter().find(|r| r.id == 61).unwrap().slot;
    let shortcut = [0, from.try_into()?, 130, 255, 255, 255, 255];
    let mut recent = crate::replay::RecentRequests::default();
    recent.dispatch(&app, &mut s, 28, 8, &shortcut, 1)?;
    let base = app.db.get(2)?;
    assert!(base.skills.iter().any(|r| (r.id, r.floor, r.slot) == (61, 1, 130)));
    assert!(base.skills.iter().any(|r| r.id == 57 && r.floor == 13));
    let (sp, tp) = base.points(catalog)?;
    let learn = [0, 2, 61, 0, 0, 1, 210, 0, 0, 1, 0];
    recent.dispatch(&app, &mut s, 29, 9, &learn, 2)?;
    let paid = app.db.get(2)?;
    assert_eq!(paid.points(catalog)?, (sp - 45, tp - 1));
    let reply = |role: &game::Role| -> anyhow::Result<_> {
        Ok([
            wire::character::skill_book(role, catalog)?,
            wire::character::experience(role, catalog)?,
            wire::a(483, [1, 0, 1]),
        ])
    };
    // 第二次已无可退等级，仍须刷新。随后重新学习，旧请求只能复述确认。
    for seq in [10, 11] {
        assert_eq!(recent.dispatch(&app, &mut s, 483, seq, &[0, 1], 3)?, reply(&base)?);
        check_skill_state(&app, &s, &base)?;
    }
    recent.dispatch(&app, &mut s, 29, 12, &learn, 4)?;
    // 被忽略的请求未改变账号状态，不能清空已成功的重置记录。
    assert!(recent.dispatch(&app, &mut s, 1, 13, &[], 4)?.is_empty());
    assert_eq!(recent.dispatch(&app, &mut s, 483, 11, &[0, 1], 5)?, [wire::a(483, [1, 0, 1])]);
    assert!(recent.dispatch(&app, &mut s, 28, 8, &shortcut, 5)?.is_empty());
    assert!(recent.dispatch(&app, &mut s, 29, 9, &learn, 5)?.is_empty());
    check_skill_state(&app, &s, &paid)?;

    let other = app.db.get(4)?;
    for (slot, seq, original) in [(1u16, 20, &base), (3, 21, &other)] {
        let now = u64::from(seq);
        recent.dispatch(&app, &mut s, 7, 13, &[], now)?;
        recent.dispatch(&app, &mut s, 4, 14, &slot.to_le_bytes(), now)?;
        recent.dispatch(&app, &mut s, 666, 15, &[], now)?;
        if slot == 3 {
            recent.dispatch(&app, &mut s, 29, 16, &[0, 1, 82, 0, 0, 1, 0], now)?;
        }
        let learned = app.db.get(original.id)?;
        assert_ne!(learned.skills, original.skills);
        assert!(recent.dispatch(&app, &mut s, 483, 10, &[0, 1], now)?.is_empty());
        assert!(recent.dispatch(&app, &mut s, 29, 9, &learn, now)?.is_empty());
        check_skill_state(&app, &s, &learned)?;
        assert_eq!(recent.dispatch(&app, &mut s, 483, seq, &[0, 1], now)?, reply(original)?);
        check_skill_state(&app, &s, original)?;
    }
    recent.dispatch(&app, &mut s, 3, 22, &[], 22)?;
    let (mut fresh, _) = login(&app, 11, 3);
    assert_eq!(recent.dispatch(&app, &mut fresh, 483, 10, &[0, 1], 23)?, reply(&other)?);
    Ok(())
}

#[test]
fn skill_reset_after_reselection_ignores_prior_learning_and_moves() -> anyhow::Result<()> {
    let mut app = app();
    app.resources.catalog.experience = (0..110).map(|n| n * 100).collect();
    let (mut s, _) = login(&app, 11, 3);
    let mut recent = crate::replay::RecentRequests::default();
    let base = app.db.get(4)?;
    let learn = [0, 1, 82, 0, 0, 1, 0];
    let reply = recent.dispatch(&app, &mut s, 29, 1, &learn, 1)?;
    let from = reply[0].body[7];
    let to = if from == 0 { 1 } else { 0 };
    let shortcut = [0, from, to, 255, 255, 255, 255];
    recent.dispatch(&app, &mut s, 28, 2, &shortcut, 2)?;
    for (slot, seq) in [(3u16, 3), (1, 10)] {
        recent.dispatch(&app, &mut s, 7, seq, &[], 3)?;
        recent.dispatch(&app, &mut s, 4, seq + 1, &slot.to_le_bytes(), 4)?;
        recent.dispatch(&app, &mut s, 666, seq + 2, &[], 5)?;
        recent.dispatch(&app, &mut s, 483, seq + 3, &[0, 1], 6)?;
        let current = app.db.get(slot + 1)?;
        if slot == 3 {
            assert_eq!(current.points(&app.resources.catalog)?, base.points(&app.resources.catalog)?);
            assert!(!current.skills.iter().any(|row| row.id == 82));
        }
        assert!(recent.dispatch(&app, &mut s, 29, 1, &learn, 7)?.is_empty());
        assert!(recent.dispatch(&app, &mut s, 28, 2, &shortcut, 8)?.is_empty());
        check_skill_state(&app, &s, &current)?;
        if slot == 3 {
            assert_eq!(recent.dispatch(&app, &mut s, 29, seq + 4, &learn, 9)?[0].id, 29);
            assert!(app.db.get(4)?.skills.iter().any(|row| row.id == 82));
        }
    }
    Ok(())
}

#[test]
fn skill_reset_rejects_invalid_requests_and_rolls_back_failed_refresh() -> anyhow::Result<()> {
    let path = std::env::temp_dir().join(format!("s9-reset-{}.sqlite", Session::serial()));
    let mut app = App::fixture(&path, None)?;
    let (mut s, _) = login(&app, 11, 3);
    let base = app.db.get(4)?;
    let mut recent = crate::replay::RecentRequests::default();
    let learn = [0, 1, 82, 0, 0, 1, 0];
    let learned = recent.dispatch(&app, &mut s, 29, 1, &learn, 1)?;
    let paid = app.db.get(4)?;
    assert_ne!(paid.skills, base.skills);
    for body in [&[][..], &[0], &[0, 1, 0], &[1, 1], &[0, 0], &[0, 2]] {
        assert!(recent.dispatch(&app, &mut s, 483, 2, body, 2).is_err());
        check_skill_state(&app, &s, &paid)?;
    }
    assert_eq!(recent.dispatch(&app, &mut s, 29, 1, &learn, 2)?, &learned[..1]);
    let (mut other, _) = login(&app, 91, 3);
    assert!(app.dispatch(&mut other, 483, &[0, 1], 3)?.is_empty());
    check_skill_state(&app, &other, &paid)?;
    app.dispatch(&mut s, 15, &5000u32.to_le_bytes(), 3)?;
    assert_eq!(s.scene, crate::session::Scene::Gate);
    assert!(app.dispatch(&mut s, 483, &[0, 1], 3)?.is_empty());
    check_skill_state(&app, &s, &paid)?;
    app.dispatch(&mut s, 42, &[], 3)?;
    recent.dispatch(&app, &mut s, 7, 1, &[], 4)?;
    recent.dispatch(&app, &mut s, 4, 2, &[3, 0], 4)?;
    assert!(recent.dispatch(&app, &mut s, 483, 3, &[0, 1], 4)?.is_empty());
    check_skill_state(&app, &s, &paid)?;
    recent.dispatch(&app, &mut s, 666, 4, &[], 5)?;
    app.resources.catalog.experience = vec![0];
    assert!(recent.dispatch(&app, &mut s, 483, 3, &[0, 1], 6).is_err());
    check_skill_state(&app, &s, &paid)?;
    app.resources.catalog.experience = (0..110).map(|n| n * 100).collect();
    let sql = rusqlite::Connection::open(&path)?;
    sql.execute_batch("CREATE TRIGGER reject_reset AFTER UPDATE OF state ON characters
                       BEGIN SELECT RAISE(ABORT,'reset rollback'); END;")?;
    let err = recent.dispatch(&app, &mut s, 483, 3, &[0, 1], 7).unwrap_err();
    assert!(format!("{err:#}").contains("reset rollback"));
    check_skill_state(&app, &s, &paid)?;
    sql.execute_batch("DROP TRIGGER reject_reset")?;
    drop(sql);
    let retry = recent.dispatch(&app, &mut s, 483, 3, &[0, 1], 8)?;
    assert_eq!(retry.last(), Some(&wire::a(483, [1, 0, 1])));
    check_skill_state(&app, &s, &base)?;
    drop(app);
    let reopened = App::fixture(&path, None)?;
    let (fresh, _) = login(&reopened, 11, 3);
    check_skill_state(&reopened, &fresh, &base)?;
    drop(reopened);
    std::fs::remove_file(path)?;
    Ok(())
}

#[test]
fn skill_shortcut_refresh_reads_the_current_page_after_reset_and_learning() -> anyhow::Result<()> {
    use game::inventory::AssetRepository;

    let mut app = app();
    app.resources.catalog.experience = (0..110).map(|n| n * 100).collect();
    let (mut s, _) = login(&app, 11, 3);
    let mut recent = crate::replay::RecentRequests::default();
    let base = app.db.get(4)?;
    let learn = [0, 1, 82, 0, 0, 1, 0];
    recent.dispatch(&app, &mut s, 29, 1, &learn, 1)?;
    assert_ne!(app.db.get(4)?.skills, base.skills);
    recent.dispatch(&app, &mut s, 483, 2, &[0, 1], 2)?;
    check_skill_state(&app, &s, &base)?;
    let learned = recent.dispatch(&app, &mut s, 29, 3, &learn, 3)?;
    let paid = app.db.get(4)?;
    let assets = app.db.assets(4)?;
    let body = [0; 28];
    let result = |role: &game::Role| -> anyhow::Result<_> {
        Ok([
            wire::character::skill_book(role, &app.resources.catalog)?,
            wire::a(778, [1, 0, 0, 0, 0]),
        ])
    };
    let (reply, writes) = store::observe_writes(|| recent.dispatch(&app, &mut s, 778, 4, &body, 4));
    assert_eq!(reply?, result(&paid)?);
    assert_eq!(writes.commits, 0);
    assert_eq!(learned[1], result(&paid)?[0]);
    let (reply, writes) = store::observe_writes(|| recent.dispatch(&app, &mut s, 778, 4, &body, 5));
    assert_eq!(reply?, result(&paid)?);
    assert_eq!(writes.commits, 0);
    check_skill_state(&app, &s, &paid)?;

    let from = learned[0].body[7];
    let to = if from == 0 { 1 } else { 0 };
    recent.dispatch(&app, &mut s, 28, 5, &[0, from, to, 255, 255, 255, 255], 6)?;
    let moved = app.db.get(4)?;
    assert_ne!(moved.skills, paid.skills);
    // 用旧的连接缓存模拟同一角色的技能页过时，仍应读取当前持久状态。
    s.role = Some(paid.into());
    let (reply, writes) = store::observe_writes(|| recent.dispatch(&app, &mut s, 778, 4, &body, 7));
    assert_eq!(reply?, result(&moved)?);
    assert_eq!(writes.commits, 0);
    check_skill_state(&app, &s, &moved)?;
    assert_eq!(app.db.assets(4)?, assets);

    recent.dispatch(&app, &mut s, 7, 6, &[], 8)?;
    recent.dispatch(&app, &mut s, 4, 7, &[3, 0], 8)?;
    let town = recent.dispatch(&app, &mut s, 666, 8, &[], 8)?;
    assert!(town.contains(&result(&moved)?[0]));
    assert_eq!(recent.dispatch(&app, &mut s, 778, 4, &body, 9)?, result(&moved)?);
    check_skill_state(&app, &s, &moved)?;
    Ok(())
}

#[test]
fn skill_shortcut_refresh_rejects_unbound_scenes_shapes_and_unavailable_skill_pages() -> anyhow::Result<()> {
    use game::inventory::AssetRepository;

    let mut app = app();
    let (mut s, _) = login(&app, 11, 3);
    let mut recent = crate::replay::RecentRequests::default();
    let before = app.db.get(4)?;
    let assets = app.db.assets(4)?;
    let body = [0; 28];
    let mut unknown = body;
    unknown[26] = 1;
    for invalid in [&body[..27], &unknown[..]] {
        let (reply, writes) = store::observe_writes(|| recent.dispatch(&app, &mut s, 778, 1, invalid, 1));
        assert!(reply.is_err());
        assert_eq!(writes.commits, 0);
        check_skill_state(&app, &s, &before)?;
    }
    let mut unauthenticated = Session::new(11, 33102);
    assert!(app.dispatch(&mut unauthenticated, 778, &body, 2)?.is_empty());
    let expected = [wire::character::skill_book(&before, &app.resources.catalog)?, wire::a(778, [1, 0, 0, 0, 0])];
    let (mut other_channel, _) = login(&app, 91, 3);
    assert_eq!(app.dispatch(&mut other_channel, 778, &body, 2)?, expected);
    assert!(app.dispatch(&mut other_channel, 483, &[0, 1], 2)?.is_empty());
    check_skill_state(&app, &other_channel, &before)?;
    let binding = s.role.clone();
    s.role = Some(app.db.get(2)?.into());
    assert!(app.dispatch(&mut s, 778, &body, 2)?.is_empty());
    s.role = binding;
    s.tutorial_skip = Some(1);
    assert_eq!(app.dispatch(&mut s, 778, &body, 2)?, expected);
    s.tutorial_skip = None;
    s.scene = crate::session::Scene::Selection;
    assert!(app.dispatch(&mut s, 778, &body, 2)?.is_empty());
    for scene in [crate::session::Scene::Gate, crate::session::Scene::Training] {
        s.scene = scene;
        assert_eq!(app.dispatch(&mut s, 778, &body, 2)?, expected);
        assert!(app.dispatch(&mut s, 483, &[0, 1], 2)?.is_empty());
    }
    s.scene = crate::session::Scene::Town;
    check_skill_state(&app, &s, &before)?;

    let skill = before.skills[0].id;
    let career = app.resources.catalog.jobs.get_mut(&before.job).unwrap();
    let definition = career.skills.remove(&skill).unwrap();
    let (reply, writes) = store::observe_writes(|| recent.dispatch(&app, &mut s, 778, 1, &body, 3));
    assert!(reply.is_err());
    assert_eq!(writes.commits, 0);
    app.resources.catalog.jobs.get_mut(&before.job).unwrap().skills.insert(skill, definition);
    check_skill_state(&app, &s, &before)?;
    let (reply, writes) = store::observe_writes(|| recent.dispatch(&app, &mut s, 778, 1, &body, 4));
    assert_eq!(reply?, [wire::character::skill_book(&before, &app.resources.catalog)?, wire::a(778, [1, 0, 0, 0, 0])]);
    assert_eq!(writes.commits, 0);
    check_skill_state(&app, &s, &before)?;
    assert_eq!(app.db.assets(4)?, assets);
    Ok(())
}

#[test]
fn muse_skill_guide_is_independent_of_learning_and_current_switch_selection() -> anyhow::Result<()> {
    let mut app = app();
    app.resources.catalog.experience = (0..110).map(|n| n * 100).collect();
    let skills = &mut app.resources.catalog.jobs.get_mut(&16).unwrap().skills;
    for id in [45, 54] {
        skills.get_mut(&id).unwrap().offer_skill_guide = true;
    }
    let id = app.db.role_at_slot(1)?.id;
    let catalog = &app.resources.catalog;
    let before = app.db.change(id, |r| {
        r.stage = 0;
        r.level = 50;
        r.skills.clear();
        r.refresh(catalog, false)?;
        Ok(r.clone())
    })?;
    let template = &mut app.wire.characters[usize::from(id - 1)];
    for rows in [&mut template.select, &mut template.town] {
        rows.extend([wire::n(1485, [9]), wire::n(1485, [8]), wire::a(1485, [7])]);
    }
    let (mut s, _) = login(&app, 11, 1);
    let assets = app.assets(id)?;
    let change = wire::settings::OFFER_SKILL_GUIDE_CHANGE;
    assert!(app.dispatch(&mut s, change, &[1, 0, 54, 0, 1], 1)?.is_empty());
    let saved = app.db.get(id)?;
    assert_eq!(before.skills, saved.skills);
    assert_eq!(before.points(catalog)?, saved.points(catalog)?);
    let learn = |session: &mut Session| -> anyhow::Result<()> {
        for skill in [44, 48] {
            if !app.db.get(id)?.skills.iter().any(|row| row.id == u16::from(skill) && row.level > 0) {
                let replies = app.dispatch(session, 29, &[0, 1, skill, 0, 0, 1, 0], 2)?;
                assert_eq!(replies[0].body[0], 1);
            }
        }
        let packets = app.dispatch(session, 1421, &[48, 0, 38, 50, 255, 255], 3)?;
        assert_eq!(packets[0], wire::a(1421, [1]));
        assert_eq!(session.switch_skill, Some(48));
        Ok(())
    };
    let refresh = |session: &mut Session| -> anyhow::Result<()> {
        let (reply, writes) = store::observe_writes(|| app.dispatch(session, 778, &[0; 28], 4));
        assert_eq!(writes.commits, 0);
        assert_eq!(reply?, [
            wire::character::skill_book(&app.db.get(id)?, catalog)?,
            wire::a(778, [1, 0, 0, 0, 0]),
        ]);
        Ok(())
    };
    learn(&mut s)?;
    refresh(&mut s)?;
    assert_eq!(s.switch_skill, Some(48));
    // 另一处已提交的重置使连接上的技能页过时。
    let mut next = s.clone();
    let mut old = s.clone();
    app.dispatch(&mut next, 483, &[0, 1], 5)?;
    assert_eq!(next.switch_skill, None);
    refresh(&mut s)?;
    assert_eq!(s.switch_skill, None);
    assert!(app.dispatch(&mut old, change, &[1, 0, 45, 0, 2], 6)?.is_empty());
    assert_eq!(old.switch_skill, None);
    learn(&mut old)?;
    app.dispatch(&mut old, 7, &[], 7)?;
    assert_eq!(old.switch_skill, None);
    let select = app.dispatch(&mut old, 4, &[1, 0], 8)?;
    assert!(!select.iter().any(|p| (p.kind, p.id) == (0, 1485)));
    let town = app.dispatch(&mut old, 666, &[], 9)?;
    assert_eq!(town.iter().filter(|p| (p.kind, p.id) == (0, 1485)).count(), 1);
    assert!(town.contains(&wire::n(1485, [2, 45, 0, 5, 54, 0, 5])));
    assert!(town.contains(&wire::a(1485, [7])));
    assert_eq!(old.switch_skill, None);
    assert_eq!(assets, app.assets(id)?);
    Ok(())
}
