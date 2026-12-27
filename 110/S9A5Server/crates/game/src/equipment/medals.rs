use crate::inventory::{Assets, Item, MEDAL_BAG_CAPACITY, MEDAL_CAPACITY, Position};
use anyhow::{Context, Result, ensure};
use resources::items::{ItemCatalog, MEDAL_WORN_SLOT};
use serde_json::Value;

fn guardian_gem_key(template: u32) -> Option<u16> {
    let key = u16::try_from(template.checked_sub(89_999)?).ok()?;
    (key != 0 && key <= i16::MAX as u16).then_some(key)
}

pub(crate) fn saved_guardian_gems(value: &Value) -> Option<[u32; 4]> {
    let slots = value.as_array()?;
    let [a, b, c, d] = slots.as_slice() else {
        return None;
    };
    let parse = |value: &Value| {
        let value = u32::try_from(value.as_u64()?).ok()?;
        (value == 0 || guardian_gem_key(value).is_some()).then_some(value)
    };
    Some([parse(a)?, parse(b)?, parse(c)?, parse(d)?])
}

impl Item {
    pub fn guardian_gem_keys(&self) -> [u8; 8] {
        let gems = self
            .metadata
            .get("guardian_gems")
            .and_then(saved_guardian_gems)
            .unwrap_or_default();
        let mut bytes = [0; 8];
        for (target, gem) in bytes.chunks_exact_mut(2).zip(gems) {
            target.copy_from_slice(&guardian_gem_key(gem).unwrap_or_default().to_le_bytes());
        }
        bytes
    }
}

impl Assets {
    pub fn mount_guardian_gem(
        &mut self,
        items: &ItemCatalog,
        role: &crate::Role,
        medal: u32,
        gem_slot: u16,
        gem: u32,
        socket: usize,
    ) -> Result<()> {
        ensure!(
            (MEDAL_CAPACITY..MEDAL_BAG_CAPACITY).contains(&gem_slot) && socket < 4,
            "守护珠槽位无效"
        );
        let worn = self
            .index(Position::worn(u16::from(MEDAL_WORN_SLOT))?)
            .context("未穿戴勋章")?;
        let target = &self.items[worn];
        let definition = items.get(target.template)?;
        ensure!(
            definition.is_medal()
                && definition
                    .client_equipment
                    .is_some_and(|gear| gear.template == medal)
                && target.quantity == 1
                && target.trade_lock_until.is_none()
                && target.medal_metadata(),
            "勋章实例不可镶嵌"
        );
        let source = self
            .index(Position::medal(gem_slot)?)
            .context("守护珠槽为空")?;
        let expense = &self.items[source];
        let definition = items.get(expense.template)?;
        ensure!(
            definition.guardian_gem
                && definition.client_material == Some(gem)
                && guardian_gem_key(gem).is_some()
                && expense.metadata.is_null()
                && expense.trade_lock_until.is_none()
                && definition.can_wear(role.level, role.job, role.grow, |_| false),
            "守护珠实例不可使用"
        );
        let mut gems = target
            .metadata
            .get("guardian_gems")
            .and_then(saved_guardian_gems)
            .unwrap_or_default();
        ensure!(
            gems.iter()
                .enumerate()
                .all(|(index, &other)| index == socket || other / 10 != gem / 10),
            "同属性守护珠已镶嵌"
        );
        if gems[socket] != gem {
            gems[socket] = gem;
            self.items[worn].metadata["guardian_gems"] = serde_json::json!(gems);
            self.take(source, 1)?;
        }
        Ok(())
    }
}
