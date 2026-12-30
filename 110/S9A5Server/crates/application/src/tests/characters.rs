use crate::session::Session;
use crate::{App, Config, replay::RecentRequests};
use game::{Repository, inventory::AssetRepository};
use wire::{
    a,
    character::{CHECK_NAME, CREATE, DELETE},
    u16at, u32at,
};

mod roster;

#[test]
fn empty_roster_creates_first_character_and_protects_it_from_legacy_import() {
    let dir = std::env::temp_dir().join(format!("empty-roster-{}", std::process::id()));
    std::fs::create_dir(&dir).unwrap();
    let config = Config {
        database: dir.join("fresh.sqlite"),
        ..Config::default()
    };
    let app = App::from_config(&config).unwrap();
    assert!(app.db.roles().unwrap().is_empty());
    assert!(app.roles().unwrap().is_empty());
    let mut session = Session::new(11, 33102);
    app.dispatch(&mut session, 1, b"\x05\0\0\x0010001", 100)
        .unwrap();
    let packets = app.dispatch(&mut session, 8, &[], 100).unwrap();
    for offset in [7, 13] {
        assert_eq!(u16at(&packets[0].body, offset).unwrap(), 0);
    }
    assert!(app.dispatch(&mut session, 4, &[0, 0], 100).is_err());
    let legacy = dir.join("character-1-skills.json");
    std::fs::write(
        &legacy,
        br#"{"Stage":0,"BonusSP":100,"BonusTP":0,"Pages":[{"Context":0,"Skills":[]}]}"#,
    )
    .unwrap();
    assert!(app.import(&dir).is_err());
    let request = |grow| {
        let mut body = b"\x10\x05\0\0\0Cloud".to_vec();
        body.extend([0, 0, 1, 0, 255, 1, grow, 0, 0, 0, 0]);
        body
    };
    for invalid in [5, 255] {
        assert!(
            app.dispatch(&mut session, CREATE, &request(invalid), 101)
                .is_err()
        );
    }
    assert!(app.db.roster().unwrap().is_empty());
    let created = app
        .dispatch(&mut session, CREATE, &request(3), 102)
        .unwrap();
    assert_eq!(created[0].body[0], 1);
    assert_eq!(u16at(&created[0].body, 1).unwrap(), 0);
    assert_eq!(u16at(&created[1].body, 13).unwrap(), 1);
    let role = app.db.role_at_slot(0).unwrap();
    assert_eq!((role.job, role.grow), (16, 3));
    assert_eq!(
        (role.id, role.name.as_str(), role.created),
        (1, "Cloud", true)
    );
    assert!(app.import(&dir).is_err());
    let assets = app.db.assets(role.id).unwrap();
    assert!(assets.items.iter().any(|item| {
        item.position.container == game::inventory::Container::Worn && item.position.slot == 0
    }));
    app.dispatch(&mut session, 4, &[0, 0], 102).unwrap();
    let entered = app.dispatch(&mut session, 666, &[], 103).unwrap();
    let actor = entered
        .iter()
        .find(|p| p.id == 2 && p.body[0] == 0)
        .unwrap();
    assert_eq!(&actor.body[221..226], b"Cloud");
    assert_eq!(&actor.body[44..61], &[0; 17]);
    drop(app);
    let app = App::from_config(&config).unwrap();
    assert_eq!(app.db.roles().unwrap().len(), 1);
    let restored = app.db.get(role.id).unwrap();
    assert_eq!((restored.job, restored.grow, restored.bonus_sp), (16, 3, 0));
    assert_eq!(app.db.assets(role.id).unwrap(), assets);
    drop(app);
    std::fs::remove_file(legacy).unwrap();
    std::fs::remove_file(config.database).unwrap();
    std::fs::remove_dir(dir).unwrap();
}

