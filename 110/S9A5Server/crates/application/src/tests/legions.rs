use super::*;
mod entrance;
mod retry;

fn fields(values: &[u32]) -> Vec<u8> {
    let mut v = vec![0; 13];
    v.extend(values.iter().flat_map(|n| n.to_le_bytes()));
    v
}

fn boss_report(object: u16, actor: u16) -> Vec<u8> {
    let mut b = vec![0; 88]; // one 14-byte statistics row and the four-byte native trailer
    b[..4].copy_from_slice(&u32::from(object).to_le_bytes());
    b[4..6].copy_from_slice(&actor.to_le_bytes());
    b[30] = 1;
    b
}
fn choose(app: &App, s: &mut Session, tier: usize) {
    let mut b = fields(&[2]);
    b.extend(s.island.choices[tier].id.to_le_bytes());
    let v = dispatch(app, s, 2143, &b);
    assert_eq!(v[0].body[7], 1);
    assert_eq!(v[1].body[59 + s.island.phase * 10 + 8], u8::from(tier == 3));
}
fn recruit_request() -> Vec<u8> {
    let name = b"Dusk";
    let mut body = vec![0, 0];
    body.extend((name.len() as u32).to_le_bytes());
    body.extend(name);
    let mut party = [0; 12];
    party[0] = 1;
    party[9] = 16;
    body.extend(party);
    body.extend(7u32.to_le_bytes());
    body.extend([0; 8]);
    body
}

fn create(app: &App, s: &mut Session) {
    let frame = request_frame(12, 1, &recruit_request());
    let (op, _, b) = wire::read_request(&mut frame.as_slice()).unwrap();
    let v = dispatch(app, s, op, &b);
    let actor = s.selected.unwrap().to_le_bytes();
    let mut expected = [0; 97];
    expected[..4].copy_from_slice(&[1, 0, 15, 39]);
    expected[4..6].copy_from_slice(&actor);
    expected[6..8].copy_from_slice(&[1, 91]);
    expected[14] = 4;
    expected[18..22].copy_from_slice(b"Dusk");
    expected[23] = 1;
    expected[32] = 16;
    expected[49] = 7;
    expected[66] = 1;
    expected[68..70].copy_from_slice(&actor);
    expected[88] = 16;
    assert_eq!(v[1], wire::n(9, expected));
    dispatch(app, s, 2043, &fields(&[103]));
}

pub(crate) fn enter_dusky_island_on_highest_tier(app: &App, session: &mut Session) {
    create(app, session);
    assert_eq!(session.island.choices.map(|card| card.tier), [0, 1, 2, 3]);
    choose(app, session, 3);
    assert_eq!(session.island.selected[0].unwrap().id, 15);
    let replies = dispatch(app, session, 2045, &fields(&[103, 0]));
    assert_eq!(replies[0].body[0], 1);
    assert_eq!(session.scene, crate::session::Scene::Island);
    let dungeon = replies.iter().find(|packet| packet.id == 28).unwrap();
    assert_eq!(wire::u32at(&dungeon.body, 0).unwrap(), 100003431);
}

#[test]
fn island_recruitment_survives_start_abandon_and_relogin() {
    let app = app();
    let (mut s, _) = login(&app, 91, 3);
    let mut recent = crate::replay::RecentRequests::default();
    let request = recruit_request();
    let mut invalid = request.clone();
    invalid[2] = 64;
    assert!(app.dispatch(&mut s, 12, &invalid, 1).is_err());
    assert!(app.db.resume(4).unwrap().is_none());

    let created = recent.dispatch(&app, &mut s, 12, 1, &request, 2).unwrap();
    assert_eq!(recent.dispatch(&app, &mut s, 12, 1, &request, 3).unwrap(), &created[..1]);
    let saved = s.island.recruitment.as_ref().unwrap();
    assert_eq!(saved.name.as_slice(), b"Dusk");
    assert_eq!(saved.extra, 7u64.to_le_bytes());
    assert_eq!(format!("{saved:?}"), "Recruitment { .. }");
    dispatch(&app, &mut s, 2043, &fields(&[103]));
    let (mut s, packets) = login(&app, 91, 3);
    assert_eq!(packets.iter().find(|p| p.id == 9), Some(&created[1]));
    assert_eq!(s.island.stage, Stage::Picking);
    dispatch(&app, &mut s, 2044, &fields(&[0]));
    let (s, packets) = login(&app, 91, 3);
    assert_eq!(s.island.stage, Stage::Waiting);
    assert_eq!(packets.iter().find(|p| p.id == 9), Some(&created[1]));
}

