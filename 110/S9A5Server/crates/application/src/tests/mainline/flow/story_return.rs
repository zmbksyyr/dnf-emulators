use super::*;
use crate::handlers::accounts::LOCAL_ACCOUNT;
use resources::{TownSpawn, quests::quest_progress_id};

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，逐条验证剧情通关后的城镇落点"]
fn v50_story_return_commits_position_with_exit() -> Result<()> {
    let mut config = Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    };
    config.features.debug_epic_fame_top_up = true;
    let mut app = App::fixture_from_config(&config)?;
    let mut role = app.db.role_at_slot(1)?;
    role.created = true;
    role.level = 110;
    role.stage = 3;
    role.experience = None;
    role.skills.clear();
    role.pending_tutorial = None;
    let weapon = app
        .resources
        .starter_weapons
        .get(&(role.job, role.grow))
        .copied();
    let cat = &app.resources.quests.native_quests;
    for (id, town, area, x, y) in [
        (13733, 139, 0, 730, 290),
        (21018, 139, 0, 730, 290),
        (21060, 139, 0, 730, 290),
        (21166, 177, 0, 1415, 250),
        (21185, 175, 0, 1320, 252),
        (21221, 169, 0, 550, 330),
        (21224, 169, 0, 550, 330),
        (21284, 169, 0, 485, 330),
        (22545, 168, 6, 615, 265),
        (22549, 184, 1, 509, 338),
        (22556, 184, 1, 770, 220),
    ] {
        // 每条从独立的前置历史开始。只预置入口，清场、交付与离场均发正式命令。
        app.db = store::Store::open(
            std::path::Path::new(":memory:"),
            LOCAL_ACCOUNT,
            &[(role.clone(), weapon)],
            app.shared_materials,
        )?;
        for prior in sweep::prior(cat, id, role.job, role.grow) {
            app.db
                .record_progress(role.id, quest_progress_id(prior), |p| {
                    p.claimed = true;
                    Ok(())
                })?;
        }
        let quest = cat.get(id).context("缺少剧情任务")?;
        let rejoin = || -> Result<Session> {
            let mut s = Session::new(11, 33102);
            app.dispatch(&mut s, 1, b"\x05\0\0\x0010001", 1)?;
            app.dispatch(&mut s, 8, &[], 1)?;
            app.dispatch(&mut s, 4, &0u16.to_le_bytes(), 1)?;
            app.dispatch(&mut s, 666, &[], 1)?;
            Ok(s)
        };
        let mut s = rejoin()?;
        let (dungeon, _) = app
            .resources
            .quests
            .story_room(quest)
            .context("缺少剧情副本")?;
        command(&app, &mut s, 31, id, &[]).with_context(|| format!("接取 {id}"))?;
        battle(&app, &mut s, id, dungeon).with_context(|| format!("清场 {id}"))?;
        assert!(app.story_return(&s)?.is_none());
        command(&app, &mut s, 34, id, &[255, 255, 1, 0, 255, 255])?;
        let expected = Some(TownSpawn { town, area, x, y });
        assert_eq!(app.story_return(&s)?, expected, "剧情任务 {id}");
        let before = app.db.get(role.id)?.last_town;
        app.dispatch(&mut s, 72, &[2, 2, 1], 104)?;
        assert!(s.solo.is_some());
        assert_eq!(app.db.get(role.id)?.last_town, before);
        let packets = if id == 13733 {
            app.dispatch(&mut s, 42, &[], 105)?
        } else {
            app.dispatch(&mut s, 72, &[1, 2, 1], 105)?
        };
        assert_eq!(s.town_position(), expected, "任务 {id} 返城");
        assert!(packets.contains(&s.loc.area_update(role.id)));
        assert!(packets.contains(&s.loc.users(role.id)));
        assert!(packets.iter().any(|p| p.kind == 0 && p.id == 5));
        assert!(app.db.solo_run(role.id, dungeon)?.is_none());
        assert_eq!(app.db.get(role.id)?.last_town, expected);
        assert_eq!(rejoin()?.town_position(), expected, "任务 {id} 重登");
    }
    Ok(())
}