#[test]
fn career_catalog_creates_from_declared_jobs_and_short_weapon_tables() {
    let mut catalog = super::app().resources.catalog.clone();
    let mut short = catalog.jobs.remove(&16).unwrap();
    catalog.jobs.clear();
    short.branches = vec![0, 1];
    short.weapons.truncate(2);
    let mut base = short.clone();
    base.branches = vec![0];
    base.weapons.clear();
    catalog.jobs.insert(9, base.clone());
    catalog.jobs.insert(10, base);
    let path = std::env::temp_dir().join(format!("career-catalog-{}.json", std::process::id()));
    let open = |catalog: &resources::Catalog| {
        std::fs::write(&path, serde_json::to_vec(catalog).unwrap()).unwrap();
        let app = App::open(std::path::Path::new(":memory:"), Some(&path)).unwrap();
        std::fs::remove_file(&path).unwrap();
        let mut session = Session::new(11, 33102);
        super::dispatch(&app, &mut session, 1, b"\x05\0\0\x0010001");
        (app, session)
    };
    let request = |job, grow, name: &[u8; 5]| {
        let mut body = vec![job, 5, 0, 0, 0];
        body.extend(name);
        body.extend([0, 0, 1, 0, 255, 1, grow, 0, 0, 0, 0]);
        body
    };
    let (app, mut session) = open(&catalog);
    for (job, grow) in [(16, 1), (9, 2)] {
        let body = request(job, grow, b"Cloud");
        assert!(app.dispatch(&mut session, CREATE, &body, 1_800_000_000).is_err());
    }
    assert!(app.db.roster().unwrap().is_empty());
    let slot = game::inventory::Position::worn(0).unwrap();
    for (job, choice, name) in [(9, 0, b"Amber"), (10, 1, b"River")] {
        let packets = super::dispatch(&app, &mut session, CREATE, &request(job, choice, name));
        let index = u16at(&packets[0].body, 1).unwrap();
        let role = app.db.role_at_slot(index).unwrap();
        assert_eq!((role.job, role.grow), (job, 0));
        let assets = app.db.assets(role.id).unwrap();
        assert!(assets.items.iter().all(|item| item.position != slot));
    }
    catalog.jobs.clear();
    let expected = short.weapons[1];
    catalog.jobs.insert(16, short);
    let (app, mut session) = open(&catalog);
    super::dispatch(&app, &mut session, CREATE, &request(16, 1, b"Cloud"));
    let role = app.db.role_at_slot(0).unwrap();
    assert_eq!((role.job, role.grow), (16, 1));
    let assets = app.db.assets(role.id).unwrap();
    let starter = assets.items.iter().find(|item| item.position == slot).unwrap();
    let weapon = app.resources.items.get(starter.template).unwrap();
    assert_eq!(weapon.client_equipment.unwrap().template, expected);
}

#[test]
fn career_catalog_rejects_missing_creation_resources() {
    let mut catalog = super::app().resources.catalog.clone();
    let mut career = catalog.jobs.remove(&16).unwrap();
    catalog.jobs.clear();
    assert!(catalog.validate().is_err());
    career.weapons.truncate(2);
    catalog.jobs.insert(16, career.clone());
    assert!(catalog.validate().is_err()); // 旧目录仍由授予记录推导其他分支。
    career.branches = vec![0, 1];
    career.grants.push((2, 0, u16::MAX, 1, 1));
    catalog.jobs.insert(16, career.clone());
    catalog.validate().unwrap();
    for weapons in [vec![0], vec![0, 0], vec![0, 1], vec![0, u32::MAX]] {
        catalog.jobs.get_mut(&16).unwrap().weapons = weapons;
        assert!(catalog.validate().is_err());
    }
    catalog.jobs.insert(16, career.clone());
    catalog.jobs.get_mut(&16).unwrap().skills.clear();
    assert!(catalog.validate().is_err());
    for branch in [1, 255] {
        catalog.jobs.insert(16, career.clone());
        catalog.jobs.get_mut(&16).unwrap().grants.push((branch, 0, u16::MAX, 1, 1));
        assert!(catalog.validate().is_err());
    }
}

#[test]
fn partial_roster_reopens_without_adding_fixtures() {
    let fixture = App::fixture(std::path::Path::new(":memory:"), None).unwrap();
    let mut hunter = fixture.db.get(4).unwrap();
    hunter.name = "测试角色".into();
    let expected = fixture.db.assets(hunter.id).unwrap();
    let path = std::env::temp_dir().join(format!("partial-roster-{}.sqlite", std::process::id()));
    let config = Config {
        database: path.clone(),
        ..Default::default()
    };
    drop(
        App::load(
            &config,
            |_, weapons| {
                let template = weapons[&(hunter.job, hunter.grow)];
                Ok(vec![(hunter, Some(template))])
            },
            false,
        )
        .unwrap(),
    );
    let sql = rusqlite::Connection::open(&path).unwrap();
    sql.execute("UPDATE characters SET slot=2 WHERE id=4", [])
        .unwrap();
    drop(sql);
    let app = App::open(&path, None).unwrap();
    assert_eq!(app.db.roles().unwrap().len(), 1);
    assert!(app.db.role_at_slot(0).is_err());
    assert_eq!(app.db.role_at_slot(2).unwrap().id, 4);
    assert_eq!(app.db.assets(4).unwrap(), expected);
    let (_, town) = crate::tests::login(&app, 11, 2);
    let actor = &town
        .iter()
        .find(|p| p.id == 2 && p.body[0] == 0)
        .unwrap()
        .body;
    assert_eq!(
        wire::character::request_name(&actor[217..]).unwrap().0,
        "测试角色"
    );
    assert_eq!(&actor[44..52], &actor[221..229]);
    drop(app);
    let reopened = App::open(&path, None).unwrap();
    assert_eq!(reopened.db.roles().unwrap().len(), 1);
    assert_eq!(reopened.db.role_at_slot(2).unwrap().id, 4);
    assert_eq!(reopened.db.assets(4).unwrap(), expected);
    drop(reopened);
    std::fs::remove_file(path).unwrap();
}

