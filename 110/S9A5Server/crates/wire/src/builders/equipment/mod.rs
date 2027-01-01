pub mod dimensional;
pub mod enchant;
pub mod forging;
pub mod fusion;
pub mod gear_growth;
pub mod gear_upgrade;
pub mod inheritance;
pub mod quality_box;
pub mod reinforcement;
pub mod runes;
pub mod sockets;

use crate::{Packet, n, u32at};
use anyhow::{Context, Result, ensure};
use game::inventory::{Assets, Container, Item};
use resources::items::{ClientEquipment, ItemCatalog, ItemDefinition, TALISMAN_SOCKET_COLORS, TALISMAN_WORN_START};

pub const SLOT_UNLOCK_QUESTS: [(u16, u8); 3] = [(649, 0x01), (650, 0x02), (2636, 0x10)];

pub fn slot_unlocks(completed: &[u32]) -> u8 {
    SLOT_UNLOCK_QUESTS
        .iter()
        .filter(|&&(quest, _)| completed.contains(&u32::from(quest)))
        .fold(0, |flags, &(_, bit)| flags | bit)
}

pub fn project_slot_unlocks(packet: &mut Packet, flags: u8) -> Result<()> {
    if (packet.kind, packet.id, packet.body.first()) == (0, 2, Some(&1)) {
        // The byte follows the length-prefixed actor stats in the detailed N2.
        let offset = 256 + usize::try_from(u32at(&packet.body, 252)?)?;
        let byte = packet.body.get_mut(offset).context("缺少穿戴栏解锁字段")?;
        *byte = (*byte & !0x13) | (flags & 0x13);
    }
    Ok(())
}

pub fn project_unique_avatar(packet: &mut Packet, shape: [u8; 2]) -> Result<()> {
    if (packet.kind, packet.id, packet.body.first()) == (0, 2, Some(&0)) {
        packet
            .body
            .get_mut(138..140)
            .context("缺少神器装扮形态字段")?
            .copy_from_slice(&shape);
    }
    Ok(())
}

#[test]
fn unique_avatar_shape_projects_only_two_mode_zero_bytes() -> Result<()> {
    let mut actor = n(2, vec![0; 160]);
    let mut expected = actor.clone();
    expected.body[138..140].copy_from_slice(&[3, 42]);
    project_unique_avatar(&mut actor, [3, 42])?;
    assert_eq!(actor, expected);
    actor.body[0] = 1;
    let expected = actor.clone();
    project_unique_avatar(&mut actor, [0, 0])?;
    assert_eq!(actor, expected);
    assert!(project_unique_avatar(&mut n(2, vec![0; 139]), [0, 0]).is_err());
    Ok(())
}

#[test]
fn equipment_slot_unlocks_follow_terminal_quests() -> Result<()> {
    let mut packet = n(2, vec![0; 347]);
    packet.body[0] = 1;
    packet.body[252..256].copy_from_slice(&89u32.to_le_bytes());
    packet.body[345] = 0x24;
    packet.body[346] = 1;

    project_slot_unlocks(&mut packet, slot_unlocks(&[649, 675, 2635]))?;
    assert_eq!(&packet.body[345..], &[0x25, 1]);
    project_slot_unlocks(&mut packet, slot_unlocks(&[649, 650, 2636]))?;
    assert_eq!(&packet.body[345..], &[0x37, 1]);
    project_slot_unlocks(&mut packet, slot_unlocks(&[]))?;
    assert_eq!(&packet.body[345..], &[0x24, 1]);
    Ok(())
}

pub fn client_equipment(catalog: &ItemCatalog, item: &Item) -> Option<ClientEquipment> {
    if item.quantity != 1 {
        return None;
    }
    let definition = catalog.get(item.template).ok()?;
    if !item.valid_quality_metadata(definition) {
        return None;
    }
    let mut equipment = definition.client_equipment?;
    if definition.custom_options.is_some()
        || !item.plain_equipment_metadata()
            && item.magic_seal_options(definition).is_none()
            && equipment.avatar_ability.is_none()
            && !(definition.is_medal() && item.medal_metadata())
    {
        equipment.fixed_growth = Some(
            item.fixed_growth()
                .filter(|&options| definition.allows_growth_options(options))?,
        );
    }
    equipment.durability = item.durability.unwrap_or(equipment.durability);
    equipment.initial_growth_exp = item.growth_exp();
    Some(equipment)
}