#[test]
fn island_recruitment_disband_replaces_settings_and_keeps_legacy_display() {
    let app = app();
    let (mut s, _) = login(&app, 91, 3);
    let mut recent = crate::replay::RecentRequests::default();
    let first = recruit_request();
    recent.dispatch(&app, &mut s, 12, 1, &first, 1).unwrap();
    recent.dispatch(&app, &mut s, 13, 2, &[], 2).unwrap();
    assert!(s.island.recruitment.is_none());
    assert!(app.db.resume(4).unwrap().is_none());

    // 无自定义名字的表单。13 字节尾部也只回显前 8 字节。
    let mut next = vec![1, 1, 4, 0, 0, 0, 0, 0, 0, 0, 0, 16, 1, 0];
    next.extend(1..=13);
    let created = recent.dispatch(&app, &mut s, 12, 3, &next, 3).unwrap();
    recent.dispatch(&app, &mut s, 13, 2, &[], 4).unwrap();
    recent.dispatch(&app, &mut s, 12, 1, &first, 5).unwrap();
    let (s, packets) = login(&app, 91, 3);
    let saved = s.island.recruitment.as_ref().unwrap();
    assert!(saved.name.is_empty());
    assert_eq!(saved.settings[0], 4);
    assert_eq!(saved.extra, [1, 2, 3, 4, 5, 6, 7, 8]);
    assert_eq!(packets.iter().find(|p| p.id == 9), Some(&created[1]));
    let mut invalid = saved.clone();
    invalid.settings[9] = 0;
    assert!(wire::island::party(4, Some(&invalid)).is_err());

    let mut legacy = serde_json::to_value(&s.island).unwrap();
    legacy.as_object_mut().unwrap().remove("recruitment");
    app.db.checkpoint(4, &serde_json::from_value(legacy).unwrap()).unwrap();
    let (s, packets) = login(&app, 91, 3);
    assert_eq!(s.island.stage, Stage::Waiting);
    let display = packets.iter().find(|p| p.id == 9).unwrap();
    assert_eq!(&display.body[12..27], &[1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 16, 1, 0]);
    assert_eq!(&display.body[41..49], &[0; 8]);
}

