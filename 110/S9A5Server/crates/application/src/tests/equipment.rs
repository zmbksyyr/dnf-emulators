use crate::session::Session;
use crate::{App, Config};
use game::inventory::{AssetRepository, Position};
use serde_json::Value;
use std::path::Path;
use wire::{fusion, gear_growth, gear_upgrade};

#[test]
fn gear_upgrade_checks_result_requirements_only_when_worn() -> anyhow::Result<()> {
    use game::Repository;
    use resources::{equipment::gear_upgrade::Rules, pvf::Token};
    use serde_json::json;

    let tag = |name: &str| Token {
        kind: 3,
        value: 0,
        text: Some(name.into()),
    };
    let number = |value| Token {
        kind: 0,
        value,
        text: None,
    };
    let rules = Rules::parse(&[
        tag("[equipment upgrade group]"),
        number(110),
        tag("[upgrade list]"),
        number(810105),
        number(810110),
        tag("[/upgrade list]"),
        tag("[required option exp]"),
        number(1000),
        tag("[required item]"),
        number(0),
        number(50),
        number(810120),
        number(2),
        tag("[/required item]"),
        tag("[/equipment upgrade group]"),
    ])?;

    // 角色 2 的职业为 16，转职分支为 1。原上衣均可穿戴，只改变升级后的资格。
    for (level, job, grow, allowed) in [
        (109, 16, 1, false),
        (110, 0, 1, false),
        (110, 16, 2, false),
        (110, 16, 1, true),
    ] {
        let mut app = App::fixture(Path::new(":memory:"), None)?;
        app.resources.items.append_debug_items(&serde_json::to_vec(&json!([
            {"template":810105,"name":"Coat","max_stack":1,"equipment_slot":2,"minimum_level":105,
             "client_equipment":{"template":810105,"durability":40,"fixed_growth":[1,2,3,4],"initial_growth_exp":1000}},
            {"template":810110,"name":"New coat","max_stack":1,"equipment_slot":2,"minimum_level":110,
             "wear_job":job,"wear_grow":grow,
             "client_equipment":{"template":810110,"durability":40,"fixed_growth":[1,2,3,4]}},
            {"template":810120,"name":"Stone","max_stack":20,"bag_page":"materials","client_material":810120}
        ]))?)?;
        let items = &app.resources.items;
        if level < 110 {
            app.db.change(2, |role| {
                role.level = level;
                role.skills.clear();
                role.refresh(&app.resources.catalog, false)
            })?;
        }
        app.db.edit_assets(2, 0, |assets, _| {
            assets.gold = 100;
            assets.grant(items.get(810105)?, 1, Value::Null)?;
            assets.grant(items.get(810120)?, 2, Value::Null)
        })?;
        let (mut session, _) = crate::tests::login(&app, 11, 1);
        let mut wear = [0; 28];
        wear[1] = 9;
        wear[3..7].copy_from_slice(&810105u32.to_le_bytes());
        wear[11] = 3;
        wear[12] = 14;
        wear[22..26].fill(255);
        app.dispatch(&mut session, 19, &wear, 1)?;
        let upgrade = |revision, target| {
            app.db.edit_assets(2, revision, |assets, role| {
                assert_eq!(assets.upgrade_gear(items, &rules, role, target)?, 810110);
                Ok(())
            })
        };
        let mut expected = app.db.assets(2)?;
        let mut target = Position::worn(2)?;
        if !allowed {
            assert!(upgrade(expected.revision, target).is_err());
            assert_eq!(app.db.assets(2)?, expected);
            if level == 110 {
                continue;
            }
            // 同一件上衣卸回背包后允许升级，不能随升级自动穿上。
            wear[0] = 3;
            wear[1] = 14;
            wear[11] = 0;
            wear[12] = 9;
            app.dispatch(&mut session, 19, &wear, 2)?;
            expected = app.db.assets(2)?;
            target = Position::bag(0)?;
        }
        upgrade(expected.revision, target)?;
        expected.revision += 1;
        expected.gold -= 50;
        expected.items.retain(|item| item.template != 810120);
        expected
            .items
            .iter_mut()
            .find(|item| item.position == target)
            .unwrap()
            .template = 810110;
        assert_eq!(app.db.assets(2)?, expected);
    }
    Ok(())
}

