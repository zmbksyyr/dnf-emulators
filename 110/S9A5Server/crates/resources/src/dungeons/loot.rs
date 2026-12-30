use super::Room;
use crate::{
    items::{BAG_CONSUMABLE_SLOTS, BAG_MATERIAL_SLOTS, BagPage, CustomOptions, ItemCatalog, ItemDefinition},
    pvf::{Archive, Token},
    pvf::tokens::{resource_path, sections},
    quests::milestones::RewardItem,
};
use anyhow::{Context, Result, ensure};
use std::collections::{BTreeMap, BTreeSet, btree_map::Entry};
use std::sync::Arc;

mod ordinary;

// One discovery pass owns these intermediate results. Only the selected pools
// and route-specific rules survive when the catalog is published.
#[derive(Default)]
pub(super) struct Preparation {
    rates: [Option<DropRates>; 5],
    gold: Option<Vec<(u8, u32, u32)>>,
    tables: Option<DropTables>,
    proxies: BTreeMap<i32, bool>,
    restrictions: BTreeMap<u32, (bool, bool)>,
    materials: Materials,
    equipment: BTreeMap<(bool, Vec<i32>), Arc<EquipmentPool>>,
    ordinary: BTreeMap<u8, Option<Arc<ordinary::Pool>>>,
}

fn prepared<T>(slot: &mut Option<T>, load: impl FnOnce() -> Result<T>) -> Result<&T> {
    if let Some(value) = slot {
        return Ok(value);
    }
    Ok(slot.insert(load()?))
}

type MaterialPool = Weighted<Arc<[MaterialGroup]>>;

#[derive(PartialEq, Eq)]
pub struct MaterialDrops {
    pool: Arc<MaterialPool>,
    rates: BTreeMap<u8, [u32; 2]>,
    restricted: BTreeSet<u32>,
}

#[derive(PartialEq, Eq)]
pub struct GoldDrops {
    rates: [u32; 2],
    amounts: BTreeMap<u8, (u32, u32)>,
    restricted: BTreeSet<u32>,
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub struct EquipmentDrop {
    pub template: u32,
    pub durability: u16,
    pub fixed_growth: Option<[u16; 4]>,
    pub growth_exp: u64,
}

#[derive(Clone, PartialEq, Eq)]
pub(super) struct EquipmentChoice {
    drop: EquipmentDrop,
    custom: Option<CustomOptions>,
}

impl EquipmentChoice {
    pub(super) fn new(item: &ItemDefinition) -> Option<Self> {
        let gear = item.client_equipment?;
        item.ordinary_shop_equipment().then(|| Self {
            drop: EquipmentDrop {
                template: item.template,
                durability: gear.durability,
                fixed_growth: gear.fixed_growth,
                growth_exp: gear.initial_growth_exp,
            },
            custom: item.custom_options.clone(),
        })
    }

