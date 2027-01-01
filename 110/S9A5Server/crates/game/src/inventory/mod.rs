use anyhow::{Context, Result, ensure};
use resources::items::{
    BagPage, ItemCatalog, ItemDefinition, MAX_WAREHOUSE_CAPACITY, MEDAL_WORN_SLOT,
    TALISMAN_WORN_END, TALISMAN_WORN_START, WAREHOUSE_CAPACITY_STEP, WarehouseTicket,
};
use serde::{Deserialize, Serialize};
use serde_json::Value;

mod auction;
mod consumables;
mod gift_boxes;
mod escrow;
mod exchange;
mod mail;
mod magic_seal;
mod shared_materials;
mod trade_locks;

use crate::{
    avatars::{self, avatar_wearable},
    equipment::{fusion, jades, medals, sockets},
    pets::{self, PET_CAPACITY},
};
pub use exchange::{StackOffer, exchange_stacks, transferable_stack};
pub use magic_seal::MagicSealOption;
pub use trade_locks::{TradeLockAction, TradeLockState};

pub const BAG_EQUIPMENT_PAGE: u16 = 56;
// Slots 56..64 were valid in old saves but have no equipment-page client slots.
pub const BAG_LEGACY_CAPACITY: u16 = 64;
pub use resources::items::{BAG_CONSUMABLE_SLOTS, BAG_MATERIAL_SLOTS};
pub const BAG_QUEST_SLOTS: std::ops::Range<u16> = 176..232;
pub const BAG_EMBLEM_SLOTS: std::ops::Range<u16> = 288..360;
pub const SHORTCUT_SLOTS: u16 = 6;
pub const EQUIPMENT_CAPACITY: u16 = MEDAL_WORN_SLOT as u16 + 1;
pub const AVATAR_CAPACITY: u16 = 120;
const TALISMAN_CAPACITY: u16 = 80;
pub(crate) const RUNE_CAPACITY: u16 = 240;
const SOCKET_COUNT: u16 = 9;
pub(crate) const MEDAL_CAPACITY: u16 = 56;
pub(crate) const MEDAL_BAG_CAPACITY: u16 = 112;

#[derive(Debug)]
pub struct BagFull;

impl std::fmt::Display for BagFull {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str("背包空间不足")
    }
}

impl std::error::Error for BagFull {}

impl Assets {
    pub fn add_starter_weapon(&mut self, template: u32) -> Result<()> {
        self.insert_stack(
            template,
            Position {
                container: Container::Worn,
                slot: 0,
            },
            1,
            Value::Null,
        )
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Container {
    Bag,
    Worn,
    Warehouse,
    Avatar,
    Pet,
    Talisman,
    Rune,
    MountedRune,
    Jade,
    Medal,
    Shortcut,
    AccountWarehouse,
    SharedMaterial,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord, Serialize, Deserialize)]
pub struct Position {
    pub container: Container,
    pub slot: u16,
}

impl Position {
    pub fn shared_material(slot: u16) -> Result<Self> {
        ensure!(
            resources::items::shared_material_template(slot).is_some(),
            "共享材料槽无效"
        );
        Ok(Self {
            container: Container::SharedMaterial,
            slot,
        })
    }

    pub fn bag(slot: u16) -> Result<Self> {
        ensure!(
            slot < BAG_QUEST_SLOTS.end || BAG_EMBLEM_SLOTS.contains(&slot),
            "背包槽位无效"
        );
        Ok(Self {
            container: Container::Bag,
            slot,
        })
    }

    pub fn warehouse(slot: u16) -> Result<Self> {
        ensure!(slot < MAX_WAREHOUSE_CAPACITY, "仓库槽位无效");
        Ok(Self {
            container: Container::Warehouse,
            slot,
        })
    }

    pub fn account_warehouse(slot: u16) -> Result<Self> {
        ensure!(
            slot < resources::items::account_warehouse::MAX_SLOTS,
            "账号金库槽位无效"
        );
        Ok(Self {
            container: Container::AccountWarehouse,
            slot,
        })
    }

    pub fn worn(slot: u16) -> Result<Self> {
        ensure!(slot < EQUIPMENT_CAPACITY, "装备槽位无效");
        Ok(Self {
            container: Container::Worn,
            slot,
        })
    }

    pub fn avatar(slot: u16) -> Result<Self> {
        ensure!(slot < AVATAR_CAPACITY, "装扮背包槽位无效");
        Ok(Self {
            container: Container::Avatar,
            slot,
        })
    }

    pub fn pet(slot: u16) -> Result<Self> {
        ensure!(slot < PET_CAPACITY, "宠物背包槽位无效");
        Ok(Self {
            container: Container::Pet,
            slot,
        })
    }

