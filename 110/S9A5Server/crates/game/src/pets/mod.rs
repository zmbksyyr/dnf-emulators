use crate::inventory::{Assets, Position};
use anyhow::{Result, ensure};
use resources::items::ItemDefinition;
use std::ops::Range;

const PET_BODY_CAPACITY: u16 = 160;
pub(crate) const PET_CAPACITY: u16 = 216;
pub(crate) const PET_WORN_SLOT: u16 = 28;

pub(crate) fn storage_slots(definition: &ItemDefinition) -> Range<u16> {
    if definition.equipment_slot == Some(26) {
        0..PET_BODY_CAPACITY
    } else {
        PET_BODY_CAPACITY..PET_CAPACITY
    }
}

impl Assets {
    pub(crate) fn check_pet_requirement(&self, definition: &ItemDefinition) -> Result<()> {
        if let Some(minimum) = definition.minimum_pet_level() {
            ensure!(
                minimum <= 1 && self.index(Position::worn(PET_WORN_SLOT)?).is_some(),
                "需要先穿戴满足等级要求的宠物"
            );
        }
        Ok(())
    }
}
