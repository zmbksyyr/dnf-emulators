use super::*;
use crate::tests::login;
use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
use resources::{
    dungeons::{DungeonLoader, advanced::Kind},
    pvf::Archive,
    quests::quest_progress_id,
};
use std::collections::BTreeSet;

const WHITE_CLOUD: u32 = 100003312;
const SOLIDARIS: u32 = 100003318;
const ENTRIES: [(u32, u32, u32); 2] = [(WHITE_CLOUD, 5, 352), (SOLIDARIS, 7, 354)];

fn claim(app: &App, character: u16, quest: u16) -> Result<()> {
    app.db
        .record_progress(character, quest_progress_id(quest), |p| {
            p.accepted = true;
            p.completed = 1;
            p.claimed = true;
            Ok(())
        })?;
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn white_sea_preflight_bootstrap_registers_independent_special_entries() -> Result<()> {
    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .expect("缺少 PVF").into(),
        }),
        solo_dungeon: Some(crate::SoloConfig::Pvf(resources::dungeons::PvfDungeon {
            id: 100003221,
            town: 162,
            area: 1,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        })),
        ..crate::Config::default()
    })?;
    let white = app.resources.white_cloud.as_ref().expect("缺少白云溪谷原生入口");
    let solidaris = app.resources.solidaris.as_ref().expect("缺少索利达里斯原生入口");
    for (entries, (dungeon, area, gate)) in [(white, ENTRIES[0]), (solidaris, ENTRIES[1])] {
        for (tier, entry) in entries.iter().enumerate() {
            assert_eq!((entry.dungeon, entry.waiting.area, entry.gate()), (dungeon, area, gate));
            assert_eq!(usize::from(entry.difficulty), tier);
        }
        assert!(!app.resources.solo_dungeons.contains_key(&dungeon));
    }
    for quest in [21194, 21237] {
        assert!(app.quest_progress_ids().any(|id| id == quest_progress_id(quest)));
    }
    assert!(app.resources.solo_dungeons.contains_key(&100003221));
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn white_sea_preflight_checks_bound_role_exact_area_channel_and_each_tier_without_writes()
-> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let white = loader.white_sea_entrances(Kind::WhiteCloudValley)?;
    let solidaris = loader.white_sea_entrances(Kind::Solidaris)?;
    assert!(loader.white_sea_entrances(Kind::Dusk).is_err());
    for (entries, (dungeon, area, gate)) in [(&white, ENTRIES[0]), (&solidaris, ENTRIES[1])] {
        for (tier, fame) in [36132, 47624, 54098].into_iter().enumerate() {
            let entry = &entries[tier];
            assert_eq!(
                (
                    entry.dungeon,
                    entry.waiting.town,
                    entry.waiting.area,
                    entry.gate()
                ),
                (dungeon, 168, area, gate)
            );
            assert_eq!(
                (entry.minimum_level, entry.minimum_fame, entry.difficulty),
                (110, fame, tier as u8)
            );
            assert_eq!(
                entry.completion_quest_ids().collect::<BTreeSet<_>>(),
                BTreeSet::from([21194, 21237])
            );
        }
    }

    let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
    for quest in [21194, 21237] {
        app.resources
            .quests
            .history_only
            .insert(quest_progress_id(quest), quest);
    }
    app.resources.catalog.fame = 54098;
    app.resources.white_cloud = Some(white);
    app.resources.solidaris = Some(solidaris);
    let mut client = ClientSession::new(11, 33102);
    client.session = login(&app, 11, 1).0;
    let character = client.session.selected.unwrap();
    for (dungeon, area, gate) in ENTRIES {
        client.session.loc = wire::town::Location::new(168, area, 0, 0);
        assert!(!client.white_sea_preflight(&app, dungeon, gate, 0)?);
    }
    claim(&app, character, 21194)?;
    app.db
        .record_progress(character, quest_progress_id(21237), |p| {
            p.accepted = true;
            p.completed = 1;
            Ok(())
        })?;
    for (dungeon, area, gate) in ENTRIES {
        client.session.loc = wire::town::Location::new(168, area, 0, 0);
        assert!(!client.white_sea_preflight(&app, dungeon, gate, 0)?);
    }
    claim(&app, character, 21237)?;

    let assets = app.db.assets(character)?;
    let role = serde_json::to_value(app.db.get(character)?)?;
    let quests = app.db.quest_progress(character, app.quest_progress_ids())?;
    for (tier, fame) in [36132, 47624, 54098].into_iter().enumerate() {
        let tier = tier as u8;
        app.resources.catalog.fame = fame - 1;
        client.session.epic_fame_floor = fame;
        assert_eq!(app.town_entry(character)?.fame, fame - 1);
        for (dungeon, area, gate) in ENTRIES {
            client.session.loc = wire::town::Location::new(168, area, 0, 0);
            assert!(!client.white_sea_preflight(&app, dungeon, gate, tier)?);
        }
        app.resources.catalog.fame = fame;
        assert_eq!(app.town_entry(character)?.fame, fame);
        let (checked, writes) = store::observe_writes(|| -> Result<()> {
            for (dungeon, area, gate) in ENTRIES {
                let (other, other_gate) = if dungeon == WHITE_CLOUD {
                    (SOLIDARIS, 354)
                } else {
                    (WHITE_CLOUD, 352)
                };
                client.session.loc = wire::town::Location::new(168, area, 0, 0);
                assert!(client.white_sea_preflight(&app, dungeon, gate, tier)?);
                assert!(client.white_sea_preflight(&app, dungeon, 0, tier)?);
                for channel in [17, 19, 92, 93, 94, 95] {
                    client.session.channel = channel;
                    assert!(client.white_sea_preflight(&app, dungeon, gate, tier)?);
                    assert!(!client.white_sea_preflight(&app, other, other_gate, tier)?);
                }
                client.session.channel = 11;
                for wrong in [3, 4, u8::MAX] {
                    assert!(!client.white_sea_preflight(&app, dungeon, gate, wrong)?);
                }
                for wrong in [other_gate, 356, 357] {
                    assert!(!client.white_sea_preflight(&app, dungeon, wrong, tier)?);
                }
                for wrong in [
                    100003942, 100003943, 100003306, 100003311, 100003349, 100003384,
                ] {
                    assert!(!client.white_sea_preflight(&app, wrong, gate, tier)?);
                }
                assert!(!client.white_sea_preflight(&app, other, 0, tier)?);
                client.session.loc = wire::town::Location::new(168, 1, 0, 0);
                assert!(!client.white_sea_preflight(&app, dungeon, gate, tier)?);
                client.session.loc = wire::town::Location::new(177, 1, 0, 0);
                assert!(!client.white_sea_preflight(&app, dungeon, gate, tier)?);
                client.session.loc = wire::town::Location::new(168, area, 0, 0);
                client.session.scene = crate::session::Scene::Selection;
                assert!(!client.white_sea_preflight(&app, dungeon, gate, tier)?);
                client.session.scene = crate::session::Scene::Town;
                assert!(client.white_sea_preflight(&app, dungeon, gate, tier)?);
            }
            Ok(())
        });
        checked?;
        assert_eq!(
            (writes.commits, writes.rollbacks, writes.failures),
            (0, 0, 0)
        );
    }
    assert_eq!(app.db.assets(character)?, assets);
    assert_eq!(serde_json::to_value(app.db.get(character)?)?, role);
    assert_eq!(
        app.db.quest_progress(character, app.quest_progress_ids())?,
        quests
    );

    let mut other = ClientSession::new(11, 33102);
    other.session = login(&app, 11, 2).0;
    let selected = other.session.selected.unwrap();
    claim(&app, selected, 21237)?;
    for (dungeon, area, gate) in ENTRIES {
        other.session.loc = wire::town::Location::new(168, area, 0, 0);
        assert!(!other.white_sea_preflight(&app, dungeon, gate, 2)?);
        other.session.selected = Some(character);
        assert!(!other.white_sea_preflight(&app, dungeon, gate, 2)?);
        other.session.selected = Some(selected);
        client.session.loc = wire::town::Location::new(168, area, 0, 0);
        assert!(client.white_sea_preflight(&app, dungeon, gate, 2)?);
    }
    let instance = other.session.instance.take();
    assert!(other.white_sea_preflight(&app, SOLIDARIS, 354, 2).is_err());
    other.session.instance = instance;

    let resource = app.resources.solidaris.take();
    assert!(!client.white_sea_preflight(&app, SOLIDARIS, 354, 2)?);
    client.session.loc = wire::town::Location::new(168, 5, 0, 0);
    assert!(client.white_sea_preflight(&app, WHITE_CLOUD, 352, 2)?);
    app.resources.solidaris = resource;
    check_equipped_fame(&mut app, &mut client, character)?;
    app.db.change(character, |saved| {
        saved.level = 109;
        Ok(())
    })?;
    assert_eq!(client.session.level(), Some(110));
    for (dungeon, area, gate) in ENTRIES {
        client.session.loc = wire::town::Location::new(168, area, 0, 0);
        assert!(!client.white_sea_preflight(&app, dungeon, gate, 2)?);
    }
    Ok(())
}

