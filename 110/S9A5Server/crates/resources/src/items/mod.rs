pub mod account_warehouse;
pub mod gift_boxes;
mod disassembly;
pub use disassembly::{DisassemblyInput, DisassemblyPreview, ordinary_disassembly_materials, preview_disassembly_materials};
mod debug;
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;

pub const OFFHAND_WORN_SLOT: u8 = 12;
pub const TALISMAN_WORN_START: u8 = 32;
pub const TALISMAN_WORN_END: u8 = 35;
pub const TALISMAN_SOCKET_COLORS: [u8; 3] = [1, 2, 3];
pub const MEDAL_WORN_SLOT: u8 = 35;
pub const INITIAL_WAREHOUSE_CAPACITY: u16 = 8;
pub const MAX_WAREHOUSE_CAPACITY: u16 = 264;
pub const WAREHOUSE_CAPACITY_STEP: u16 = 16;
pub const BAG_CONSUMABLE_SLOTS: std::ops::Range<u16> = 64..120;
pub const BAG_MATERIAL_SLOTS: std::ops::Range<u16> = 120..176;

mod jade;
mod snapshot;
mod growth;
mod pvf;
pub use jade::JadeDefinition;
pub use growth::CustomOptions;
pub use pvf::EquipmentImport;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash, Deserialize, Serialize)]
pub struct UniqueAvatarSet {
    pub type_id: u8,
    pub part_set: u32,
}

const SYSTEM_MAIL_SINGLE_GIFTS: [u32; 3] = [10326646, 10325827, 10325826];

#[derive(Clone, Debug, Deserialize, Serialize)]
pub struct ItemDefinition {
    pub template: u32,
    pub name: String,
    pub max_stack: u32,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub epic_period_days: Option<std::num::NonZeroU16>,
    #[serde(default)]
    pub equipment_slot: Option<u8>,
    #[serde(default, skip_serializing_if = "is_zero")]
    pub fame: u32,
    #[serde(default, skip_serializing_if = "is_zero")]
    pub kill_experience_bp: u32,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub enhancement_fame_rarity: Option<u8>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub enhancement_grade: Option<u8>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub reinforcement_discount: Option<f32>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub amplification_discount: Option<f32>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub reinforcement_blocked: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub forging_blocked: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub reinforcement_ticket: Option<Box<FixedEnhancementTicket>>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub amplification_ticket: Option<Box<FixedEnhancementTicket>>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub forging_ticket: Option<Box<FixedEnhancementTicket>>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub dimensional_book: Option<Box<DimensionalBook>>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub amplification_protection: Option<Box<AmplificationProtection>>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub enchant_bead: Option<Box<EnchantBead>>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub enchant_blocked: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub inheritance_rarity: Option<u8>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub socket_colors: Vec<u16>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub avatar_drill_required: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub socket_material: Option<Box<SocketMaterial>>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub dimensional_blocked: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub dimensional_role_levels: Option<[u8; 2]>,
    #[serde(default)]
    pub minimum_level: u8,
    /// 仅表示一次升一级的券及其等级上限，不授权通用消耗或任务完成。
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub level_up_ticket_maximum: Option<std::num::NonZeroU8>,
    #[serde(default)]
    pub consumable: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub use_recipe: Option<Box<UseRecipe>>,
    #[serde(default)]
    pub buy_price: Option<i64>,
    #[serde(default)]
    pub sell_price: Option<i64>,
    #[serde(skip)]
    pub equipment_sale: Option<EquipmentSale>,
    #[serde(default)]
    pub client_material: Option<u32>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub bag_page: Option<BagPage>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub personal_warehouse_blocked: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub account_warehouse_allowed: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    free_transfer: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    mail_equipment: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    system_mail_single_gift: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub bind_on_equip: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub discard_blocked: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub warehouse_ticket: Option<Box<WarehouseTicket>>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub golden_weapon_quality_box: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub client_equipment: Option<ClientEquipment>,
    #[serde(skip)]
    pub custom_options: Option<CustomOptions>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub rune_color: Option<u8>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub guardian_gem: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub charm: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub avatar_requires_source: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub repair: Option<RepairPrice>,
    #[serde(skip)]
    pub jade: Option<JadeDefinition>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub wear_job: Option<u8>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub wear_grow: Option<u8>,
    #[serde(skip)]
    pvf_wear: Option<std::sync::Arc<pvf::WearRequirements>>,
}

