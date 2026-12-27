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
    pub database: PathBuf,
    pub run_directory: PathBuf,
    #[serde(default)]
    pub logging: crate::diagnostics::Logging,
    pub catalog: Option<PathBuf>,
    pub pvf: Option<PvfConfig>,
    pub items: Option<PathBuf>,
    pub milestones: Option<PathBuf>,
    pub vendor: Option<Vendor>,
    pub solo_dungeon: Option<SoloConfig>,
    #[serde(default)]
    pub debug_mixed: bool,
    #[serde(default)]
    pub shared_materials: bool,
    #[serde(default)]
    pub features: Features,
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
    // Validate at application creation, not Config::load: stop only needs the instance paths.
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
        let mut ports = [c.directory, c.ordinary, c.island, c.gm];
        ports.sort_unstable();
        ensure!(
            ports[0] != 0 && ports.windows(2).all(|v| v[0] != v[1]),
            "端口冲突"
        );
        Ok(c)
    }
}

#[cfg(test)]
mod tests {
    use super::Config;

    #[test]
    fn debug_epic_top_ups_require_independent_opt_in() {
        let mut json: serde_json::Value =
            serde_json::from_str(include_str!("../../../../server.example.json")).unwrap();
        let enabled = |value| {
            let features = serde_json::from_value::<Config>(value).unwrap().features;
            (features.debug_epic_level_top_up, features.debug_epic_fame_top_up)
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
