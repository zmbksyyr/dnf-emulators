use crate::App;
use anyhow::Result;
use game::Repository;
use serde::{Deserialize, Serialize};

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RoleView {
    pub id: u16,
    pub name: String,
    pub level: u8,
    pub stage: u8,
    pub sp: u16,
    pub tp: u16,
    pub max_stage: u8,
    pub stages: Vec<u8>,
}

#[derive(Deserialize)]
pub struct RoleEdit {
    pub id: u16,
    pub stage: u8,
    pub sp: u16,
    pub tp: u16,
}

impl App {
    pub fn roles(&self) -> Result<Vec<RoleView>> {
        self.db
            .roles()?
            .into_iter()
            .map(|role| {
                let (sp, tp) = role.points(&self.resources.catalog)?;
                let stages = role.awakening_stages(&self.resources.catalog)?;
                Ok(RoleView {
                    id: role.id,
                    name: role.name,
                    level: role.level,
                    stage: role.stage,
                    sp,
                    tp,
                    max_stage: stages.last().copied().unwrap_or(0),
                    stages,
                })
            })
            .collect()
    }

    pub fn edit_role(&self, edit: RoleEdit) -> Result<()> {
        crate::diagnostics::record(|f| f.target = Some(edit.id));
        self.db.change(edit.id, |role| {
            role.edit(&self.resources.catalog, edit.stage, edit.sp, edit.tp)
        })
    }
}
