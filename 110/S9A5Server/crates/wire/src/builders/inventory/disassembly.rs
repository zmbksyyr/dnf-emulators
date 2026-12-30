use super::{client_bag_slot, client_equipment, client_material};
use crate::{Packet, a, disassembly::{DISJOINT_ITEM, NpcDisassembly}};
use anyhow::{Context, Result, ensure};
use game::inventory::{BAG_MATERIAL_SLOTS, Container, Item};
use resources::items::{BagPage, ItemCatalog};
use std::collections::{BTreeMap, BTreeSet};

impl NpcDisassembly {
    /// 只投影同笔事务的实际物品差额，不在协议层决定资格、费用或产物。
    pub fn ack(&self, before: &[Item], after: &[Item], catalog: &ItemCatalog) -> Result<Packet> {
        let mut missing: BTreeSet<_> = self.slots().iter().copied().collect();
        let mut previous: BTreeMap<_, _> = before.iter().map(|item| (item.position, item)).collect();
        ensure!(previous.len() == before.len(), "分解前槽位重复");
        let identities: BTreeSet<_> = before.iter().map(Item::identity).collect();
        ensure!(identities.len() == before.len(), "分解前物品实例重复");
        let mut seen = BTreeSet::new();
        let mut instances = BTreeSet::new();
        let mut gains = Vec::new();
        for item in after {
            ensure!(seen.insert(item.position), "分解后槽位重复");
            ensure!(instances.insert(item.identity()), "分解后物品实例重复");
            let old = previous.remove(&item.position);
            if old == Some(item) {
                continue;
            }
            let slot = client_bag_slot(item).context("分解产物不在主背包")?;
            let template = client_material(catalog, item).context("分解产物不是材料")?;
            let definition = catalog.get(item.template)?;
            ensure!(item.quantity <= definition.max_stack, "分解材料超过堆叠上限");
            ensure!(match item.position.container {
                Container::Bag => matches!(definition.bag_page, Some(BagPage::Materials))
                    && BAG_MATERIAL_SLOTS.contains(&item.position.slot),
                Container::SharedMaterial => definition.shared_material_slot() == Some(slot),
                _ => false,
            }, "分解产物位置不符");
            let quantity = if let Some(old) = old {
                let mut expected = old.clone();
                expected.quantity = item.quantity;
                ensure!(*item == expected && item.quantity > old.quantity, "分解材料变动不符");
                item.quantity - old.quantity
            } else {
                ensure!(!identities.contains(&item.identity()),
                    "已有物品换位不能计作分解产物");
                item.quantity
            };
            ensure!(quantity > 0, "分解产物数量无效");
            gains.push((template, slot, quantity));
        }
        for item in previous.into_values() {
            ensure!(client_equipment(catalog, item).is_some()
                && client_bag_slot(item).is_some_and(|slot| missing.remove(&slot)),
                "分解移除的物品与请求不符");
        }
        ensure!(missing.is_empty() && !gains.is_empty(), "分解装备或材料变动不完整");
        gains.sort_unstable();
        let mut body = vec![1, u8::try_from(self.slots().len())?];
        for slot in self.slots() {
            body.extend(slot.to_le_bytes());
        }
        body.extend([0, 255, 255, u8::try_from(gains.len())?]);
        for (template, slot, quantity) in gains {
            body.extend(slot.to_le_bytes());
            body.extend(template.to_le_bytes());
            body.extend(quantity.to_le_bytes());
        }
        Ok(a(DISJOINT_ITEM, body))
    }
}

#[test]
fn confirmation_requires_exact_removals_and_material_gains() -> Result<()> {
    use game::inventory::Position;
    let catalog = ItemCatalog::parse(br#"[
        {"template":1,"name":"Blade","max_stack":1,"equipment_slot":0,
         "client_equipment":{"template":91,"durability":20}},
        {"template":2,"name":"Ore","max_stack":99,"client_material":4000,"bag_page":"materials"},
        {"template":3,"name":"Shard","max_stack":99,"client_material":3033,"bag_page":"materials"},
        {"template":4,"name":"Potion","max_stack":99,"client_material":4001,"bag_page":"consumables"}
    ]"#)?;
    let item = |id, template, quantity, position| Item {
        id, template, quantity, position, origin_character: 1, durability: None,
        metadata: serde_json::Value::Null, sort_locked: false, trade_lock_until: None,
    };
    let request = NpcDisassembly::parse(&[0, 255, 255, 7, 0, 0, 0, 2, 12, 0, 9, 0])?;
    let before = [
        item(1, 1, 1, Position::bag(0)?), item(2, 1, 1, Position::bag(3)?),
        item(3, 3, 11, Position::shared_material(363)?),
    ];
    let mut after = vec![
        item(4, 2, 7, Position::bag(120)?), item(3, 3, 14, Position::shared_material(363)?),
    ];
    let ack = request.ack(&before, &after, &catalog)?;
    assert_eq!((ack.kind, ack.id), (1, 26));
    assert_eq!(ack.body, [
        1, 2, 12, 0, 9, 0, 0, 255, 255, 2,
        107, 1, 217, 11, 0, 0, 3, 0, 0, 0,
        121, 0, 160, 15, 0, 0, 7, 0, 0, 0,
    ]);
    assert!(request.ack(&before, &before, &catalog).is_err());
    assert!(request.ack(&before, &before[2..], &catalog).is_err());
    assert!(request.ack(&after, &after, &catalog).is_err());
    assert!(request.ack(&before, &after[..1], &catalog).is_err());
    after.push(before[0].clone());
    assert!(request.ack(&before, &after, &catalog).is_err());
    after.pop();
    after[0].id = before[0].id;
    assert!(request.ack(&before, &after, &catalog).is_err());
    after[0].id = 4;
    after[1].sort_locked = true;
    assert!(request.ack(&before, &after, &catalog).is_err());
    after[1].sort_locked = false;
    after[0].template = 4;
    assert!(request.ack(&before, &after, &catalog).is_err());
    after[0].template = 2;
    after[0].quantity = 100;
    assert!(request.ack(&before, &after, &catalog).is_err());
    after[0].quantity = 7;
    after.push(item(4, 2, 1, Position::bag(121)?));
    assert!(request.ack(&before, &after, &catalog).is_err());
    after.pop();
    after[1].quantity = 10;
    assert!(request.ack(&before, &after, &catalog).is_err());
    Ok(())
}
