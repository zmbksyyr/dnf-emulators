//! 账号收集箱的单件实物托管，选箱及原生格序由调用方独立处理。
use crate::inventory::{
    Assets, BAG_CONSUMABLE_SLOTS, BAG_MATERIAL_SLOTS, Container, Item, Position, StackOffer,
    TradeLockState, storage,
};
use anyhow::{Context, Result, ensure};
use resources::items::{BagPage, ItemCatalog};

/// 由原生收集箱目录取得的原始格序及其唯一模板。
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Slot {
    pub box_id: u8,
    pub position: u16,
    pub template: u32,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct HeldItem {
    pub slot: Slot,
    pub deposited_by: u16,
    pub item: Item,
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Snapshot {
    pub revision: i64,
    pub items: Vec<HeldItem>,
}

impl Slot {
    pub fn validate(self) -> Result<()> {
        ensure!(self.box_id > 0 && self.template > 0, "收集箱格无效");
        Ok(())
    }
}

fn check_item(slot: Slot, item: &Item, now: u64) -> Result<()> {
    slot.validate()?;
    ensure!(
        item.template == slot.template
            && item.quantity > 0
            && item.origin_character > 0
            && item.id > 0
            && item.position.container == Container::Bag
            && (BAG_CONSUMABLE_SLOTS.contains(&item.position.slot)
                || BAG_MATERIAL_SLOTS.contains(&item.position.slot))
            && item.durability.is_none()
            && item.trade_lock(now) == TradeLockState::Unlocked
            && (item.metadata.is_null() || item.metadata.is_object())
            && !item.bound()
            && item.metadata.get("quest_expires_at").is_none(),
        "该原物不满足收集箱实物托管条件"
    );
    Ok(())
}

fn bag_slots(
    assets: &Assets,
    catalog: &ItemCatalog,
    slot: Slot,
) -> Result<(std::ops::Range<u16>, u32)> {
    slot.validate()?;
    let definition = catalog.get(slot.template)?;
    let (container, slots) = storage(definition);
    ensure!(
        container == Container::Bag
            && matches!(
                definition.bag_page,
                Some(BagPage::Materials | BagPage::Consumables)
            )
            && definition.client_material == Some(slot.template)
            && definition.client_equipment.is_none()
            && definition.equipment_slot.is_none()
            && definition.max_stack > 0
            && (!assets.shared_materials || definition.shared_material_slot().is_none()),
        "该模板不是允许账号保管的有效主包物品"
    );
    Ok((slots, definition.max_stack))
}

/// 以原报价及候选资产验证精确的单件扣取。托管前分配拆出物编号。
fn take_one(assets: &mut Assets, slot: Slot, offer: StackOffer, now: u64) -> Result<Item> {
    ensure!(
        assets.character == offer.character
            && assets.character != 0
            && assets.revision == offer.revision
            && offer.quantity == 1
            && offer.template == slot.template,
        "收集箱源槽报价已变化"
    );
    let position = Position::bag(offer.slot)?;
    let index = assets.index(position).context("收集箱来源槽为空")?;
    let original = &assets.items[index];
    check_item(slot, original, now)?;
    ensure!(
        original.identity() == (offer.origin_character, offer.id)
            && original.quantity == offer.stack,
        "收集箱来源实例或数量已变化"
    );
    let mut item = original.clone();
    if item.quantity == 1 {
        assets.items.remove(index);
    } else {
        item.origin_character = assets.character;
        item.id = assets.next_item_id;
        ensure!(
            item.id > 0
                && !assets
                    .items
                    .iter()
                    .any(|other| other.identity() == item.identity()),
            "收集箱拆分实物编号无效"
        );
        assets.next_item_id = item.id.checked_add(1).context("物品编号耗尽")?;
        item.quantity = 1;
        assets.items[index].quantity -= 1;
    }
    Ok(item)
}

impl Assets {
    pub fn offer_collection_item(
        &self,
        catalog: &ItemCatalog,
        slot: Slot,
        bag_slot: u16,
        now: u64,
    ) -> Result<StackOffer> {
        let (slots, max_stack) = bag_slots(self, catalog, slot)?;
        let position = Position::bag(bag_slot)?;
        let item = &self.items[self.index(position).context("收集箱来源槽为空")?];
        check_item(slot, item, now)?;
        ensure!(
            self.character > 0 && slots.contains(&bag_slot) && item.quantity <= max_stack,
            "收集箱来源格或堆叠数量无效"
        );
        Ok(StackOffer {
            character: self.character,
            revision: self.revision,
            slot: bag_slot,
            origin_character: item.origin_character,
            id: item.id,
            template: item.template,
            stack: item.quantity,
            quantity: 1,
        })
    }

    pub fn escrow_collection_item(
        &mut self,
        catalog: &ItemCatalog,
        slot: Slot,
        offer: StackOffer,
        now: u64,
    ) -> Result<Item> {
        ensure!(
            self.offer_collection_item(catalog, slot, offer.slot, now)? == offer,
            "收集箱源槽报价已变化"
        );
        take_one(self, slot, offer, now)
    }

    pub fn receive_collection_item(
        &mut self,
        catalog: &ItemCatalog,
        slot: Slot,
        mut item: Item,
        now: u64,
    ) -> Result<()> {
        let (slots, _) = bag_slots(self, catalog, slot)?;
        check_item(slot, &item, now)?;
        ensure!(
            item.quantity == 1
                && slots.contains(&item.position.slot)
                && self.character > 0
                && !self
                    .items
                    .iter()
                    .any(|other| other.identity() == item.identity()),
            "收集箱原物已存在或数量无效"
        );
        let bag_slot = slots
            .into_iter()
            .find(|&slot| {
                self.index(Position {
                    container: Container::Bag,
                    slot,
                })
                .is_none()
            })
            .context("收集箱取回需要一个可用主包空格")?;
        item.position = Position::bag(bag_slot)?;
        self.items.push(item);
        self.items.sort_by_key(|item| item.position);
        Ok(())
    }
}

/// 仓储复核实际调用方生成的候选，确保只移动原槽的一件物品。
pub fn verify_deposit(
    before: &Assets,
    after: &Assets,
    slot: Slot,
    offer: StackOffer,
    item: &Item,
    now: u64,
) -> Result<()> {
    let mut expected = before.clone();
    let original = take_one(&mut expected, slot, offer, now)?;
    expected.items.sort_by_key(|item| item.position);
    ensure!(
        &original == item && &expected == after,
        "收集箱扣取候选与实际来源不符"
    );
    Ok(())
}

/// 取回保持独立实例原样入包，不允许追加其他物品或修改已有堆叠。
pub fn verify_withdrawal(
    before: &Assets,
    after: &Assets,
    slot: Slot,
    item: &Item,
    now: u64,
) -> Result<()> {
    check_item(slot, item, now)?;
    ensure!(
        item.quantity == 1
            && !before
                .items
                .iter()
                .any(|other| other.identity() == item.identity()),
        "收集箱原物已存在或数量无效"
    );
    let placed = after
        .items
        .iter()
        .find(|other| other.identity() == item.identity())
        .context("收集箱原物未入包")?;
    ensure!(
        placed.position.container == Container::Bag
            && ((BAG_CONSUMABLE_SLOTS.contains(&item.position.slot)
                && BAG_CONSUMABLE_SLOTS.contains(&placed.position.slot))
                || (BAG_MATERIAL_SLOTS.contains(&item.position.slot)
                    && BAG_MATERIAL_SLOTS.contains(&placed.position.slot)))
            && before.index(placed.position).is_none(),
        "收集箱原物取回位置无效"
    );
    let mut original = item.clone();
    original.position = placed.position;
    let mut expected = before.clone();
    expected.items.push(original);
    expected.items.sort_by_key(|item| item.position);
    ensure!(&expected == after, "收集箱取回候选与原物不符");
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};

    fn catalog() -> Result<ItemCatalog> {
        ItemCatalog::parse(br#"[
            {"template":901,"name":"Ore","max_stack":10,"bag_page":"materials","client_material":901,"account_warehouse_allowed":true},
            {"template":902,"name":"Single","max_stack":1,"bag_page":"materials","client_material":902,"personal_warehouse_blocked":true},
            {"template":903,"name":"Potion","max_stack":10,"bag_page":"consumables","client_material":903,"account_warehouse_allowed":true}
        ]"#)
    }

    fn bag(character: u16) -> Assets {
        Assets {
            character,
            revision: 5,
            gold: 20,
            revival_coins: 0,
            warehouse_capacity: 8,
            account_warehouse: Default::default(),
            items: Vec::new(),
            cooldowns: Default::default(),
            vendor_purchases: Default::default(),
            character_purchase_counts: Default::default(),
            account_purchase_counts: Default::default(),
            shared_materials: false,
            next_item_id: 1,
        }
    }

    #[test]
    fn collection_box_single_piece_and_independent_identity_in_empty_slot() -> Result<()> {
        let catalog = catalog()?;
        let slot = Slot {
            box_id: 1,
            position: 0,
            template: 901,
        };
        let mut sender = bag(1);
        sender.grant(catalog.get(slot.template)?, 3, json!({"marker":17}))?;
        sender.items[0].trade_lock_until = Some(100);
        sender.items[0].sort_locked = true;
        assert!(
            sender
                .offer_collection_item(&catalog, slot, 120, 99)
                .is_err()
        );
        let offer = sender.offer_collection_item(&catalog, slot, 120, 100)?;
        let original = sender.clone();
        let item = sender.escrow_collection_item(&catalog, slot, offer, 100)?;
        assert_eq!((item.identity(), item.quantity), ((1, 2), 1));
        assert_eq!(item.metadata, original.items[0].metadata);
        assert_eq!(item.trade_lock_until, Some(100));
        assert!(item.sort_locked && sender.items[0].sort_locked);
        assert_eq!(
            (sender.items[0].identity(), sender.items[0].quantity),
            ((1, 1), 2)
        );
        verify_deposit(&original, &sender, slot, offer, &item, 100)?;
        assert!(
            sender
                .escrow_collection_item(&catalog, slot, offer, 100)
                .is_err()
        );
        let mut receiver = bag(2);
        receiver.grant(
            catalog.get(slot.template)?,
            BAG_MATERIAL_SLOTS.len() as u32 * 10,
            Value::Null,
        )?;
        receiver.items[0].quantity = 1;
        let full = receiver.clone();
        assert!(
            receiver
                .receive_collection_item(&catalog, slot, item.clone(), 100)
                .is_err()
        );
        assert_eq!(receiver, full);
        let vacant = receiver.items.pop().unwrap().position;
        let original = receiver.clone();
        receiver.receive_collection_item(&catalog, slot, item.clone(), 100)?;
        verify_withdrawal(&original, &receiver, slot, &item, 100)?;
        let restored = receiver.items.last().unwrap().clone();
        assert_eq!(restored.position, vacant);
        assert_eq!(restored.identity(), item.identity());
        assert_eq!(restored.metadata, item.metadata);
        assert_eq!(restored.trade_lock_until, item.trade_lock_until);
        assert!(restored.sort_locked);
        assert_eq!(receiver.items[0], original.items[0]);
        let offer = receiver.offer_collection_item(&catalog, slot, vacant.slot, 100)?;
        let second = receiver.escrow_collection_item(&catalog, slot, offer, 100)?;
        assert_eq!(second, restored);
        assert_eq!(receiver, original);
        Ok(())
    }

    #[test]
    fn collection_box_rejects_wrong_template_slot_and_nonshareable_assets() -> Result<()> {
        let catalog = catalog()?;
        let slot = Slot {
            box_id: 1,
            position: 0,
            template: 901,
        };
        let mut assets = bag(1);
        assets.grant(catalog.get(901)?, 1, Value::Null)?;
        assets.grant(catalog.get(902)?, 1, Value::Null)?;
        assets.grant(catalog.get(903)?, 1, Value::Null)?;
        let previous = assets.clone();
        assert!(
            assets
                .offer_collection_item(&catalog, slot, 121, 10)
                .is_err()
        );
        assert!(
            assets
                .offer_collection_item(&catalog, slot, 64, 10)
                .is_err()
        );
        assert!(
            assets
                .offer_collection_item(&catalog, Slot { box_id: 0, ..slot }, 120, 10)
                .is_err()
        );
        assert_eq!(assets, previous);
        let index = assets.index(Position::bag(120)?).unwrap();
        for metadata in [json!({"bound":true}), json!({"quest_expires_at":100})] {
            assets.items[index].metadata = metadata;
            assert!(
                assets
                    .offer_collection_item(&catalog, slot, 120, 10)
                    .is_err()
            );
        }
        assets.items[index].metadata = Value::Null;
        assets.items[index].trade_lock_until = Some(0);
        assert!(
            assets
                .offer_collection_item(&catalog, slot, 120, 10)
                .is_err()
        );
        assets.items[index].trade_lock_until = None;
        let offer = assets.offer_collection_item(&catalog, slot, 120, 10)?;
        assert!(
            assets
                .escrow_collection_item(
                    &catalog,
                    slot,
                    StackOffer {
                        revision: offer.revision - 1,
                        ..offer
                    },
                    10
                )
                .is_err()
        );
        assert_eq!(assets, previous);
        Ok(())
    }

    #[test]
    fn collection_box_single_stack_limit_preserves_whole_instance_without_warehouse_permission()
    -> Result<()> {
        let catalog = catalog()?;
        let slot = Slot {
            box_id: 1,
            position: 1,
            template: 902,
        };
        let definition = catalog.get(slot.template)?;
        assert_eq!(definition.max_stack, 1);
        assert!(!definition.account_warehouse_allowed && definition.personal_warehouse_blocked);
        let mut sender = bag(1);
        sender.grant(definition, 1, json!({"marker":17}))?;
        sender.items[0].sort_locked = true;
        let original = sender.clone();
        sender.items[0].quantity = 2;
        assert!(
            sender
                .offer_collection_item(&catalog, slot, 120, 10)
                .is_err()
        );
        sender.items[0].quantity = 1;
        let offer = sender.offer_collection_item(&catalog, slot, 120, 10)?;
        let item = sender.escrow_collection_item(&catalog, slot, offer, 10)?;
        assert_eq!(item, original.items[0]);
        assert!(sender.items.is_empty());
        assert_eq!(sender.next_item_id, original.next_item_id);
        verify_deposit(&original, &sender, slot, offer, &item, 10)?;
        let mut receiver = bag(2);
        let before = receiver.clone();
        receiver.receive_collection_item(&catalog, slot, item.clone(), 10)?;
        assert_eq!(receiver.items, [item.clone()]);
        verify_withdrawal(&before, &receiver, slot, &item, 10)?;
        receiver.items[0].position = Position::bag(64)?;
        assert!(verify_withdrawal(&before, &receiver, slot, &item, 10).is_err());
        let mut wrong_page = item.clone();
        wrong_page.position = Position::bag(64)?;
        let mut empty = before.clone();
        assert!(
            empty
                .receive_collection_item(&catalog, slot, wrong_page, 10)
                .is_err()
        );
        assert_eq!(empty, before);
        Ok(())
    }
}