    pub(super) fn select(&self, mut draw: impl FnMut(u64) -> u64) -> Result<EquipmentDrop> {
        let mut drop = self.drop;
        if let Some(pool) = &self.custom {
            drop.fixed_growth = Some(pool.select(|limit| Ok(draw(limit)))?);
        }
        Ok(drop)
    }
}

type EquipmentPool = Weighted<Option<EquipmentChoice>>;

#[derive(PartialEq, Eq)]
pub struct EquipmentDrops {
    normal: Arc<EquipmentPool>,
    special: BTreeMap<u32, Arc<EquipmentPool>>,
    ordinary: BTreeMap<u8, Arc<ordinary::Pool>>,
    rates: BTreeMap<u8, [u32; 2]>,
    restricted: BTreeSet<u32>,
}

impl EquipmentDrops {
    pub fn select(
        &self,
        monster: u32,
        level: u8,
        boss: bool,
        mut draw: impl FnMut(u64) -> u64,
    ) -> Option<EquipmentDrop> {
        if self.restricted.contains(&monster)
            || draw(10_000) >= u64::from(self.rates.get(&level)?[usize::from(boss)])
        {
            return None;
        }
        let pool = match self.ordinary.get(&level) {
            Some(rarities) => rarities.select(&mut draw)?,
            None => self.special.get(&monster).unwrap_or(&self.normal),
        };
        pool.select(&mut draw)?.as_ref()?.select(draw).ok()
    }
}

pub(super) fn load(
    archive: &mut Archive,
    dungeon: &[(&str, &[Token])],
    rooms: &[Room],
    monsters: &BTreeMap<i32, String>,
    items: &mut ItemCatalog,
    basis: u8,
    difficulty: u8,
    ordinary_route: bool,
    prep: &mut Preparation,
) -> Result<(Option<MaterialDrops>, GoldDrops, Option<EquipmentDrops>)> {
    let column = usize::from(difficulty);
    let slot = prep.rates.get_mut(column).context("掉落难度超出倍率表")?;
    let rates = prepared(slot, || DropRates::load(archive, column))?;
    let (levels, templates) = drop_sources(rooms);
    let (restrict_items, restrict_gold) =
        restricted_monsters(archive, templates, monsters, &mut prep.restrictions)?;
    let groups = DropGroups::load(archive, dungeon, &mut prep.tables, &mut prep.proxies)?;
    let materials = groups
        .as_ref()
        .map(|groups| groups.materials(archive, items, &mut prep.materials))
        .transpose()?
        .flatten()
        .map(|pool| -> Result<_> {
            Ok(MaterialDrops {
                pool,
                rates: levels
                    .iter()
                    .map(|&level| Ok((level, rates.at(level, 1)?)))
                    .collect::<Result<_>>()?,
                restricted: restrict_items.clone(),
            })
        })
        .transpose()?;
    let equipment = groups
        .map(|groups| -> Result<_> {
            let mut pool = |mut ids: Vec<i32>| {
                ids.retain(|id| !groups.tables[id].equipment.is_empty());
                prep.equipment
                    .entry((groups.ordinary_equipment_rows, ids))
                    .or_insert_with_key(|(_, ids)| Arc::new(groups.equipment_pool(ids, items)))
                    .clone()
            };
            let normal = pool(groups.equipment.clone());
            let special: BTreeMap<_, _> = groups
                .special
                .iter()
                .map(|(&monster, extra)| {
                    let mut ids = groups.equipment.clone();
                    for &id in extra {
                        if !ids.contains(&id) {
                            ids.push(id);
                        }
                    }
                    (monster, pool(ids))
                })
                .collect();
            let mut ordinary = BTreeMap::new();
            if normal.total == 0 && special.values().all(|pool| pool.total == 0) {
                if !ordinary_route || !groups.allows_creation(dungeon) {
                    return Ok(None);
                }
                let Some(rules) = &rates.ordinary else { return Ok(None) };
                for &level in &levels {
                    let pool = prep.ordinary.entry(level)
                        .or_insert_with(|| rules.pool(level, items).map(Arc::new));
                    if let Some(pool) = pool {
                        ordinary.insert(level, Arc::clone(pool));
                    }
                }
                if ordinary.is_empty() {
                    return Ok(None);
                }
            }
            Ok(Some(EquipmentDrops {
                normal,
                special,
                rates: levels
                    .iter()
                    .map(|&level| {
                        let probability_level = if ordinary.is_empty() { level } else { basis };
                        Ok((level, rates.at(probability_level, 2)?))
                    })
                    .collect::<Result<_>>()?,
                ordinary,
                restricted: restrict_items,
            }))
        })
        .transpose()?
        .flatten();
    let rows = prepared(&mut prep.gold, || gold_rows(archive))?;
    let amounts = gold_amounts(rows, &levels)?;
    Ok((
        materials,
        GoldDrops {
            rates: rates.at(basis, 0)?,
            amounts,
            restricted: restrict_gold,
        },
        equipment,
    ))
}

#[cfg(test)]
pub(super) fn assert_seon_story_native_drop_group(
    archive: &mut Archive, fields: &[(&str, &[Token])], items: &mut ItemCatalog,
    route: &super::SoloDungeon, difficulty: u8,
) -> Result<()> {
    let mut tables = None;
    let groups = DropGroups::load(archive, fields, &mut tables, &mut BTreeMap::new())?
        .context("缺少剧情原生分组")?;
    assert_eq!(groups.equipment, [10901]);
    let gear = route.equipment_drops.as_ref().context("缺少剧情装备池")?;
    let material = route.material_drops.as_ref().context("缺少剧情材料池")?;
    let expected = groups.equipment_pool(&groups.equipment, items);
    assert!(gear.normal.as_ref() == &expected && gear.ordinary.is_empty());
    let expected = groups.materials(archive, items, &mut Materials::default())?
        .context("缺少原生剧情材料池")?;
    assert!(material.pool == expected);
    let rates = DropRates::load(archive, usize::from(difficulty))?;
    assert_eq!(material.rates[&110], rates.at(110, 1)?);
    assert_eq!(gear.rates[&110], rates.at(110, 2)?);
    Ok(())
}

fn gold_rows(archive: &mut Archive) -> Result<Vec<(u8, u32, u32)>> {
    let tokens = archive.read_tokens("etc/itemdropinfo_common.etc")?;
    let fields: Vec<_> = sections(&tokens).collect();
    let (rows, tail) = field(&fields, "[gold drop ref table]").as_chunks::<3>();
    ensure!(!rows.is_empty() && tail.is_empty(), "金币掉落数量表不完整");
    let mut gold = Vec::new();
    for [level, amount, spread] in rows {
        let level = positive(level)?;
        let amount = positive(amount)?;
        let spread = nonnegative(spread)?;
        ensure!(spread <= 100, "金币掉落浮动比例无效");
        if let Ok(level) = u8::try_from(level) {
            gold.push((level, amount, spread));
        }
    }
    Ok(gold)
}

fn gold_amounts(
    rows: &[(u8, u32, u32)],
    levels: &BTreeSet<u8>,
) -> Result<BTreeMap<u8, (u32, u32)>> {
    let mut amounts = BTreeMap::new();
    for &(level, amount, spread) in rows {
        if levels.contains(&level) {
            ensure!(amounts.insert(level, (amount, spread)).is_none(), "金币掉落等级重复");
        }
    }
    ensure!(amounts.len() == levels.len(), "怪物等级缺少金币掉落数量");
    Ok(amounts)
}

impl GoldDrops {
    pub fn select(
        &self,
        monster: u32,
        level: u8,
        boss: bool,
        mut draw: impl FnMut(u64) -> u64,
    ) -> Option<u32> {
        if self.restricted.contains(&monster) {
            return None;
        }
        let &(amount, spread) = self.amounts.get(&level)?;
        let spread = i64::from(spread);
        let variation = draw((spread * 2 + 1) as u64) as i64 - spread;
        if draw(10_000) >= u64::from(self.rates[usize::from(boss)]) {
            return None;
        }
        let amount = i64::from(amount);
        Some((amount + variation * amount / 100).max(1) as u32)
    }
}

#[derive(PartialEq, Eq)]
struct MaterialGroup {
    draws: u32,
    pool: Weighted<RewardItem>,
}

#[derive(PartialEq, Eq)]
struct Weighted<T> {
    total: u64,
    rows: Box<[(u64, T)]>,
}

impl<T> Weighted<T> {
    fn new(values: impl IntoIterator<Item = (u32, T)>) -> Self {
        let mut total = 0;
        let rows = values
            .into_iter()
            .filter(|(weight, _)| *weight > 0)
            .map(|(weight, value)| {
                total += u64::from(weight);
                (total, value)
            })
            .collect();
        Self { total, rows }
    }

    fn select(&self, draw: &mut impl FnMut(u64) -> u64) -> Option<&T> {
        if self.total == 0 {
            return None;
        }
        let roll = draw(self.total);
        self.rows
            .iter()
            .find(|(end, _)| roll < *end)
            .map(|(_, value)| value)
    }
}

type DropRows = Vec<(u32, u32)>;

struct Table {
    order: usize,
    ordinary: Result<DropRows>,
    smart: Result<DropRows>,
    declares_equipment: bool,
}

struct DropTables(BTreeMap<i32, Vec<Table>>);

impl DropTables {
    fn read(tokens: &[Token]) -> Self {
        let fields: Vec<_> = sections(tokens).collect();
        let mut tables = BTreeMap::<_, Vec<_>>::new();
        for (order, table) in fields.split(|(tag, _)| *tag == "[table]").skip(1).enumerate() {
            let [group] = field(table, "[group]") else { continue };
            // An invalid field only affects a route that actually consumes it.
            tables.entry(group.value).or_default().push(Table {
                order,
                ordinary: pairs(field(table, "[drop item]")),
                smart: pairs(field(table, "[smart drop item]")),
                declares_equipment: table.iter().any(|(tag, _)| {
                    matches!(*tag, "[smart drop item]" | "[creation rate]" | "[armor creation rate]")
                }),
            });
        }
        Self(tables)
    }

