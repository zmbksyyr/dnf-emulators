use crate::{App, Config};
use anyhow::Result;
use game::Role;
use resources::Catalog;
use std::path::Path;
impl App {
    pub(crate) fn fixture(database: &Path, catalog: Option<&Path>) -> Result<Self> {
        Self::fixture_from_config(&Config {
            database: database.into(),
            catalog: catalog.map(Path::to_path_buf),
            ..Config::default()
        })
    }

    pub(crate) fn fixture_from_config(config: &Config) -> Result<Self> {
        fn legacy_roster(
            c: &Catalog,
            weapons: &std::collections::BTreeMap<(u8, u8), u32>,
        ) -> Result<Vec<(Role, Option<u32>)>> {
            (0..=4u8)
                .map(|grow| {
                    let mut role = Role {
                        id: u16::from(grow) + 1,
                        name: format!("Fixture{grow}"),
                        job: if grow == 0 { 0 } else { 16 },
                        grow,
                        level: if grow == 0 { 1 } else { 110 },
                        experience: None,
                        stage: if grow == 0 { 0 } else { 3 },
                        bonus_sp: 0,
                        bonus_tp: 0,
                        claimed_milestones: Vec::new(),
                        skills: Vec::new(),
                        skill_commands: Default::default(),
                        created: false,
                        last_town: None,
                        story_digest_level: None,
                        selected_collection_box: None,
                        pending_tutorial: None,
                        skipped_cinematics: Default::default(),
                        offer_skill_guides: Default::default(),
                        read_synopses: Default::default(),
                        dungeon_life_opening_seen: false,
                        clear_potion: None,
                    };
                    role.refresh(c, false)?;
                    role.points(c)?;
                    let starter = if grow == 0 {
                        None
                    } else {
                        Some(
                            *weapons
                                .get(&(role.job, grow))
                                .ok_or_else(|| anyhow::anyhow!("缺少测试角色初装"))?,
                        )
                    };
                    Ok((role, starter))
                })
                .collect()
        }

        let isolated_routes =
            config.pvf.is_some() && config.solo_dungeon.is_some() && !config.debug_mixed;
        Self::load(config, legacy_roster, isolated_routes)
    }
}