#[test]
fn new_character_town_transition_restores_committed_position_after_reopen() {
    use crate::tests::login;
    use game::Repository;

    let database =
        std::env::temp_dir().join(format!("s9a5-town-pos-{}.sqlite", std::process::id()));
    let config = Config {
        database: database.clone(),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    let mut session = Session::new(11, 33102);
    app.dispatch(&mut session, 1, b"\x05\0\0\x0010001", 100)
        .unwrap();
    let mut create = b"\0\x05\0\0\0Trail".to_vec();
    create.extend([0, 0, 0, 0, 0, 255, 0, 0, 0]);
    let created = app.dispatch(&mut session, CREATE, &create, 100).unwrap();
    let slot = u16at(&created[0].body, 1).unwrap();
    let role = app.db.role_at_slot(slot).unwrap();
    let select = |app: &App, channel, slot: u16| {
        let mut session = Session::new(channel, 33102);
        app.dispatch(&mut session, 1, b"\x05\0\0\x0010001", 100)
            .unwrap();
        app.dispatch(&mut session, 4, &slot.to_le_bytes(), 100)
            .unwrap();
        let entered = app.dispatch(&mut session, 666, &[], 100).unwrap();
        (session, entered)
    };
    let (mut session, _) = select(&app, 11, slot);
    let initial = session.town_position().unwrap();
    let mut change = Vec::new();
    change.extend(129u32.to_le_bytes());
    change.extend(7u32.to_le_bytes());
    change.extend(380u16.to_le_bytes());
    change.extend(212u16.to_le_bytes());
    change.push(3);
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_town AFTER UPDATE ON characters
        BEGIN SELECT RAISE(ABORT,'town rollback'); END;",
    )
    .unwrap();
    let error = app.dispatch(&mut session, 36, &change, 101).unwrap_err();
    assert!(format!("{error:#}").contains("town rollback"));
    assert_eq!(session.town_position(), Some(initial));
    assert_eq!(app.db.get(role.id).unwrap().last_town, None);
    sql.execute_batch("DROP TRIGGER reject_town").unwrap();
    let moved = app.dispatch(&mut session, 36, &change, 102).unwrap();
    assert_eq!(moved[0], a(36, [1]));
    assert_eq!(
        app.db.get(role.id).unwrap().last_town,
        session.town_position()
    );
    let mut teleport = vec![0; 16];
    teleport[7..11].copy_from_slice(&98u32.to_le_bytes());
    teleport[11] = 3;
    teleport[12..14].copy_from_slice(&641u16.to_le_bytes());
    teleport[14..].copy_from_slice(&179u16.to_le_bytes());
    app.dispatch(&mut session, 237, &teleport, 103).unwrap();
    let expected = session.town_position().unwrap();
    app.dispatch(&mut session, 35, &[0, 2, 0, 1, 5], 104)
        .unwrap();
    assert_ne!(session.town_position(), Some(expected));
    assert_eq!(app.db.get(role.id).unwrap().last_town, Some(expected));
    drop(sql);
    drop(app);

    let app = App::fixture_from_config(&config).unwrap();
    let (island, _) = select(&app, 91, slot);
    assert_eq!(island.town_region(), Some((178, 1)));
    let (restored, packets) = select(&app, 11, slot);
    assert_eq!(restored.town_position(), Some(expected));
    let place = &packets.iter().find(|packet| packet.id == 23).unwrap().body;
    assert_eq!(
        (u32at(place, 2).unwrap(), u32at(place, 6).unwrap()),
        (98, 3)
    );
    assert_eq!(
        (u16at(place, 10).unwrap(), u16at(place, 12).unwrap()),
        (641, 179)
    );
    let (old, _) = login(&app, 11, 0);
    assert_eq!(old.town_region(), Some((39, 0)));
    drop(app);
    std::fs::remove_file(database).unwrap();
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn pvf_careers_create_and_enter_through_the_protocol() {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })
    .unwrap();
    let catalog = &app.resources.catalog;
    assert_eq!(catalog.experience.len(), 110);
    assert!(catalog.experience[109] > u64::from(u32::MAX));
    let spawn = catalog.starting_town.unwrap();
    assert_eq!(
        (spawn.town, spawn.area, spawn.x, spawn.y),
        (38, 1, 561, 234)
    );
    let mut session = Session::new(11, 33102);
    app.dispatch(&mut session, 1, b"\x05\0\0\x0010001", 100)
        .unwrap();
    app.dispatch(&mut session, 4, &1u16.to_le_bytes(), 100)
        .unwrap();
    app.dispatch(&mut session, 666, &[], 100).unwrap();
    assert_eq!(session.town_region(), Some((39, 0)));
    app.dispatch(&mut session, 7, &[], 100).unwrap();
    assert_eq!(catalog.jobs.len(), 17);
    assert_eq!(catalog.jobs[&16].fame_profiles.get(&3), Some(&1));
    assert_eq!(catalog.forging_fame_ranks.get(&8), Some(&13));
    let island = &catalog.dungeons[2];
    assert_eq!(island.room_exits, [1, 5, 5, 5, 4]);
    assert!(island.connects([0, 0], [1, 0]) && island.connects([1, 0], [0, 0]));
    assert!(island.connects([1, 0], [2, 0]) && !island.connects([1, 0], [3, 0]));
    let weapon = resources::items::ItemCatalog::parse(
        br#"[{
        "template":811269,"name":"Trial weapon","equipment_slot":0,"minimum_level":100,
        "max_stack":1,"fame":400,"enhancement_fame_rarity":4,
        "client_equipment":{"template":811269,"durability":30}
    }]"#,
    )
    .unwrap();
    let support = game::Role::new_character(catalog, "Support".into(), 16, 1).unwrap();
    let shooter = game::Role::new_character(catalog, "Shooter".into(), 16, 3).unwrap();
    let gear = |rank, forge, dimensional| {
        [game::equipment::EquippedEnhancement {
            template: 811269,
            rank,
            forge,
            dimensional,
            ..Default::default()
        }]
    };
    assert_eq!(support.fame(catalog, &weapon, gear(13, 0, 0)), 400);
    let forged = support.fame(catalog, &weapon, gear(13, 8, 0));
    assert_eq!(forged, support.fame(catalog, &weapon, gear(0, 8, 0)));
    assert!(forged > 400);
    assert_eq!(shooter.fame(catalog, &weapon, gear(0, 8, 0)), 400);
    assert_eq!(shooter.fame(catalog, &weapon, gear(13, 0, 0)), forged);
    let amplified = support.fame(catalog, &weapon, gear(13, 0, 4));
    assert!(amplified > forged);
    assert_eq!(support.fame(catalog, &weapon, gear(13, 0, 3)), 400);
    assert_eq!(support.fame(catalog, &weapon, gear(13, 8, 4)), amplified);
    assert_eq!(shooter.fame(catalog, &weapon, gear(13, 0, 4)), forged);
    assert_eq!(shooter.fame(catalog, &weapon, gear(13, 0, 3)), amplified);
    let mut verified = 0;
    let mut equipped = 0;
    for (&job, career) in &catalog.jobs {
        for &grow in &career.branches {
            let name = format!("Career{job}B{grow}");
            let mut named = (name.len() as u32).to_le_bytes().to_vec();
            named.extend(name.as_bytes());
            let mut request = vec![job];
            request.extend(&named);
            // Single-branch careers use selection button 1 and save branch 0.
            let choice = if career.branches == [0] { 1 } else { grow };
            request.extend([0, 0, 0, 0, 255, 0, choice, 0, 0, 0, 0]);
            let created = app
                .dispatch(&mut session, CREATE, &request, 100)
                .unwrap_or_else(|e| panic!("建角失败 job={job} grow={grow}: {e:#}"));
            let slot = u16at(&created[0].body, 1).unwrap();
            let role = app.db.role_at_slot(slot).unwrap();
            assert_eq!((role.job, role.grow, role.level), (job, grow, 1));
            let assets = app.db.assets(role.id).unwrap();
            let starter = assets.items.iter().find(|item| {
                item.position.container == game::inventory::Container::Worn
                    && item.position.slot == 0
            });
            let expected = career.weapons.get(usize::from(grow)).copied().unwrap_or_default();
            if expected > 1 {
                let weapon = app.resources.items.get(starter.unwrap().template).unwrap();
                assert_eq!(weapon.client_equipment.unwrap().template, expected);
                equipped += 1;
            } else {
                assert_eq!(grow, 0);
                assert!(starter.is_none());
            }
            app.dispatch(&mut session, 4, &slot.to_le_bytes(), 100)
                .unwrap();
            let entered = app.dispatch(&mut session, 666, &[], 100).unwrap();
            let town = &entered.iter().find(|packet| packet.id == 23).unwrap().body;
            assert_eq!(session.town_region(), Some((spawn.town, spawn.area)));
            assert_eq!(u16at(town, 10).unwrap(), spawn.x);
            assert_eq!(u16at(town, 12).unwrap(), spawn.y);
            let actor = &entered
                .iter()
                .find(|p| p.id == 2 && p.body[0] == 0)
                .unwrap()
                .body;
            let end = 221 + name.len();
            assert_eq!(u16at(actor, 215).unwrap(), role.id);
            assert_eq!(&actor[221..end], name.as_bytes());
            assert_eq!(&actor[end..end + 3], &[job, grow, 1]);
            assert!(entered.iter().any(|p| p.id == 19));
            app.dispatch(&mut session, 7, &[], 100).unwrap();
            let mut delete = slot.to_le_bytes().to_vec();
            delete.extend(named);
            app.dispatch(&mut session, DELETE, &delete, 100).unwrap();
            assert!(app.db.role_at_slot(slot).is_err());
            verified += 1;
        }
    }
    assert_eq!((verified, equipped), (82, 67));
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn pvf_career_growth_and_skill_purchase_refund_are_consistent() {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let catalog =
        resources::prepare_pvf(&mut resources::pvf::Archive::open(&path).unwrap()).unwrap();
    let mut verified = 0;
    for (&job, career) in &catalog.jobs {
        for grow in (0..=15).filter(|&grow| career.supports_creation(grow)) {
            let mut role = game::Role::new_character(&catalog, "Trail".into(), job, grow).unwrap();
            for (index, &boundary) in catalog.experience.iter().enumerate().skip(1) {
                let award = boundary - role.cumulative_experience(&catalog).unwrap();
                role.gain_experience(&catalog, award).unwrap();
                assert_eq!(usize::from(role.level), index + 1);
            }
            let point_balance = role.points(&catalog).unwrap();
            let (&id, price) = career
                .skills
                .values()
                .find_map(|skill| {
                    let rank = role
                        .skills
                        .iter()
                        .find(|row| row.id == skill.id)
                        .map_or(0, |r| r.level);
                    let price = skill.price(rank.checked_add(1)?, false).ok()?;
                    if price <= 0 || skill.tp || skill.fixed {
                        return None;
                    }
                    let mut probe = role.clone();
                    probe.learn(&catalog, &[(skill.id, 1)]).ok()?;
                    Some((&skill.id, price as u16))
                })
                .unwrap_or_else(|| panic!("职业 {job} 分支 {grow} 没有可学习的技能"));
            role.learn(&catalog, &[(id, 1)]).unwrap();
            assert_eq!(
                role.points(&catalog).unwrap(),
                (point_balance.0 - price, point_balance.1)
            );
            role.learn(&catalog, &[(id, -1)]).unwrap();
            assert_eq!(role.points(&catalog).unwrap(), point_balance);
            verified += 1;
        }
    }
    // 与协议建角用例一致，包含未转职及外传职业的基础分支。
    assert_eq!(verified, 82);
}