#[test]
fn four_tiers_and_mixed_three_bosses() {
    let app = app();
    let before = serde_json::to_vec(&app.db.get(4).unwrap()).unwrap();
    for tiers in [[0, 0, 0], [1, 1, 1], [2, 2, 2], [3, 3, 3], [2, 0, 3]] {
        let (mut s, _) = login(&app, 91, 3);
        create(&app, &mut s);
        let mut refresh = fields(&[4]);
        refresh.extend([255, 255]);
        dispatch(&app, &mut s, 2143, &refresh);
        assert_eq!(s.island.rerolls, 1);
        for (phase, tier) in tiers.into_iter().enumerate() {
            choose(&app, &mut s, tier);
            if tier == 3 {
                assert_eq!(
                    usize::from(s.island.selected[phase].unwrap().id),
                    15 + phase
                )
            }
            let input = fields(&[103, phase as u32]);
            let v = dispatch(&app, &mut s, 2045, &input);
            assert_eq!(
                v.iter().map(|p| p.id).collect::<Vec<_>>(),
                [2045, 2474, 3, 26, 27, 28, 29]
            );
            assert_eq!(
                wire::u32at(&v[5].body, 0).unwrap(),
                100003431 + phase as u32
            );
            let check_stage_cards = |packet: &Packet, state: &Session| {
                assert_eq!(packet.id, 2474);
                for (index, selection) in state.island.selected.iter().enumerate() {
                    let field = &packet.body[59 + 10 * index..69 + 10 * index];
                    if let Some(card) = selection {
                        assert_eq!(wire::u16at(field, 0).unwrap(), card.id);
                        assert_eq!(wire::u16at(field, 4).unwrap() as i16, card.value);
                        assert_eq!(field[8], u8::from(card.tier == 3));
                    } else {
                        assert_eq!(field, [0; 10]);
                    }
                }
            };
            check_stage_cards(&v[1], &s);
            let repeat = dispatch(&app, &mut s, 2045, &input);
            assert_eq!(repeat, &v[..1]);
            let key = s.island.object;
            let death = boss_report(key, 4);
            assert!(app.dispatch(&mut s, 39, &death, 0).is_err());
            dispatch(&app, &mut s, 37, &[]);
            let same_room = [0; 11];
            let snapshot = s.island.clone();
            assert_eq!(dispatch(&app, &mut s, 45, &same_room), [wire::a(45, [1])]);
            assert_eq!(s.island, snapshot);
            assert!(app.dispatch(&mut s, 46, &[], 0).is_err());
            if phase != 0 {
                assert!(app.dispatch(&mut s, 39, &death, 0).is_err());
                let mut move_body = [0u8; 11];
                move_body[0] = 1;
                let v = dispatch(&app, &mut s, 45, &move_body);
                check_stage_cards(&v[1], &s);
                assert_eq!(
                    wire::u32at(&v[2].body, 45).unwrap(),
                    109016117 + phase as u32
                );
                let pending = s.island.clone();
                assert!(app.dispatch(&mut s, 39, &death, 0).is_err());
                assert!(app.dispatch(&mut s, 45, &move_body, 0).is_err());
                assert_eq!(app.db.resume(4).unwrap(), Some(pending));
                assert_eq!(dispatch(&app, &mut s, 37, &[]).len(), 3);
                assert_eq!(dispatch(&app, &mut s, 37, &[]).len(), 1);
            }
            dispatch(&app, &mut s, 40, &[0; 6]);
            assert!(app.dispatch(&mut s, 39, &death, 0).is_err());
            dispatch(&app, &mut s, 41, &4u16.to_le_bytes());
            dispatch(&app, &mut s, 38, &[0, 78, 0]);
            let mut confirm = [0; 39];
            confirm[..2].copy_from_slice(&4u16.to_le_bytes());
            confirm[2..4].copy_from_slice(&key.to_le_bytes());
            assert_eq!(dispatch(&app, &mut s, 117, &confirm)[0].body[1], 0);
            let result = dispatch(&app, &mut s, 39, &death);
            assert_eq!(dispatch(&app, &mut s, 117, &confirm)[0].body[1], 1);
            assert_eq!(
                result.iter().map(|p| p.id).collect::<Vec<_>>(),
                [39, 38, 115, 31, 2260, 2261, 2474]
            );
            assert_eq!(result[4].body.len(), 4172);
            assert_eq!(result[5].body.len(), 2405);
            assert!(result[4].body[..4160].iter().all(|v| *v == 0));
            assert!(result[5].body[..2401].iter().all(|v| *v == 0));
            assert_eq!(&result[4].body[4168..], &[1; 4]);
            assert_eq!(&result[5].body[2401..], &[1; 4]);
            assert_eq!(dispatch(&app, &mut s, 39, &death).len(), 2);
            let mut settled = fields(&[103, phase as u32]);
            settled.push(0);
            let (result, facts) = crate::diagnostics::observe(|| {
                app.dispatch(&mut s, 2046, &settled, 1_800_000_000)
            });
            let replies = result.unwrap();
            assert_eq!(&replies[0].body[5..], &settled[13..]);
            assert_eq!(replies[1], wire::n(2262, [0; 140]));
            assert_eq!(replies[2].id, 2474);
            assert_eq!(facts.operation, Some("echo_reply"));
            assert_eq!(facts.commits, 0);
            settled[13] = 0;
            let (invalid, facts) =
                crate::diagnostics::observe(|| app.dispatch(&mut s, 2046, &settled, 0));
            assert!(invalid.is_err());
            assert_ne!(facts.operation, Some("echo_reply"));
            dispatch(&app, &mut s, 72, &[1, 2, 1]);
        }
        assert_eq!(s.island.stage, Stage::Finished);
        dispatch(&app, &mut s, 2043, &fields(&[103]));
        assert_eq!(s.island.cleared, 0);
        dispatch(&app, &mut s, 2044, &fields(&[0]));
        dispatch(&app, &mut s, 13, &[]);
    }
    assert_eq!(before, serde_json::to_vec(&app.db.get(4).unwrap()).unwrap());
}

