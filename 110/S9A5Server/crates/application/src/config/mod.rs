#[cfg(any(debug_assertions, test))]
use anyhow::Context;
use anyhow::{Result, ensure};
use game::shops::Vendor;
use resources::dungeons::PvfDungeon;
#[cfg(any(debug_assertions, test))]
use resources::{items::ItemCatalog, quests::milestones::MilestoneCatalog};
use serde::Deserialize;
use std::{
    fs,
    path::{Path, PathBuf},
};

#[derive(Default, Deserialize)]
pub struct Config {
    pub directory: u16,
    pub ordinary: u16,
    pub island: u16,
    pub gm: u16,
    pub secondary: Option<SecondaryAccount>,
    pub database: PathBuf,
    pub run_directory: PathBuf,
    #[serde(default)]
    pub logging: crate::diagnostics::Logging,
    pub catalog: Option<PathBuf>,
    pub pvf: Option<PvfConfig>,
    pub items: Option<PathBuf>,
    pub milestones: Option<PathBuf>,
    pub vendor: Option<Vendor>,
    #[serde(default)]
    pub dungeon_benefits: Vec<game::dungeons::benefits::Grant>,
    pub solo_dungeon: Option<SoloConfig>,
    #[serde(default)]
    pub debug_mixed: bool,
    #[serde(default)]
    pub shared_materials: bool,
    #[serde(default)]
    pub features: Features,
    pub mail_policy: Option<MailPolicy>,
}

/// 兼容寄件只有在部署方显式指定本服编号、有效期和报价后才启用。
#[derive(Debug, Clone, Copy, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct MailPolicy {
    pub server: u8,
    pub group: u8,
    pub lifetime_seconds: u32,
    pub base_fee: u32,
    pub fee_per_item: u32,
    pub gold_percent: u8,
    pub gold_fee_cap: u32,
}

/// 仅供本机第二组频道使用。账号由服务端预置，登录请求只能核对身份。
#[derive(Clone, Copy, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct SecondaryAccount {
    pub account_id: u16,
    pub directory: u16,
    pub ordinary: u16,
    pub island: u16,
}

#[derive(Default, Deserialize)]
#[serde(default)]
pub struct Features {
    pub debug_epic_level_top_up: bool,
    pub debug_epic_fame_top_up: bool,
}

#[derive(Deserialize)]
#[serde(untagged)]
pub enum SoloConfig {
    File(PathBuf),
    Pvf(PvfDungeon),
    Routes(Vec<SoloConfig>),
}

#[derive(Deserialize)]
pub struct PvfConfig {
    pub(crate) path: PathBuf,
}