fn is_zero(value: &u32) -> bool {
    *value == 0
}

#[test]
fn item_definition_keeps_sparse_payloads_out_of_line() {
    let size = size_of::<ItemDefinition>();
    eprintln!("ItemDefinition {size} bytes");
    // Keep 292,000 inline definitions within 125 MiB before index and string storage.
    assert!(size <= 448);
    assert_eq!(size_of::<Option<CustomOptions>>(), size_of::<usize>());
    assert_eq!(size_of::<Option<JadeDefinition>>(), size_of::<usize>());

    let catalog = ItemCatalog::parse(
        br#"[{"template":300,"name":"Ticket","max_stack":1,"client_material":300,
             "bag_page":"consumables","reinforcement_ticket":{"target_level":12,"jobs":[2,4]}}]"#,
    )
    .unwrap();
    let bytes = serde_json::to_vec(catalog.get(300).unwrap()).unwrap();
    let item: ItemDefinition = serde_json::from_slice(&bytes).unwrap();
    let ticket = item.reinforcement_ticket.unwrap();
    assert_eq!(ticket.target_level, 12);
    assert_eq!(ticket.jobs, [2, 4]);
    assert!(item.enchant_bead.is_none());
}

#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct FixedEnhancementTicket {
    pub target_level: u8,
    #[serde(default = "guaranteed_chance")]
    pub success_chance: u8,
    #[serde(default)]
    pub role_maximum: Option<u8>,
    #[serde(default)]
    pub equipment_levels: Option<[u8; 2]>,
    #[serde(default)]
    pub jobs: Vec<u8>,
}

#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct DimensionalBook {
    pub count: u32,
    pub fixed_attribute: u8,
    #[serde(default)]
    pub maximum_rank: Option<u8>,
    #[serde(default)]
    pub role_maximum: Option<u8>,
    #[serde(default)]
    pub equipment_levels: Option<[u8; 2]>,
    #[serde(default)]
    pub jobs: Vec<u8>,
    #[serde(default)]
    pub cooldown_seconds: u32,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub amplification_random: Vec<[u8; 2]>,
}

impl DimensionalBook {
    pub fn valid_random_upgrade(&self) -> bool {
        let rows = &self.amplification_random;
        self.count == 1 && self.fixed_attribute == 0 && self.maximum_rank.is_none()
            && self.equipment_levels.is_some_and(|[min, max]| min > 0 && min <= max)
            && (2..=4).contains(&rows.len())
            && rows.iter().enumerate().all(|(i, &[rank, weight])| {
                (3..=6).contains(&rank) && weight > 0 && rows[..i].iter().all(|row| row[0] != rank)
            })
            && rows.iter().map(|row| u32::from(row[1])).sum::<u32>() == 100
    }

    pub fn random_upgrade_level(&self, roll: u32) -> Option<u8> {
        if !self.valid_random_upgrade() || roll >= 100 { return None; }
        let mut threshold = 0;
        self.amplification_random.iter().find_map(|&[rank, weight]| {
            threshold += u32::from(weight);
            (roll < threshold).then_some(rank)
        })
    }
}

#[derive(Clone, Debug, Default, Deserialize, Serialize)]
#[serde(default, deny_unknown_fields)]
pub struct AmplificationProtection {
    pub role_maximum: Option<u8>,
    pub equipment_levels: Option<[u8; 2]>,
    pub jobs: Vec<u8>,
}

#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct EnchantBead {
    pub card: u32,
    pub slots: Vec<u8>,
    #[serde(default = "maximum_role_level")]
    pub maximum: u8,
    #[serde(default)]
    pub jobs: Vec<u8>,
    #[serde(default)]
    pub equipment_levels: Option<[u8; 2]>,
    #[serde(default)]
    pub targets: Vec<u32>,
    #[serde(default)]
    pub cooldown_seconds: u32,
    #[serde(default)]
    pub cooldown_group: Option<u16>,
}

impl EnchantBead {
    pub fn allows_slot(
        &self, equipment: &ItemDefinition, worn: Option<u8>, can_equip: impl FnOnce(u8) -> bool,
    ) -> bool {
        let Some(slot) = equipment.equipment_slot else { return false };
        !equipment.is_avatar() && !equipment.is_creature() && self.slots.contains(&slot)
            && worn.is_none_or(|actual| {
                actual == slot || (slot == 0 && actual == OFFHAND_WORN_SLOT && can_equip(actual))
            })
    }
}