#[test]
fn solo_settlement_persists_experience_and_skill_points_once() {
    use crate::{SoloConfig, tests::login};
    use wire::n;

    let dir = std::env::temp_dir().join(format!("s9a5-growth-{}", std::process::id()));
    std::fs::create_dir_all(&dir).unwrap();
    let database = dir.join("growth.sqlite");
    let catalog_file = dir.join("catalog.json");
    let dungeon = dir.join("dungeon.json");
    let mut catalog: resources::Catalog =
        serde_json::from_slice(include_bytes!("../../../../resources/catalog.json")).unwrap();
    catalog.experience = (0..110).map(|step| step * 100).collect();
    std::fs::write(&catalog_file, serde_json::to_vec(&catalog).unwrap()).unwrap();
    std::fs::write(
        &dungeon,
        br#"{
        "id":998,"town":39,"area":0,"clear_experience":250,
        "rooms":[{"cell":[0,0],"map":1100,"monsters":[
            {"ordinal":1,"template":7301,"level":1,"boss":true}
        ]}]
    }"#,
    )
    .unwrap();
    let config = Config {
        database: database.clone(),
        catalog: Some(catalog_file.clone()),
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    let (mut session, _) = login(&app, 11, 0);
    let before = app.db.get(1).unwrap();
    let before_assets = app.db.assets(1).unwrap();
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&998u32.to_le_bytes());
    app.dispatch(&mut session, 15, &[0; 4], 100).unwrap();
    app.dispatch(&mut session, 16, &entry, 100).unwrap();
    assert!(app.dispatch(&mut session, 46, &[], 101).is_err());
    app.dispatch(&mut session, 37, &[], 101).unwrap();
    let key = session.solo.as_ref().unwrap().keys()[0];
    let mut death = u32::from(key).to_le_bytes().to_vec();
    death.extend(1u16.to_le_bytes());
    app.dispatch(&mut session, 39, &death, 103).unwrap();
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER fail_experience AFTER UPDATE OF state ON characters
         BEGIN SELECT RAISE(ABORT,'experience rollback'); END;",
    )
    .unwrap();
    let error = app.dispatch(&mut session, 46, &[], 104).unwrap_err();
    assert!(format!("{error:#}").contains("experience rollback"));
    assert_eq!(app.db.solo_run(1, 998).unwrap(), session.solo);
    assert!(!session.solo.as_ref().unwrap().settled);
    assert_eq!(app.db.get(1).unwrap().experience, before.experience);
    assert_eq!(session.level(), Some(1));
    sql.execute_batch("DROP TRIGGER fail_experience").unwrap();

    let result = app.dispatch(&mut session, 46, &[], 104).unwrap();
    let after = app.db.get(1).unwrap();
    assert_eq!((after.level, after.experience), (3, Some(250)));
    assert_eq!(session.level(), Some(3));
    let (sp, tp) = after.points(&catalog).unwrap();
    assert_eq!(
        u32::from(sp),
        (catalog.sp[3] - catalog.sp[1]) as u32 + u32::from(before.points(&catalog).unwrap().0)
    );
    let mut notice = [0; 91];
    notice[0] = 3;
    notice[1..9].copy_from_slice(&250u64.to_le_bytes());
    for (offset, value) in [(13, sp), (15, sp), (17, tp), (19, tp)] {
        notice[offset..offset + 2].copy_from_slice(&value.to_le_bytes());
    }
    assert_eq!(result[2].id, 35);
    assert_eq!(result[3], n(37, notice));
    assert_eq!(result[4].id, 19);
    assert_eq!(
        app.dispatch(&mut session, 46, &[], 105).unwrap(),
        result[..4]
    );
    assert_eq!(app.db.assets(1).unwrap(), before_assets);
    drop(app);

    let app = App::fixture_from_config(&config).unwrap();
    let (mut resumed, _) = login(&app, 11, 0);
    assert_eq!(resumed.level(), Some(3));
    app.dispatch(&mut resumed, 15, &[0; 4], 110).unwrap();
    app.dispatch(&mut resumed, 16, &entry, 110).unwrap();
    app.dispatch(&mut resumed, 37, &[], 110).unwrap();
    assert_eq!(
        app.dispatch(&mut resumed, 46, &[], 110).unwrap(),
        result[..4]
    );
    assert_eq!(app.db.get(1).unwrap().experience, Some(250));
    app.dispatch(&mut resumed, 72, &[1, 0, 1], 111).unwrap();
    assert!(app.db.solo_run(1, 998).unwrap().is_none());
    assert_eq!(app.db.get(1).unwrap().skills, after.skills);
    drop(app);
    drop(sql);
    for file in [catalog_file, dungeon, database] {
        std::fs::remove_file(file).unwrap();
    }
    std::fs::remove_dir(dir).unwrap();
}

