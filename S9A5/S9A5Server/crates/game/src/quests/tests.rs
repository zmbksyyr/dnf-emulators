use super::{collection_remaining, consume_collection};
use crate::inventory::{Assets, BAG_QUEST_SLOTS, Position};
use resources::{items::ItemCatalog, quests::milestones::RewardItem};
use serde_json::{Value, json};

#[test]
fn collection_consumes_only_eligible_stacks_and_keeps_failed_claim_intact() {
    let items = ItemCatalog::parse(
        br#"[
            {"template":901,"name":"Stone shard","max_stack":2,"bag_page":"quest","client_material":901},
            {"template":902,"name":"Copper seal","max_stack":10,"bag_page":"quest","client_material":902},
            {"template":903,"name":"Copper ore","max_stack":20,"bag_page":"materials","client_material":903}
        ]"#,
    )
    .unwrap();
    let mut assets = Assets {
        revision: 0,
        gold: 0,
        revival_coins: 0,
        warehouse_capacity: 8,
        account_warehouse: Default::default(),
        items: Vec::new(),
        cooldowns: Default::default(),
        vendor_purchases: Default::default(),
        character_purchase_counts: Default::default(),
        account_purchase_counts: Default::default(),
        shared_materials: false,
        character: 1,
        next_item_id: 1,
    };
    let mut required = [
        RewardItem {
            template: 901,
            quantity: 3,
        },
        RewardItem {
            template: 902,
            quantity: 1,
        },
    ];
    let shard = items.get(901).unwrap();
    assets.grant(shard, 4, Value::Null).unwrap();
    assets.grant(shard, 2, json!({"reserved":true})).unwrap();
    assets
        .grant(items.get(902).unwrap(), 1, Value::Null)
        .unwrap();
    let seal = assets.items.last_mut().unwrap();
    let seal_position = seal.position;
    seal.position = Position::warehouse(0).unwrap();

    assert_eq!(collection_remaining(&assets, &items, &required).unwrap(), 2);
    let before = assets.clone();
    assert!(consume_collection(&mut assets, &items, &required).is_err());
    assert_eq!(assets, before);

    assets.items.last_mut().unwrap().position = seal_position;
    assert_eq!(collection_remaining(&assets, &items, &required).unwrap(), 0);
    required[1].template = 903;
    assert!(consume_collection(&mut assets, &items, &required).is_err());
    assert_eq!(assets.items.len(), before.items.len());
    required[1].template = 901;
    assert!(collection_remaining(&assets, &items, &required).is_err());
    assert!(consume_collection(&mut assets, &items, &required).is_err());
    required[1].template = 902;

    let first = BAG_QUEST_SLOTS.start;
    assert_eq!(
        consume_collection(&mut assets, &items, &required).unwrap(),
        [(first, 2), (first + 1, 1), (first + 3, 1)]
    );
    assert_eq!(assets.items.len(), 2);
    assert_eq!(assets.items[0].quantity, 1);
    assert_eq!(assets.items[1].quantity, 2);
    assert_eq!(assets.items[1].metadata, json!({"reserved":true}));
}