#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct SocketMaterial {
    pub mask: u16,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub avatar_drill: bool,
    #[serde(default)]
    pub maximum: Option<u8>,
    #[serde(default)]
    pub jobs: Vec<u8>,
}

const fn maximum_role_level() -> u8 {
    u8::MAX
}

impl FixedEnhancementTicket {
    pub fn allows(&self, level: u8, job: u8, minimum: u8, gear_level: u8) -> bool {
        level >= minimum
            && self.role_maximum.is_none_or(|max| level <= max)
            && (self.jobs.is_empty() || self.jobs.contains(&job))
            && self.equipment_levels.is_none_or(|[min, max]| (min..=max).contains(&gear_level))
    }
}

const fn guaranteed_chance() -> u8 {
    100
}

#[derive(Clone, Copy, Debug, Deserialize, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum BagPage {
    Consumables,
    Materials,
    Quest,
    Emblems,
}

const SHARED_MATERIALS: [u32; 12] = [
    3033, 3034, 3035, 3036, 3037, 3262, 10100115, 10100116, 10099773, 10099774, 10099775, 10158124,
];

pub fn shared_material_slot(client: u32) -> Option<u16> {
    SHARED_MATERIALS.iter().position(|&template| template == client).map(|index| 363 + index as u16)
}

pub fn shared_material_template(slot: u16) -> Option<u32> {
    SHARED_MATERIALS.get(usize::from(slot.checked_sub(363)?)).copied()
}

#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct UseRecipe {
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub maximum_level: Option<u8>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub clear_boost: Option<ClearBoost>,
    // 原生恢复品没有背包产物，调试配方仍须指定产物。
    pub reward: Option<crate::quests::milestones::RewardItem>,
    pub cooldown_group: u32,
    pub cooldown_seconds: u32,
    pub scene: UseScene,
}

#[derive(Clone, Copy, Debug, Deserialize, Serialize)]
pub struct ClearBoost {
    pub basis_points: u32,
    pub seconds: u32,
}

#[derive(Clone, Copy, Debug, Deserialize, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum UseScene {
    Town,
    Combat,
    Either,
    Guided,
    GuidedCombat,
}

impl UseScene {
    pub fn guided(self) -> bool {
        matches!(self, Self::Guided | Self::GuidedCombat)
    }
}

#[derive(Clone, Debug, Deserialize, Serialize)]
pub struct WarehouseTicket {
    #[serde(default)]
    pub target_capacity: Option<u16>,
    pub maximum_level: u8,
    #[serde(default)]
    pub jobs: Option<Vec<u8>>,
}

impl WarehouseTicket {
    pub fn valid_capacity(capacity: u16) -> bool {
        (INITIAL_WAREHOUSE_CAPACITY..=MAX_WAREHOUSE_CAPACITY).contains(&capacity)
            && (capacity - INITIAL_WAREHOUSE_CAPACITY).is_multiple_of(WAREHOUSE_CAPACITY_STEP)
    }
}

#[derive(Clone, Copy, Debug, Deserialize, Serialize)]
pub struct ClientEquipment {
    pub template: u32,
    #[serde(default)]
    pub durability: u16,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub avatar_ability: Option<u16>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub creature: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub fixed_growth: Option<[u16; 4]>,
    #[serde(default, skip_serializing_if = "is_zero_exp")]
    pub initial_growth_exp: u64,
}

fn is_zero_exp(value: &u64) -> bool {
    *value == 0
}

#[derive(Clone, Copy, Debug, Deserialize, Serialize)]
pub struct RepairPrice {
    pub grade: u8,
    pub price: i32,
    pub rate: f32,
}

#[derive(Clone, Copy, Debug, Serialize, Deserialize)]
pub struct EquipmentSale {
    pub value: i32,
    pub rate: i32,
}

impl ItemDefinition {
    pub fn is_shortcut_consumable(&self) -> bool {
        self.use_recipe.is_some() || self.level_up_ticket_maximum.is_some()
            || self.amplification_ticket.as_ref().is_some_and(|ticket| ticket.success_chance == 100)
    }