#[test]
fn island_fame_is_checked_against_the_current_equipment() {
    let mut a = app();
    a.resources.items = resources::items::ItemCatalog::parse(
        br#"[
        {"template":510,"name":"Trial weapon","max_stack":1,"equipment_slot":0,
         "fame":51947,"client_equipment":{"template":810510,"durability":30}}
    ]"#,
    )
    .unwrap();
    a.db.change(2, |role| {
        role.created = true;
        Ok(())
    })
    .unwrap();
    let mut session = Session::new(91, 33104);
    dispatch(&a, &mut session, 1, b"\x05\0\0\x0010001");
    dispatch(&a, &mut session, 4, &1u16.to_le_bytes());
    let town = dispatch(&a, &mut session, 666, &[]);
    let quests = town.iter().find(|p| p.id == 342).unwrap();
    assert!(
        !wire::quests::known_completed(&quests.body)
            .unwrap()
            .contains(&21284)
    );
    let (op, recruit) = (12, recruit_request());
    assert!(a.dispatch(&mut session, op, &recruit, 1).is_err());
    let assets = game::inventory::AssetRepository::assets(&a.db, 2).unwrap();
    game::inventory::AssetRepository::edit_assets(&a.db, 2, assets.revision, |assets, _| {
        assets
            .items
            .retain(|item| item.position.container != game::inventory::Container::Worn);
        assets.add_starter_weapon(510)
    })
    .unwrap();
    assert_eq!(dispatch(&a, &mut session, op, &recruit)[0].body, [1]);
    dispatch(&a, &mut session, 2043, &fields(&[103]));
    let mut too_high = fields(&[2]);
    too_high.extend(session.island.choices[2].id.to_le_bytes());
    assert!(a.dispatch(&mut session, 2143, &too_high, 2).is_err());
    choose(&a, &mut session, 1);
    assert_eq!(session.island_fame, a.resources.catalog.island_required_fame(1));
    dispatch(&a, &mut session, 2045, &fields(&[103, 0]));
    assert_eq!(session.scene, crate::session::Scene::Island);
    let assets = game::inventory::AssetRepository::assets(&a.db, 2).unwrap();
    game::inventory::AssetRepository::edit_assets(&a.db, 2, assets.revision, |assets, _| {
        assets.items.clear();
        Ok(())
    })
    .unwrap();
    let camp = dispatch(&a, &mut session, 72, &[1, 2, 0]);
    assert!(camp.contains(&wire::town::permission(&a.resources.catalog, false)));
    let chosen = session.island.clone();
    choose(&a, &mut session, 1);
    assert_eq!(session.island, chosen);
    assert!(
        a.dispatch(&mut session, 2045, &fields(&[103, 0]), 3)
            .is_err()
    );
    assert_eq!(session.island.stage, Stage::Ready);
    assert_eq!(session.island.selected[0].unwrap().tier, 1);
    // 名望只影响再入场。恢复队伍后仍可解散。
    let (mut session, _) = login(&a, 91, 1);
    assert_eq!(session.island.stage, Stage::Ready);
    dispatch(&a, &mut session, 13, &[]);
    assert!(a.db.resume(2).unwrap().is_none());
}

#[test]
fn island_restore_requires_current_level_and_quests_at_town_entry() -> anyhow::Result<()> {
    let path =
        std::env::temp_dir().join(format!("s9a5-island-restore-{}.sqlite", Session::serial()));
    let app = App::fixture(&path, None)?;
    let (mut s, _) = login(&app, 91, 3);
    enter_dusky_island_on_highest_tier(&app, &mut s);
    dispatch(&app, &mut s, 37, &[]);
    let saved = s.island;
    assert_eq!(saved.stage, Stage::Fighting);
    drop(app);
    let mut app = App::open(&path, None)?;
    let entrance = app.resources.catalog.island_entrance.clone();
    let mut level = serde_json::to_value(&entrance)?;
    level["minimum"] = serde_json::json!(app.db.get(4)?.level + 1);
    let mut quest = serde_json::to_value(&entrance)?;
    quest["quests"] = serde_json::json!([{"completed":[21284], "active":[], "closed":[]}]);

    for rule in [level, quest] {
        app.resources.catalog.island_entrance = serde_json::from_value(rule)?;
        let mut client = crate::ClientSession::new(91, 33104);
        client.dispatch(&app, 1, 1, b"\x05\0\0\x0010001", 1)?;
        client.dispatch(&app, 4, 2, &[3, 0], 2)?;
        assert_eq!(app.db.resume(4)?.as_ref(), Some(&saved));
        let town = client.dispatch(&app, 666, 3, &[], 3)?;
        assert!(!client.session.island_admitted);
        assert_eq!(client.session.town_position(), Some(entrance.recruit));
        assert_eq!(client.session.island.stage, Stage::Recruiting);
        assert_eq!(client.town_presence(&app), None);
        assert!(!town.iter().any(|p| matches!(p.id, 9 | 2474)));
        assert!(town.contains(&client.session.loc.area_update(4)));
        assert_eq!(app.db.resume(4)?.as_ref(), Some(&saved));
        // 未恢复的战局不能借用离场或解散例外。检查点仍归原角色。
        for (op, body) in [(42, vec![]), (72, vec![1, 2, 1]), (2044, fields(&[0])), (13, vec![])] {
            assert!(client.dispatch(&app, op, op, &body, 4)?.is_empty());
            assert_eq!(client.session.island.stage, Stage::Recruiting);
            assert_eq!(app.db.resume(4)?.as_ref(), Some(&saved));
        }

        // 同一连接重获资格时不得以新队伍覆盖尚未恢复的旧局。
        app.resources.catalog.island_entrance = entrance.clone();
        assert!(client.dispatch(&app, 12, 4, &recruit_request(), 4).is_err());
        assert_eq!(app.db.resume(4)?.as_ref(), Some(&saved));
    }
    assert_eq!(login(&app, 11, 3).0.island.stage, Stage::Recruiting);
    assert_eq!(app.db.resume(4)?.as_ref(), Some(&saved));
    let (mut s, packets) = login(&app, 91, 3);
    assert_eq!(s.town_position(), Some(entrance.camp));
    assert_eq!(s.island.stage, Stage::Ready);
    assert_eq!(s.island.run, saved.run);
    assert_eq!(s.island.selected, saved.selected);
    assert!(packets.iter().any(|p| p.id == 9));
    assert!(packets.iter().any(|p| p.id == 2474));
    let repeated = dispatch(&app, &mut s, 666, &[]);
    assert!(!repeated.iter().any(|p| matches!(p.id, 9 | 2474)));
    assert_eq!(app.db.resume(4)?, Some(s.island));
    drop(app);
    std::fs::remove_file(path)?;
    Ok(())
}