    pub fn talisman(slot: u16) -> Result<Self> {
        ensure!(slot < TALISMAN_CAPACITY, "护石背包槽位无效");
        Ok(Self {
            container: Container::Talisman,
            slot,
        })
    }

    pub fn rune(slot: u16) -> Result<Self> {
        ensure!(slot < RUNE_CAPACITY, "符文背包槽位无效");
        Ok(Self {
            container: Container::Rune,
            slot,
        })
    }

    pub fn mounted_rune(slot: u16) -> Result<Self> {
        ensure!(slot < SOCKET_COUNT, "符文装配槽无效");
        Ok(Self {
            container: Container::MountedRune,
            slot,
        })
    }

    pub fn jade(slot: u16) -> Result<Self> {
        ensure!(slot < 209, "玉石槽位无效");
        Ok(Self {
            container: Container::Jade,
            slot,
        })
    }

    pub fn medal(slot: u16) -> Result<Self> {
        ensure!(slot < MEDAL_BAG_CAPACITY, "勋章背包槽位无效");
        Ok(Self {
            container: Container::Medal,
            slot,
        })
    }

    pub fn shortcut(slot: u16) -> Result<Self> {
        ensure!(slot < SHORTCUT_SLOTS, "道具快捷槽无效");
        Ok(Self {
            container: Container::Shortcut,
            slot,
        })
    }
}

pub(crate) fn storage(definition: &ItemDefinition) -> (Container, std::ops::Range<u16>) {
    if let Some(jade) = &definition.jade {
        let first = u16::from(jade.bag_start());
        (Container::Jade, first..first + 100)
    } else if definition.rune_color.is_some() {
        (Container::Rune, 0..RUNE_CAPACITY)
    } else if definition.is_medal() {
        (Container::Medal, 0..MEDAL_CAPACITY)
    } else if definition.guardian_gem {
        (Container::Medal, MEDAL_CAPACITY..MEDAL_BAG_CAPACITY)
    } else if definition.is_talisman() {
        (Container::Talisman, 0..TALISMAN_CAPACITY)
    } else if definition.is_avatar() {
        (Container::Avatar, 0..AVATAR_CAPACITY)
    } else if definition.is_creature() {
        (Container::Pet, pets::storage_slots(definition))
    } else {
        let slots = match definition.bag_page {
            Some(BagPage::Consumables) => BAG_CONSUMABLE_SLOTS,
            Some(BagPage::Materials) => BAG_MATERIAL_SLOTS,
            Some(BagPage::Quest) => BAG_QUEST_SLOTS,
            Some(BagPage::Emblems) => BAG_EMBLEM_SLOTS,
            None if definition.client_equipment.is_some()
                || definition.client_material.is_some() =>
            {
                0..BAG_EQUIPMENT_PAGE
            }
            None => 0..BAG_LEGACY_CAPACITY,
        };
        (Container::Bag, slots)
    }
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Item {
    pub id: i64,
    pub origin_character: u16,
    pub template: u32,
    pub quantity: u32,
    pub position: Position,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub durability: Option<u16>,
    #[serde(default, skip_serializing_if = "Value::is_null")]
    pub metadata: Value,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub sort_locked: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub trade_lock_until: Option<u64>,
}

impl Item {
    pub fn identity(&self) -> (u16, i64) {
        (self.origin_character, self.id)
    }

    pub fn fixed_growth(&self) -> Option<[u16; 4]> {
        fixed_growth(&self.metadata)
    }

    pub fn growth_exp(&self) -> u64 {
        self.metadata
            .get("growth_exp")
            .and_then(Value::as_u64)
            .unwrap_or_default()
    }

    pub fn bound(&self) -> bool {
        self.metadata.get("bound").and_then(Value::as_bool) == Some(true)
    }

    pub fn plain_equipment_metadata(&self) -> bool {
        self.metadata.is_null()
            || self.metadata.as_object().is_some_and(|fields| {
                !fields.is_empty()
                    && fields.iter().all(|(key, value)| self.plain_equipment_field(key, value))
            })
    }

    fn plain_equipment_field(&self, key: &str, value: &Value) -> bool {
        match key {
            "bound" | "force_trade_attach" => value.as_bool() == Some(true),
            "reinforcement" => value.as_u64().is_some_and(|level| level <= 31),
            "forging" => self.forging() > 0,
            "dimensional" => self.dimensional_attribute() > 0,
            "enchant_card" => self.enchant_card() > 0,
            "inherited" => value.as_bool() == Some(true),
            "sockets" => sockets::saved_sockets(&self.metadata).is_some(),
            "fusion" => fusion::saved_fusion(value).is_some(),
            "quality_seed" => crate::equipment::quality::valid_quality_seed(value),
            _ => false,
        }
    }

    pub(crate) fn plain_or_fixed_growth(&self, definition: &ItemDefinition) -> bool {
        if self.has_magic_seal_state() || !self.valid_quality_metadata(definition) {
            return false;
        }
        (definition.custom_options.is_none() && self.plain_equipment_metadata())
            || (self.quantity == 1
                && self
                    .fixed_growth()
                    .is_some_and(|options| definition.allows_growth_options(options)))
    }

    fn ordinary_inventory_metadata(&self, definition: &ItemDefinition) -> bool {
        // 资产读取已按事务时间排除过期故事书。
        self.plain_or_fixed_growth(definition)
            || (definition.epic_period_days.is_some()
                && definition.client_material.is_some()
                && matches!(definition.bag_page, Some(BagPage::Consumables))
                && definition.max_stack == 1
                && self.quantity == 1
                && self.trade_lock_until.is_none()
                && self.metadata.as_object().is_some_and(|fields| {
                    fields.len() == 1
                        && fields
                            .get("quest_expires_at")
                            .and_then(Value::as_u64)
                            .is_some_and(|end| end > 0)
                }))
    }

    pub fn medal_metadata(&self) -> bool {
        if self.metadata.get("quality_seed").is_some() {
            return false;
        }
        self.plain_equipment_metadata()
            || self.metadata.as_object().is_some_and(|fields| {
                fields.contains_key("guardian_gems")
                    && fields.iter().all(|(key, value)| match key.as_str() {
                        "guardian_gems" => medals::saved_guardian_gems(value).is_some(),
                        "bound" | "force_trade_attach" => value.as_bool() == Some(true),
                        _ => false,
                    })
            })
    }
}

#[test]
fn medal_gems_accept_only_valid_binding_flags() {
    use serde_json::json;

    let valid = |metadata| {
        Item {
            id: 1,
            origin_character: 1,
            template: 100380000,
            quantity: 1,
            position: Position::worn(MEDAL_WORN_SLOT.into()).unwrap(),
            durability: None,
            metadata,
            sort_locked: false,
            trade_lock_until: None,
        }
        .medal_metadata()
    };
    let gems = [90000, 0, 90010, 0];
    for metadata in [
        json!({"reinforcement":1}),
        json!({"guardian_gems":gems}),
        json!({"guardian_gems":gems,"bound":true}),
        json!({"guardian_gems":gems,"force_trade_attach":true}),
        json!({"guardian_gems":gems,"bound":true,"force_trade_attach":true}),
    ] {
        assert!(valid(metadata));
    }
    for invalid in [
        json!({"guardian_gems":gems,"bound":false}),
        json!({"guardian_gems":gems,"force_trade_attach":1}),
        json!({"guardian_gems":gems,"unknown":true}),
        json!({"guardian_gems":gems,"reinforcement":1}),
        json!({"guardian_gems":[90000,0,0]}),
        json!({"guardian_gems":[89999,0,0,0]}),
    ] {
        assert!(!valid(invalid));
    }
}

fn fixed_growth(metadata: &Value) -> Option<[u16; 4]> {
    let object = metadata.as_object().filter(|fields| {
        fields.iter().all(|(key, value)| match key.as_str() {
            "fixed_growth" => true,
            "growth_exp" => value.is_u64(),
            "bound" | "force_trade_attach" => value.as_bool() == Some(true),
            "reinforcement" => value.as_u64().is_some_and(|level| level <= 31),
            "forging" => value.as_u64().is_some_and(|level| (1..=8).contains(&level)),
            "dimensional" => value.as_u64().is_some_and(|kind| (1..=4).contains(&kind)),
            "enchant_card" => value
                .as_u64()
                .is_some_and(|card| (1..=u64::from(u32::MAX)).contains(&card)),
            "inherited" => value.as_bool() == Some(true),
            "sockets" => sockets::saved_sockets(metadata).is_some(),
            "fusion" => fusion::saved_fusion(value).is_some(),
            "quality_seed" => crate::equipment::quality::valid_quality_seed(value),
            _ => false,
        })
    })?;
    let options = serde_json::from_value::<[u16; 4]>(object.get("fixed_growth")?.clone()).ok()?;
    options.iter().all(|&id| id != 0).then_some(options)
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct Assets {
    pub revision: i64,
    pub gold: i64,
    pub revival_coins: u32,
    pub warehouse_capacity: u16,
    pub account_warehouse: crate::economy::AccountWarehouse,
    pub items: Vec<Item>,
    #[serde(skip_serializing_if = "std::collections::BTreeMap::is_empty")]
    pub cooldowns: std::collections::BTreeMap<u32, u64>,
    #[serde(skip_serializing_if = "std::collections::BTreeMap::is_empty")]
    pub vendor_purchases: std::collections::BTreeMap<u32, u32>,
    #[serde(skip)]
    pub character_purchase_counts:
        std::collections::BTreeMap<(u32, u8), crate::shops::PurchaseCount>,
    #[serde(skip)]
    pub account_purchase_counts: std::collections::BTreeMap<(u32, u8), crate::shops::PurchaseCount>,
    #[serde(skip)]
    pub shared_materials: bool,
    #[serde(skip)]
    pub character: u16,
    #[serde(skip)]
    pub next_item_id: i64,
}

#[derive(Deserialize)]
#[serde(tag = "action", rename_all = "snake_case", deny_unknown_fields)]
pub enum InventoryAction {
    Grant {
        template: u32,
        quantity: u32,
        #[serde(default)]
        metadata: Value,
    },
    GrantRevivalCoins {
        quantity: u32,
    },
    Move {
        from: u8,
        to: u8,
    },
    Equip {
        from: u8,
    },
    Unequip {
        from: u8,
        to: u8,
    },
    Consume {
        from: u8,
        quantity: u32,
    },
    SetAvatarAppearance {
        target: u16,
        source: u16,
    },
}

impl Assets {
    pub fn set_sort_lock(&mut self, position: Position, locked: bool) -> Result<()> {
        ensure!(
            matches!(
                position.container,
                Container::Bag
                    | Container::Warehouse
                    | Container::AccountWarehouse
                    | Container::Avatar
            ),
            "此位置不支持整理锁"
        );
        let index = self.index(position).context("整理锁目标槽为空")?;
        self.items[index].sort_locked = locked;
        Ok(())
    }

    pub(crate) fn index(&self, position: Position) -> Option<usize> {
        self.items.iter().position(|item| item.position == position)
    }

    pub(crate) fn bag_item(&self, slot: u8) -> Result<usize> {
        self.index(Position::bag(slot.into())?)
            .context("背包槽为空")
    }

    pub fn expand_warehouse(
        &mut self,
        catalog: &ItemCatalog,
        role: &crate::Role,
        source: Position,
    ) -> Result<()> {
        ensure!(
            source.container == Container::Bag && BAG_CONSUMABLE_SLOTS.contains(&source.slot),
            "个人金库扩容券须位于消耗品栏"
        );
        let index = self.index(source).context("扩容券槽为空")?;
        let item = &self.items[index];
        let definition = catalog.get(item.template)?;
        let ticket = definition
            .warehouse_ticket
            .as_ref()
            .context("物品无法扩容个人金库")?;
        ensure!(
            item.metadata.is_null()
                && definition.client_material.is_some()
                && role.level >= definition.minimum_level
                && role.level <= ticket.maximum_level
                && ticket
                    .jobs
                    .as_ref()
                    .is_none_or(|jobs| jobs.contains(&role.job)),
            "不满足个人金库扩容券使用条件"
        );
        let capacity = ticket
            .target_capacity
            .unwrap_or(self.warehouse_capacity + WAREHOUSE_CAPACITY_STEP);
        ensure!(
            capacity > self.warehouse_capacity && WarehouseTicket::valid_capacity(capacity),
            "个人金库已达到该扩容档位"
        );
        self.take(index, 1)?;
        self.warehouse_capacity = capacity;
        Ok(())
    }

    pub fn transfer(
        &mut self,
        catalog: &ItemCatalog,
        from: Position,
        to: Position,
        quantity: u32,
    ) -> Result<()> {
        self.transfer_for_role(catalog, None, from, to, quantity)
    }

    pub fn transfer_for_role(
        &mut self,
        catalog: &ItemCatalog,
        role: Option<&crate::Role>,
        from: Position,
        to: Position,
        quantity: u32,
    ) -> Result<()> {
        if [from, to].into_iter().filter_map(|position| self.index(position))
            .any(|index| self.items[index].has_magic_seal_state())
        {
            ensure!([from, to].iter().all(|position| position.container == Container::Bag
                && position.slot < BAG_EQUIPMENT_PAGE), "带解封状态的装备目前仅支持主装备包内移动");
        }
        if [from, to]
            .iter()
            .any(|position| position.container == Container::SharedMaterial)
        {
            return self.move_shared_material(catalog, from, to, quantity);
        }
        for position in [from, to] {
            match position.container {
                Container::Bag => Position::bag(position.slot)?,
                Container::Warehouse => {
                    ensure!(
                        position.slot < self.warehouse_capacity,
                        "个人金库格尚未开放"
                    );
                    Position::warehouse(position.slot)?
                }
                Container::AccountWarehouse => {
                    ensure!(
                        position.slot < self.account_warehouse.capacity,
                        "账号金库格尚未开放"
                    );
                    Position::account_warehouse(position.slot)?
                }
                Container::Avatar => Position::avatar(position.slot)?,
                Container::Pet => Position::pet(position.slot)?,
                Container::Talisman => Position::talisman(position.slot)?,
                Container::Rune => Position::rune(position.slot)?,
                Container::Medal => Position::medal(position.slot)?,
                Container::Shortcut => Position::shortcut(position.slot)?,
                Container::Jade => anyhow::bail!("玉石位置必须通过玉石移动操作"),
                Container::MountedRune => anyhow::bail!("镶嵌位置必须通过符文操作"),
                Container::Worn => anyhow::bail!("穿戴位置必须通过换装操作"),
                Container::SharedMaterial => {
                    unreachable!("shared material has its own transfer rules")
                }
            };
        }
        let source = self.index(from).context("源槽为空")?;
        let destination = self.index(to);
        let account_move = [from, to]
            .iter()
            .any(|position| position.container == Container::AccountWarehouse);
        if account_move {
            ensure!(
                [from, to].iter().all(|position| matches!(
                    position.container,
                    Container::Bag | Container::Shortcut | Container::AccountWarehouse
                )),
                "账号金库只能与普通背包或账号金库交换"
            );
        }
        let charm_position = |position: Position| {
            position.container == Container::Shortcut
                || (position.container == Container::Bag && position.slot < BAG_EQUIPMENT_PAGE)
                || position.container == Container::AccountWarehouse
        };
        let validate_destination = |item: &Item, target: Position| -> Result<()> {
            let definition = catalog.get(item.template).ok();
            if target.container == Container::Shortcut
                && item.position.container != Container::Shortcut
                && let Some(charm) = definition.filter(|item| item.charm)
            {
                let role = role.context("佩戴纹章需要角色")?;
                ensure!(
                    charm.can_wear(role.level, role.job, role.grow, |skill| {
                        role.skills
                            .iter()
                            .any(|row| row.id == skill && row.level > 0)
                    }),
                    "不满足纹章穿戴条件"
                );
            }
            let consumable = definition.is_some_and(ItemDefinition::is_shortcut_consumable);
            ensure!(
                if definition.is_some_and(|item| item.charm) {
                    item.quantity == 1 && charm_position(item.position) && charm_position(target)
                } else if [item.position, target]
                    .iter()
                    .any(|position| position.container == Container::Shortcut)
                {
                    consumable
                        && [item.position, target].iter().all(|position| {
                            position.container == Container::Shortcut
                                || (position.container == Container::Bag
                                    && BAG_CONSUMABLE_SLOTS.contains(&position.slot))
                        })
                } else {
                    true
                },
                "该物品不能在这些快捷栏与背包槽位之间移动"
            );
            if target.container == Container::Bag
                && (account_move
                    || target.slot >= BAG_LEGACY_CAPACITY
                    || definition.is_some_and(|item| item.bag_page.is_some()))
            {
                let (container, slots) = storage(definition.context("物品缺少分页定义")?);
                ensure!(
                    container == Container::Bag && slots.contains(&target.slot),
                    "目标不属于物品的主背包分页"
                );
            }
            if target.container == Container::Warehouse
                && item.position.container != Container::Warehouse
            {
                ensure!(
                    !definition.is_some_and(|item| {
                        item.personal_warehouse_blocked
                            || matches!(item.bag_page, Some(BagPage::Quest))
                    }),
                    "该物品无法存入个人仓库"
                );
            }
            if account_move {
                let definition = definition.context("物品缺少仓库资源")?;
                ensure!(
                    storage(definition).0 == Container::Bag,
                    "账号金库只能保管普通道具"
                );
                if target.container == Container::AccountWarehouse
                    && item.position.container != Container::AccountWarehouse
                {
                    ensure!(
                        definition.account_warehouse_allowed
                            && !definition.personal_warehouse_blocked
                            && !item.bound()
                            && !matches!(item.trade_lock_until, Some(at) if at > 0)
                            && !matches!(definition.bag_page, Some(BagPage::Quest))
                            && item.ordinary_inventory_metadata(definition),
                        "该实例无法存入账号金库"
                    );
                }
            }
            Ok(())
        };
        validate_destination(&self.items[source], to)?;
        if let Some(index) = destination {
            validate_destination(&self.items[index], from)?;
        }
        let dedicated = |container| {
            matches!(
                container,
                Container::Avatar
                    | Container::Pet
                    | Container::Talisman
                    | Container::Rune
                    | Container::Medal
            )
        };
        if dedicated(from.container) || dedicated(to.container) {
            let (container, slots) = storage(catalog.get(self.items[source].template)?);
            ensure!(
                from.container == container
                    && to.container == container
                    && slots.contains(&to.slot),
                "物品只能在对应的背包分页内移动"
            );
        }
        let count = self.items[source].quantity;
        let quantity = if quantity == 0 { count } else { quantity };
        ensure!(quantity <= count, "物品数量不足");
        if from == to {
            return Ok(());
        }

        if let Some(destination) = destination {
            let item = &self.items[source];
            let other = &self.items[destination];
            if item.template == other.template
                && item.metadata == other.metadata
                && item.trade_lock_until.is_none()
                && other.trade_lock_until.is_none()
                && !item.sort_locked
                && !other.sort_locked
            {
                let room = catalog
                    .get(item.template)?
                    .max_stack
                    .saturating_sub(other.quantity);
                let moved = room.min(quantity);
                if moved > 0 {
                    self.items[destination].quantity += moved;
                    return self.take(source, moved);
                }
            }
            ensure!(quantity == count, "部分移动需要空槽或可合并的堆叠");
            self.items[destination].position = from;
            if from.container == Container::Shortcut {
                self.items[destination].sort_locked = false;
            }
        } else if quantity < count {
            ensure!(self.items[source].trade_lock_until.is_none(), "交易保护中的物品不可拆分");
            let mut part = self.items[source].clone();
            part.id = self.next_item_id;
            part.origin_character = self.character;
            self.next_item_id = part.id.checked_add(1).context("物品编号耗尽")?;
            part.position = to;
            part.quantity = quantity;
            part.sort_locked = false;
            self.take(source, quantity)?;
            self.items.push(part);
            return Ok(());
        }
        self.items[source].position = to;
        if to.container == Container::Shortcut {
            self.items[source].sort_locked = false;
        }
        Ok(())
    }

    pub fn growth_metadata(options: [u16; 4], experience: u64) -> Value {
        let mut state = serde_json::json!({ "fixed_growth": options });
        if experience != 0 {
            state["growth_exp"] = experience.into();
        }
        state
    }

    pub fn grant(
        &mut self,
        definition: &ItemDefinition,
        quantity: u32,
        metadata: Value,
    ) -> Result<()> {
        self.grant_with_merge(definition, quantity, metadata, None, |item| {
            item.trade_lock_until.is_none()
        })
    }

    fn grant_with_merge(
        &mut self,
        definition: &ItemDefinition,
        quantity: u32,
        metadata: Value,
        mut moved: Option<Item>,
        can_merge: impl Fn(&Item) -> bool,
    ) -> Result<()> {
        ensure!(
            quantity > 0
                && (metadata.is_null() || metadata.is_object())
                && metadata.get("fusion").is_none(),
            "数量或物品属性无效"
        );
        let metadata = if let Some(jade) = &definition.jade {
            jades::grant_options(jade, metadata)?
        } else {
            metadata
        };
        let initial = definition
            .client_equipment
            .map_or(0, |gear| gear.initial_growth_exp);
        let fixed = definition
            .client_equipment
            .and_then(|gear| gear.fixed_growth);
        let force_attach = metadata.as_object().is_some_and(|fields| {
            fields.len() == 1 && fields.get("force_trade_attach") == Some(&Value::Bool(true))
        });
        let initialize = metadata.is_null() || force_attach;
        let growth = |options| {
            let mut state = Self::growth_metadata(options, initial);
            if force_attach {
                state["force_trade_attach"] = true.into();
            }
            state
        };
        let metadata = match (initialize, fixed) {
            (true, Some(options)) => growth(options),
            (false, _) if definition.has_growth_options() => {
                ensure!(
                    fixed_growth(&metadata)
                        .is_some_and(|options| definition.allows_growth_options(options)),
                    "装备词条实例无效"
                );
                metadata
            }
            _ => metadata,
        };
        let custom = definition
            .custom_options
            .as_ref()
            .filter(|_| initialize && fixed.is_none());
        let mut remaining = quantity;
        let (container, slots) = storage(definition);
        if self.shared_materials
            && metadata.is_null()
            && let Some(slot) = definition.shared_material_slot()
        {
            let position = Position::shared_material(slot)?;
            if let Some(index) = self.index(position) {
                let item = &mut self.items[index];
                ensure!(item.template == definition.template, "共享材料槽物品不符");
                if item.metadata == metadata && can_merge(item) {
                    let amount = definition
                        .max_stack
                        .saturating_sub(item.quantity)
                        .min(remaining);
                    item.quantity += amount;
                    remaining -= amount;
                }
            } else {
                let amount = definition.max_stack.min(remaining);
                self.insert_stack(definition.template, position, amount, metadata.clone())?;
                remaining -= amount;
            }
        }
        for item in &mut self.items {
            if item.position.container == container
                && slots.contains(&item.position.slot)
                && item.template == definition.template
                && item.metadata == metadata
                && can_merge(item)
            {
                let add = definition
                    .max_stack
                    .saturating_sub(item.quantity)
                    .min(remaining);
                if add > 0 {
                    // 普通发放只接纳无标记堆。换物和托管接收已按本次时间核对解锁。
                    item.trade_lock_until = None;
                    item.quantity += add;
                    remaining -= add;
                }
            }
        }
        for slot in slots {
            if remaining == 0 {
                return Ok(());
            }
            let position = Position { container, slot };
            if self.index(position).is_none() {
                let quantity = definition.max_stack.min(remaining);
                let item_metadata = if let Some(pool) = custom {
                    let options = pool.select(|limit| {
                        let random = getrandom::u64()
                            .map_err(|error| anyhow::anyhow!("无法获得词条随机值 {error}"))?;
                        Ok(((u128::from(random) * u128::from(limit)) >> 64) as u64)
                    })?;
                    growth(options)
                } else {
                    metadata.clone()
                };
                if let Some(mut item) = moved.take() {
                    item.quantity = quantity;
                    item.position = position;
                    self.items.push(item);
                } else {
                    self.insert_stack(definition.template, position, quantity, item_metadata)?;
                }
                remaining -= quantity;
            }
        }
        ensure!(remaining == 0, BagFull);
        Ok(())
    }

    fn insert_stack(
        &mut self,
        template: u32,
        position: Position,
        quantity: u32,
        metadata: Value,
    ) -> Result<()> {
        let id = self.next_item_id;
        self.next_item_id = id.checked_add(1).context("物品编号耗尽")?;
        self.items.push(Item {
            id,
            origin_character: self.character,
            template,
            quantity,
            position,
            durability: None,
            metadata,
            sort_locked: false,
            trade_lock_until: None,
        });
        Ok(())
    }

    pub fn consolidate_bag_page(
        &mut self,
        catalog: &ItemCatalog,
        slots: std::ops::Range<u16>,
    ) -> Result<()> {
        let mut indices = self
            .items
            .iter()
            .enumerate()
            .filter_map(|(index, item)| {
                (item.position.container == Container::Bag
                    && slots.contains(&item.position.slot)
                    && item.trade_lock_until.is_none()
                    && !item.sort_locked)
                    .then_some(index)
            })
            .collect::<Vec<_>>();
        indices.sort_by_key(|&index| self.items[index].position.slot);
        for (offset, &destination) in indices.iter().enumerate() {
            let item = &self.items[destination];
            if item.quantity == 0 {
                continue;
            }
            let template = item.template;
            let limit = catalog.get(template)?.max_stack;
            for &source in &indices[offset + 1..] {
                let target = &self.items[destination];
                let room = limit.saturating_sub(target.quantity);
                if room == 0 {
                    break;
                }
                let candidate = &self.items[source];
                if candidate.template != template || candidate.metadata != target.metadata {
                    continue;
                }
                let moved = room.min(candidate.quantity);
                self.items[source].quantity -= moved;
                self.items[destination].quantity += moved;
            }
        }
        self.items.retain(|item| item.quantity > 0);
        Ok(())
    }

    pub fn take(&mut self, index: usize, quantity: u32) -> Result<()> {
        let item = self.items.get_mut(index).context("物品不存在")?;
        ensure!(item.trade_lock_until.is_none(), "交易保护中的物品不可消耗");
        ensure!(quantity > 0 && quantity <= item.quantity, "物品数量不足");
        item.quantity -= quantity;
        if item.quantity == 0 {
            self.items.remove(index);
        }
        Ok(())
    }

    pub fn discard_bag_item(
        &mut self,
        catalog: &ItemCatalog,
        index: usize,
        quantity: u32,
    ) -> Result<()> {
        let item = self.items.get(index).context("丢弃物品不存在")?;
        let definition = catalog.get(item.template)?;
        ensure!(
            matches!(
                item.position.container,
                Container::Bag | Container::Shortcut | Container::SharedMaterial
            ) && !definition.discard_blocked
                && item.ordinary_inventory_metadata(definition),
            "该物品无法丢弃"
        );
        self.take(index, quantity)
    }

    pub fn apply(
        &mut self,
        catalog: &ItemCatalog,
        role: &crate::Role,
        action: InventoryAction,
    ) -> Result<()> {
        match action {
            InventoryAction::Grant {
                template,
                quantity,
                metadata,
            } => {
                ensure!(
                    metadata.get(avatars::APPEARANCE).is_none(),
                    "外观来源须通过装扮操作设置"
                );
                self.grant(catalog.get(template)?, quantity, metadata)
            }
            InventoryAction::GrantRevivalCoins { quantity } => {
                ensure!(quantity > 0, "发放复活币数量须为正数");
                self.revival_coins = self
                    .revival_coins
                    .checked_add(quantity)
                    .context("复活币余额超出范围")?;
                Ok(())
            }
            InventoryAction::Move { from, to } => self.transfer(
                catalog,
                Position::bag(from.into())?,
                Position::bag(to.into())?,
                0,
            ),
            InventoryAction::Equip { from } => {
                let position = Position::bag(from.into())?;
                let index = self.index(position).context("背包槽为空")?;
                let slot = catalog
                    .get(self.items[index].template)?
                    .worn_slot()
                    .context("此物品不可穿戴")?;
                self.equip(catalog, role, position, Position::worn(slot.into())?)
            }
            InventoryAction::Unequip { from, to } => {
                let to = u16::from(to);
                let target = match from {
                    MEDAL_WORN_SLOT => Position::medal(to)?,
                    slot if (TALISMAN_WORN_START..TALISMAN_WORN_END).contains(&slot) => {
                        Position::talisman(to)?
                    }
                    28..=31 => Position::pet(to)?,
                    16..=27 => Position::avatar(to)?,
                    _ => Position::bag(to)?,
                };
                self.unequip(catalog, Position::worn(from.into())?, target)
            }
            InventoryAction::Consume { from, quantity } => {
                let index = self.bag_item(from)?;
                let item = catalog.get(self.items[index].template)?;
                ensure!(
                    item.consumable && item.use_recipe.is_none(),
                    "此物品不可消耗"
                );
                self.take(index, quantity)
            }
            InventoryAction::SetAvatarAppearance { target, source } => {
                self.set_avatar_appearance(catalog, role, target, source)
            }
        }
    }

    pub fn equip(
        &mut self,
        catalog: &ItemCatalog,
        role: &crate::Role,
        from: Position,
        target: Position,
    ) -> Result<()> {
        let source = self.index(from).context("背包槽为空")?;
        let item = &self.items[source];
        ensure!(!item.has_magic_seal_state()
            && self.index(target).is_none_or(|index| !self.items[index].has_magic_seal_state()),
            "带解封状态的装备目前不支持穿戴交换");
        let definition = catalog.get(item.template)?;
        if definition.avatar_requires_source {
            let appearance = item
                .avatar_appearance(catalog)?
                .context("该装扮需要外观来源")?;
            ensure!(avatar_wearable(appearance, role), "角色无法使用该外观");
        }
        let (storage, slots) = storage(definition);
        ensure!(
            target.container == Container::Worn
                && from.container == storage
                && slots.contains(&from.slot)
                && item.quantity == 1
                && role.can_equip_in_slot(definition, target.slot.try_into()?),
            "不满足装备条件"
        );
        self.check_pet_requirement(definition)?;
        if definition.is_talisman() && self.index(target).is_some() {
            self.return_talisman_runes(catalog, target.slot)?;
        }
        let source = self.index(from).context("源装备不存在")?;
        if definition.bind_on_equip {
            let item = &mut self.items[source];
            ensure!(
                item.plain_or_fixed_growth(definition),
                "装备实例附加属性不受支持"
            );
            item.metadata["bound"] = Value::Bool(true);
        }
        if let Some(index) = self.index(target) {
            self.items[index].position = from;
            self.items[index].sort_locked = self.items[source].sort_locked;
        }
        self.items[source].position = target;
        self.items[source].sort_locked = false;
        Ok(())
    }

    pub fn unequip(&mut self, catalog: &ItemCatalog, from: Position, to: Position) -> Result<()> {
        ensure!(
            from.container == Container::Worn && self.index(to).is_none(),
            "卸下的源槽或目标槽无效"
        );
        let index = self.index(from).context("装备槽为空")?;
        ensure!(!self.items[index].has_magic_seal_state(), "带解封状态的装备目前仅支持主装备包内移动");
        let (storage, slots) = storage(catalog.get(self.items[index].template)?);
        ensure!(
            to.container == storage && slots.contains(&to.slot),
            "装备无法卸到此背包槽"
        );
        if storage == Container::Talisman {
            self.return_talisman_runes(catalog, from.slot)?;
        }
        let index = self.index(from).context("装备槽为空")?;
        self.items[index].position = to;
        Ok(())
    }
}

pub trait AssetRepository {
    fn asset_revision(&self, character: u16) -> Result<i64>;
    fn assets(&self, character: u16) -> Result<Assets>;
    fn edit_assets(
        &self,
        character: u16,
        revision: i64,
        edit: impl FnOnce(&mut Assets, &crate::Role) -> Result<()>,
    ) -> Result<Assets>;
}