    pub fn transferable_stack(&self) -> bool {
        self.free_transfer
            && matches!(self.bag_page, Some(BagPage::Materials | BagPage::Consumables))
            && (2..=i32::MAX as u32).contains(&self.max_stack)
            && self.client_material.is_some()
            && self.equipment_slot.is_none()
            && self.client_equipment.is_none()
            && self.epic_period_days.is_none()
            && self.warehouse_ticket.is_none()
            && self.socket_material.is_none()
            && !self.bind_on_equip
    }

    /// 系统信件的非装备附件。最大堆叠为1时须有已确认的原生单件许可。
    pub fn system_mail_stack(&self, quantity: u32) -> bool {
        if self.is_known_system_mail_single_gift() {
            return self.system_mail_single_gift && self.system_mail_single_gift_shape(quantity);
        }
        quantity > 0
            && self.equipment_slot.is_none()
            && self.client_equipment.is_none()
            && self.client_material.is_some()
            && self.epic_period_days.is_none()
            && matches!(self.bag_page, Some(BagPage::Materials | BagPage::Consumables))
            && self.max_stack > 1
    }

    pub fn is_known_system_mail_single_gift(&self) -> bool {
        SYSTEM_MAIL_SINGLE_GIFTS.contains(&self.template)
    }

    /// 已存系统单件附件仍可按当前匹配的实物定义展示。此形状不授予新的投递或领取许可。
    pub fn system_mail_single_gift_shape(&self, quantity: u32) -> bool {
        self.is_known_system_mail_single_gift()
            && quantity == 1 && self.max_stack == 1
            && self.client_material == Some(self.template)
            && self.client_equipment.is_none() && self.equipment_slot.is_none()
            && matches!(self.bag_page, Some(BagPage::Consumables))
            && self.epic_period_days.is_none()
            && !self.consumable && !self.is_shortcut_consumable() && !self.transferable_stack()
    }

    /// 仅完整原生普通装备资源可授予许可；实际实例与所在槽位另行校验。
    pub fn mailable_equipment(&self) -> bool {
        self.mail_equipment
            && self.pvf_wear.is_some()
            && self.ordinary_shop_equipment()
            && self.equipment_slot.is_some_and(|slot| matches!(slot, 0 | 2..=11 | 13))
            && self.client_equipment.is_some_and(|gear| {
                gear.template == self.template && gear.initial_growth_exp == 0
            })
            && !self.has_growth_options()
            && self.epic_period_days.is_none()
            && !self.bind_on_equip
    }

    pub fn has_growth_options(&self) -> bool {
        self.custom_options.is_some() || self.client_equipment.is_some_and(|gear| gear.fixed_growth.is_some())
    }

    /// 本版原生确认过的普通随机属性装备类别，仅用于已有状态读取与内部解封预检。
    pub fn supports_magic_seal(&self) -> bool {
        self.pvf_wear.as_ref().is_some_and(|wear| wear.magic_seal)
    }

    pub fn allows_growth_options(&self, options: [u16; 4]) -> bool {
        self.custom_options.as_ref().map_or_else(|| {
            self.client_equipment.and_then(|gear| gear.fixed_growth).is_some()
        }, |pool| pool.allows(options))
    }

    pub fn same_inheritance_category(&self, other: &Self) -> bool {
        self.equipment_slot == other.equipment_slot
            && self.equipment_slot.is_some_and(|slot| matches!(slot, 0 | 2..=11 | 13))
            && (self.equipment_slot != Some(0) || matches!((&self.pvf_wear, &other.pvf_wear), (Some(a), Some(b)) if a.same_weapon_category(b)))
    }

    pub(crate) fn matches_fusion_target(&self, target: &Self) -> bool {
        let Some((source, part)) = self.pvf_wear.as_ref().and_then(|wear| wear.fusion_part.map(|part| (wear, part))) else {
            return self.same_inheritance_category(target);
        };
        target.equipment_slot == Some(part)
            && (part != 0 || target.pvf_wear.as_ref().is_some_and(|wear| source.same_weapon_category(wear)))
    }
    pub fn shared_material_slot(&self) -> Option<u16> {
        if matches!(self.bag_page, Some(BagPage::Materials)) && self.use_recipe.is_none() {
            shared_material_slot(self.client_material?)
        } else {
            None
        }
    }

    pub fn ordinary_shop_equipment(&self) -> bool {
        self.client_equipment.is_some()
            && self.equipment_slot.is_some_and(|slot| slot < 16)
            && self.max_stack == 1
            && !self.is_avatar()
            && !self.is_creature()
    }