    fn select(
        &self,
        selected: &BTreeMap<i32, [bool; 2]>,
        ordinary_equipment: bool,
    ) -> Result<BTreeMap<i32, DropTable<'_>>> {
        let mut requested = Vec::new();
        for (&id, &[_, material]) in selected {
            if let Some(rows) = self.0.get(&id) {
                requested.extend(rows.iter().map(|row| (id, material, row)));
            }
        }
        // Validate even superseded declarations in source order, then keep the last one.
        requested.sort_unstable_by_key(|(_, _, row)| row.order);
        let mut tables = BTreeMap::new();
        for (id, material, row) in requested {
            let no_smart = row.smart.as_ref().is_ok_and(Vec::is_empty);
            let materials = if material || (!ordinary_equipment && no_smart) {
                row.ordinary.as_deref().map_err(|e| anyhow::anyhow!("{e}"))?
            } else {
                &[]
            };
            let equipment = if ordinary_equipment && no_smart {
                &row.ordinary
            } else {
                &row.smart
            };
            tables.insert(id, DropTable {
                materials,
                equipment: equipment.as_deref().map_err(|e| anyhow::anyhow!("{e}"))?,
                declares_equipment: row.declares_equipment,
            });
        }
        for id in selected.keys() {
            ensure!(tables.contains_key(id), "缺少掉落组 {id}");
        }
        Ok(tables)
    }
}

struct DropTable<'a> {
    materials: &'a [(u32, u32)],
    equipment: &'a [(u32, u32)],
    declares_equipment: bool,
}

struct DropGroups<'a> {
    stackables: Arc<BTreeMap<i32, String>>,
    tables: BTreeMap<i32, DropTable<'a>>,
    ordinary_equipment_rows: bool,
    materials: Vec<i32>,
    equipment: Vec<i32>,
    special: BTreeMap<u32, Vec<i32>>,
}

impl<'a> DropGroups<'a> {
    fn equipment_pool(&self, ids: &[i32], items: &ItemCatalog) -> EquipmentPool {
        Weighted::new(ids.iter().flat_map(|id| {
            self.tables[id].equipment.iter().map(|&(id, weight)| {
                let drop = items.get(id).ok().and_then(EquipmentChoice::new);
                (weight, drop)
            })
        }))
    }

    fn load(
        archive: &mut Archive,
        fields: &[(&str, &[Token])],
        tables: &'a mut Option<DropTables>,
        kinds: &mut BTreeMap<i32, bool>,
    ) -> Result<Option<Self>> {
        if fields.iter().any(|(tag, _)| *tag == "[disable drop item]") {
            return Ok(None);
        }
        let Some(list) = block(
            fields,
            "[difficulty dropitem group list]",
            "[/difficulty dropitem group list]",
        ) else {
            return Ok(None);
        };
        let normal =
            block(list, "[group info]", "[/group info]").context("掉落表缺少普通难度组")?;
        let proxies = numbers(field(normal, "[item index]"))?;
        let groups = numbers(field(normal, "[normal group index]"))?;
        let stackables = archive.shared_list("list/stackable.lst")?;
        let mut cursor = groups.as_slice();
        let mut selected = BTreeMap::<i32, [bool; 2]>::new();
        let mut order = Vec::new();
        let mut proxies_by_kind = BTreeMap::new();
        for proxy in proxies {
            let (&count, tail) = cursor.split_first().context("掉落代理缺少分组数量")?;
            let (ids, rest) = tail
                .split_at_checked(usize::try_from(count)?)
                .context("掉落分组不完整")?;
            cursor = rest;
            let material = if let Some(&material) = kinds.get(&proxy) {
                material
            } else if let Some(path) = stackables.get(&proxy) {
                let tokens = archive.read_tokens(&resource_path("stackable", path))?;
                let fields: Vec<_> = sections(&tokens).collect();
                matches!(field(&fields, "[icon]"), [name, index]
                    if name.kind == 6 && name.text.as_deref().is_some_and(|name|
                        name.replace('\\', "/").eq_ignore_ascii_case("WorldMap/RewardButton.img"))
                       && index.kind == 0 && index.value == 6)
            } else {
                false
            };
            kinds.insert(proxy, material);
            proxies_by_kind.insert(proxy, material);
            for &id in ids {
                match selected.entry(id) {
                    Entry::Vacant(first) => {
                        order.push(id);
                        let mut kinds = [false; 2];
                        kinds[usize::from(material)] = true;
                        first.insert(kinds);
                    }
                    Entry::Occupied(mut previous) => {
                        previous.get_mut()[usize::from(material)] = true
                    }
                }
            }
        }
        ensure!(cursor.is_empty(), "掉落分组有多余编号");
        let mut special = BTreeMap::<u32, Vec<i32>>::new();
        for (_, row) in normal
            .iter()
            .filter(|(tag, _)| *tag == "[special monster info]")
        {
            let values = numbers(row)?;
            let [proxy, monster, count, ids @ ..] = values.as_slice() else {
                anyhow::bail!("怪物专属装备掉落分组不完整");
            };
            ensure!(
                usize::try_from(*count)? == ids.len() && *monster > 0,
                "怪物专属装备掉落分组无效"
            );
            if proxies_by_kind.get(proxy) == Some(&false) {
                special.entry(*monster as u32).or_default().extend(ids);
                for &id in ids {
                    selected.entry(id).or_default();
                }
            }
        }
        if selected.is_empty() {
            return Ok(None);
        }

        let tables = prepared(tables, || {
            let tokens = archive.read_tokens("etc/dungeondroptablebygroup.etc")?;
            Ok(DropTables::read(&tokens))
        })?;
        let ordinary_equipment_rows = field(fields, "[dungeon type]")
            .first()
            .is_some_and(|token| token.text.as_deref() == Some("storm in castle"));
        let tables = tables.select(&selected, ordinary_equipment_rows)?;
        let equipment = order.iter().copied().filter(|id| selected[id][0]).collect();
        Ok(Some(Self {
            stackables,
            tables,
            ordinary_equipment_rows,
            materials: order,
            equipment,
            special,
        }))
    }

    fn materials(
        &self,
        archive: &mut Archive,
        items: &mut ItemCatalog,
        materials: &mut Materials,
    ) -> Result<Option<Arc<MaterialPool>>> {
        // A group may expose its ordinary rows in one maze and only smart rows in another.
        // Keep the source order, including groups with unsupported but weighted rewards.
        let ids: Vec<_> = self
            .materials
            .iter()
            .copied()
            .filter(|id| !self.tables[id].materials.is_empty())
            .collect();
        if let Some(pool) = materials.pools.get(&ids) {
            return Ok(pool.clone());
        }
        let mut leaves = BTreeMap::new();
        let mut entries = Vec::new();
        let mut has_material = false;
        for id in &ids {
            for &(id, weight) in self.tables[id].materials {
                if weight == 0 {
                    continue;
                }
                let reward = match materials.rewards.entry(id) {
                    Entry::Occupied(entry) => entry.into_mut(),
                    Entry::Vacant(entry) => {
                        let mut paths = BTreeMap::new();
                        let groups = preparation(archive, &self.stackables, &mut paths, id)?;
                        entry.insert(MaterialPlan {
                            paths,
                            groups: groups.into(),
                        })
                    }
                };
                has_material |= !reward.paths.is_empty();
                for (&template, path) in &reward.paths {
                    if !materials.checked.contains(&template) {
                        leaves.entry(template).or_insert_with(|| path.clone());
                    }
                }
                entries.push((weight, id));
            }
        }
        if !has_material {
            materials.pools.insert(ids, None);
            return Ok(None);
        }
        items.prepare_drop_materials_with_names(archive, &leaves, &mut materials.names)?;
        materials.checked.extend(leaves.into_keys());
        let pool = Arc::new(Weighted::new(entries.into_iter().map(|(weight, id)| {
            let plan = materials.rewards.get_mut(&id).unwrap();
            (weight, plan.validated(items))
        })));
        materials.pools.insert(ids, Some(pool.clone()));
        Ok(Some(pool))
    }
}