#[test]
fn quest_claim_commits_growth_progress_and_gold_together() {
    use crate::tests::login;
    use game::quests::ProgressRepository;

    let database =
        std::env::temp_dir().join(format!("s9a5-quest-growth-{}.sqlite", std::process::id()));
    let catalog_file = database.with_extension("catalog.json");
    let milestones = database.with_extension("milestones.json");
    let mut catalog: resources::Catalog =
        serde_json::from_slice(include_bytes!("../../../../resources/catalog.json")).unwrap();
    catalog.experience = (0..110).map(|step| step * 100).collect();
    std::fs::write(&catalog_file, serde_json::to_vec(&catalog).unwrap()).unwrap();
    std::fs::write(
        &milestones,
        br#"[{"id":33,"name":"First training", "target":1,
        "track_practice":true,"client_quest":35020,"experience":121,"gold":40}]"#,
    )
    .unwrap();
    let config = Config {
        database: database.clone(),
        catalog: Some(catalog_file.clone()),
        milestones: Some(milestones.clone()),
        ..Default::default()
    };
    let mut app = App::fixture_from_config(&config).unwrap();
    let (mut session, _) = login(&app, 11, 0);
    let quest = |op: u16, len| {
        let mut body = op.to_le_bytes().to_vec();
        body.extend(35020u16.to_le_bytes());
        body.resize(len, 0);
        body
    };
    let reject_projection = |app: &mut App, session: &mut Session, op| {
        let before = app.db.progress(1, 33).unwrap();
        let town = &mut app.wire.characters[0].town;
        let index = town
            .iter()
            .position(|p| (p.kind, p.id) == (0, 342))
            .unwrap();
        let saved = town.remove(index);
        let body = quest(op, if op == 34 { 10 } else { 4 });
        let error = app.dispatch(session, op, &body, 3).unwrap_err();
        assert_eq!(error.to_string(), "缺少基础任务完成列表");
        assert_eq!(app.db.progress(1, 33).unwrap(), before);
        app.wire.characters[0].town.insert(index, saved);
    };
    reject_projection(&mut app, &mut session, 31);
    app.dispatch(&mut session, 31, &quest(31, 4), 1).unwrap();
    reject_projection(&mut app, &mut session, 32);
    let mut enter = [0; 25];
    enter[..4].copy_from_slice(&5000u32.to_le_bytes());
    for (op, body) in [(15, &enter[..4]), (16, &enter[..]), (37, &[]), (42, &[])] {
        app.dispatch(&mut session, op, body, 2).unwrap();
    }
    assert_eq!(app.db.progress(1, 33).unwrap().completed, 1);
    let original = app.db.assets(1).unwrap();
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_growth AFTER UPDATE OF state ON characters
        BEGIN SELECT RAISE(ABORT,'quest growth rollback'); END;",
    )
    .unwrap();
    let req = quest(34, 10);
    let error = app.dispatch(&mut session, 34, &req, 3).unwrap_err();
    assert!(format!("{error:#}").contains("quest growth rollback"));
    assert!(!app.db.progress(1, 33).unwrap().claimed);
    assert_eq!(app.db.assets(1).unwrap(), original);
    assert_eq!(session.level(), Some(1));
    sql.execute_batch("DROP TRIGGER reject_growth").unwrap();
    let experience = app.db.get(1).unwrap().experience;
    reject_projection(&mut app, &mut session, 34);
    assert_eq!(app.db.assets(1).unwrap(), original);
    assert_eq!(app.db.get(1).unwrap().experience, experience);
    assert_eq!(session.level(), Some(1));
    let claimed = app.dispatch(&mut session, 34, &req, 3).unwrap();
    let notice = claimed.iter().find(|p| p.kind == 0 && p.id == 37).unwrap();
    assert_eq!(notice.body[0], 2);
    assert_eq!(
        u64::from_le_bytes(notice.body[1..9].try_into().unwrap()),
        121
    );
    assert_eq!(session.level(), Some(2));
    assert_eq!(app.db.assets(1).unwrap().gold, original.gold + 40);
    assert!(app.db.progress(1, 33).unwrap().claimed);
    let repeated = app.dispatch(&mut session, 34, &req, 4).unwrap();
    assert!(!repeated.iter().any(|p| p.id == 37));
    drop(sql);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.get(1).unwrap().experience, Some(121));
    assert!(app.db.progress(1, 33).unwrap().claimed);
    assert_eq!(app.db.assets(1).unwrap().gold, original.gold + 40);
    drop(app);
    for file in [catalog_file, milestones, database] {
        std::fs::remove_file(file).unwrap();
    }
}