    pub fn ordinary_weapon(&self) -> bool {
        self.equipment_slot == Some(0) && self.ordinary_shop_equipment() && !self.is_fusion_stone()
    }

    pub fn is_fusion_stone(&self) -> bool {
        self.client_equipment.is_some()
            && self.max_stack == 1
            && self.pvf_wear.as_ref().is_some_and(|wear| wear.fusion_part.is_some())
    }

    pub fn npc_purchase_equipment(&self) -> bool {
        self.ordinary_shop_equipment() || self.buy_price.is_some() && self.is_fusion_stone()
    }

    pub fn npc_sale_equipment(&self) -> bool {
        self.ordinary_shop_equipment() || self.equipment_sale.is_some() && self.is_fusion_stone()
    }

    pub fn is_medal(&self) -> bool {
        self.equipment_slot == Some(32) && self.client_equipment.is_some()
    }

    pub fn is_talisman(&self) -> bool {
        self.equipment_slot == Some(34) && self.client_equipment.is_some()
    }

    pub fn is_avatar(&self) -> bool {
        self.client_equipment
            .is_some_and(|gear| gear.avatar_ability.is_some())
    }

    pub fn unique_avatar_set(&self) -> Option<UniqueAvatarSet> {
        self.pvf_wear.as_ref()?.unique_avatar_set
    }

    pub fn worn_slot(&self) -> Option<u8> {
        self.equipment_slot.map(|slot| {
            if self.is_medal() {
                MEDAL_WORN_SLOT
            } else if self.is_talisman() {
                TALISMAN_WORN_START
            } else if self.is_avatar() {
                slot + 16
            } else if self.is_creature() {
                slot + 2
            } else {
                slot
            }
        })
    }

    pub fn fits_worn_slot(&self, slot: u8) -> bool {
        if self.is_talisman() {
            (TALISMAN_WORN_START..TALISMAN_WORN_END).contains(&slot)
        } else {
            self.worn_slot() == Some(slot)
                || (slot == OFFHAND_WORN_SLOT
                    && self.pvf_wear.as_deref().is_some_and(pvf::WearRequirements::fits_offhand))
        }
    }

    pub fn can_wear_in_slot(
        &self, slot: u8, level: u8, job: u8, grow: u8, has_skill: impl Fn(u16) -> bool,
    ) -> bool {
        let fits = if slot == OFFHAND_WORN_SLOT && self.worn_slot() != Some(slot) {
            self.pvf_wear.as_ref().is_some_and(|requirements| requirements.allows_offhand(job, grow))
        } else {
            self.fits_worn_slot(slot)
        };
        fits && self.can_wear(level, job, grow, has_skill)
    }

    pub fn is_creature(&self) -> bool {
        self.client_equipment.is_some_and(|gear| gear.creature)
    }

    pub fn can_wear(&self, level: u8, job: u8, grow: u8, has_skill: impl Fn(u16) -> bool) -> bool {
        level >= self.minimum_level
            && self.wear_job.is_none_or(|required| required == job)
            && self.wear_grow.is_none_or(|required| required == grow)
            && self
                .pvf_wear
                .as_ref()
                .is_none_or(|requirements| requirements.allows(level, job, grow, has_skill))
    }

    pub fn minimum_pet_level(&self) -> Option<u8> {
        (self.is_creature() && matches!(self.equipment_slot, Some(27..=29)))
            .then(|| self.pvf_wear.as_ref().map_or(0, |wear| wear.pet_level))
    }
}

#[derive(Serialize, Deserialize, Debug, PartialEq, Eq)]
pub(crate) struct EquipmentCreation {
    pub template: u32,
    pub grade: u32,
    pub rarity: u8,
    pub weight: u32,
    pub plain: bool,
}

#[derive(Default)]
pub struct ItemCatalog(
    BTreeMap<u32, ItemDefinition>,
    BTreeMap<u32, u32>,
    growth::Curves,
    BTreeMap<u32, u32>,
    Vec<EquipmentCreation>,
);

impl ItemCatalog {
    pub(crate) fn equipment_creations(&self) -> &[EquipmentCreation] {
        &self.4
    }

    pub fn get(&self, id: u32) -> Result<&ItemDefinition> {
        self.0.get(&id).with_context(|| format!("未知物品 {id}"))
    }

    pub fn enchantment_fame(&self, card: u32) -> u32 {
        self.1.get(&card).copied().unwrap_or_default()
    }