#[test]
fn island_start_keeps_stage_order_on_repeat_and_reconnect() {
    let mut app = app();
    let (mut session, _) = login(&app, 91, 3);
    create(&app, &mut session);
    let saved = app.db.resume(4).unwrap().unwrap();
    assert_eq!(saved, session.island);
    dispatch(&app, &mut session, 2043, &fields(&[103]));
    assert_eq!(session.island, saved);

    // 首场和卡池不变，只调换后两场。重发和重选都不得替原战局改绑。
    app.resources.catalog.dungeons.swap(1, 2);
    app.resources.catalog.validate().unwrap();
    assert!(app.dispatch(&mut session, 2043, &fields(&[103]), 2).is_err());
    assert_eq!(session.island, saved);
    dispatch(&app, &mut session, 7, &[]);
    assert!(app.dispatch(&mut session, 4, &3u16.to_le_bytes(), 3).is_err());
    assert_eq!(session.selected, None);
    assert_eq!(app.db.resume(4).unwrap().as_ref(), Some(&saved));

    app.resources.catalog.dungeons.swap(1, 2);
    dispatch(&app, &mut session, 4, &3u16.to_le_bytes());
    dispatch(&app, &mut session, 666, &[]);
    assert_eq!(session.island, saved);
}

#[test]
fn island_card_weight_change_keeps_choices_and_selection_until_redraw() {
    let mut app = app();
    let (mut session, _) = login(&app, 91, 3);
    create(&app, &mut session);
    let picking = session.island.clone();
    let new_weight = picking.choices.iter().map(|card| card.weight).max().unwrap() + 1;
    for card in &mut app.resources.catalog.cards {
        card.weight = new_weight;
    }
    app.resources.catalog.validate().unwrap();

    let repeated = dispatch(&app, &mut session, 2043, &fields(&[103]));
    assert_eq!(session.island, picking);
    let (mut session, town) = login(&app, 91, 3);
    assert_eq!(session.island, picking);
    assert_eq!(town.iter().find(|p| p.id == 2474), Some(&repeated[1]));

    choose(&app, &mut session, 1);
    let ready = app.db.resume(4).unwrap().unwrap();
    assert_eq!(ready.selected[0], Some(picking.choices[1]));
    let (mut session, town) = login(&app, 91, 3);
    assert_eq!(session.island, ready);
    assert_eq!(app.db.resume(4).unwrap(), Some(ready));
    let status = town.iter().find(|p| p.id == 2474).unwrap();
    assert_eq!(wire::u16at(&status.body, 59).unwrap(), picking.choices[1].id);
    assert_eq!(&status.body[89..129], &repeated[1].body[89..129]);

    let mut redraw = fields(&[4]);
    redraw.extend(u16::MAX.to_le_bytes());
    dispatch(&app, &mut session, 2143, &redraw);
    assert_eq!(session.island.rerolls, 1);
    assert_eq!(session.island.selected[0], None);
    assert_eq!(session.island.choices.map(|card| card.weight), [new_weight; 4]);
    assert_eq!(login(&app, 91, 3).0.island, session.island);
}

#[test]
fn island_card_weight_change_still_rejects_invalid_cards() {
    use resources::Card;

    let mut app = app();
    let (mut session, _) = login(&app, 91, 3);
    create(&app, &mut session);
    choose(&app, &mut session, 3);
    let saved = session.island.clone();
    let picked = saved.selected[0].unwrap();
    dispatch(&app, &mut session, 7, &[]);
    let cards = &mut app.resources.catalog.cards;
    let next_phase = *cards.iter().filter(|card| card.tier == 3).nth(1).unwrap();
    for card in cards {
        card.weight += 1;
    }
    app.resources.catalog.validate().unwrap();
    let mut reject = |run: &game::legions::Island| {
        app.db.checkpoint(4, run).unwrap();
        assert!(app.dispatch(&mut session, 4, &3u16.to_le_bytes(), 3).is_err());
        assert_eq!(session.selected, None);
        assert_eq!(app.db.resume(4).unwrap().as_ref(), Some(run));
    };
    for invalid in [
        Card { weight: 0, ..picked },
        Card { id: 0, ..picked },
        Card { tier: 2, ..picked },
        Card { step: picked.step + 1, ..picked },
        Card { maximum: picked.maximum + 1, ..picked },
        Card { value: picked.maximum + 1, ..picked },
        next_phase,
    ] {
        let mut run = saved.clone();
        run.selected[0] = Some(invalid);
        reject(&run);
    }
    let mut run = saved.clone();
    run.choices[0].weight = 0;
    reject(&run);
    app.db.checkpoint(4, &saved).unwrap();
    assert_eq!(login(&app, 91, 3).0.island, saved);

    let cards = &mut app.resources.catalog.cards;
    cards.iter_mut().find(|card| card.id == picked.id).unwrap().weight = 0;
    assert!(app.resources.catalog.validate().is_err());
    assert!(app.dispatch(&mut session, 4, &3u16.to_le_bytes(), 3).is_err());
    assert_eq!(app.db.resume(4).unwrap(), Some(saved));
}

