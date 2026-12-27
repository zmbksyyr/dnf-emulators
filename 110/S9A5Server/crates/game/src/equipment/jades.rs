use crate::Role;
use crate::inventory::{Assets, Container, Item, Position};
use anyhow::{Context, Result, ensure};
use resources::items::{ItemCatalog, JadeDefinition};
use serde_json::{Value, json};

pub(crate) fn grant_options(definition: &JadeDefinition, mut metadata: Value) -> Result<Value> {
    if metadata.is_null() {
        metadata = json!({ "jade_options": definition.default_options() });
    }
    validate_options(definition, &metadata)?;
    Ok(metadata)
}

fn validate_options(definition: &JadeDefinition, metadata: &Value) -> Result<[u8; 16]> {
    let options = metadata.get("jade_options").context("玉石缺少词条")?;
    let bytes: [u8; 16] = serde_json::from_value(options.clone())?;
    ensure!(definition.accepts_options(&bytes), "玉石词条超出资源定义");
    Ok(bytes)
}

impl Item {
    pub fn jade_options(&self, catalog: &ItemCatalog) -> Result<[u8; 16]> {
        let definition = catalog.get(self.template)?;
        let jade = definition.jade.as_ref().context("物品不是玉石")?;
        ensure!(self.quantity == 1, "玉石必须使用单件实例");
        validate_options(jade, &self.metadata)
    }
}

impl Assets {
    pub fn move_jade(
        &mut self,
        catalog: &ItemCatalog,
        role: &Role,
        from: Position,
        to: Position,
    ) -> Result<()> {
        ensure!(
            from.container == Container::Jade && to.container == Container::Jade,
            "玉石只能在专用背包移动"
        );
        let source = self.index(from).context("玉石来源槽为空")?;
        let destination = self.index(to);
        let check = |item: &Item, target: Position| -> Result<()> {
            let definition = catalog.get(item.template)?;
            let jade = definition.jade.as_ref().context("物品不是玉石")?;
            item.jade_options(catalog)?;
            ensure!(
                jade.accepts_slot(target.slot.try_into()?)
                    && (target.slot < 200
                        || definition.can_wear(role.level, role.job, role.grow, |_| false)),
                "玉石不适用目标槽"
            );
            Ok(())
        };
        check(&self.items[source], to)?;
        if let Some(index) = destination {
            check(&self.items[index], from)?;
            self.items[index].position = from;
        }
        self.items[source].position = to;
        Ok(())
    }
}

#[test]
fn granted_real_jade_options_survive_validation() -> Result<()> {
    let jade: JadeDefinition = serde_json::from_value(json!({
        "options": 1, "colors": ["Real"],
        "pools": [{"color":"Real", "code":1, "min":-7, "max":0, "special":false}]
    }))?;
    let mut metadata = grant_options(&jade, Value::Null)?;
    let options = validate_options(&jade, &metadata)?;
    assert_eq!(options[4] as i8, -1);
    metadata["jade_options"][4] = json!(0);
    assert!(grant_options(&jade, metadata).is_err());
    Ok(())
}