#[test]
fn new_character_can_enter_then_delete_and_reuse_slot_without_reusing_id() {
    let database =
        std::env::temp_dir().join(format!("s9a5-character-{}.sqlite", std::process::id()));
    let config = Config {
        database: database.clone(),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    let original = app.db.roster().unwrap();
    let original_bag = app.db.assets(2).unwrap();
    let mut session = Session::new(11, 33102);
    let mut recent = RecentRequests::default();
    let named = |name: &str| {
        let mut out = (name.len() as u32).to_le_bytes().to_vec();
        out.extend(name.as_bytes());
        out
    };
    let make_create = |name: &str| {
        let mut request = vec![0];
        request.extend(named(name));
        request.extend([0, 0, 0, 0, 255, 0, 0, 0, 0]);
        request
    };
    let create = make_create("Lantern");
    let mut plain_archer = vec![16];
    plain_archer.extend(named("Windsong"));
    plain_archer.extend([0, 0, 0, 0, 255, 0, 0, 0, 0, 0, 0]);
    let (name, job, grow) = wire::character::create_request(&plain_archer).unwrap();
    let native = game::Role::new_character(&app.resources.catalog, name, job, grow).unwrap();
    assert_eq!((native.job, native.grow, native.level), (16, 0, 1));
    assert!(app.dispatch(&mut session, CREATE, &create, 100).is_err());
    app.dispatch(&mut session, 1, b"\x05\0\0\x0010001", 100)
        .unwrap();
    assert_eq!(
        app.dispatch(&mut session, CHECK_NAME, &named("Lantern"), 100)
            .unwrap(),
        [a(CHECK_NAME, [1])]
    );
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_character AFTER INSERT ON character_assets
         BEGIN SELECT RAISE(ABORT,'character rollback'); END;",
    )
    .unwrap();
    let error = recent
        .dispatch(&app, &mut session, CREATE, 1, &create, 100)
        .unwrap_err();
    assert!(format!("{error:#}").contains("character rollback"));
    assert_eq!(app.db.roster().unwrap().len(), original.len());
    sql.execute_batch("DROP TRIGGER reject_character").unwrap();
    let created = recent
        .dispatch(&app, &mut session, CREATE, 1, &create, 100)
        .unwrap();
    let slot = u16at(&created[0].body, 1).unwrap();
    assert_eq!(slot, 5);
    assert_eq!(&created[0].body[7..], b"Lantern");
    assert_eq!(u16at(&created[1].body, 7).unwrap(), 6);
    assert_eq!(u16at(&created[1].body, 13).unwrap(), 6);
    let role = app.db.role_at_slot(slot).unwrap();
    assert_eq!(
        (role.id, role.name.as_str(), role.level, role.stage),
        (6, "Lantern", 1, 0)
    );
    assert_eq!(
        recent
            .dispatch(&app, &mut session, CREATE, 1, &create, 100)
            .unwrap(),
        [a(CREATE, [0, 2, 0]), created[1].clone()]
    );
    assert!(
        app.dispatch(&mut session, CREATE, &make_create("lantern"), 100)
            .is_err()
    );
    let selected = app
        .dispatch(&mut session, 4, &slot.to_le_bytes(), 100)
        .unwrap();
    assert_eq!(
        u32at(
            &selected.iter().find(|packet| packet.id == 4).unwrap().body,
            9
        )
        .unwrap(),
        6
    );
    let entered = app.dispatch(&mut session, 666, &[], 100).unwrap();
    let actor = entered
        .iter()
        .find(|p| p.id == 2 && p.body[0] == 0)
        .unwrap();
    assert_eq!(u16at(&actor.body, 215).unwrap(), 6);
    assert_eq!(&actor.body[221..228], b"Lantern");
    assert_eq!(
        u32at(
            &entered.iter().find(|packet| packet.id == 342).unwrap().body,
            0
        )
        .unwrap(),
        0
    );
    let mut delete = slot.to_le_bytes().to_vec();
    delete.extend(named("Lantern"));
    assert!(app.dispatch(&mut session, DELETE, &delete, 100).is_err());
    app.dispatch(&mut session, 7, &[], 100).unwrap();
    let mut wrong = slot.to_le_bytes().to_vec();
    wrong.extend(named("Wrong"));
    assert!(app.dispatch(&mut session, DELETE, &wrong, 100).is_err());
    sql.execute_batch(
        "CREATE TRIGGER reject_delete BEFORE DELETE ON characters
         BEGIN SELECT RAISE(ABORT,'deletion rollback'); END;",
    )
    .unwrap();
    let error = recent
        .dispatch(&app, &mut session, DELETE, 2, &delete, 100)
        .unwrap_err();
    assert!(format!("{error:#}").contains("deletion rollback"));
    assert!(app.db.assets(role.id).is_ok());
    sql.execute_batch("DROP TRIGGER reject_delete").unwrap();
    let deleted = recent
        .dispatch(&app, &mut session, DELETE, 2, &delete, 100)
        .unwrap();
    assert_eq!(deleted[0], a(DELETE, [1, 0, 5, 0]));
    assert_eq!(u16at(&deleted[1].body, 13).unwrap(), 5);
    assert_eq!(
        recent
            .dispatch(&app, &mut session, DELETE, 2, &delete, 100)
            .unwrap(),
        [a(DELETE, [0, 2, 0]), deleted[1].clone()]
    );
    assert!(app.db.assets(role.id).is_err());
    assert!(app.db.role_at_slot(slot).is_err());

    // 同一连接重用角色槽后，旧删除请求不能影响新角色。
    app.dispatch(&mut session, CREATE, &make_create("Copper"), 100)
        .unwrap();
    assert_eq!(app.db.role_at_slot(slot).unwrap().id, 7);
    let stale = recent
        .dispatch(&app, &mut session, DELETE, 2, &delete, 100)
        .unwrap();
    assert_eq!(stale[0], a(DELETE, [0, 2, 0]));
    assert_eq!(u16at(&stale[1].body, 13).unwrap(), 6);
    drop(app);

    let app = App::fixture_from_config(&config).unwrap();
    assert!(app.check_account(&session).is_err());
    assert_eq!(app.db.role_at_slot(slot).unwrap().id, 7);
    assert_eq!(app.db.assets(2).unwrap(), original_bag);
    for ((slot, role), (before_slot, before_role)) in app.db.roster().unwrap().iter().zip(original)
    {
        assert_eq!(
            (*slot, role.id, &role.skills),
            (before_slot, before_role.id, &before_role.skills)
        );
    }
    assert_eq!(
        sql.query_row("SELECT count(*) FROM pragma_foreign_key_check", [], |row| {
            row.get::<_, u32>(0)
        })
        .unwrap(),
        0
    );
    drop(app);
    drop(sql);
    std::fs::remove_file(database).unwrap();
}
