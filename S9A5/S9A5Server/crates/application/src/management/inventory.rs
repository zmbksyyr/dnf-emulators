use crate::App;
use anyhow::{Result, ensure};
use game::{
    Role,
    inventory::{AssetRepository, Assets},
    quests::{Progress, ProgressRepository},
};
use resources::{items::ItemDefinition, quests::milestones::Milestone};
use serde::Deserialize;
use serde_json::{Value, json};

pub use game::{
    inventory::{Container, InventoryAction},
    quests::ProgressAction,
    shops::Trade,
};

#[derive(Deserialize)]
pub struct AssetEdit<T> {
    pub revision: i64,
    pub operation: T,
}

impl App {
    pub fn item_definitions(&self) -> impl Iterator<Item = &ItemDefinition> {
        self.resources.items.definitions()
    }

    pub fn item_name(&self, template: u32) -> Option<&str> {
        self.resources
            .items
            .get(template)
            .ok()
            .map(|item| item.name.as_str())
    }

    pub fn assets(&self, character: u16) -> Result<Assets> {
        self.db.assets(character)
    }

    pub fn edit_assets(
        &self,
        character: u16,
        edit: AssetEdit<InventoryAction>,
        now: u64,
    ) -> Result<Assets> {
        self.db
            .edit_assets(character, edit.revision, |assets, role| {
                assets.expire_trade_locks(now);
                assets.apply(&self.resources.items, role, edit.operation)
            })
    }

    pub fn trade(&self, character: u16, edit: AssetEdit<Trade>, now: u64) -> Result<Assets> {
        self.db.edit_assets(character, edit.revision, |assets, _| {
            assets.expire_trade_locks(now);
            assets.trade(&self.resources.items, edit.operation)
        })
    }

    pub fn milestones(&self) -> impl Iterator<Item = &Milestone> {
        self.resources.milestones.definitions()
    }

    pub fn progress(&self, character: u16, id: u32) -> Result<Progress> {
        let definition = self.resources.milestones.get(id)?;
        self.db.progress(character, definition.id)
    }

    pub fn update_progress(
        &self,
        character: u16,
        id: u32,
        operation: ProgressAction,
    ) -> Result<Value> {
        let definition = self.resources.milestones.get(id)?;
        ensure!(
            definition.collection.is_none(),
            "收集任务请通过玩家入口交付"
        );
        match operation {
            ProgressAction::Record { completed } => {
                let progress = self.db.record_progress(character, id, |progress| {
                    progress.record(definition, completed)
                })?;
                Ok(serde_json::to_value(progress)?)
            }
            ProgressAction::Claim { revision } => {
                let (progress, assets, _) = self.db.claim_progress(
                    character,
                    id,
                    revision,
                    |progress, assets| progress.claim(definition, &self.resources.items, assets),
                    (definition.experience != 0).then_some(|role: &mut Role, _: &Assets| {
                        role.gain_experience(
                            &self.resources.catalog,
                            u64::from(definition.experience),
                        )
                    }),
                )?;
                Ok(json!({"progress":progress,"assets":assets}))
            }
        }
    }
}
