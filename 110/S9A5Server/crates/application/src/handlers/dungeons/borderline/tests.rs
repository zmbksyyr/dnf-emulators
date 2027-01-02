use super::*;
use crate::{Config, SoloConfig, tests::login};
use anyhow::Context;
use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
use resources::{dungeons::PvfDungeon, quests::quest_progress_id};

#[test]
#[ignore = "需要本版 S9A5_PVF_INPUT，合成已绑定的频道95会话"]
fn v50_borderline_preflight_checks_native_channel_party_task_and_tiers_without_writes() -> Result<()> {
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into(),
        }),
        solo_dungeon: Some(SoloConfig::Pvf(PvfDungeon {
            id: 100003221, town: 162, area: 1, selection: 0, maze: 0,
            drops: Default::default(), clear_experience: None,
        })),
        ..Config::default()
    })?;
    let entry = app.resources.borderline_admission.as_ref().context("缺少异面边界原生入口")?;
    let channel_quest = quest_progress_id(u16::try_from(entry.channel_quest)?);
    let join_quest = quest_progress_id(u16::try_from(entry.join_quest)?);
    assert!(app.quest_progress_ids().any(|id| id == channel_quest));
    assert!(app.quest_progress_ids().any(|id| id == join_quest));
    assert!(app.resources.solo_dungeons.contains_key(&100003221));
    assert!(!app.resources.solo_dungeons.contains_key(&entry.dungeon));

    // 旧角色模板的完成历史用于合成入城，实际两项交付由独立测试库设置。
    for character in &mut app.wire.characters {
        if let Some(history) = character.town.iter_mut().find(|p| p.id == 342) {
            let mut completed = wire::quests::known_completed(&history.body)?;
            completed.retain(|id| !matches!(*id, 22599 | 22600));
            history.body = (completed.len() as u32).to_le_bytes().to_vec();
            history.body.extend(completed.into_iter().flat_map(u32::to_le_bytes));
        }
    }
    app.resources.catalog.fame = 55034;
    let mut client = ClientSession::new(11, 33102);
    client.session = login(&app, 11, 1).0;
    let character = client.session.selected.unwrap();
    let channel_eligible = |app: &App, client: &ClientSession| -> Result<bool> {
        let snapshot = app.entrance_snapshot(&client.session)?.context("缺少当前角色")?;
        let entry = app.resources.borderline_admission.as_ref().context("缺少原生入口")?;
        Ok(entry.meets_channel_conditions(snapshot.role.level, &snapshot.quests.completed, snapshot.fame))
    };
    assert!(!channel_eligible(&app, &client)?);
    client.session.loc = wire::town::Location::new(199, 1, 0, 0);
    assert_eq!(client.borderline_preflight(&app, 2)?, None);
    client.session.channel = 95;
    assert_eq!(client.borderline_preflight(&app, 2)?, None);
    app.db.record_progress(character, join_quest, |p| {
        p.accepted = true;
        p.completed = 1;
        Ok(())
    })?;
    app.db.record_progress(character, channel_quest, |p| {
        p.accepted = true;
        p.completed = 1;
        p.claimed = true;
        Ok(())
    })?;
    // 频道条件可供已有资源读取；当前地理位置及未交入队任务不改变频道资格。
    let (checked, writes) = store::observe_writes(|| -> Result<()> {
        for (channel, town, area) in [(11, 162, 1), (95, 199, 0), (95, 199, 1), (95, 199, 2)] {
            client.session.channel = channel;
            client.session.loc = wire::town::Location::new(town, area, 0, 0);
            assert!(channel_eligible(&app, &client)?);
            assert_eq!(client.borderline_preflight(&app, 0)?, None);
            let routes = app.solo_routes_here(&client.session, None);
            assert!(routes.iter().all(|route| route.id != 100003694));
            if channel == 11 {
                assert!(routes.iter().any(|route| route.id == 100003221));
            }
        }
        Ok(())
    });
    checked?;
    assert_eq!((writes.commits, writes.rollbacks, writes.failures), (0, 0, 0));
    app.resources.catalog.fame = 44871;
    client.session.epic_fame_floor = 55034;
    assert_eq!(app.town_entry(character)?.fame, 44871);
    assert!(!channel_eligible(&app, &client)?);
    app.resources.catalog.fame = 44872;
    assert!(channel_eligible(&app, &client)?);
    app.resources.catalog.fame = 55034;
    client.session.loc = wire::town::Location::new(199, 1, 0, 0);
    app.db.record_progress(character, join_quest, |p| {
        p.claimed = true;
        Ok(())
    })?;
    assert_eq!(client.borderline_preflight(&app, 2)?, Some(Area::Recruiting));

    for (difficulty, fame) in [(0, 44872), (1, 51527), (2, 55034)] {
        app.resources.catalog.fame = fame - 1;
        client.session.epic_fame_floor = fame;
        assert_eq!(client.borderline_preflight(&app, difficulty)?, None);
        app.resources.catalog.fame = fame;
        assert_eq!(app.town_entry(character)?.fame, fame);
        assert_eq!(client.borderline_preflight(&app, difficulty)?, Some(Area::Recruiting));
    }
    let assets = app.db.assets(character)?;
    let role = serde_json::to_value(app.db.get(character)?)?;
    let quests = app.db.quest_progress(character, app.quest_progress_ids())?;
    let (checked, writes) = store::observe_writes(|| -> Result<()> {
        for difficulty in 0..=2 {
            assert_eq!(client.borderline_preflight(&app, difficulty)?, Some(Area::Recruiting));
        }
        client.session.loc = wire::town::Location::new(199, 2, 0, 0);
        assert_eq!(client.borderline_preflight(&app, 2)?, Some(Area::Waiting));
        assert_eq!(client.borderline_preflight(&app, 2)?, Some(Area::Waiting));
        for difficulty in [3, 4, u8::MAX] {
            assert_eq!(client.borderline_preflight(&app, difficulty)?, None);
        }
        client.session.channel = 92;
        assert_eq!(client.borderline_preflight(&app, 2)?, None);
        client.session.channel = 95;
        client.session.loc = wire::town::Location::new(185, 2, 0, 0);
        assert_eq!(client.borderline_preflight(&app, 2)?, None);
        client.session.loc = wire::town::Location::new(199, 0, 0, 0);
        assert_eq!(client.borderline_preflight(&app, 2)?, None);
        client.session.loc = wire::town::Location::new(199, 2, 0, 0);
        client.session.scene = crate::session::Scene::Selection;
        assert_eq!(client.borderline_preflight(&app, 2)?, None);
        client.session.scene = crate::session::Scene::Town;
        Ok(())
    });
    checked?;
    assert_eq!((writes.commits, writes.rollbacks, writes.failures), (0, 0, 0));
    assert_eq!(app.db.assets(character)?, assets);
    assert_eq!(serde_json::to_value(app.db.get(character)?)?, role);
    assert_eq!(app.db.quest_progress(character, app.quest_progress_ids())?, quests);

    let mut other = ClientSession::new(11, 33102);
    other.session = login(&app, 11, 2).0;
    other.session.channel = 95;
    other.session.loc = wire::town::Location::new(199, 2, 0, 0);
    app.db.record_progress(other.session.selected.unwrap(), join_quest, |p| {
        p.claimed = true;
        Ok(())
    })?;
    assert_eq!(other.borderline_preflight(&app, 2)?, None);
    other.session.selected = Some(character);
    assert_eq!(other.borderline_preflight(&app, 2)?, None);
    other.session.selected = None;
    assert_eq!(other.borderline_preflight(&app, 2)?, None);
    let entry = app.resources.borderline_admission.take();
    assert_eq!(client.borderline_preflight(&app, 2)?, None);
    app.resources.borderline_admission = entry;
    assert_eq!(client.borderline_preflight(&app, 2)?, Some(Area::Waiting));
    app.db.change(character, |saved| {
        saved.level = 109;
        Ok(())
    })?;
    assert_eq!(client.session.level(), Some(110));
    assert!(!channel_eligible(&app, &client)?);
    assert_eq!(client.borderline_preflight(&app, 2)?, None);
    other.session.instance = None;
    assert!(other.borderline_preflight(&app, 2).is_err());
    Ok(())
}
