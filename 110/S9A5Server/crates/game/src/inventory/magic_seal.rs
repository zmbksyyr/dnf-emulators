use super::{Assets, BAG_EQUIPMENT_PAGE, Container, Item, Position};
use anyhow::{Context, Result, ensure};
use resources::items::{ItemCatalog, ItemDefinition};
use serde::Deserialize;
use serde_json::Value;

const MAGIC_SEAL: &str = "magic_seal";

#[derive(Clone, Copy, Debug, PartialEq, Eq, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct MagicSealOption {
    pub id: u8,
    // 两组平行数值按原形读回，含义及生成规则尚待独立确认。
    pub values: [u8; 2],
}

fn decode_magic_seal(value: &Value) -> Option<Vec<MagicSealOption>> {
    let options: Vec<MagicSealOption> = serde_json::from_value(value.clone()).ok()?;
    if !matches!(options.len(), 1 | 2)
        || options.iter().any(|option| option.id == 0 || option.values.iter().any(|&v| v > 100))
        || options.len() == 2 && options[0].id == options[1].id
    {
        return None;
    }
    Some(options)
}

impl Item {
    pub(crate) fn has_magic_seal_state(&self) -> bool {
        self.metadata.get(MAGIC_SEAL).is_some()
    }

    /// 只读取主装备包中已持久化且结构完整的解封属性。
    pub fn magic_seal_options(&self, definition: &ItemDefinition) -> Option<Vec<MagicSealOption>> {
        if definition.template != self.template
            || !definition.supports_magic_seal()
            || self.origin_character == 0 || self.id <= 0
            || self.quantity != 1
            || self.position.container != Container::Bag
            || self.position.slot >= BAG_EQUIPMENT_PAGE
        {
            return None;
        }
        let fields = self.metadata.as_object()?;
        if !fields.iter().all(|(key, value)| {
            key == MAGIC_SEAL || self.plain_equipment_field(key, value)
        }) {
            return None;
        }
        decode_magic_seal(fields.get(MAGIC_SEAL)?)
    }
}

#[test]
fn magic_seal_saved_state_checks_counts_ids_and_parallel_values() {
    use serde_json::json;

    let one = json!({"id": 1, "values": [0, 100]});
    let two = json!({"id": 2, "values": [45, 60]});
    assert_eq!(decode_magic_seal(&json!([one.clone()])).unwrap().len(), 1);
    assert_eq!(decode_magic_seal(&json!([one.clone(), two.clone()])).unwrap().len(), 2);
    for invalid in [
        json!(null), json!([]),
        json!([one.clone(), one.clone()]),
        json!([one, two, {"id": 3, "values": [0, 0]}]),
        json!([{"id": 0, "values": [0, 0]}]),
        json!([{"id": 3, "values": [0, 101]}]),
        json!([{"id": 3, "values": [0]}]),
        json!([{"id": 3, "values": [0, 1], "unknown": 1}]),
    ] {
        assert!(decode_magic_seal(&invalid).is_none());
    }
}