pub(crate) fn fusion_template(catalog: &ItemCatalog, item: &Item) -> u32 {
    item.fusion_template()
        .and_then(|id| catalog.get(id).ok())
        .and_then(|definition| definition.client_equipment)
        .map_or(0, |equipment| equipment.template)
}

pub(crate) fn equipment_flags(item: &Item, fusion: u32) -> u8 {
    (u8::from(item.inherited()) << 1) | (u8::from(fusion != 0) << 2)
}

pub(crate) fn growth_block(options: [u16; 4], experience: u64) -> [u8; 21] {
    // The client uses six consecutive option IDs, one mask byte and a shared u64 experience.
    let mut block = [0; 21];
    for (bytes, option) in block.chunks_exact_mut(2).zip(options) {
        bytes.copy_from_slice(&option.to_le_bytes());
    }
    block[13..21].copy_from_slice(&experience.to_le_bytes());
    block
}

pub(crate) fn pet_key(character: u16, item: &Item) -> Result<u32> {
    let id = u32::try_from(item.id)?;
    ensure!(
        character <= 255 && (1..=0x00ff_ffff).contains(&id),
        "宠物编号超出表示范围"
    );
    Ok((u32::from(character) << 24) | id)
}

pub fn pet_registration(
    character: u16,
    assets: &Assets,
    catalog: &ItemCatalog,
) -> Result<Option<Packet>> {
    let mut body = vec![0];
    for item in &assets.items {
        if client_equipment(catalog, item).is_some_and(|gear| {
            gear.creature
                && catalog
                    .get(item.template)
                    .is_ok_and(|definition| definition.equipment_slot == Some(26))
        }) {
            body.extend(pet_key(character, item)?.to_le_bytes());
            body.extend([100, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0]);
            body[0] += 1;
        }
    }
    Ok((body[0] > 0).then(|| n(105, body)))
}