impl Config {
    // 资源模式依赖实际装配的路线，在创建应用时检查。
    pub(crate) fn resource_mode(&self, debug: bool, isolated_routes: bool) -> Result<&'static str> {
        let custom = self.items.is_some()
            || self.milestones.is_some()
            || self.vendor.is_some()
            || (self.solo_dungeon.is_some() && !isolated_routes);
        if !debug {
            ensure!(
                !self.debug_mixed && self.catalog.is_none() && !custom && !isolated_routes,
                "Release 不支持调试资源配置"
            );
            ensure!(self.pvf.is_some(), "Release 需要配置 pvf.path");
        }
        if self.pvf.is_none() {
            ensure!(!self.debug_mixed, "debug_mixed 需要配置 pvf.path");
            return Ok("debug");
        }
        ensure!(self.catalog.is_none(), "catalog 不能替换 PVF 目录");
        ensure!(
            !custom || self.debug_mixed,
            "PVF 与自定义调试内容混用需要显式设置 debug_mixed=true"
        );
        Ok(if self.debug_mixed { "mixed" } else { "pvf" })
    }

    #[cfg(any(debug_assertions, test))]
    pub(crate) fn debug_content(&self, items: &mut ItemCatalog) -> Result<MilestoneCatalog> {
        if let Some(path) = &self.items {
            let bytes = fs::read(path).with_context(|| path.display().to_string())?;
            if self.pvf.is_some() {
                items
                    .append_debug_items(&bytes)
                    .with_context(|| path.display().to_string())?;
            } else {
                *items = ItemCatalog::parse(&bytes).with_context(|| path.display().to_string())?;
            }
        } else if self.pvf.is_none() {
            *items =
                ItemCatalog::parse(include_bytes!("../../../../resources/items.example.json"))?;
        }
        if let Some(path) = &self.milestones {
            let bytes = fs::read(path).with_context(|| path.display().to_string())?;
            MilestoneCatalog::parse(&bytes, items).with_context(|| path.display().to_string())
        } else if self.pvf.is_none() && self.items.is_none() {
            MilestoneCatalog::parse(
                include_bytes!("../../../../resources/milestones.example.json"),
                items,
            )
        } else {
            Ok(MilestoneCatalog::default())
        }
    }

    pub fn load(file: &Path) -> Result<Self> {
        let mut c: Self = serde_json::from_slice(&fs::read(file)?)?;
        c.logging.validate()?;
        let dir = file.parent().unwrap_or(Path::new("."));
        let resolve = |p: &mut PathBuf| {
            if p.is_relative() {
                *p = dir.join(&*p);
            }
        };
        resolve(&mut c.database);
        resolve(&mut c.run_directory);
        for p in [&mut c.catalog, &mut c.items, &mut c.milestones]
            .into_iter()
            .flatten()
        {
            resolve(p);
        }
        if let Some(pvf) = &mut c.pvf {
            resolve(&mut pvf.path);
        }
        if let Some(solo) = &mut c.solo_dungeon {
            let sources = match solo {
                SoloConfig::Routes(routes) => routes.as_mut_slice(),
                single => std::slice::from_mut(single),
            };
            for source in sources {
                if let SoloConfig::File(path) = source {
                    resolve(path);
                }
            }
        }
        c.validate_local_accounts()?;
        Ok(c)
    }

    pub(crate) fn validate_local_accounts(&self) -> Result<()> {
        let mut ports = vec![self.directory, self.ordinary, self.island, self.gm];
        if let Some(second) = self.secondary {
            crate::handlers::accounts::validate_secondary(second.account_id)?;
            ports.extend([second.directory, second.ordinary, second.island]);
        }
        ports.sort_unstable();
        ensure!(
            ports[0] != 0 && ports.windows(2).all(|v| v[0] != v[1]),
            "端口冲突"
        );
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::Config;

    #[test]
    fn dungeon_benefit_windows_check_resources_scope_and_time() -> anyhow::Result<()> {
        use crate::AccountId;
        use game::dungeons::benefits::Schedule;
        use resources::dungeons::ExperienceTables;
        use serde_json::json;

        let mut settings: serde_json::Value =
            serde_json::from_str(include_str!("../../../../server.example.json"))?;
        settings["database"] = json!(":memory:");
        settings["pvf"] = json!(null);
        let default: Config = serde_json::from_value(settings.clone())?;
        assert!(default.dungeon_benefits.is_empty());
        let first = json!({
            "account_id": 8801, "starts_at": 10, "expires_at": 20,
            "kind": "black_diamond", "tier": 3
        });
        let mut next = first.clone();
        next["starts_at"] = json!(20);
        next["expires_at"] = json!(40);
        next["character_id"] = json!(9);
        next["tier"] = json!(5);
        settings["dungeon_benefits"] = json!([first, next, first]);
        let config: Config = serde_json::from_value(settings.clone())?;
        let failed = crate::App::from_config(&config).err().unwrap();
        assert!(failed.to_string().contains("经验档位"));
        let mut tables = ExperienceTables::default();
        tables.premium.extend([(3, 500), (5, 1000)]);
        let schedule = Schedule::new(&config.dungeon_benefits, &tables)?;
        let tier = |account, role, at| schedule.at(AccountId(account), role, at).black_diamond;
        assert_eq!(tier(8801, 8, 9), None);
        assert_eq!(tier(8801, 8, 10), Some(3));
        assert_eq!(tier(8801, 9, 19), Some(3));
        assert_eq!(tier(8801, 8, 20), None);
        assert_eq!(tier(8801, 9, 20), Some(5));
        assert_eq!(tier(8802, 9, 20), None);
        assert_eq!(tier(8801, 9, 40), None);
        for (key, value) in [
            ("account_id", json!(0)),
            ("character_id", json!(0)),
            ("starts_at", json!(19)),
            ("expires_at", json!(20)),
            ("kind", json!("growth_contract")),
        ] {
            let mut invalid = settings.clone();
            invalid["dungeon_benefits"][1][key] = value;
            let invalid: Config = serde_json::from_value(invalid)?;
            assert!(Schedule::new(&invalid.dungeon_benefits, &tables).is_err());
        }
        settings["dungeon_benefits"][0]["multiplier"] = json!(100);
        assert!(serde_json::from_value::<Config>(settings).is_err());
        Ok(())
    }

    #[test]
    fn local_accounts_require_distinct_identities_and_ports() {
        let mut json: serde_json::Value =
            serde_json::from_str(include_str!("../../../../server.example.json")).unwrap();
        let config = |value| serde_json::from_value::<Config>(value).unwrap();
        let primary = config(json.clone());
        assert!(primary.secondary.is_none());
        primary.validate_local_accounts().unwrap();
        json["secondary"] = serde_json::json!({
            "account_id": 10002, "directory": 33201, "ordinary": 33202, "island": 33204
        });
        config(json.clone()).validate_local_accounts().unwrap();
        for (field, value) in [
            ("account_id", 0),
            ("account_id", 10001),
            ("directory", primary.gm),
            ("ordinary", primary.island),
            ("island", 33202),
            ("ordinary", 0),
        ] {
            let mut invalid = json.clone();
            invalid["secondary"][field] = value.into();
            assert!(config(invalid).validate_local_accounts().is_err());
        }
    }

    #[test]
    fn debug_epic_top_ups_require_independent_opt_in() {
        let mut json: serde_json::Value =
            serde_json::from_str(include_str!("../../../../server.example.json")).unwrap();
        let enabled = |value| {
            let features = serde_json::from_value::<Config>(value).unwrap().features;
            (
                features.debug_epic_level_top_up,
                features.debug_epic_fame_top_up,
            )
        };
        assert_eq!(enabled(json.clone()), (false, false));
        json["features"]["debug_epic_level_top_up"] = true.into();
        assert_eq!(enabled(json.clone()), (true, false));
        json["features"] = serde_json::json!({"debug_epic_fame_top_up": true});
        assert_eq!(enabled(json.clone()), (false, true));
        json.as_object_mut().unwrap().remove("features");
        assert_eq!(enabled(json), (false, false));
    }
}