// 小、中成长石各一颗，分别结算大成功倍率。
fn assert_growth_result(start: u64, experience: u64, limit: u64) {
    let rolls = [1, 2, 5, 10];
    assert!(
        rolls.into_iter().any(|small| {
            rolls
                .into_iter()
                .any(|medium| experience == (start + 500 * small + 20_000 * medium).min(limit))
        }),
        "成长前 {start}，成长后 {experience}，经验上限 {limit}"
    );
}

#[test]
#[ignore = "需要 S9A5_PVF_ACCEPTANCE_CONFIG 指定雾神版本原始资源"]
fn growth_uses_saved_drop_experience_even_when_template_starts_at_cap() -> anyhow::Result<()> {
    use game::inventory::{Assets, Item};
    use serde_json::json;

    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").expect("PVF 配置");
    let mut config = Config::load(Path::new(&path))?;
    config.database = ":memory:".into();
    let mut app = App::fixture_from_config(&config)?;
    let rules = app.resources.equipment.gear_growth.as_ref().unwrap();
    let limit = rules.limit(app.resources.items.get(100051198)?)?;
    let template = 810202u32;
    app.resources
        .items
        .append_debug_items(&serde_json::to_vec(&json!([{
            "template":template,"name":"Coat","max_stack":1,"equipment_slot":2,"minimum_level":105,
            "client_equipment":{"template":template,"durability":52,"fixed_growth":[5,6,7,8],
                                "initial_growth_exp":limit}
        }]))?)?;
    let items = &app.resources.items;
    let weapon = items.get(117020204)?;
    assert!(weapon.minimum_level < 105 && weapon.has_growth_options());
    let (mut session, _) = crate::tests::login(&app, 11, 3);
    enter_town(&app, &mut session, |loc, completed| {
        app.resources
            .town_shops
            .offers_gear_growth(loc, 110, completed)
    });
    let id = 4;
    let initial = app
        .db
        .edit_assets(id, app.db.asset_revision(id)?, |assets, _| {
            for (material, count) in [(template, 1), (10354296, 3), (10354297, 3), (10327283, 1)] {
                assets.grant(items.get(material)?, count, Value::Null)?;
            }
            assets.grant(weapon, 1, Value::Null)?;
            assets.grant(
                items.get(template)?,
                1,
                Assets::growth_metadata([1, 2, 3, 4], 0),
            )?;
            assets.gold = 1_000;
            Ok(())
        })?;
    let request = |target: &Item| {
        let mut body = [0; 36];
        body[14..16].copy_from_slice(&(target.position.slot + 9).to_le_bytes());
        body[16..20].copy_from_slice(&target.template.to_le_bytes());
        body[20] = 1;
        body[24] = 1;
        body
    };
    let mut coats = initial.items.iter().filter(|i| i.template == template);
    let first = coats.next().unwrap();
    let second = coats.next().unwrap();
    let body = request(first);
    let prepare = |state| {
        app.db
            .edit_assets(id, app.db.asset_revision(id)?, |assets, _| {
                let coat = assets
                    .items
                    .iter_mut()
                    .find(|i| i.position == first.position)
                    .unwrap();
                coat.durability = Some(48);
                coat.metadata = state;
                Ok(())
            })
    };
    let mut receipts = crate::replay::RecentRequests::default();
    // 实物满级和没有词条而沿用模板初值的旧档均不可继续成长。
    for state in [Assets::growth_metadata([1, 2, 3, 4], limit), Value::Null] {
        let full = prepare(state)?;
        let error = receipts
            .dispatch(&app, &mut session, gear_growth::GROW, 30, &body, 2)
            .unwrap_err();
        assert!(format!("{error:#}").contains("已经达到成长上限"));
        assert_eq!(app.db.assets(id)?, full);
    }

    // 地面物品固化时的词条、耐久与经验都可能不同于当前模板，零经验会省略存储。
    let short = prepare(Assets::growth_metadata([1, 2, 3, 4], 100))?;
    let error = receipts
        .dispatch(&app, &mut session, gear_growth::GROW, 30, &body, 3)
        .unwrap_err();
    assert!(format!("{error:#}").contains("材料不足"));
    assert_eq!(app.db.assets(id)?, short);
    let ready = app.db.edit_assets(id, short.revision, |assets, _| {
        assets.grant(items.get(10327283)?, 5, Value::Null)
    })?;
    // 已有词条的低等级原生武器仍不能用成长石。
    let low = initial
        .items
        .iter()
        .find(|i| i.template == weapon.template)
        .unwrap();
    assert!(
        receipts
            .dispatch(&app, &mut session, gear_growth::GROW, 29, &request(low), 3)
            .is_err()
    );
    assert_eq!(app.db.assets(id)?, ready);
    for (seq, target, start) in [(30, first, 100), (31, second, 0)] {
        let mut before = app.db.assets(id)?;
        let body = request(target);
        let packets = receipts.dispatch(&app, &mut session, gear_growth::GROW, seq, &body, 4)?;
        let saved = app.db.assets(id)?;
        let grown = saved
            .items
            .iter()
            .find(|i| i.position == target.position)
            .unwrap();
        assert_growth_result(start, grown.growth_exp(), limit);
        before.revision += 1;
        before.gold -= 255;
        for item in &mut before.items {
            match item.template {
                10354296 | 10354297 => item.quantity -= 1,
                10327283 => item.quantity -= 2,
                _ if item.position == target.position => {
                    item.metadata["growth_exp"] = grown.growth_exp().into()
                }
                _ => {}
            }
        }
        assert_eq!(saved, before);
        let row = packets
            .iter()
            .find(|p| p.id == 14 && wire::u32at(&p.body, 5).ok() == Some(template))
            .unwrap();
        assert_eq!(wire::u16at(&row.body, 3)?, grown.position.slot + 9);
        assert_eq!(
            &row.body[3 + 0xa7..3 + 0xaf],
            &grown.growth_exp().to_le_bytes()
        );
        let retry = receipts.dispatch(&app, &mut session, gear_growth::GROW, seq, &body, 5)?;
        assert!(retry.contains(row));
        assert_eq!(app.db.assets(id)?, saved);
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_ACCEPTANCE_CONFIG 指定 雾神版本原始资源"]
fn v50_gear_progression_preserves_instances_and_receipts() {
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").expect("PVF 配置");
    let mut config = Config::load(Path::new(&path)).unwrap();
    config.database = ":memory:".into();
    let app = App::fixture_from_config(&config).unwrap();
    for (source, target) in [
        (117020138, 117020139),
        (100301597, 100301579),
        (100345736, 100345704),
    ] {
        app.resources
            .equipment
            .gear_fusion
            .as_ref()
            .unwrap()
            .check(
                app.resources.items.get(source).unwrap(),
                app.resources.items.get(target).unwrap(),
            )
            .unwrap();
    }
    let (mut session, _) = crate::tests::login(&app, 11, 3);
    let id = 4;
    enter_town(&app, &mut session, |loc, completed| {
        app.resources
            .town_shops
            .offers_gear_growth(loc, 110, completed)
    });

    let template = 100051198;
    let initial = app.db.assets(id).unwrap();
    let granted = app
        .db
        .edit_assets(id, initial.revision, |assets, _| {
            for (template, count) in [(template, 1), (10354296, 1), (10354297, 1), (10327283, 2)] {
                assets.grant(app.resources.items.get(template)?, count, Value::Null)?;
            }
            assets
                .items
                .iter_mut()
                .find(|item| item.template == template)
                .unwrap()
                .metadata["reinforcement"] = 7.into();
            assets.gold = 254;
            Ok(())
        })
        .unwrap();
    let target = granted
        .items
        .iter()
        .find(|item| item.template == template)
        .unwrap()
        .clone();
    let mut body = [0u8; 36];
    body[..13].fill(0xA5);
    body[14..16].copy_from_slice(&(target.position.slot + 9).to_le_bytes());
    body[16..20].copy_from_slice(&template.to_le_bytes());
    body[20..24].copy_from_slice(&1u32.to_le_bytes());
    body[24..28].copy_from_slice(&1u32.to_le_bytes());
    assert!(
        app.dispatch(&mut session, gear_growth::GROW, &body, 2)
            .is_err()
    );
    assert_eq!(app.db.assets(id).unwrap(), granted);

    app.db
        .edit_assets(id, granted.revision, |assets, _| {
            assets.gold = 1_000;
            Ok(())
        })
        .unwrap();
    let mut receipts = crate::replay::RecentRequests::default();
    let packets = receipts
        .dispatch(&app, &mut session, gear_growth::GROW, 30, &body, 2)
        .unwrap();
    let ack = packets.last().unwrap();
    assert_eq!(
        (ack.id, ack.body.len(), ack.body[0], ack.body[5]),
        (gear_growth::GROW, 6, 1, 0)
    );
    let saved = app.db.assets(id).unwrap();
    assert_eq!(saved.gold, 745);
    let grown = saved
        .items
        .iter()
        .find(|item| item.template == template)
        .unwrap();
    assert_eq!(grown.identity(), target.identity());
    assert_eq!(grown.position, target.position);
    assert_eq!(grown.fixed_growth(), target.fixed_growth());
    assert_eq!(grown.reinforcement(), 7);
    let limit = app
        .resources
        .equipment
        .gear_growth
        .as_ref()
        .unwrap()
        .limit(app.resources.items.get(template).unwrap())
        .unwrap();
    assert_growth_result(target.growth_exp(), grown.growth_exp(), limit);
    assert!(
        !saved
            .items
            .iter()
            .any(|item| matches!(item.template, 10354296 | 10354297 | 10327283))
    );
    let retry = receipts
        .dispatch(&app, &mut session, gear_growth::GROW, 30, &body, 3)
        .unwrap();
    assert!(!retry.contains(ack));
    assert_eq!(app.db.assets(id).unwrap(), saved);

    let (mut session, town) = crate::tests::login(&app, 11, 3);
    let bag = town
        .iter()
        .find(|packet| packet.kind == 0 && packet.id == 13 && packet.body.first() == Some(&0))
        .unwrap();
    let row = bag.body[5..]
        .chunks_exact(203)
        .find(|row| wire::u32at(row, 2).unwrap() == template)
        .unwrap();
    assert_eq!(&row[0xA7..0xAF], &grown.growth_exp().to_le_bytes());

    enter_town(&app, &mut session, |loc, completed| {
        app.resources
            .town_shops
            .offers_gear_upgrade(loc, 110, completed, &[])
    });
    let mut upgrade = [0u8; 16];
    upgrade[..13].fill(0xC3);
    upgrade[14..16].copy_from_slice(&(target.position.slot + 9).to_le_bytes());
    assert!(
        app.dispatch(&mut session, gear_upgrade::UPGRADE, &upgrade, 4)
            .is_err()
    );
    assert_eq!(app.db.assets(id).unwrap(), saved);
    app.db
        .edit_assets(id, saved.revision, |assets, _| {
            assets.gold = 250_000;
            assets.grant(app.resources.items.get(10327283)?, 300, Value::Null)
        })
        .unwrap();
    let result = app
        .dispatch(&mut session, gear_upgrade::UPGRADE, &upgrade, 5)
        .unwrap();
    let upgraded_template = 100051204u32;
    let request = gear_upgrade::Request::parse(&upgrade).unwrap();
    assert_eq!(result.last(), Some(&request.applied(upgraded_template)));
    let upgraded = app.db.assets(id).unwrap();
    assert_eq!(upgraded.gold, 50_000);
    let newer = upgraded
        .items
        .iter()
        .find(|item| item.template == upgraded_template)
        .unwrap();
    assert_eq!(newer.identity(), grown.identity());
    assert_eq!(newer.position, grown.position);
    assert_eq!(newer.metadata, grown.metadata);

    let fusion_town = |loc, completed: &[u32]| {
        loc == (21, 2)
            && app
                .resources
                .town_shops
                .allows_region(loc, 110, completed, &[])
    };
    enter_town(&app, &mut session, fusion_town);
    let donor_template = 100051173u32;
    let worn = Position::worn(2).unwrap();
    let prepared = app
        .db
        .edit_assets(id, upgraded.revision, |assets, role| {
            assets.equip(&app.resources.items, role, newer.position, worn)?;
            assets.grant(app.resources.items.get(donor_template)?, 1, Value::Null)
        })
        .unwrap();
    let donor = prepared
        .items
        .iter()
        .find(|item| item.template == donor_template)
        .unwrap();
    let mut attach = vec![14, 0];
    attach.extend(upgraded_template.to_le_bytes());
    attach.push(3);
    attach.extend((donor.position.slot + 9).to_le_bytes());
    attach.extend(donor_template.to_le_bytes());
    attach.extend([0, 255, 255, 255, 255, 0]);
    let result = receipts
        .dispatch(&app, &mut session, fusion::FUSE, 31, &attach, 6)
        .unwrap();
    assert_eq!(
        result.last(),
        Some(&fusion::FusionRequest::parse(&attach).unwrap().applied())
    );
    let row = result
        .iter()
        .find(|packet| packet.id == 14 && packet.body.first() == Some(&3))
        .unwrap();
    assert_eq!(row.body[3 + 0x7B] & 4, 4);
    assert_eq!(&row.body[3 + 0x7C..3 + 0x80], &donor_template.to_le_bytes());
    let fused = app.db.assets(id).unwrap();
    assert!(
        !fused
            .items
            .iter()
            .any(|item| item.identity() == donor.identity())
    );
    let fused_item = fused
        .items
        .iter()
        .find(|item| item.identity() == newer.identity())
        .unwrap();
    assert_eq!(fused_item.fusion_template(), Some(donor_template));
    assert_eq!(app.resources.items.fusion_fame(donor_template), 350);
    assert!(result.iter().any(|packet| packet.id == 2265));

    let (mut session, town) = crate::tests::login(&app, 11, 3);
    let joined = town
        .iter()
        .find(|packet| packet.id == 2 && packet.body.first() == Some(&1))
        .unwrap();
    assert!(
        joined
            .body
            .windows(5)
            .any(|bytes| bytes[0] & 4 != 0 && bytes[1..] == donor_template.to_le_bytes())
    );
    enter_town(&app, &mut session, fusion_town);
    let mut detach = attach[..7].to_vec();
    detach.push(0);

    use game::inventory::{BAG_EQUIPMENT_PAGE, Container};
    let full = app
        .db
        .edit_assets(id, fused.revision, |assets, _| {
            let occupied = assets
                .items
                .iter()
                .filter(|item| {
                    item.position.container == Container::Bag
                        && item.position.slot < BAG_EQUIPMENT_PAGE
                })
                .count();
            let free = u32::from(BAG_EQUIPMENT_PAGE) - occupied as u32;
            assets.grant(app.resources.items.get(template)?, free, Value::Null)
        })
        .unwrap();
    let error = receipts
        .dispatch(&app, &mut session, fusion::SEPARATE, 32, &detach, 7)
        .unwrap_err();
    assert!(format!("{error:#}").contains("装备背包没有分离所需的空槽"));
    assert_eq!(app.db.assets(id).unwrap(), full);

    // 只腾出中间一格，返物后首包与重发读回的主背包应保持相同行序。
    let hole = Position::bag(BAG_EQUIPMENT_PAGE / 2).unwrap();
    let index = full
        .items
        .iter()
        .position(|item| item.position == hole && item.template == template)
        .unwrap();
    let mut expected = app
        .db
        .edit_assets(id, full.revision, |assets, _| assets.take(index, 1))
        .unwrap();
    let result = receipts
        .dispatch(&app, &mut session, fusion::SEPARATE, 32, &detach, 8)
        .unwrap();
    let mut returned = donor.clone();
    returned.position = hole;
    expected.items.insert(index, returned);
    expected
        .items
        .iter_mut()
        .find(|item| item.position == worn)
        .unwrap()
        .metadata = newer.metadata.clone();
    expected.revision += 1;
    assert_eq!(app.db.assets(id).unwrap(), expected);
    assert_eq!(result[0].id, 13);
    let row = result[0].body[5..]
        .chunks_exact(203)
        .find(|row| wire::u16at(row, 0).unwrap() == hole.slot + 9)
        .unwrap();
    assert_eq!(wire::u32at(row, 2).unwrap(), donor_template);
    let reply = result.last().unwrap();
    assert_eq!(
        (reply.id, reply.body.len(), reply.body[0]),
        (fusion::SEPARATE, 15, 1)
    );
    assert_eq!(wire::u16at(&reply.body, 8).unwrap(), hole.slot + 9);
    assert_eq!(wire::u32at(&reply.body, 10).unwrap(), donor_template);
    let retry = receipts
        .dispatch(&app, &mut session, fusion::SEPARATE, 32, &detach, 9)
        .unwrap();
    assert_eq!(retry[0], fusion::failed(fusion::SEPARATE, 19));
    assert!(retry[1] == result[0], "分离首包与重传的主背包内容不一致");
    assert_eq!(app.db.assets(id).unwrap(), expected);
}

fn enter_town(app: &App, session: &mut Session, accepts: impl Fn((u32, u32), &[u32]) -> bool) {
    let completed = [3156, 10100];
    let location = (0u32..500)
        .flat_map(|town| (0..20).map(move |area| (town, area)))
        .find(|&location| accepts(location, &completed))
        .expect("雾神版本应包含满足条件的城镇区域");
    eprintln!("workshop location {} / {}", location.0, location.1);
    let mut travel = [0; 13];
    travel[..4].copy_from_slice(&location.0.to_le_bytes());
    travel[4..8].copy_from_slice(&location.1.to_le_bytes());
    app.dispatch(session, 36, &travel, 1).unwrap();
}