impl MaterialDrops {
    pub fn select(
        &self,
        monster: u32,
        level: u8,
        boss: bool,
        mut draw: impl FnMut(u64) -> u64,
    ) -> Vec<RewardItem> {
        if self.restricted.contains(&monster) {
            return Vec::new();
        }
        let rate = self
            .rates
            .get(&level)
            .map_or(0, |rates| rates[usize::from(boss)]);
        if rate == 0 || draw(10_000) >= u64::from(rate) {
            return Vec::new();
        }
        let mut drops = Vec::new();
        if let Some(groups) = self.pool.select(&mut draw) {
            for group in groups.iter() {
                for _ in 0..group.draws {
                    if let Some(item) = group
                        .pool
                        .select(&mut draw)
                        .filter(|item| item.template != 0)
                    {
                        drops.push(item.clone());
                    }
                }
            }
        }
        drops
    }
}

#[derive(Default)]
struct Materials {
    rewards: BTreeMap<u32, MaterialPlan>,
    pools: BTreeMap<Vec<i32>, Option<Arc<MaterialPool>>>,
    checked: BTreeSet<u32>,
    names: Option<String>,
}

struct MaterialPlan {
    paths: BTreeMap<u32, String>,
    groups: Arc<[MaterialGroup]>,
}

// 地面一行记录整笔数量。只计算可用于入包的分页和适用的共享槽，实际余量由拾取事务检查。
pub(super) fn fits_stack(item: &ItemDefinition, quantity: u32) -> bool {
    let slots = match item.bag_page {
        Some(BagPage::Materials) => BAG_MATERIAL_SLOTS.len() + usize::from(item.shared_material_slot().is_some()),
        Some(BagPage::Consumables) => BAG_CONSUMABLE_SLOTS.len(),
        _ => 1,
    };
    item.client_material.is_some()
        && item.client_equipment.is_none()
        && item.rune_color.is_none()
        && !item.guardian_gem
        && (1..=item.max_stack.saturating_mul(slots as u32)).contains(&quantity)
}

impl MaterialPlan {
    fn validated(&mut self, items: &ItemCatalog) -> Arc<[MaterialGroup]> {
        // Publish only after all leaf templates are loaded. A shared plan is already checked.
        if let Some(groups) = Arc::get_mut(&mut self.groups) {
            for group in groups {
                for (_, reward) in &mut group.pool.rows {
                    if !items.get(reward.template).is_ok_and(|item| {
                        item.client_material == Some(reward.template)
                            && !matches!(item.bag_page, Some(BagPage::Quest))
                            && fits_stack(item, reward.quantity)
                    }) {
                        // An unsupported reward consumes its draw without boosting another item.
                        reward.template = 0;
                    }
                }
            }
        }
        self.groups.clone()
    }
}

fn preparation(
    archive: &mut Archive,
    stackables: &BTreeMap<i32, String>,
    leaves: &mut BTreeMap<u32, String>,
    id: u32,
) -> Result<Vec<MaterialGroup>> {
    let Some(path) = stackables.get(&i32::try_from(id)?) else {
        return Ok(Vec::new());
    };
    let path = resource_path("stackable", path);
    let tokens = archive.read_tokens(&path)?;
    let fields: Vec<_> = sections(&tokens).collect();
    match field(&fields, "[stackable type]")
        .first()
        .and_then(|token| token.text.as_deref())
    {
        Some("[material]") => {
            leaves.insert(id, path);
            Ok(vec![MaterialGroup {
                draws: 1,
                pool: Weighted::new([(
                    1,
                    RewardItem {
                        template: id,
                        quantity: 1,
                    },
                )]),
            }])
        }
        Some("[booster]") => {
            let Some(info) = block(&fields, "[booster info]", "[/booster info]") else {
                return Ok(Vec::new());
            };
            let mut open = info;
            let mut groups = Vec::new();
            let mut total_draws = 0;
            while let Some((("[etc]", row), rest)) = open.split_first() {
                let Some((("[/etc]", _), tail)) = rest.split_first() else {
                    return Ok(Vec::new());
                };
                let Some((draws, rows)) = row.split_first() else {
                    return Ok(Vec::new());
                };
                let draws = positive(draws)?;
                let (rows, remainder) = rows.as_chunks::<3>();
                ensure!(
                    remainder.is_empty() && !rows.is_empty(),
                    "材料生成盒候选格式无效"
                );
                total_draws += u64::from(draws);
                ensure!(total_draws <= 32, "单个材料生成盒的掉落数量过多");
                let mut roll = Vec::new();
                for [template, weight, quantity] in rows {
                    let template = positive(template)?;
                    let weight = nonnegative(weight)?;
                    let quantity = positive(quantity)?;
                    if weight > 0
                        && let Some(path) = stackables.get(&i32::try_from(template)?)
                    {
                        leaves
                            .entry(template)
                            .or_insert_with(|| resource_path("stackable", path));
                    }
                    roll.push((weight, RewardItem { template, quantity }));
                }
                groups.push(MaterialGroup {
                    draws,
                    pool: Weighted::new(roll),
                });
                open = tail;
            }
            Ok(if open.is_empty() { groups } else { Vec::new() })
        }
        _ => Ok(Vec::new()),
    }
}

struct DropRates {
    rows: Vec<[i32; 7]>,
    scales: [[f64; 2]; 3],
    ordinary: Option<ordinary::Rules>,
}