fn check_equipped_fame(app: &mut App, client: &mut ClientSession, character: u16) -> Result<()> {
    app.resources.catalog.fame = 54097;
    app.resources.items.append_debug_items(
        br#"[{"template":2000000202,"name":"Coat","max_stack":1,"equipment_slot":2,"fame":54098,
            "client_equipment":{"template":2000000202,"durability":48}}]"#,
    )?;
    app.db.edit_assets(character, app.db.asset_revision(character)?, |assets, _| {
        assets.grant(app.resources.items.get(2000000202)?, 1, serde_json::Value::Null)
    })?;
    let mut wear = [0; 28];
    wear[1] = 9;
    wear[3..7].copy_from_slice(&2000000202u32.to_le_bytes());
    wear[7] = 1;
    wear[11] = 3;
    wear[12] = 14;
    wear[22..26].fill(255);
    let mut remove = wear;
    remove[0] = 3;
    remove[1] = 14;
    remove[11] = 0;
    remove[12] = 9;

    // 先穿上达标装备，再卸下。旧请求重发不能恢复旧名望，新请求仍可重新穿上。
    client.session.channel = 19;
    client.session.epic_fame_floor = 54098;
    let eligible = |client: &ClientSession| client.white_sea_preflight(app, WHITE_CLOUD, 352, 2);
    assert!(!eligible(client)?);
    for (seq, movement, allowed) in [(1, wear, true), (2, remove, false), (1, wear, false), (3, wear, true)] {
        let response = client.dispatch(app, 19, seq, &movement, 5)?;
        assert!(!response.is_empty());
        assert_eq!(eligible(client)?, allowed);
        assert!(client.white_sea_preflight(app, WHITE_CLOUD, 352, 1)?);
    }
    client.session.channel = 11;
    Ok(())
}
