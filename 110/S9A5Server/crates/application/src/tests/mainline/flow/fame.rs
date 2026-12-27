use super::*;
use resources::quests::quest_progress_id;

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，验证新角色进入神界主线的临时名望"]
fn v50_debug_epic_fame_top_up_survives_rejoin_without_changing_gear() -> Result<()> {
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
    let mut app = App::fixture_from_config(&config)?;
    assert!(!app.debug_epic_fame_top_up);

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

    // 预置神界前一条的等级、觉醒和前置历史，保留建角实发装备。
    app.db.change(id, |role| {
        role.pending_tutorial = None;
        role.level = 110;
        role.experience = None;
        role.set_awakening(&app.resources.catalog, 3)
    })?;
    let cat = &app.resources.quests.native_quests;
    let next = 21290;
    let quest = cat.get(next).context("缺少神界主线")?;
    let required = quest.minimum_fame;
    let target = quest.progress.target;
    for prior in sweep::prior(cat, 21092, role.job, role.grow) {
        app.db
            .record_progress(id, quest_progress_id(prior), |state| {
                state.claimed = true;
                Ok(())
            })?;
    }
    let enter = |app: &App| -> Result<_> {
        let mut s = Session::new(11, 33102);
        app.dispatch(&mut s, 1, b"\x05\0\0\x0010001", 1)?;
        app.dispatch(&mut s, 8, &[], 1)?;
        app.dispatch(&mut s, 4, &slot.to_le_bytes(), 1)?;
        let packets = app.dispatch(&mut s, 666, &[], 1)?;
        assert_eq!(s.selected, Some(id));
        Ok((s, packets))
    };
    app.debug_epic_fame_top_up = true;
    let (mut s, _) = enter(&app)?;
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
        let (s, packets) = enter(app)?;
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