#[test]
fn magic_seal_custody_allows_only_main_equipment_bag_moves() -> Result<()> {
    use serde_json::json;
    let catalog = ItemCatalog::parse(br#"[{"template":901,"name":"Equipment","max_stack":1,
        "equipment_slot":2,"account_warehouse_allowed":true,"sell_price":8,
        "client_equipment":{"template":901,"durability":50}}]"#)?;
    let definition = catalog.get(901)?;
    let role: crate::Role = serde_json::from_value(json!({
        "id":1, "name":"Test", "job":1, "grow":1, "level":110,
        "stage":3, "bonus_sp":0, "bonus_tp":0, "skills":[]
    }))?;
    let mut assets = Assets {
        character: role.id, revision: 0, gold: 10, revival_coins: 0,
        warehouse_capacity: 8, account_warehouse: Default::default(), items: Vec::new(),
        cooldowns: Default::default(), vendor_purchases: Default::default(),
        character_purchase_counts: Default::default(), account_purchase_counts: Default::default(),
        shared_materials: false, next_item_id: 1,
    };
    assets.account_warehouse.capacity = 8;
    let metadata = json!({"reinforcement":2,"magic_seal":[{"id":7,"values":[10,20]}]});
    assets.grant(definition, 1, metadata)?;
    assets.grant(definition, 1, Value::Null)?;
    let before = assets.clone();
    let sealed = assets.items[0].clone();
    let plain = assets.items[1].clone();
    let from = sealed.position;
    let worn = Position::worn(2)?;
    for target in [Position::warehouse(0)?, Position::account_warehouse(0)?,
        Position::bag(BAG_EQUIPMENT_PAGE)?, Position::shortcut(0)?] {
        assert!(assets.transfer(&catalog, from, target, 1).is_err());
        assert_eq!(assets, before);
    }
    assert!(assets.equip(&catalog, &role, from, worn).is_err());
    assert!(assets.sell_bag_item(&catalog, from.slot, 1).is_err());
    assert!(assets.discard_bag_item(&catalog, 0, 1).is_err());
    assert!(!sealed.plain_or_fixed_growth(definition));
    let mut mixed = sealed.clone();
    mixed.metadata["fixed_growth"] = json!([1, 2, 3, 4]);
    assert!(mixed.fixed_growth().is_none() && !mixed.plain_or_fixed_growth(definition));
    assert_eq!(assets, before);

    let mut historical = before.clone();
    let vault = Position::warehouse(0)?;
    historical.items[0].position = vault;
    let old = historical.clone();
    assert!(historical.transfer(&catalog, plain.position, vault, 1).is_err());
    assert!(historical.transfer(&catalog, vault, from, 1).is_err());
    assert_eq!(historical, old);
    historical.items[0].position = worn;
    let old = historical.clone();
    assert!(historical.equip(&catalog, &role, plain.position, worn).is_err());
    assert!(historical.unequip(&catalog, worn, from).is_err());
    assert_eq!(historical, old);

    let destination = Position::bag(2)?;
    assets.transfer(&catalog, from, destination, 1)?;
    assert_eq!(assets.items.iter().find(|item| item.identity() == sealed.identity()),
        Some(&Item { position: destination, ..sealed.clone() }));
    assets.transfer(&catalog, plain.position, destination, 1)?;
    assert_eq!(assets.items.iter().find(|item| item.identity() == sealed.identity()),
        Some(&Item { position: plain.position, ..sealed.clone() }));
    let mut ordinary = before.clone();
    ordinary.equip(&catalog, &role, plain.position, worn)?;
    ordinary.unequip(&catalog, worn, plain.position)?;
    ordinary.sell_bag_item(&catalog, plain.position.slot, 1)?;
    assert_eq!((ordinary.gold, ordinary.items.len()), (18, 1));
    Ok(())
}

impl Assets {
    /// 仅核对当前主包实例能否列入未解封候选；不改变资产或计算费用。
    pub fn unseal_candidate(
        &self,
        catalog: &ItemCatalog,
        position: Position,
        identity: (u16, i64),
    ) -> Result<&Item> {
        ensure!(position.container == Container::Bag && position.slot < BAG_EQUIPMENT_PAGE,
            "解封候选不在主装备包");
        let item = &self.items[self.index(position).context("缺少解封候选实例")?];
        let definition = catalog.get(item.template)?;
        ensure!(
            item.identity() == identity && item.origin_character != 0 && item.id > 0
                && item.quantity == 1
                && definition.supports_magic_seal()
                && !item.bound() && !item.sort_locked && item.trade_lock_until.is_none()
                && !item.has_magic_seal_state() && item.plain_equipment_metadata(),
            "解封候选已变化、已解封或不具备已确认的前置条件"
        );
        Ok(item)
    }
}