#[test]
fn island_uses_catalog_dungeons_cards_and_gate_on_reconnect() {
    let mut app = app();
    let stages = [700023, 700007, 700091];
    for (dungeon, id) in app.resources.catalog.dungeons.iter_mut().zip(stages) {
        dungeon.id = id;
    }
    let liberated = [710, 359, 905];
    for (card, id) in app
        .resources
        .catalog
        .cards
        .iter_mut()
        .filter(|card| card.tier == 3)
        .zip(liberated)
    {
        card.id = id;
    }
    app.resources.catalog.island_entrance.gate = 770;
    app.resources.catalog.island_entrance.recruit.town = 779;
    app.resources.catalog.island_entrance.camp.town = 779;
    app.resources.catalog.validate().unwrap();

    let (mut session, town) = login(&app, 91, 3);
    assert_eq!(
        session.town_region(),
        Some((779, app.resources.catalog.island_entrance.recruit.area))
    );
    let available = town.iter().find(|packet| packet.id == 5).unwrap();
    assert_eq!(wire::u32at(&available.body, 7).unwrap(), stages[0]);
    create(&app, &mut session);
    for (phase, (stage, card)) in stages.into_iter().zip(liberated).enumerate() {
        assert_eq!(session.island.choices[3].id, card);
        choose(&app, &mut session, 3);
        let picked = dispatch(&app, &mut session, 15, &770u32.to_le_bytes());
        let dungeon = picked.iter().find(|packet| packet.id == 28).unwrap();
        assert_eq!(wire::u32at(&dungeon.body, 0).unwrap(), stage);
        if phase == 1 {
            let mut checkpoint = serde_json::to_value(&session.island).unwrap();
            checkpoint.as_object_mut().unwrap().remove("stage_ids");
            app.db
                .checkpoint(4, &serde_json::from_value(checkpoint).unwrap())
                .unwrap();
            (session, _) = login(&app, 91, 3);
            assert_eq!(session.island.stage, Stage::Ready);
            assert_eq!(session.island.selected[phase].unwrap().id, card);
            let restored = serde_json::to_value(app.db.resume(4).unwrap().unwrap()).unwrap();
            assert_eq!(restored["stage_ids"], serde_json::json!(stages));
            dispatch(&app, &mut session, 2045, &fields(&[103, phase as u32]));
        }
        dispatch(&app, &mut session, 37, &[]);
        let go = app.resources.catalog.dungeons[phase].boss;
        if go != app.resources.catalog.dungeons[phase].start {
            let mut movement = [0; 11];
            movement[..2].copy_from_slice(&go);
            dispatch(&app, &mut session, 45, &movement);
            dispatch(&app, &mut session, 37, &[]);
        }
        let boss = boss_report(session.island.object, 4);
        dispatch(&app, &mut session, 39, &boss);
        dispatch(&app, &mut session, 72, &[1, 2, 1]);
    }
    assert_eq!(session.island.stage, Stage::Finished);
    let previous = session.island.run;
    app.resources.catalog.dungeons.swap(1, 2);
    dispatch(&app, &mut session, 2043, &fields(&[103]));
    assert_ne!(session.island.run, previous);
    assert_eq!((session.island.stage, session.island.phase), (Stage::Picking, 0));
    let restarted = serde_json::to_value(app.db.resume(4).unwrap().unwrap()).unwrap();
    assert_eq!(restarted["stage_ids"], serde_json::json!([stages[0], stages[2], stages[1]]));
    assert_eq!(login(&app, 91, 3).0.island, session.island);
}
#[test]
fn cold_actor_drags_and_midrun_resume() {
    let dir = std::env::temp_dir().join(format!(
        "s9a5-replay-{}-{}",
        std::process::id(),
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap()
            .as_nanos()
    ));
    std::fs::create_dir_all(&dir).unwrap();
    let path = dir.join("save.sqlite");
    let a = App::fixture(&path, None).unwrap();
    let file = dir.join("character-4-skills.json");
    std::fs::write(
        &file,
        br#"{
        "Stage":3,"BonusSP":0,"BonusTP":0,
        "Pages":[{"Context":0,"Skills":[{"ID":82,"Level":1,"GrantedLevel":0,"Slot":11}]}]
    }"#,
    )
    .unwrap();
    assert_eq!(a.import(&dir).unwrap(), 1);
    let (mut s, _) = login(&a, 91, 3);
    let mut frames = Vec::new();
    for (from, to) in [(11, 20), (20, 21), (21, 22), (22, 12)] {
        let mut body = vec![0, from, to];
        body.extend(u32::MAX.to_le_bytes());
        frames.extend(request_frame(28, u16::from(to), &body));
    }
    let mut history = Cursor::new(frames);
    while history.position() < history.get_ref().len() as u64 {
        let (op, _, b) = wire::read_request(&mut history).unwrap();
        assert_eq!(dispatch(&a, &mut s, op, &b)[0].body, [1, 0, b[1], b[2]]);
    }
    let role = a.db.get(4).unwrap();
    assert_eq!(
        role.skills.iter().find(|row| row.id == 82).unwrap().slot,
        12
    );
    let end = serde_json::to_vec(&role).unwrap();
    create(&a, &mut s);
    choose(&a, &mut s, 3);
    dispatch(&a, &mut s, 2045, &fields(&[103, 0]));
    drop(a);
    let a = App::open(&path, None).unwrap();
    assert_eq!(a.import(&dir).unwrap(), 0);
    assert_eq!(end, serde_json::to_vec(&a.db.get(4).unwrap()).unwrap());
    let (mut s, v) = login(&a, 91, 3);
    assert!(v.iter().any(|p| p.id == 9));
    assert_eq!(s.island.stage, Stage::Ready);
    assert_eq!(s.island.selected[0].unwrap().id, 15);
    dispatch(&a, &mut s, 2045, &fields(&[103, 0]));
    drop(a);
    std::fs::remove_file(path).unwrap();
    std::fs::remove_file(file).unwrap();
    std::fs::remove_dir(dir).unwrap();
}