impl DropRates {
    fn load(archive: &mut Archive, column: usize) -> Result<Self> {
        let tokens = archive.read_tokens("etc/itemdropinfo_monseter.etc")?;
        let fields: Vec<_> = sections(&tokens).collect();
        let probabilities = numbers(field(&fields, "[drop prob]"))?;
        let (rows, rest) = probabilities.as_chunks::<7>();
        let counts = numbers(field(&fields, "[drop prob count]"))?;
        ensure!(
            !rows.is_empty() && rest.is_empty() && counts == [i32::try_from(rows.len())?],
            "怪物掉落概率行不完整"
        );
        let rank = field(&fields, "[monster type drop bonusrate]");
        let difficulty = field(&fields, "[dungeon difficulty drop bonusrate]");
        let party = field(&fields, "[party member drop bonusrate]");
        ensure!(
            column < 5 && rank.len() == 20 && difficulty.len() == 25 && party.len() == 20,
            "怪物掉落倍率字段无效"
        );
        let mut scales = [[0.0; 2]; 3];
        for (channel, scale) in scales.iter_mut().enumerate() {
            let common = rate(&difficulty[channel * 5 + column])? * rate(&party[channel * 4])?;
            *scale = [
                common * rate(&rank[channel * 4])?,
                common * rate(&rank[channel * 4 + 3])?,
            ];
        }
        Ok(Self {
            rows: rows.to_vec(),
            scales,
            ordinary: ordinary::Rules::read(&fields),
        })
    }

    fn at(&self, level: u8, channel: usize) -> Result<[u32; 2]> {
        let row = self
            .rows
            .iter()
            .find(|row| (row[0]..=row[1]).contains(&i32::from(level)))
            .context("怪物等级不在掉落概率表")?;
        let probability = row[2 + channel];
        ensure!(probability >= 0, "怪物掉落概率为负");
        Ok(self.scales[channel]
            .map(|scale| (scale * f64::from(probability)).floor().min(10_000.0) as u32))
    }
}

fn drop_sources(rooms: &[Room]) -> (BTreeSet<u8>, BTreeSet<u32>) {
    let mut levels = BTreeSet::new();
    let mut templates = BTreeSet::new();
    for room in rooms {
        // C39 也能结算战斗分层，通关后的演出不再引入掉落规则。
        let layers = room.battle_layers().iter().flat_map(|layer| &layer.monsters);
        for actor in room.enemies().chain(layers.filter(|m| !m.nonblocking)) {
            levels.insert(actor.level);
            if !actor.ai_character {
                templates.insert(actor.template);
            }
        }
    }
    (levels, templates)
}

fn restricted_monsters(
    archive: &mut Archive,
    ids: BTreeSet<u32>,
    monsters: &BTreeMap<i32, String>,
    restrictions: &mut BTreeMap<u32, (bool, bool)>,
) -> Result<(BTreeSet<u32>, BTreeSet<u32>)> {
    let mut paths = BTreeMap::<_, Vec<_>>::new();
    for &id in &ids {
        if restrictions.contains_key(&id) {
            continue;
        }
        let path = monsters
            .get(&i32::try_from(id)?)
            .context("掉落怪物缺少 PVF 路径")?;
        // Archive visitors use lowercase Unicode keys even for non-ASCII filenames.
        paths
            .entry(resource_path("monster", path).to_lowercase())
            .or_default()
            .push(id);
    }
    archive.visit_tokens(
        &paths.keys().cloned().collect::<Vec<_>>(),
        |path, tokens| {
            let mut restriction = (false, false);
            for (tag, values) in sections(tokens) {
                if !matches!(tag, "[category]" | "[drop restriction]") {
                    continue;
                }
                for value in values.iter().filter(|v| v.kind == 6) {
                    match (tag, value.text.as_deref()) {
                        ("[category]", Some("[fixture]")) => restriction = (true, true),
                        ("[drop restriction]", Some("item")) => restriction.0 = true,
                        ("[drop restriction]", Some("gold")) => restriction.1 = true,
                        _ => {}
                    }
                }
            }
            restrictions.extend(paths[path].iter().map(|&id| (id, restriction)));
            Ok(())
        },
    )?;
    let items = ids.iter().copied().filter(|id| restrictions[id].0).collect();
    let gold = ids.into_iter().filter(|id| restrictions[id].1).collect();
    Ok((items, gold))
}

type Fields<'a> = [(&'a str, &'a [Token])];

fn field<'a>(fields: &Fields<'a>, name: &str) -> &'a [Token] {
    fields
        .iter()
        .find(|(tag, _)| *tag == name)
        .map_or(&[], |(_, tokens)| *tokens)
}

fn block<'a, 'b>(fields: &'b Fields<'a>, start: &str, end: &str) -> Option<&'b Fields<'a>> {
    let begin = fields.iter().position(|(tag, _)| *tag == start)? + 1;
    let rest = &fields[begin..];
    let end = rest.iter().position(|(tag, _)| *tag == end)?;
    Some(&rest[..end])
}

fn numbers(tokens: &[Token]) -> Result<Vec<i32>> {
    tokens
        .iter()
        .map(|token| {
            ensure!(token.kind == 0, "掉落规则需要整数");
            Ok(token.value)
        })
        .collect()
}

fn pairs(tokens: &[Token]) -> Result<Vec<(u32, u32)>> {
    let (rows, remainder) = tokens.as_chunks::<2>();
    ensure!(remainder.is_empty(), "掉落权重表不完整");
    rows.iter()
        .map(|[id, weight]| Ok((positive(id)?, nonnegative(weight)?)))
        .collect()
}

fn positive(token: &Token) -> Result<u32> {
    let value = nonnegative(token)?;
    ensure!(value > 0, "掉落字段应大于零");
    Ok(value)
}

fn nonnegative(token: &Token) -> Result<u32> {
    ensure!(token.kind == 0 && token.value >= 0, "掉落规则需要非负整数");
    Ok(token.value as u32)
}

