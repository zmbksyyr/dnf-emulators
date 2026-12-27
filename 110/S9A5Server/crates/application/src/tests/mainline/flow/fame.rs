use super::*;
use resources::quests::quest_progress_id;

fn archer_before(quest: u16) -> Result<(App, u16, u16)> {
    let config = Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    };
    assert!(!config.features.debug_epic_fame_top_up);
    let app = App::fixture_from_config(&config)?;
    assert!(!app.debug_epic_fame_top_up && !app.debug_epic_level_top_up);

    let mut creation = Session::new(11, 33102);
    app.dispatch(&mut creation, 1, b"\x05\0\0\x0010001", 1)?;
    let mut request = vec![16];
    request.extend(b"\x07\0\0\0SeonBow");
    request.extend([0, 0, 0, 0, 255, 0, 1, 0, 0, 0, 0]);
    let created = app.dispatch(&mut creation, wire::character::CREATE, &request, 1)?;
    let slot = wire::u16at(&created[0].body, 1)?;
    let role = app.db.role_at_slot(slot)?;
    assert!(role.created && (role.job, role.grow) == (16, 1));
    let id = role.id;

    // 预置神界入口附近的等级、觉醒和前置历史，保留建角实发装备。
    app.db.change(id, |role| {
        role.pending_tutorial = None;
        role.level = 110;
        role.experience = None;
        role.set_awakening(&app.resources.catalog, 3)
    })?;
    let cat = &app.resources.quests.native_quests;
    for prior in sweep::prior(cat, quest, role.job, role.grow) {
        app.db
            .record_progress(id, quest_progress_id(prior), |state| {
                state.claimed = true;
                Ok(())
            })?;
    }
    Ok((app, slot, id))
}