pub fn project_actor(
    packet: &mut Packet,
    character: u16,
    assets: &Assets,
    catalog: &ItemCatalog,
) -> Result<()> {
    let mut rows = Vec::new();
    for item in &assets.items {
        if item.position.container != Container::Worn {
            continue;
        }
        let Some(equipment) = client_equipment(catalog, item) else {
            continue;
        };
        let definition = catalog.get(item.template)?;
        let appearance_template = if definition.avatar_requires_source {
            item.avatar_appearance(catalog)?
                .and_then(|appearance| appearance.client_equipment)
                .map_or(equipment.template, |appearance| appearance.template)
        } else {
            equipment.template
        };
        let worn_slot = u8::try_from(item.position.slot)?;
        ensure!(
            definition.fits_worn_slot(worn_slot),
            "装备实例和穿戴部位不符"
        );
        let talisman = definition.is_talisman();
        let slot = if talisman {
            34 + (worn_slot - TALISMAN_WORN_START)
        } else if definition.is_medal() {
            32
        } else if equipment.avatar_ability.is_some() {
            worn_slot - 16
        } else if equipment.creature {
            worn_slot - 2
        } else {
            worn_slot + 12
        };
        let key = if slot == 26 {
            Some(pet_key(character, item)?)
        } else {
            None
        };
        rows.push((slot, equipment, key, talisman, appearance_template, item));
    }
    rows.sort_by_key(|row| row.0);
    let (offset, size, appearance) = match packet.body.first() {
        Some(0) => (226 + u32at(&packet.body, 217)? as usize, 35, true),
        Some(1) => (346, 131, false),
        _ => return Ok(()),
    };
    let previous = usize::from(*packet.body.get(offset).context("缺少基础穿戴列表")?);
    ensure!(previous <= 1, "基础穿戴投影格式发生变化");
    let start = offset + 1;
    let end = start + previous * size;
    ensure!(
        end <= packet.body.len() && (previous == 0 || packet.body[start] == 12),
        "基础穿戴投影长度或初始武器槽不符"
    );
    if appearance && let Some(index) = rows.iter().position(|row| row.2.is_some()) {
        let summary = packet
            .body
            .get_mut(end + 30..end + 39)
            .context("缺少城镇宠物摘要")?;
        let (_, equipment, _, _, _, _) = rows.remove(index);
        summary[..4].copy_from_slice(&equipment.template.to_le_bytes());
        summary[8] = 1;
    }
    if appearance {
        rows.retain(|row| !row.3);
    }
    packet.body[offset] = u8::try_from(rows.len())?;
    let mut projection = Vec::with_capacity(size * rows.len());
    for (slot, equipment, key, talisman, appearance_template, item) in rows {
        if appearance {
            let mut row = [0; 35];
            row[0] = slot;
            row[1..5].copy_from_slice(&appearance_template.to_le_bytes());
            if slot == 12 {
                row[5] = (item.reinforcement() << 1) | u8::from(item.dimensional_attribute() != 0);
            }
            row[30..34].copy_from_slice(&item.enchant_card().to_le_bytes());
            projection.extend(row);
        } else {
            let definition = catalog.get(item.template)?;
            let mut row = typed_row(
                slot,
                equipment,
                key,
                talisman,
                item,
                fusion_template(catalog, item),
                definition,
            );
            if equipment.avatar_ability.is_some() {
                row.splice(40..40, avatar_sockets(item, definition));
            }
            projection.extend(row);
        }
    }
    if !appearance {
        let mut jades = Vec::new();
        for item in &assets.items {
            if item.position.container == Container::Jade && item.position.slot >= 200 {
                let definition = catalog
                    .get(item.template)?
                    .client_equipment
                    .context("穿戴玉石缺少客户端装备")?;
                jades.push(u8::try_from(item.position.slot)?);
                jades.extend(definition.template.to_le_bytes());
                jades.extend(item.jade_options(catalog)?);
            }
        }
        if !jades.is_empty() {
            let count = packet.body.get_mut(end + 13).context("缺少穿戴玉石数量")?;
            ensure!(*count == 0, "基础装备包意外携带玉石");
            *count = u8::try_from(jades.len() / 21)?;
            packet.body.splice(end + 14..end + 14, jades);
        }
        let mut runes = [0u32; 9];
        for item in &assets.items {
            if item.position.container == Container::MountedRune {
                let template = catalog
                    .get(item.template)?
                    .client_material
                    .context("镶嵌符文缺少客户端编号")?;
                runes[usize::from(item.position.slot)] = template;
            }
        }
        if let Some(last) = runes.iter().rposition(|&id| id != 0) {
            let count = packet.body.get_mut(end + 4).context("缺少装备符文向量")?;
            ensure!(*count == 0, "基础装备包意外携带符文");
            *count = (last + 1) as u8;
            let values = runes[..=last].iter().flat_map(|id| id.to_le_bytes());
            packet.body.splice(end + 5..end + 5, values);
        }
    }
    packet.body.splice(start..end, projection);
    Ok(())
}

