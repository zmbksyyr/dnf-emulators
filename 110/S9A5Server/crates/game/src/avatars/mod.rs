use crate::Role;
use crate::inventory::{Assets, Container, Item, Position};
use anyhow::{Context, Result, ensure};
use resources::items::{ItemCatalog, ItemDefinition, UniqueAvatarSet};
use serde_json::{Map, Value, json};

pub(crate) const APPEARANCE: &str = "avatar_appearance";

pub(crate) fn avatar_wearable(definition: &ItemDefinition, role: &Role) -> bool {
    definition.can_wear(role.level, role.job, role.grow, |skill| {
        role.skills
            .iter()
            .any(|row| row.id == skill && row.level > 0)
    })
}

impl Item {
    pub fn avatar_appearance<'a>(
        &self,
        catalog: &'a ItemCatalog,
    ) -> Result<Option<&'a ItemDefinition>> {
        let target = catalog.get(self.template)?;
        let Some(value) = self.metadata.get(APPEARANCE) else {
            return Ok(None);
        };
        ensure!(
            target.avatar_requires_source && target.is_avatar(),
            "该道具不支持外观来源"
        );
        let template = value
            .as_u64()
            .and_then(|value| u32::try_from(value).ok())
            .context("无效的装扮外观编号")?;
        let source = catalog.get(template)?;
        ensure!(
            source.is_avatar()
                && !source.avatar_requires_source
                && source.equipment_slot == target.equipment_slot,
            "装扮外观与部位不符"
        );
        Ok(Some(source))
    }
}

impl Assets {
    pub fn unique_avatar_set(&self, catalog: &ItemCatalog, role: &Role) -> Option<UniqueAvatarSet> {
        if self.character != role.id {
            return None;
        }
        let mut set = None;
        for slot in 16..=23u8 {
            let mut worn = self.items.iter().filter(|item| {
                item.position.container == Container::Worn && item.position.slot == u16::from(slot)
            });
            let item = worn.next()?;
            let definition = catalog.get(item.template).ok()?;
            let current = definition.unique_avatar_set()?;
            let appearance = item.avatar_appearance(catalog).ok()?;
            if worn.next().is_some()
                || item.quantity != 1
                || !definition.is_avatar()
                || !role.can_equip_in_slot(definition, slot)
                || (definition.avatar_requires_source
                    && !appearance.is_some_and(|source| avatar_wearable(source, role)))
                || set.is_some_and(|previous| previous != current)
            {
                return None;
            }
            set = Some(current);
        }
        set
    }

    pub fn set_avatar_appearance(
        &mut self,
        catalog: &ItemCatalog,
        role: &Role,
        target: u16,
        source: u16,
    ) -> Result<()> {
        ensure!(target != source, "目标装扮不能作为外观来源");
        let target = self
            .index(Position::avatar(target)?)
            .context("目标装扮不存在")?;
        let source = self
            .index(Position::avatar(source)?)
            .context("外观来源不存在")?;
        let source = &self.items[source];
        let definition = catalog.get(source.template)?;
        ensure!(
            self.items[target].quantity == 1
                && source.quantity == 1
                && avatar_wearable(definition, role),
            "角色无法使用该外观"
        );

        let mut candidate = self.items[target].clone();
        let mut metadata = match candidate.metadata {
            Value::Null => Map::new(),
            Value::Object(metadata) => metadata,
            _ => anyhow::bail!("装扮实例的附加属性无效"),
        };
        metadata.insert(APPEARANCE.into(), json!(source.template));
        candidate.metadata = Value::Object(metadata);
        candidate.avatar_appearance(catalog)?;
        self.items[target] = candidate;
        Ok(())
    }
}