    pub fn set_fusion_fame(&mut self, values: &BTreeMap<u32, u32>) {
        self.3.clone_from(values);
    }

    pub fn fusion_fame(&self, source: u32) -> u32 {
        self.0.get(&source).and_then(|item| item.client_equipment)
            .and_then(|equipment| self.3.get(&equipment.template)).copied().unwrap_or_default()
    }

    pub fn option_growth_fame(&self, gear: &ItemDefinition, experience: u64) -> u32 {
        if experience == 0 || !gear.has_growth_options() {
            return 0;
        }
        self.2.fame(gear.minimum_level, experience)
    }

    pub fn definitions(&self) -> impl ExactSizeIterator<Item = &ItemDefinition> {
        self.0.values()
    }

    pub fn register_starter_weapon(&mut self, job: u8, grow: u8, client: u32) -> Result<u32> {
        ensure!(client > 1 && client <= i32::MAX as u32, "初始武器模板无效");
        let starter_id = |job: u8, grow: u8| 0xf0000000 | (u32::from(job) << 8) | u32::from(grow);
        let template = starter_id(job, grow);
        ensure!(!self.0.contains_key(&template), "初始武器目录编号已被占用");
        // 职业目录给出客户端编号。异号回查时跳过已为其他分支生成的初始武器。
        let weapon = |item: &&ItemDefinition| {
            item.equipment_slot == Some(0) && item.ordinary_shop_equipment()
                && item.client_equipment.is_some_and(|gear| gear.template == client)
        };
        let source = self.0.get(&client).filter(weapon).or_else(|| {
            self.0.values().filter(weapon).find(|item| {
                !matches!((item.wear_job, item.wear_grow),
                    (Some(job), Some(grow)) if item.template == starter_id(job, grow))
            })
        });
        let repair = source.and_then(|item| item.repair);
        let name = source.map_or_else(|| format!("职业 {job} 分支 {grow} 初始武器"), |item| item.name.clone());
        let durability = source
            .and_then(|item| item.client_equipment)
            .map_or(50, |equipment| equipment.durability);
        self.0.insert(
            template,
            ItemDefinition {
                template,
                name,
                max_stack: 1,
                epic_period_days: None,
                equipment_slot: Some(0),
                fame: source.map_or(0, |item| item.fame),
                enhancement_fame_rarity: source.and_then(|item| item.enhancement_fame_rarity),
                enhancement_grade: source.and_then(|item| item.enhancement_grade),
                reinforcement_discount: None,
                kill_experience_bp: 0,
                amplification_discount: None,
                reinforcement_blocked: source.is_some_and(|item| item.reinforcement_blocked),
                forging_blocked: source.is_some_and(|item| item.forging_blocked),
                reinforcement_ticket: None,
                amplification_ticket: None,
                forging_ticket: None,
                dimensional_book: None,
                amplification_protection: None,
                enchant_bead: None,
                enchant_blocked: source.is_some_and(|item| item.enchant_blocked),
                inheritance_rarity: None,
                socket_colors: Vec::new(),
                avatar_drill_required: false,
                socket_material: None,
                dimensional_blocked: source.is_some_and(|item| item.dimensional_blocked),
                dimensional_role_levels: source.and_then(|item| item.dimensional_role_levels),
                minimum_level: 1,
                consumable: false,
                use_recipe: None,
                buy_price: None,
                sell_price: None,
                equipment_sale: None,
                client_material: None,
                bag_page: None,
                personal_warehouse_blocked: source.is_some_and(|item| item.personal_warehouse_blocked),
                account_warehouse_allowed: source.is_some_and(|item| item.account_warehouse_allowed),
                free_transfer: false,
                mail_equipment: false,
                system_mail_single_gift: false,
                bind_on_equip: source.is_some_and(|item| item.bind_on_equip),
                discard_blocked: source.is_some_and(|item| item.discard_blocked),
                warehouse_ticket: None,
                golden_weapon_quality_box: false,
                level_up_ticket_maximum: None,
                client_equipment: Some(ClientEquipment {
                    template: client,
                    durability,
                    avatar_ability: None,
                    creature: false,
                    fixed_growth: None,
                    initial_growth_exp: 0,
                }),
                custom_options: None,
                rune_color: None,
                guardian_gem: false,
                charm: false,
                avatar_requires_source: false,
                repair,
                jade: None,
                wear_job: Some(job),
                wear_grow: Some(grow),
                pvf_wear: None,
            },
        );
        Ok(template)
    }
}