#[test]
fn second_boss_retreat_retry_abandon_and_clean_restart() {
    let a = app();
    let (mut s, _) = login(&a, 91, 3);
    let before = serde_json::to_value(a.db.get(4).unwrap()).unwrap();
    create(&a, &mut s);
    choose(&a, &mut s, 3);
    dispatch(&a, &mut s, 2045, &fields(&[103, 0]));
    dispatch(&a, &mut s, 37, &[]);
    let report = boss_report(s.island.object, 4);
    dispatch(&a, &mut s, 39, &report);
    dispatch(&a, &mut s, 72, &[1, 2, 1]);
    choose(&a, &mut s, 3);
    let run = s.island.run;
    let cards = s.island.selected;
    let second = fields(&[103, 1]);
    for (op, body) in [(42, &[][..]), (72, &[1, 2, 0][..])] {
        dispatch(&a, &mut s, 2045, &second);
        dispatch(&a, &mut s, 37, &[]);
        let old = boss_report(s.island.object, 4);
        let mut next = [0; 11];
        next[0] = 1;
        dispatch(&a, &mut s, 45, &next);
        assert_eq!(dispatch(&a, &mut s, 37, &[]).len(), 3);
        assert_eq!(dispatch(&a, &mut s, 37, &[]).len(), 1);
        let preview = dispatch(&a, &mut s, 72, &[2, 2, 1]);
        assert_eq!(preview.len(), 1);
        assert_eq!(s.island.stage, Stage::Fighting);
        dispatch(&a, &mut s, 40, &[0; 6]);
        let town = dispatch(&a, &mut s, op, body);
        let area = &town.iter().find(|p| p.id == 23).unwrap().body;
        assert_eq!(
            (wire::u32at(area, 2).unwrap(), wire::u32at(area, 6).unwrap()),
            (178, 2)
        );
        let saved = a.db.resume(4).unwrap().unwrap();
        assert_eq!(saved, s.island);
        assert_eq!(
            (
                saved.stage,
                saved.run,
                saved.phase,
                saved.cleared,
                saved.selected,
                saved.dead
            ),
            (Stage::Ready, run, 1, 1, cards, false)
        );
        dispatch(&a, &mut s, 2045, &second);
        dispatch(&a, &mut s, 37, &[]);
        dispatch(&a, &mut s, 45, &next);
        assert!(a.dispatch(&mut s, 39, &old, 0).is_err());
        assert_eq!(s.island.cleared, 1);
        dispatch(&a, &mut s, 42, &[]);
    }
    // A real client can abandon inside a room; a retransmitted abandon must
    // not erase a subsequent run even if the new run is already fighting.
    dispatch(&a, &mut s, 2045, &second);
    let old = boss_report(s.island.object, 4);
    let mut recent = crate::replay::RecentRequests::default();
    let reason = fields(&[0]);
    let abandoned = recent.dispatch(&a, &mut s, 2044, 30, &reason, 100).unwrap();
    assert_eq!(abandoned[0].body, [1, 0, 0, 0, 0, 0, 0, 0, 0]);
    assert_eq!(
        (s.island.stage, s.island.cleared, s.island.selected),
        (Stage::Waiting, 0, [None; 3])
    );
    let (mut s, _) = login(&a, 91, 3);
    assert_eq!(s.island.stage, Stage::Waiting);
    recent
        .dispatch(&a, &mut s, 2043, 31, &fields(&[103]), 200)
        .unwrap();
    assert_ne!(s.island.run, run);
    choose(&a, &mut s, 0);
    dispatch(&a, &mut s, 2045, &fields(&[103, 0]));
    dispatch(&a, &mut s, 37, &[]);
    assert!(a.dispatch(&mut s, 39, &old, 0).is_err());
    let retry = recent.dispatch(&a, &mut s, 2044, 30, &reason, 210).unwrap();
    assert_eq!(retry.as_slice(), &abandoned[..1]);
    assert_eq!(s.island.stage, Stage::Fighting);
    assert_eq!(serde_json::to_value(a.db.get(4).unwrap()).unwrap(), before);
}