fn enter(app: &App, slot: u16, id: u16) -> Result<(Session, Vec<wire::Packet>)> {
    let mut s = Session::new(11, 33102);
    app.dispatch(&mut s, 1, b"\x05\0\0\x0010001", 1)?;
    app.dispatch(&mut s, 8, &[], 1)?;
    app.dispatch(&mut s, 4, &slot.to_le_bytes(), 1)?;
    let packets = app.dispatch(&mut s, 666, &[], 1)?;
    assert_eq!(s.selected, Some(id));
    Ok((s, packets))
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对穿脱称号与移动快捷栏纹章后的任务书"]
fn v50_equipment_fame_refreshes_available_quests_on_crossing() -> Result<()> {
    let next = 21290;
    let (mut app, slot, id) = archer_before(next)?;
    let cat = &app.resources.quests.native_quests;
    let required = cat.get(next).context("缺少神界主线")?.minimum_fame;
    let role = app.db.get(id)?;
    let original = app.db.assets(id)?;
    let base = role.fame(
        &app.resources.catalog,
        &app.resources.items,
        original.fame_equipment(),
    );
    assert!(base + 1 < required);

    // 两件合成物品合计恰好达到资源门槛，先穿哪一件都不足以接取。
    let title = 1_930_012_001u32;
    let charm = 1_930_012_002u32;
    app.resources
        .items
        .append_debug_items(&serde_json::to_vec(&json!([
            {"template":title,"name":"Title","max_stack":1,"equipment_slot":1,
             "fame":required - base - 1,"client_equipment":{"template":title,"durability":25}},
            {"template":charm,"name":"Charm","max_stack":1,"charm":true,
             "fame":1,"client_equipment":{"template":charm,"durability":50}}
        ]))?)?;
    let bag = app.db.edit_assets(id, original.revision, |assets, _| {
        for template in [title, charm] {
            assets.grant(
                app.resources.items.get(template)?,
                1,
                serde_json::Value::Null,
            )?;
        }
        Ok(())
    })?;
    let movement = |template: u32, list: u8, to: u8, remove: bool| {
        let from = bag.items.iter().find(|i| i.template == template).unwrap();
        let mut body = [0; 28];
        body[1..3].copy_from_slice(
            &wire::inventory::client_bag_slot(from)
                .unwrap()
                .to_le_bytes(),
        );
        let offset = if remove { 14 } else { 3 };
        body[offset..offset + 4].copy_from_slice(&template.to_le_bytes());
        body[11] = list;
        body[12] = to;
        body[22..26].fill(255);
        body
    };
    let wear = movement(title, 3, 13, false);
    let mount = movement(charm, 0, 3, false);
    let (mut s, _) = enter(&app, slot, id)?;
    assert!(
        app.dispatch(&mut s, 19, &movement(charm, 3, 13, false), 1)
            .is_err()
    );
    assert_eq!(app.db.assets(id)?, bag);

    let below = app.dispatch(&mut s, 19, &wear, 2)?;
    assert!(below.contains(&wire::character::fame(id, required - 1)));
    assert!(!below.iter().any(|p| p.kind == 0 && p.id == 21));
    let before = app.db.assets(id)?;
    let mut recent = crate::replay::RecentRequests::default();
    // 在跨门槛的回包预检中注入缺失定义，移动与资产版本必须一起回滚。
    app.resources.quests.client_quests.push(u32::MAX);
    assert!(recent.dispatch(&app, &mut s, 19, 3, &mount, 3).is_err());
    assert_eq!(app.db.assets(id)?, before);
    assert_eq!(app.resources.quests.client_quests.pop(), Some(u32::MAX));
    assert!(command(&app, &mut s, 31, next, &[]).is_err());

    let check = |packets: &[wire::Packet], fame: u32, visible: bool| -> Result<()> {
        let actual = app.db.assets(id)?;
        let offers = app.available_quests(&role, &app.character_quests(&role)?, Some(&actual))?;
        assert_eq!(offers.contains(&next), visible);
        let expected = quests::available(role.level, &offers)?;
        let at = packets
            .iter()
            .position(|p| *p == wire::character::fame(id, fame))
            .unwrap();
        assert_eq!(
            packets.iter().filter(|p| p.kind == 0 && p.id == 21).count(),
            1
        );
        assert!(packets[at + 1..].contains(&expected));
        Ok(())
    };
    let reached = recent.dispatch(&app, &mut s, 19, 3, &mount, 4)?;
    check(&reached, required, true)?;
    let saved = app.db.assets(id)?;
    let retry = recent.dispatch(&app, &mut s, 19, 3, &mount, 5)?;
    assert!(retry.contains(&wire::character::fame(id, required)));
    assert_eq!(app.db.assets(id)?, saved);
    let removed = app.dispatch(&mut s, 19, &movement(title, 3, 13, true), 6)?;
    check(&removed, base + 1, false)?;
    assert!(command(&app, &mut s, 31, next, &[]).is_err());
    let restored = app.dispatch(&mut s, 19, &wear, 7)?;
    check(&restored, required, true)?;
    let offers = restored.iter().find(|p| p.kind == 0 && p.id == 21).unwrap();
    let (mut s, rejoined) = enter(&app, slot, id)?;
    assert!(rejoined.contains(offers));
    command(&app, &mut s, 31, next, &[])?;
    let active = app.dispatch(&mut s, 19, &movement(charm, 0, 3, true), 8)?;
    assert!(!active.iter().any(|p| p.kind == 0 && p.id == 21));
    assert!(app.db.progress(id, quest_progress_id(next))?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，验证新角色进入神界主线的临时名望"]
fn v50_debug_epic_fame_top_up_survives_rejoin_without_changing_gear() -> Result<()> {
    let (mut app, slot, id) = archer_before(21092)?;
    let cat = &app.resources.quests.native_quests;
    let next = 21290;
    let quest = cat.get(next).context("缺少神界主线")?;
    let required = quest.minimum_fame;
    let target = quest.progress.target;
    app.debug_epic_fame_top_up = true;
    let (mut s, _) = enter(&app, slot, id)?;
    assert_eq!(s.epic_fame_floor, 0);
    command(&app, &mut s, 31, 21092, &[])?;
    let objective = &cat.scripts()[&21092].objective;
    s.loc = Location::new(
        objective[0].try_into()?,
        objective[1].try_into()?,
        objective[2].try_into()?,
        objective[3].try_into()?,
    );
    command(&app, &mut s, 33, 21092, &[0; 5])?;
    let mut claim = 34u16.to_le_bytes().to_vec();
    claim.extend(21092u16.to_le_bytes());
    claim.extend([255, 255, 1, 0, 255, 255]);
    let packets = app.dispatch(&mut s, 34, &claim, 101)?;
    let updated = packets
        .iter()
        .position(|p| *p == wire::character::fame(id, required));
    let offers = packets.iter().position(|p| p.kind == 0 && p.id == 21);
    assert!(updated.zip(offers).is_some_and(|(f, q)| f < q));
    assert_eq!(s.epic_fame_floor, required);
    let saved = app.db.get(id)?;
    let gear = app.db.assets(id)?;
    let actual = saved.fame(
        &app.resources.catalog,
        &app.resources.items,
        gear.fame_equipment(),
    );
    assert!(actual < required);
    let actors = app.equipment_actors(&s, &gear, actual)?;
    assert!(actors.contains(&wire::character::fame(id, required)));
    for actor in actors.iter().filter(|p| p.kind == 0 && p.id == 2) {
        let mut expected = actor.clone();
        wire::character::project_fame(&mut expected, required)?;
        assert_eq!(actor, &expected);
    }
    assert!(
        app.equipment_actors(&s, &gear, required + 1)?
            .contains(&wire::character::fame(id, required + 1))
    );

    let check = |app: &App, expected: u32, offered: bool| -> Result<_> {
        let (s, packets) = enter(app, slot, id)?;
        let role = app.db.get(id)?;
        let state = app.character_quests(&role)?;
        let offers = app.available_quests(&role, &state, Some(&gear))?;
        assert_eq!(offers.contains(&next), offered);
        assert!(packets.contains(&quests::available(role.level, &offers)?));
        assert!(packets.contains(&wire::character::fame(id, expected)));
        assert_eq!(app.db.assets(id)?, gear);
        assert_eq!(json!(role), json!(saved));
        Ok((s, packets))
    };

    app.debug_epic_fame_top_up = false;
    let (mut s, _) = check(&app, actual, false)?;
    assert!(command(&app, &mut s, 31, next, &[]).is_err());
    app.debug_epic_fame_top_up = true;
    let (mut s, _) = check(&app, required, true)?;
    command(&app, &mut s, 31, next, &[])?;
    let (mut s, packets) = check(&app, required, false)?;
    assert!(packets.contains(&quests::active_progress(&[(next, target)])?));
    command(&app, &mut s, 32, next, &[])?;
    app.debug_epic_fame_top_up = false;
    let (mut s, _) = check(&app, actual, false)?;
    assert!(command(&app, &mut s, 31, next, &[]).is_err());
    Ok(())
}