fn typed_row(
    slot: u8,
    equipment: ClientEquipment,
    key: Option<u32>,
    talisman: bool,
    item: &Item,
    fusion: u32,
    definition: &ItemDefinition,
) -> Vec<u8> {
    let mut row = vec![slot];
    row.extend(equipment.template.to_le_bytes());
    row.extend(
        key.unwrap_or_else(|| {
            if matches!(slot, 12 | 24) && definition.ordinary_weapon() {
                item.quality_seed()
            } else {
                u32::from(!talisman && equipment.avatar_ability.is_none())
            }
        })
            .to_le_bytes(),
    );
    row.push(item.reinforcement());
    row.extend(
        equipment
            .avatar_ability
            .unwrap_or(equipment.durability)
            .to_le_bytes(),
    );
    // Plain rows have an empty magic-seal block before the forge level.
    row.extend([0; 35]);
    row[32..36].copy_from_slice(&item.enchant_card().to_le_bytes());
    row[37] = item.dimensional_attribute();
    row.push(item.forging());
    row.extend([0; 11]);
    row.extend(0u32.to_le_bytes());
    let gems = if slot == 32 {
        item.guardian_gem_keys()
    } else {
        [0; 8]
    };
    let has_gems = gems != [0; 8];
    row.extend((if has_gems { 8u32 } else { 0 }).to_le_bytes());
    if has_gems {
        row.extend(gems);
    }
    row.push(0);
    row.extend(5u32.to_le_bytes());
    if talisman {
        row.extend(TALISMAN_SOCKET_COLORS);
        row.extend([0; 2]);
    } else {
        row.extend([0; 5]);
    }
    row.extend(1u32.to_le_bytes());
    row.push(0);
    row.extend(0u32.to_le_bytes());
    row.extend(1u32.to_le_bytes());
    row.push(equipment_flags(item, fusion));
    row.extend(fusion.to_le_bytes());
    for length in [4u32, 0] {
        row.extend(length.to_le_bytes());
        row.resize(row.len() + length as usize, 0);
    }
    row.push(0);
    if let Some(options) = equipment.fixed_growth {
        let growth = growth_block(options, equipment.initial_growth_exp);
        row.extend((growth.len() as u32).to_le_bytes());
        row.extend(growth);
    } else {
        row.extend(0u32.to_le_bytes());
    }
    row.extend([0; 19]);
    if key.is_some() {
        row.splice(40..40, [0; 5]);
    } else if equipment.avatar_ability.is_none() {
        let sockets = item.sockets();
        row[45] = sockets.len() as u8;
        row.splice(46..46, sockets.into_iter().flat_map(i32::to_le_bytes));
    }
    row
}

#[test]
fn golden_weapon_quality_details_preserve_primary_and_offhand() -> Result<()> {
    use game::{equipment::GOLDEN_WEAPON_QUALITY_SEED, inventory::Position};
    use serde_json::{Value, json};
    let catalog = ItemCatalog::parse(br#"[
        {"template":400,"name":"Weapon","max_stack":1,"equipment_slot":0,
         "client_equipment":{"template":811400,"durability":48}},
        {"template":401,"name":"Armor","max_stack":1,"equipment_slot":2,
         "client_equipment":{"template":811401,"durability":40}}
    ]"#)?;
    let weapon = catalog.get(400)?;
    let mut item = Item {
        id: 1,
        origin_character: 1,
        template: 400,
        quantity: 1,
        position: Position::worn(0)?,
        durability: Some(17),
        metadata: json!({"quality_seed": GOLDEN_WEAPON_QUALITY_SEED}),
        sort_locked: false,
        trade_lock_until: None,
    };
    let equipment = client_equipment(&catalog, &item).unwrap();
    let primary = typed_row(12, equipment, None, false, &item, 0, weapon);
    assert_eq!(u32at(&primary, 5)?, GOLDEN_WEAPON_QUALITY_SEED);
    item.position = Position::worn(12)?;
    let offhand = typed_row(24, equipment, None, false, &item, 0, weapon);
    let mut expected = primary;
    expected[0] = 24;
    assert_eq!(offhand, expected);
    item.metadata = Value::Null;
    assert_eq!(u32at(&typed_row(24, equipment, None, false, &item, 0, weapon), 5)?, 1);
    item.template = 401;
    item.metadata = json!({"quality_seed": GOLDEN_WEAPON_QUALITY_SEED});
    assert!(client_equipment(&catalog, &item).is_none());
    Ok(())
}

pub(crate) fn avatar_sockets(
    item: &Item,
    definition: &resources::items::ItemDefinition,
) -> [u8; 42] {
    let mut sockets = [0; 42];
    sockets[0] = 30;
    sockets[34] = 4;
    let (colors, installed) = item.avatar_sockets(definition);
    for (index, (color, emblem)) in colors.into_iter().zip(installed).enumerate() {
        let offset = 4 + 6 * index;
        sockets[offset..offset + 2].copy_from_slice(&color.to_le_bytes());
        sockets[offset + 2..offset + 6].copy_from_slice(&emblem.to_le_bytes());
    }
    sockets
}