fn rate(token: &Token) -> Result<f64> {
    let value = match token.kind {
        0 => f64::from(token.value),
        // Use the authored decimal (for example 6.6) before flooring the roll threshold.
        2 => f32::from_bits(token.value as u32).to_string().parse()?,
        _ => -1.0,
    };
    ensure!(value.is_finite() && value >= 0.0, "掉落倍率无效");
    Ok(value)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tag(name: &str) -> Token {
        Token { kind: 3, value: 0, text: Some(name.into()) }
    }

    fn int(value: i32) -> Token {
        Token { kind: 0, value, text: None }
    }

    #[test]
    #[ignore = "需要本版原始资源"]
    fn v50_storm_drop_rates_respect_selected_column() -> Result<()> {
        use crate::dungeons::{DungeonLoader, PvfDungeon, storm::Guide};

        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path)?;
        let guide = Guide::load(&mut archive)?;
        let mut loader = DungeonLoader::new(&mut archive, None, None);
        let mut items = ItemCatalog::default();
        let source = PvfDungeon {
            id: 100003295, town: 162, area: 1, selection: 0, maze: 0,
            drops: Default::default(), clear_experience: None,
        };
        // 共用一次装配缓存，从高档切回普通，再切回高档。
        for (difficulty, material, equipment) in [
            (2, [16, 64], [43, 3628]),
            (0, [10, 40], [27, 2268]),
            (1, [14, 56], [37, 3175]),
            (2, [16, 64], [43, 3628]),
        ] {
            let d = loader.storm(&guide, &source, difficulty, &mut items)?;
            assert_eq!(d.gold_drops.as_ref().context("缺少逆鳞金币")?.rates, [750, 4950]);
            assert_eq!(d.material_drops.as_ref().context("缺少逆鳞材料")?.rates[&140], material);
            assert_eq!(d.equipment_drops.as_ref().context("缺少逆鳞装备")?.rates[&140], equipment);
        }
        Ok(())
    }

    #[test]
    #[ignore = "需要本版原始资源"]
    fn v50_seon_drop_groups_and_rates_keep_the_actual_difficulty_cache() -> Result<()> {
        use crate::dungeons::{DungeonLoader, PvfDungeon, SoloDungeon};

        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path)?;
        let mut items = ItemCatalog::parse(b"[]")?;
        items.merge_from_pvf(&mut archive)?;
        let source = PvfDungeon {
            id: 100003307, town: 168, area: 5, selection: 0, maze: 0,
            drops: Default::default(), clear_experience: None,
        };
        let list = archive.shared_list("list/dungeon.lst")?;
        let tokens = archive.read_tokens(&resource_path("dungeon", &list[&(source.id as i32)]))?;
        let fields: Vec<_> = sections(&tokens).collect();
        let raw = block(&fields, "[difficulty dropitem group list]", "[/difficulty dropitem group list]")
            .context("缺少神界原生掉落组")?;
        let groups: Vec<_> = raw.split(|(tag, _)| *tag == "[group info]").skip(1).map(|rows| {
            let end = rows.iter().position(|(tag, _)| *tag == "[/group info]")
                .context("缺少神界掉落组结束声明")?;
            Ok(&rows[..end])
        }).collect::<Result<_>>()?;
        let columns: [&[i32]; 5] = [
            &[1, 10901, 5, 20002, 20004, 20006, 20007, 20044],
            &[1, 10901, 6, 20002, 20004, 20006, 20007, 20010, 20044],
            &[1, 10901, 6, 20002, 20004, 20006, 20007, 20010, 20044],
            &[1, 10901, 7, 20002, 20004, 20006, 20007, 20010, 20044, 20008],
            &[1, 10901, 8, 20002, 20004, 20006, 20007, 20010, 20044, 20009, 20005],
        ];
        assert_eq!(groups.len(), columns.len());

        // 独立读取每个原始组和每列倍率，作为共享装配缓存的对照。
        let mut expected = Vec::new();
        for (column, group) in groups.into_iter().enumerate() {
            assert_eq!(numbers(field(group, "[item index]"))?, [10326880, 10326884]);
            assert_eq!(numbers(field(group, "[normal group index]"))?.as_slice(), columns[column]);
            let mut native = vec![("[dungeon type]", field(&fields, "[dungeon type]")),
                ("[difficulty dropitem group list]", &[]), ("[group info]", &[])];
            native.extend_from_slice(group);
            native.extend([("[/group info]", &[][..]), ("[/difficulty dropitem group list]", &[])]);
            let mut tables = None;
            let parsed = DropGroups::load(&mut archive, &native, &mut tables, &mut BTreeMap::new())?
                .context("缺少可装配的神界分组")?;
            // 两个代理分别是装备和材料。装备固定用 10901，分档差异在后一组。
            assert_eq!(parsed.equipment, [10901]);
            assert_eq!(&parsed.materials[1..], &columns[column][3..]);
            let equipment = parsed.equipment_pool(&parsed.equipment, &items);
            let materials = parsed.materials(&mut archive, &mut items, &mut Materials::default())?
                .context("缺少可装配的神界材料池")?;
            let rates = DropRates::load(&mut archive, column)?;
            expected.push((equipment, materials, rates.at(140, 0)?, rates.at(140, 1)?, rates.at(140, 2)?));
        }
        assert!(expected.iter().all(|(equipment, ..)| equipment == &expected[0].0));
        assert!(expected[0].1 != expected[4].1);
        let mut loader = DungeonLoader::new(&mut archive, None, None);
        let mut high = None::<SoloDungeon>;
        for difficulty in [4u8, 0, 1, 2, 3, 4] {
            let route = loader.seon_variant_for_test(&source, &mut items, difficulty)?;
            assert_eq!(route.designated_difficulty(), Some(difficulty));
            let (equipment, materials, gold_rate, material_rate, equipment_rate) = &expected[difficulty as usize];
            let gear = route.equipment_drops.as_ref().context("缺少神界装备池")?;
            let material = route.material_drops.as_ref().context("缺少神界材料池")?;
            assert!(gear.normal.as_ref() == equipment && gear.ordinary.is_empty());
            assert!(material.pool.as_ref() == materials.as_ref());
            assert_eq!(route.gold_drops.as_ref().context("缺少神界金币")?.rates, *gold_rate);
            assert_eq!(material.rates[&140], *material_rate);
            assert_eq!(gear.rates[&140], *equipment_rate);
            if let Some(first) = high.as_ref().filter(|_| difficulty == 4) {
                assert!(route == *first);
                assert!(Arc::ptr_eq(&gear.normal, &first.equipment_drops.as_ref().unwrap().normal));
            } else if difficulty == 4 {
                high = Some(route);
            }
        }
        Ok(())
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
    fn v50_native_pool_routes() -> Result<()> {
        use crate::dungeons::{DungeonLoader, PvfDungeon};

        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path)?;
        let mut items = ItemCatalog::parse(b"[]")?;
        items.merge_from_pvf(&mut archive)?;
        let source = archive.read_tokens("stackable/10333001/10333156.stk")?;
        let fields: Vec<_> = sections(&source).collect();
        let info = block(&fields, "[booster info]", "[/booster info]").unwrap();
        assert_eq!(numbers(field(info, "[etc]"))?, [1, 10334061, 10000, 1]);
        for index in ["list/equipment.lst", "list/stackable.lst"] {
            let registered = archive.shared_list(index)?;
            assert!(!registered.contains_key(&10333156) && !registered.contains_key(&10334061));
        }
        let mut loader = DungeonLoader::new(&mut archive, None, None);
        for (id, town, area, mazes) in [
            (3, 38, 2, &[0, 1][..]),
            (5, 38, 2, &[0, 1][..]),
            (11, 40, 7, &[0, 3][..]),
            (12, 40, 7, &[0, 4][..]),
            (100003221, 162, 1, &[0][..]),
        ] {
            for &maze in mazes {
                let source = PvfDungeon {
                    id,
                    town,
                    area,
                    selection: 0,
                    maze,
                    drops: Default::default(),
                    clear_experience: None,
                };
                let route = loader.configured(&source, &mut items)?;
                if matches!(id, 3 | 5) {
                    assert!(items.get(10333156).is_err() && items.get(10334061).is_err());
                    assert!(route.material_drops.is_none());
                    if route.story_quest().is_some() {
                        assert!(route.equipment_drops.is_none());
                        continue;
                    }
                    let pool = route.equipment_drops.as_ref().context("缺少普通生成池")?;
                    let level = id as u8;
                    assert_eq!(pool.normal.total, 0);
                    assert_eq!(pool.rates[&level], [50, 4200]);
                    let tiers = &pool.ordinary[&level];
                    assert_eq!(tiers.total, 1_000_000);
                    assert!(tiers.rows[0].1.rows.iter().any(|(_, gear)| {
                        gear.as_ref().is_some_and(|choice| choice.drop.template == 117020008)
                    }));
                    // 三级窗口包含一项未支持的候选，五级窗口中所有候选均可生成。
                    let common = &tiers.rows[0].1;
                    let unsupported = common.rows.iter().filter(|(_, gear)| gear.is_none());
                    let counts = (common.total, common.rows.len(), unsupported.clone().count());
                    if id == 3 {
                        assert_eq!(counts, (78005, 157, 1));
                        let roll = unsupported.last().unwrap().0 - 1;
                        assert!(matches!(common.select(&mut |_| roll), Some(None)));
                    } else {
                        assert_eq!(counts, (62375, 131, 0));
                    }
                    assert_eq!(tiers.rows[1].1.total, 32875);
                    assert!(tiers.rows[2..].iter().all(|(_, tier)| tier.total == 0));
                    continue;
                }
                let pool = route.equipment_drops.as_ref().context("缺少原生装备池")?;
                assert!(pool.ordinary.is_empty());
                let (count, level, rates) = if id == 100003221 {
                    assert!(route.material_drops.is_some());
                    (151, 140, [27, 2268])
                } else {
                    (191, 15, [50, 4200])
                };
                assert_eq!(pool.normal.rows.len(), count);
                assert!(pool.normal.rows.iter().all(|(_, gear)| gear.is_some()));
                assert_eq!(pool.rates[&level], rates);
                let role_level = if id == 100003221 { 110 } else { 15 };
                assert!(pool.normal.rows.iter().any(|(_, gear)| {
                    let item = items.get(gear.as_ref().unwrap().drop.template).unwrap();
                    item.worn_slot().is_some_and(|slot| {
                        item.can_wear_in_slot(slot, role_level, 0, 0, |_| false)
                    })
                }), "副本 {id} 迷宫 {maze} 缺少本角色能穿戴的装备");
            }
        }
        Ok(())
    }

    #[test]
    fn ordinary_equipment_keeps_empty_tiers_and_monster_restrictions() {
        let mut metadata = vec![tag("[basis of rarity dicision]")];
        metadata.extend([0, 1_000_000, 500_000, 1_000_000, 0, 1_000_000, 0, 1_000_000].map(int));
        metadata.push(tag("[item drop ref table]"));
        metadata.extend([5, 3, 3, 110, 10, -4].map(int));
        let read = |tokens: &[Token]| ordinary::Rules::read(&sections(tokens).collect::<Vec<_>>());
        assert!(read(&metadata).is_some());
        metadata[4] = int(300_000);
        assert!(read(&metadata).is_none());

        let item = EquipmentDrop {
            template: 42, durability: 20, fixed_growth: None, growth_exp: 0,
        };
        let choice = EquipmentChoice { drop: item, custom: None };
        let ordinary = Weighted::new([
            (500_000, Weighted::new([(3, None), (7, Some(choice))])),
            (500_000, Weighted::new([])),
        ]);
        let drops = EquipmentDrops {
            normal: Arc::new(Weighted::new([])),
            special: BTreeMap::new(),
            ordinary: BTreeMap::from([(5, Arc::new(ordinary))]),
            rates: BTreeMap::from([(5, [50, 4200])]),
            restricted: BTreeSet::from([9]),
        };
        let roll = |values: &[u64]| {
            let mut draws = values.iter();
            let result = drops.select(1, 5, false, |_| *draws.next().unwrap());
            assert!(draws.next().is_none());
            result.map(|gear| gear.template)
        };
        assert_eq!(roll(&[49, 499_999, 3]), Some(42));
        assert_eq!(roll(&[50]), None);
        assert_eq!(roll(&[49, 500_000]), None);
        assert_eq!(roll(&[49, 0, 2]), None);
        assert!(drops.select(9, 5, true, |_| unreachable!()).is_none());
    }

    #[test]
    fn shared_material_keeps_unsupported_weights_and_restrictions() -> Result<()> {
        let items = ItemCatalog::parse(
            br#"[{"template":11,"name":"ore","max_stack":10,"client_material":11,"bag_page":"materials"}]"#,
        )?;
        let mut plan = MaterialPlan {
            paths: BTreeMap::new(),
            groups: Arc::from([MaterialGroup {
                draws: 1,
                pool: Weighted::new([
                    (7, RewardItem { template: 11, quantity: 561 }),
                    (3, RewardItem { template: 11, quantity: 11 }),
                ]),
            }]),
        };
        let groups = plan.validated(&items);
        assert!(Arc::ptr_eq(&groups, &plan.validated(&items)));
        let drops = MaterialDrops {
            pool: Arc::new(Weighted::new([(1, groups)])),
            rates: BTreeMap::from([(1, [10_000, 0])]),
            restricted: BTreeSet::from([2]),
        };
        assert!(drops.select(1, 1, false, |n| if n == 10 { 6 } else { 0 }).is_empty());
        assert_eq!(
            drops.select(1, 1, false, |n| if n == 10 { 7 } else { 0 }),
            [RewardItem { template: 11, quantity: 11 }]
        );
        assert!(drops.select(2, 1, false, |_| unreachable!()).is_empty());
        Ok(())
    }

    #[test]
    fn configured_drops_check_visible_slots_and_single_ordinary_equipment() -> Result<()> {
        let items = ItemCatalog::parse(br#"[
            {"template":11,"name":"ore","max_stack":10,"client_material":11,"bag_page":"materials"},
            {"template":12,"name":"food","max_stack":10,"client_material":12,"bag_page":"consumables"},
            {"template":13,"name":"hat","max_stack":1,"equipment_slot":2,
             "client_equipment":{"template":13,"durability":30}},
            {"template":14,"name":"costume","max_stack":1,"equipment_slot":2,
             "client_equipment":{"template":14,"durability":0,"avatar_ability":1}},
            {"template":15,"name":"hidden","max_stack":1,"equipment_slot":2},
            {"template":3033,"name":"crystal","max_stack":10,"client_material":3033,"bag_page":"materials"}
        ]"#)?;
        let accepts = |template: u32, quantity: u32| {
            let json = serde_json::json!({"id":1,"town":39,"area":0,"rooms":[{
                "cell":[0,0],"map":2,"monsters":[{"ordinal":1,"template":3,"level":1,
                "boss":true,"drops":[{"template":template,"quantity":quantity}]}]
            }]});
            crate::dungeons::SoloDungeon::parse(json.to_string().as_bytes(), &items).is_ok()
        };
        for (template, limit) in [(11, 560), (12, 560), (3033, 570), (13, 1)] {
            assert!(accepts(template, limit));
            assert!(!accepts(template, 0));
            assert!(!accepts(template, limit + 1));
            assert!(!accepts(template, u32::MAX));
        }
        assert!(!accepts(14, 1) && !accepts(15, 1));
        Ok(())
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
    fn v50_shared_layouts_and_drop_pools() -> Result<()> {
        use crate::dungeons::{ClearExperience, DungeonLoader, MonsterExperience, SoloDungeon};

        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path)?;
        let mut items = ItemCatalog::parse(b"[]")?;
        items.merge_from_pvf(&mut archive)?;
        let quests = crate::quests::Catalog::load(&mut archive, &items)?;
        let clear = ClearExperience::load(&mut archive, &quests)?;
        let monster = MonsterExperience::load(&mut archive)?;
        let mut loader = DungeonLoader::new(&mut archive, clear.as_ref(), monster.as_ref());
        let routes = loader.discover(&mut items)?;
        let tutorial = crate::tutorial::Catalog::load(loader.archive())?
            .get(16, 3)
            .context("缺少弓箭手职业教程")?;
        let shared_tutorial = loader.tutorial(tutorial, &mut items)?;
        let isolated_tutorial = SoloDungeon::from_tutorial(loader.archive(), tutorial, &mut items)?;
        assert!(shared_tutorial == isolated_tutorial);
        drop(loader);
        fn shared<'a, T: 'a>(kind: &str, values: impl Iterator<Item = &'a Arc<T>>) {
            let mut unique = BTreeSet::new();
            let mut count = 0;
            for value in values {
                unique.insert(Arc::as_ptr(value));
                count += 1;
            }
            eprintln!("{kind}: {} unique / {count} references", unique.len());
            assert!(!unique.is_empty() && unique.len() < count, "{kind}");
        }
        shared("rooms", routes.iter().flat_map(|route| &route.rooms));
        shared("materials", routes.iter().filter_map(|route| {
            Some(&route.material_drops.as_ref()?.pool)
        }));
        shared("equipment", routes.iter().filter_map(|route| {
            Some(&route.equipment_drops.as_ref()?.normal)
        }));
        Ok(())
    }

    #[test]
    fn ordinary_gear_never_replaces_a_declared_pool_or_drop_ban() -> Result<()> {
        let mut tokens = vec![tag("[table]"), tag("[group]"), int(1), tag("[drop item]"), int(20), int(1)];
        let allowed = |tokens: &[Token], fields: &Fields<'_>| -> Result<bool> {
            let tables = DropTables::read(tokens);
            let groups = DropGroups {
                stackables: Arc::default(),
                tables: tables.select(&BTreeMap::from([(1, [true, false])]), false)?,
                ordinary_equipment_rows: false,
                materials: vec![1],
                equipment: vec![1],
                special: BTreeMap::new(),
            };
            Ok(groups.allows_creation(fields))
        };
        assert!(allowed(&tokens, &[])?);
        assert!(!allowed(&tokens, &[("[disable drop item]", &[])])?);
        tokens[5] = int(0);
        assert!(!allowed(&tokens, &[])?);
        tokens[5] = int(1);
        tokens.push(tag("[smart drop item]"));
        assert!(!allowed(&tokens, &[])?);
        tokens.extend([int(99), int(0)]);
        assert!(!allowed(&tokens, &[])?);
        Ok(())
    }

    #[test]
    fn shared_tables_validate_only_selected_rows_and_keep_source_order() -> Result<()> {
        let tables = DropTables::read(&[
            tag("[table]"), tag("[group]"), int(1),
            tag("[drop item]"), int(10),
            tag("[smart drop item]"), int(20), int(5),
            tag("[table]"), tag("[group]"), int(2),
            tag("[drop item]"), int(15), int(2),
            tag("[table]"), tag("[group]"), int(2),
            tag("[drop item]"), int(16), int(0), int(17), int(3),
        ]);
        let selected = |id, materials| BTreeMap::from([(id, [true, materials])]);
        assert!(tables.select(&selected(1, true), false).is_err());
        assert_eq!(tables.select(&selected(1, false), false)?[&1].equipment, [(20, 5)]);
        let ordinary = tables.select(&selected(2, false), false)?;
        assert_eq!(ordinary[&2].materials, [(16, 0), (17, 3)]);
        assert!(ordinary[&2].equipment.is_empty());
        let castle = tables.select(&selected(2, false), true)?;
        assert!(castle[&2].materials.is_empty());
        assert_eq!(castle[&2].equipment, [(16, 0), (17, 3)]);
        assert!(tables.select(&selected(3, false), false).is_err());
        Ok(())
    }

    #[test]
    fn battle_layer_adds_its_level_and_restriction_source_only_until_clear() -> Result<()> {
        use crate::dungeons::{Layer, Monster};

        let mut room: Room = serde_json::from_str(r#"{"map":1,"cell":[0,0],"monsters":[
            {"ordinal":0,"template":101,"level":5}
        ]}"#)?;
        let mut monsters: Vec<Monster> = serde_json::from_str(r#"[
            {"ordinal":0,"template":102,"level":7},
            {"ordinal":1,"template":103,"level":8,"nonblocking":true},
            {"ordinal":2,"template":104,"level":7}
        ]"#)?;
        monsters[2].ai_character = true;
        room.layers.push(Layer {
            map: 2,
            monsters,
            key_offset: 1,
            object_rewards: vec![],
        });
        assert_eq!(
            drop_sources(std::slice::from_ref(&room)),
            (BTreeSet::from([5, 7]), BTreeSet::from([101, 102]))
        );
        room.post_clear_scenes = true;
        assert_eq!(drop_sources(&[room]), (BTreeSet::from([5]), BTreeSet::from([101])));
        Ok(())
    }

    #[test]
    fn gold_duplicates_and_missing_levels_remain_route_local() -> Result<()> {
        let rows = [(1, 10, 5), (2, 20, 10), (2, 21, 11)];
        assert!(gold_amounts(&rows, &BTreeSet::from([2])).is_err());
        assert!(gold_amounts(&rows, &BTreeSet::from([3])).is_err());
        assert_eq!(gold_amounts(&rows, &BTreeSet::from([1]))?[&1], (10, 5));
        Ok(())
    }
}
