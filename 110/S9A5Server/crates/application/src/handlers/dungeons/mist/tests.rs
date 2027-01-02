use super::*;
use crate::{Config, SoloConfig, tests::login};
use anyhow::Context;
use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
use resources::{dungeons::PvfDungeon, quests::quest_progress_id};

#[test]
#[ignore = "需要本版原始资源"]
fn mist_curtain_preflight_checks_bound_role_and_entrance_without_writes() -> Result<()> {
    // 使用已有的显式原生普通路线装配，避免遍历全部普通副本。
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        solo_dungeon: Some(SoloConfig::Pvf(PvfDungeon {
            id: 100003221,
            town: 162,
            area: 1,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        })),
        ..Config::default()
    })?;
    let entry = app.resources.mist.as_ref().context("缺少雾之幕原生入口")?;
    let quest = u16::try_from(entry.channel_quest)?;
    assert_eq!(quest, 22603);
    let progress = quest_progress_id(quest);
    let fame = entry.channel_fame;
    let expert_fame = entry.expert_fame;
    let dungeon = entry.dungeon;
    let gate = entry.gate();
    assert_eq!(entry.normal_fame, fame);
    assert!(fame < expert_fame);
    assert_eq!(entry.maximum_party_members, Some(4));
    assert_eq!(entry.weekly_limits.map(|limits| (limits.maximum_entries, limits.maximum_rewards)), Some((3, 1)));
    assert_eq!(entry.open_event, Some(590));
    assert!(app.quest_progress_ids().any(|id| id == progress));
    assert!(app.resources.solo_dungeons.contains_key(&100003221));
    assert!(!app.resources.solo_dungeons.contains_key(&entry.dungeon));
    // 选用显式普通路线的真实收集任务作为另一项历史交付。
    let other_progress = quest_progress_id(12485);
    assert!(app.quest_progress_ids().any(|id| id == other_progress));
    app.resources.catalog.fame = fame;

    let mut client = ClientSession::new(11, 33102);
    client.session = login(&app, 11, 1).0;
    let character = client.session.selected.unwrap();
    client.session.loc = wire::town::Location::new(185, 1, 0, 0);
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    assert_eq!(client.mist_curtain_role_qualification(&app)?, None);
    client.session.channel = 92;
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    assert!(!client.mist_curtain_selection_preflight(&app, gate, dungeon, Difficulty::Normal)?);
    app.db.record_progress(character, other_progress, |p| {
        p.accepted = true;
        p.completed = 1;
        p.claimed = true;
        Ok(())
    })?;
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    app.db.record_progress(character, progress, |p| {
        p.accepted = true;
        Ok(())
    })?;
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    app.db.record_progress(character, progress, |p| {
        p.completed = 1;
        Ok(())
    })?;
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    app.db.record_progress(character, progress, |p| {
        p.claimed = true;
        Ok(())
    })?;
    app.resources.catalog.fame = fame - 1;
    client.session.epic_fame_floor = fame;
    assert!(app.town_entry(character)?.fame < fame);
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    app.resources.catalog.fame = fame;
    assert_eq!(app.town_entry(character)?.fame, fame);

    let assets = app.db.assets(character)?;
    let role = serde_json::to_value(app.db.get(character)?)?;
    let quests = app.db.quest_progress(character, app.quest_progress_ids())?;
    let (checked, writes) = store::observe_writes(|| -> Result<()> {
        assert_eq!(client.mist_curtain_preflight(&app)?, Some(Area::Recruiting));
        assert_eq!(client.mist_curtain_preflight(&app)?, Some(Area::Recruiting));
        let normal = client.mist_curtain_role_qualification(&app)?.unwrap();
        assert_eq!(normal.area, Area::Recruiting);
        assert_eq!(normal.maximum_party_members, Some(4));
        assert_eq!(normal.weekly_limits.map(|limits| (limits.maximum_entries, limits.maximum_rewards)), Some((3, 1)));
        assert_eq!(normal.open_event, Some(590));
        assert!(normal.meets_difficulty(Difficulty::Normal));
        assert!(!normal.meets_difficulty(Difficulty::Expert));
        assert!(!client.mist_curtain_selection_preflight(&app, gate, dungeon, Difficulty::Normal)?);
        client.session.loc = wire::town::Location::new(185, 2, 0, 0);
        assert_eq!(client.mist_curtain_preflight(&app)?, Some(Area::Waiting));
        assert!(client.mist_curtain_selection_preflight(&app, gate, dungeon, Difficulty::Normal)?);
        assert!(client.mist_curtain_selection_preflight(&app, 0, dungeon, Difficulty::Normal)?);
        assert!(!client.mist_curtain_selection_preflight(&app, gate, dungeon, Difficulty::Expert)?);
        app.resources.catalog.fame = expert_fame - 1;
        client.session.epic_fame_floor = expert_fame;
        assert!(app.town_entry(character)?.fame < expert_fame);
        assert!(client.mist_curtain_selection_preflight(&app, gate, dungeon, Difficulty::Normal)?);
        assert!(!client.mist_curtain_selection_preflight(&app, gate, dungeon, Difficulty::Expert)?);
        app.resources.catalog.fame = expert_fame;
        assert_eq!(app.town_entry(character)?.fame, expert_fame);
        assert!(client.mist_curtain_selection_preflight(&app, gate, dungeon, Difficulty::Expert)?);
        assert!(client.mist_curtain_selection_preflight(&app, gate, dungeon, Difficulty::Expert)?);
        assert!(!client.mist_curtain_selection_preflight(&app, 363, dungeon, Difficulty::Expert)?);
        for wrong in [100003657, 100003667, 100004455, 100003899] {
            assert!(!client.mist_curtain_selection_preflight(&app, gate, wrong, Difficulty::Expert)?);
        }
        client.session.channel = 93;
        assert_eq!(client.mist_curtain_preflight(&app)?, None);
        assert!(!client.mist_curtain_selection_preflight(&app, gate, dungeon, Difficulty::Expert)?);
        client.session.channel = 92;
        client.session.loc = wire::town::Location::new(186, 2, 0, 0);
        assert_eq!(client.mist_curtain_preflight(&app)?, None);
        assert!(!client.mist_curtain_selection_preflight(&app, gate, dungeon, Difficulty::Expert)?);
        client.session.loc = wire::town::Location::new(185, 0, 0, 0);
        assert_eq!(client.mist_curtain_preflight(&app)?, None);
        client.session.loc = wire::town::Location::new(185, 2, 0, 0);
        client.session.scene = crate::session::Scene::Selection;
        assert_eq!(client.mist_curtain_preflight(&app)?, None);
        assert!(!client.mist_curtain_selection_preflight(&app, gate, dungeon, Difficulty::Expert)?);
        client.session.scene = crate::session::Scene::Town;
        app.resources.catalog.fame = fame;
        client.session.epic_fame_floor = fame;
        Ok(())
    });
    checked?;
    assert_eq!(
        (writes.commits, writes.rollbacks, writes.failures),
        (0, 0, 0)
    );
    assert_eq!(app.db.assets(character)?, assets);
    assert_eq!(serde_json::to_value(app.db.get(character)?)?, role);
    assert_eq!(
        app.db.quest_progress(character, app.quest_progress_ids())?,
        quests
    );

    let mut other = ClientSession::new(11, 33102);
    other.session = login(&app, 11, 2).0;
    other.session.channel = 92;
    other.session.loc = wire::town::Location::new(185, 2, 0, 0);
    assert_eq!(other.mist_curtain_preflight(&app)?, None);
    assert!(!other.mist_curtain_selection_preflight(&app, gate, dungeon, Difficulty::Normal)?);
    let selected = other.session.selected;
    other.session.selected = Some(character);
    assert_eq!(other.mist_curtain_preflight(&app)?, None);
    assert!(!other.mist_curtain_selection_preflight(&app, gate, dungeon, Difficulty::Normal)?);
    other.session.selected = selected;
    assert_eq!(client.mist_curtain_preflight(&app)?, Some(Area::Waiting));
    let resource = app.resources.mist.take();
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    app.resources.mist = resource;
    assert_eq!(client.mist_curtain_preflight(&app)?, Some(Area::Waiting));
    app.db.change(character, |saved| {
        saved.level = 109;
        Ok(())
    })?;
    assert_eq!(client.session.level(), Some(110));
    assert_eq!(client.mist_curtain_preflight(&app)?, None);
    let instance = other.session.instance.take();
    assert!(other.mist_curtain_preflight(&app).is_err());
    other.session.instance = instance;
    Ok(())
}
