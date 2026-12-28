use crate::App;
use anyhow::{Context, Result, ensure};
use game::Row;
use serde::Deserialize;
use std::{fs, path::Path};

impl App {
    /// 离线命令只装配主账号。正常启动负责迁移及旧背包整理。
    pub fn import_legacy(mut config: crate::Config, folder: &Path) -> Result<usize> {
        ensure!(folder.is_dir(), "存档目录不存在");
        ensure!(config.database.is_file(), "导入前需要已有角色存档");
        config.secondary = None;
        let database = store::Database::open_for_skill_import(
            &config.database,
            super::LOCAL_ACCOUNT,
            config.shared_materials,
        )?;
        let (app, _) =
            Self::load_observed(&config, |_, _| Ok(Vec::new()), false, None, Some(database))?;
        app.import(folder)
    }

    pub fn import(&self, folder: &Path) -> Result<usize> {
        ensure!(folder.is_dir(), "存档目录不存在");
        let mut rows = vec![];
        use game::Repository;
        for entry in fs::read_dir(folder)? {
            let entry = entry?;
            let name = entry.file_name();
            let Some(key) = name
                .to_str()
                .and_then(|s| s.strip_prefix("character-"))
                .and_then(|s| s.strip_suffix("-skills.json"))
            else {
                continue;
            };
            let id: u16 = key.parse().context("旧技能档角色编号无效")?;
            ensure!(id.to_string() == key, "旧技能档角色编号无效");
            let mut r = self
                .db
                .get(id)
                .with_context(|| format!("缺少旧档目标角色 {id}"))?;
            ensure!(!r.created && r.id == id, "不能将旧技能档导入自建角色 {id}");
            let path = entry.path();
            let data: Legacy = serde_json::from_slice(&fs::read(&path)?)
                .with_context(|| path.display().to_string())?;
            ensure!(
                data.pages.len() == 1 && data.pages[0].context == 0,
                "无效技能页"
            );
            r.skills = data.pages.into_iter().next().unwrap().skills;
            r.bonus_sp = data.bonus_sp;
            r.bonus_tp = data.bonus_tp;
            r.stage = data.stage;
            rows.push(r)
        }
        self.db.import(&rows, |role| {
            role.refresh(&self.resources.catalog, false)?;
            role.points(&self.resources.catalog)?;
            Ok(())
        })
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Legacy {
    stage: u8,
    #[serde(rename = "BonusSP")]
    bonus_sp: i32,
    #[serde(rename = "BonusTP")]
    bonus_tp: i32,
    pages: Vec<Page>,
}
#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Page {
    context: u8,
    skills: Vec<Row>,
}