#[test]
fn sqlite_failure_does_not_publish_learn_or_abandon() {
    let path = std::env::temp_dir().join(format!("s9a5-rollback-{}.sqlite", std::process::id()));
    let a = App::fixture(&path, None).unwrap();
    let con = rusqlite::Connection::open(&path).unwrap();
    let (mut s, _) = login(&a, 91, 4);
    let role = serde_json::to_value(a.db.get(5).unwrap()).unwrap();
    let mut recent = crate::replay::RecentRequests::default();
    let learn = [0, 1, 109, 0, 0, 1, 0, 0];
    con.execute_batch("CREATE TRIGGER fail AFTER UPDATE ON characters BEGIN SELECT RAISE(ABORT, 'late role write'); END;").unwrap();
    let err = recent
        .dispatch(&a, &mut s, 29, 23, &learn, 100)
        .unwrap_err();
    assert!(err.to_string().contains("late role write"), "{err}");
    assert_eq!(serde_json::to_value(a.db.get(5).unwrap()).unwrap(), role);
    con.execute_batch("DROP TRIGGER fail").unwrap();
    let reply = recent.dispatch(&a, &mut s, 29, 23, &learn, 101).unwrap();
    let changed = serde_json::to_value(a.db.get(5).unwrap()).unwrap();
    assert_ne!(changed, role);
    assert_eq!(reply.iter().map(|p| p.id).collect::<Vec<_>>(), [29, 19]);
    let retry = recent.dispatch(&a, &mut s, 29, 23, &learn, 102).unwrap();
    assert_eq!(retry.as_slice(), &reply[..1]);
    assert_eq!(serde_json::to_value(a.db.get(5).unwrap()).unwrap(), changed);
    let (mut s, _) = login(&a, 91, 3);
    create(&a, &mut s);
    choose(&a, &mut s, 3);
    dispatch(&a, &mut s, 2045, &fields(&[103, 0]));
    let previous = s.island.clone();
    con.execute_batch("CREATE TRIGGER fail AFTER UPDATE ON island_runs BEGIN SELECT RAISE(ABORT, 'late run write'); END;").unwrap();
    let mut reconnect = Session::new(91, 33104);
    dispatch(&a, &mut reconnect, 1, b"\x05\0\0\x0010001");
    dispatch(&a, &mut reconnect, 4, &[3, 0]);
    assert!(a.dispatch(&mut reconnect, 666, &[], 0).is_err());
    assert_eq!(reconnect.scene, crate::session::Scene::Selection);
    assert_eq!(a.db.resume(4).unwrap().unwrap(), previous);
    for (op, body) in [(42, vec![]), (2044, fields(&[0]))] {
        assert!(
            a.dispatch(&mut s, op, &body, 0)
                .unwrap_err()
                .to_string()
                .contains("late run write")
        );
        assert_eq!(s.island, previous);
        assert_eq!(a.db.resume(4).unwrap().unwrap(), previous);
    }
    con.execute_batch("DROP TRIGGER fail").unwrap();
    dispatch(&a, &mut reconnect, 666, &[]);
    assert_eq!(reconnect.island.stage, Stage::Ready);
    dispatch(&a, &mut reconnect, 2044, &fields(&[0]));
    drop(con);
    drop(a);
    std::fs::remove_file(path).unwrap();
}
