use crate::{
    TownSpawn,
    pvf::tokens::{resource_path, sections},
    pvf::{Archive, Token},
    towns::{QuestAdmission, map_path},
};
use anyhow::Result;
use std::collections::{BTreeMap, BTreeSet};

mod airship;
mod navigation;
pub use airship::AirshipItem;
pub use navigation::{TownMap, town_maps};
pub use crate::towns::STARTING_ROOM;

const SERIA_ROOM_IMPORT: &str = "map/common/gate_seria.map";
const SERIA_ROOM_VARIANTS: [&str; 5] = [
    "map/common/(f)gate_seria.map",
    "map/common/(r)gate_seria.map",
    "map/common/gate_seria_0.map",
    "map/common/gate_seria_1.map",
    "map/common/gate_seria_2.map",
];

#[derive(Default)]
pub struct Catalog {
    areas: BTreeMap<(u32, u32), Area>,
    public_regions: BTreeSet<(u32, u32)>,
    pub airship_items: BTreeMap<u32, AirshipItem>,
    pub seria_outdoor: Option<TownSpawn>,
    pub seria_warps: BTreeMap<u32, TownSpawn>,
    shelves: BTreeMap<u32, Shelf>,
    reinforcement: BTreeSet<u32>,
    amplification: BTreeSet<u32>,
    inheritance: BTreeSet<u32>,
    forging: BTreeSet<u32>,
    gear_growth: BTreeSet<u32>,
    gear_upgrade: BTreeSet<u32>,
    disassembly: BTreeSet<u32>,
    clear_disassembly: bool,
}

struct Area {
    level: u8,
    quests: QuestAdmission,
    base: Layout,
    phases: Vec<(Vec<u32>, Layout)>,
}

#[derive(Default)]
struct Layout {
    phase: usize,
    airship: Option<[u16; 2]>,
    shops: BTreeSet<u32>,
    npcs: NpcPositions,
    story_npcs: NpcPositions,
}

impl Layout {
    fn quest_positions(&self, npc: u32) -> Option<&BTreeSet<[i32; 2]>> {
        self.npcs.get(&npc).or_else(|| self.story_npcs.get(&npc))
    }
}

type NpcPositions = BTreeMap<u32, BTreeSet<[i32; 2]>>;

fn retain_common(known: &mut NpcPositions, variant: &NpcPositions) {
    known.retain(|id, positions| {
        let Some(other) = variant.get(id) else { return false };
        positions.extend(other);
        true
    });
}

fn imports_seria(tokens: &[Token]) -> bool {
    fields(tokens, "[import script]")
        .flatten()
        .filter_map(word)
        .any(|import| map_path(import) == SERIA_ROOM_IMPORT)
}

// 客户端决定房间变体，仅保留各个房间都存在的 NPC。
fn seria_actors(archive: &mut Archive) -> Result<NpcPositions> {
    let mut shared = None::<NpcPositions>;
    let variants = SERIA_ROOM_VARIANTS.into_iter().map(str::to_owned).collect();
    visit(archive, variants, |_, tokens| {
        let (visible, _) = placed_npcs(tokens);
        if let Some(shared) = &mut shared {
            retain_common(shared, &visible);
        } else {
            shared = Some(visible);
        }
    })?;
    Ok(shared.unwrap_or_default())
}

fn merge_actors(actors: &mut NpcPositions, shared: &NpcPositions) {
    for (&npc, positions) in shared {
        actors.entry(npc).or_default().extend(positions);
    }
}

impl Area {
    fn layout(&self, level: u8, completed: &[u32], active: &[u32]) -> Option<&Layout> {
        let is_complete = |quests: &[u32]| quests.iter().all(|quest| completed.contains(quest));
        if level < self.level || !self.quests.allows(completed, active) {
            return None;
        }
        Some(
            self.phases
                .iter()
                .rev()
                .find(|(quests, _)| is_complete(quests))
                .map_or(&self.base, |(_, layout)| layout),
        )
    }
}

pub struct Shelf {
    npc: u32,
    products: BTreeSet<(Option<u8>, u32)>,
}

impl Shelf {
    pub fn sells(&self, job: u8, template: u32) -> bool {
        self.products.contains(&(None, template)) || self.products.contains(&(Some(job), template))
    }
}

struct AreaResource {
    town: u32,
    area: u32,
    street: bool,
    level: u8,
    quests: QuestAdmission,
    maps: Vec<String>,
    phases: Option<Vec<(usize, Vec<u32>)>>,
}

impl Catalog {
    /// 无 PVF 启动的本地样本，保留原有的两扇门。实际资源缺行时不套用此表。
    pub fn fixture() -> Self {
        let west_coast = TownSpawn { town: 40, area: 0, x: 470, y: 180 };
        Self {
            public_regions: BTreeSet::from([(38, 0), (west_coast.town, west_coast.area)]),
            seria_outdoor: Some(TownSpawn { town: 38, area: 0, x: 622, y: 196 }),
            seria_warps: BTreeMap::from([(west_coast.town, west_coast)]),
            ..Self::default()
        }
    }

    pub fn load(archive: &mut Archive) -> Result<Self> {
        if !archive.contains("list/town.lst")? {
            return Ok(Self::default());
        }
        let towns = archive.read_list("list/town.lst")?;
        // 城镇通行不依赖商店清单。缺少索引时只关闭依赖它的服务，已存在的坏表仍须报错。
        let mut optional = |path: &str| -> Result<_> {
            if archive.contains(path)? {
                archive.read_list(path)
            } else {
                Ok(BTreeMap::new())
            }
        };
        let npcs = optional("list/npc.lst")?;
        let shops = optional("list/itemshop.lst")?;
        Self::from_lists(archive, &towns, &npcs, &shops)
    }

    fn from_lists(
        archive: &mut Archive,
        towns: &BTreeMap<i32, String>,
        npcs: &BTreeMap<i32, String>,
        shops: &BTreeMap<i32, String>,
    ) -> Result<Self> {
        let paths = towns
            .values()
            .map(|path| resource_path("town", path))
            .collect::<Vec<_>>();
        archive.index(&paths)?;
        let mut resources = Vec::new();
        for (&town, path) in towns.keys().zip(&paths) {
            if archive.contains(path)? {
                resources.extend(town_areas(town as u32, &archive.read_tokens(path)?));
            }
        }
        let map_paths: BTreeSet<_> = resources
            .iter()
            .flat_map(|area| area.maps.iter().cloned())
            .collect();
        let outdoors: BTreeMap<_, _> = resources.iter()
            .filter(|entry| entry.town == STARTING_ROOM.0 && entry.area != STARTING_ROOM.1)
            .map(|entry| (entry.maps[0].as_str(), entry.area))
            .collect();
        let mut placed = BTreeMap::new();
        let mut airship = BTreeMap::new();
        let mut story_npcs = BTreeMap::new();
        let mut seria_rooms = Vec::new();
        let mut seria_outdoor = None;
        let mut streets = BTreeMap::new();
        visit(archive, map_paths, |path, tokens| {
            if let Some(point) = airship::landing(tokens) {
                airship.insert(path.to_owned(), point);
            }
            if imports_seria(tokens) {
                seria_rooms.push(path.to_owned());
            } else if !airship.contains_key(path)
                && let Some(exits) = navigation::street_exits(tokens)
            {
                streets.insert(path.to_owned(), exits);
            }
            if let Some(&area) = outdoors.get(path)
                && let Some(exit) = navigation::room_arrival(tokens, area)
                && seria_outdoor.is_none_or(|prior: TownSpawn| exit.area < prior.area)
            {
                seria_outdoor = Some(exit);
            }
            let (actors, mut story) = placed_npcs(tokens);
            placed.insert(path.to_owned(), actors);
            story.retain(|&id, _| npcs.contains_key(&(id as i32)));
            if !story.is_empty() {
                story_npcs.insert(path.to_owned(), story);
            }
        })?;
        if !seria_rooms.is_empty() {
            let shared = seria_actors(archive)?;
            for path in seria_rooms {
                merge_actors(placed.entry(path).or_default(), &shared);
            }
        }
        let present: BTreeSet<_> = placed
            .values()
            .flat_map(|npcs| npcs.keys().copied())
            .collect();
        let mut npc_paths: BTreeMap<_, Vec<_>> = BTreeMap::new();
        for id in present {
            if let Some(path) = npcs.get(&(id as i32)) {
                npc_paths
                    .entry(resource_path("npc", path))
                    .or_default()
                    .push(id);
            }
        }
        let mut links = BTreeMap::<u32, BTreeSet<u32>>::new();
        let mut static_npcs = BTreeSet::new();
        let mut reinforcement = BTreeSet::new();
        let mut amplification = BTreeSet::new();
        let mut inheritance = BTreeSet::new();
        let mut forging = BTreeSet::new();
        let mut gear_growth = BTreeSet::new();
        let mut gear_upgrade = BTreeSet::new();
        let mut disassembly = BTreeSet::new();
        visit(
            archive,
            npc_paths.keys().cloned().collect(),
            |path, tokens| {
                // Event actors and alternate NPC forms require their own availability state.
                if sections(tokens).any(|(tag, _)| {
                    matches!(
                        tag.to_ascii_lowercase().as_str(),
                        "[activity id]"
                            | "[event id]"
                            | "[npc visibility]"
                            | "[visible on dungeon clear]"
                    )
                }) {
                    return;
                }
                static_npcs.extend(npc_paths[path].iter().copied());
                if disassembly_role(tokens) {
                    disassembly.extend(npc_paths[path].iter().copied());
                }
                let roles = field(tokens, "[role]");
                let has_role = |name| roles.windows(2).any(|row| word(&row[0]) == Some(name) && number(&row[1]) == Some(0));
                if has_role("[open upgrade item]") || (has_role("[upgrade item]") && has_role("[guild npc upgrade]")) {
                    reinforcement.extend(npc_paths[path].iter().copied());
                }
                if has_role("[amplify item]") {
                    amplification.extend(npc_paths[path].iter().copied());
                }
                if has_role("[equip inherit]") || has_role("[integration carving inherit]") {
                    inheritance.extend(npc_paths[path].iter().copied());
                }
                if has_role("[genuine damage upgrade]") {
                    forging.extend(npc_paths[path].iter().copied());
                }
                if has_role("[new random option growth]") {
                    gear_growth.extend(npc_paths[path].iter().copied());
                }
                if has_role("[new random option upgrade]") {
                    gear_upgrade.extend(npc_paths[path].iter().copied());
                }
                for row in roles.windows(2) {
                    if matches!(word(&row[0]), Some("[item shop]" | "[item shop 2nd]"))
                        && let Some(shop) = positive(&row[1])
                    {
                        links.entry(shop).or_default().extend(&npc_paths[path]);
                    }
                }
            },
        )?;
        // 德利拉不依赖城镇地图摆放，按已保存的副本清场状态另行核对。
        let mut clear_disassembly = false;
        if let Some(path) = npcs.get(&1000) {
            let path = resource_path("npc", path);
            if archive.contains(&path)? {
                let tokens = archive.read_tokens(&path)?;
                clear_disassembly = disassembly_role(&tokens)
                    && matches!(field(&tokens, "[visible on dungeon clear]"), [value] if number(value) == Some(1))
                    && fields(&tokens, "[visible on dungeon clear]").count() == 1
                    && !sections(&tokens).any(|(tag, _)| matches!(tag.to_ascii_lowercase().as_str(),
                        "[activity id]" | "[event id]" | "[npc visibility]"));
            }
        }
        let paths: BTreeMap<_, _> = links
            .keys()
            .filter_map(|&shop| {
                let path = resource_path("itemshop", shops.get(&(shop as i32))?);
                Some((shop, path))
            })
            .collect();
        let alternatives: Vec<_> = paths.values().filter_map(|path| regional(path)).collect();
        archive.index(&alternatives)?;
        let mut by_path = BTreeMap::<String, Vec<u32>>::new();
        for (shop, mut path) in paths {
            if let Some(variant) = regional(&path)
                && archive.contains(&variant)?
            {
                path = variant;
            }
            by_path.entry(path).or_default().push(shop);
        }
        let mut shelves = BTreeMap::new();
        visit(
            archive,
            by_path.keys().cloned().collect(),
            |path, tokens| {
                for &shop in &by_path[path] {
                    if let Some(shelf) = shelf(tokens)
                        && npcs.contains_key(&(shelf.npc as i32))
                    {
                        shelves.insert(shop, shelf);
                    }
                }
            },
        )?;
        let layout = |map: &str| -> Layout {
            let actors = placed.get(map);
            Layout {
                phase: 0,
                airship: airship.get(map).copied(),
                story_npcs: story_npcs.get(map).cloned().unwrap_or_default(),
                shops: links
                    .iter()
                    .filter_map(|(&shop, merchants)| {
                        (shelves.contains_key(&shop)
                            && actors.is_some_and(|actors| merchants.iter().any(|id| actors.contains_key(id))))
                        .then_some(shop)
                    })
                    .collect(),
                npcs: actors
                    .into_iter()
                    .flatten()
                    .filter(|(id, _)| static_npcs.contains(*id))
                    .map(|(&id, positions)| (id, positions.clone()))
                    .collect(),
            }
        };
        let mut areas = BTreeMap::new();
        let mut links = BTreeMap::new();
        for entry in resources {
            if entry.street
                && (entry.phases.is_some() || entry.maps.len() == 1)
                && let Some(mut exits) = streets.get(&entry.maps[0]).cloned()
                && entry.maps[1..].iter().all(|map| streets.contains_key(map))
            {
                for map in &entry.maps[1..] {
                    exits.retain(|target| streets[map].contains(target));
                }
                links.insert((entry.town, entry.area), exits);
            }
            let mut base = layout(&entry.maps[0]);
            let mut phases = Vec::new();
            if let Some(rules) = entry.phases {
                for (index, quests) in rules {
                    if let Some(map) = entry.maps.get(index + 1) {
                        let mut variant = layout(map);
                        // 多个阶段可能沿用同一张地图，按实际地图区分同场。
                        variant.phase = entry.maps.iter().position(|path| path == map).unwrap();
                        phases.push((quests, variant));
                    }
                }
            } else {
                for map in &entry.maps[1..] {
                    let variant = layout(map);
                    if variant.airship != base.airship {
                        base.airship = None;
                    }
                    base.shops.retain(|shop| variant.shops.contains(shop));
                    retain_common(&mut base.npcs, &variant.npcs);
                    retain_common(&mut base.story_npcs, &variant.story_npcs);
                }
            }
            areas.insert(
                (entry.town, entry.area),
                Area {
                    level: entry.level,
                    quests: entry.quests,
                    base,
                    phases,
                },
            );
        }
        let seria_warps = navigation::seria_warps(archive, &areas)?;
        let public_regions = navigation::public_streets(
            &links, seria_outdoor.iter().chain(seria_warps.values()),
        );
        Ok(Self { areas, public_regions, airship_items: BTreeMap::new(), seria_outdoor, seria_warps, shelves, reinforcement, amplification, inheritance, forging,
            gear_growth, gear_upgrade, disassembly, clear_disassembly })
    }

    pub fn has_shop(&self, shop: u32) -> bool {
        self.shelves.contains_key(&shop)
    }

    pub fn shelf(
        &self,
        location: (u32, u32),
        level: u8,
        completed: &[u32],
        active: &[u32],
        npc: u32,
        shop: u32,
    ) -> Option<&Shelf> {
        let area = self.areas.get(&location)?;
        let visible = area.layout(level, completed, active)?;
        let shelf = self.shelves.get(&shop)?;
        (shelf.npc == npc && visible.shops.contains(&shop)).then_some(shelf)
    }

    pub fn has_npc(&self, location: (u32, u32), level: u8, completed: &[u32], npc: u32) -> bool {
        self.areas.get(&location)
            .and_then(|area| area.layout(level, completed, &[]))
            .is_some_and(|layout| layout.npcs.contains_key(&npc))
    }

    pub fn has_quest_npc(
        &self, location: (u32, u32), level: u8, completed: &[u32], active: &[u32], npc: u32,
    ) -> bool {
        self.areas
            .get(&location)
            .and_then(|area| area.layout(level, completed, active))
            .is_some_and(|layout| layout.quest_positions(npc).is_some())
    }

    /// 按本次任务对应的 NPC 形态查询可进入区域，和交付时使用同一套阶段条件。
    pub fn quest_npc_regions(
        &self, npc: u32, level: u8, completed: &[u32], active: &[u32],
    ) -> impl Iterator<Item = (u32, u32)> {
        self.areas.keys().copied().filter(move |&location| {
            self.has_quest_npc(location, level, completed, active, npc)
        })
    }

    pub fn quest_npc_positions(
        &self, location: (u32, u32), npc: u32, level: u8, completed: &[u32], active: &[u32],
    ) -> impl Iterator<Item = [i32; 2]> {
        self.areas.get(&location)
            .and_then(|area| area.layout(level, completed, active))
            .and_then(|layout| layout.quest_positions(npc))
            .into_iter()
            .flatten()
            .copied()
    }

    pub fn has_region(&self, location: (u32, u32)) -> bool {
        self.areas.contains_key(&location)
    }

    /// 城镇开放、关闭及地图阶段依赖的交付记录。进行中条件只查当前任务书。
    pub fn town_history_quests(&self) -> impl Iterator<Item = u16> + '_ {
        self.areas.values().flat_map(|area| {
            area.quests.completed.iter()
                .chain(&area.quests.completed_any)
                .chain(&area.quests.closed)
                .chain(area.phases.iter().flat_map(|(ids, _)| ids))
                .filter_map(|&id| u16::try_from(id).ok())
        })
    }

    pub fn public_town_phase(
        &self, location: (u32, u32), level: u8, completed: &[u32], active: &[u32],
    ) -> Option<usize> {
        if !self.public_regions.contains(&location) {
            return None;
        }
        // 离线样本的两扇门无 TWN 表。正式资源的公开区域必有对应准入条件。
        if self.areas.is_empty() {
            return Some(0);
        }
        Some(self.areas.get(&location)?.layout(level, completed, active)?.phase)
    }

    pub fn allows_region(&self, location: (u32, u32), level: u8, completed: &[u32], active: &[u32]) -> bool {
        self.areas.get(&location).and_then(|area| area.layout(level, completed, active)).is_some()
    }

    pub fn offers_enhancement(&self, location: (u32, u32), level: u8, completed: &[u32], active: &[u32], amplify: bool) -> bool {
        let npcs = if amplify { &self.amplification } else { &self.reinforcement };
        self.areas.get(&location).and_then(|area| area.layout(level, completed, active))
            .is_some_and(|layout| layout.npcs.keys().any(|id| npcs.contains(id)))
    }

    pub fn offers_forging(&self, location: (u32, u32), level: u8, completed: &[u32], active: &[u32]) -> bool {
        self.areas.get(&location).and_then(|area| area.layout(level, completed, active))
            .is_some_and(|layout| layout.npcs.keys().any(|id| self.forging.contains(id)))
    }

    pub fn offers_inheritance(&self, location: (u32, u32), level: u8, completed: &[u32], active: &[u32]) -> bool {
        self.areas.get(&location).and_then(|area| area.layout(level, completed, active))
            .is_some_and(|layout| layout.npcs.keys().any(|id| self.inheritance.contains(id)))
    }

    pub fn offers_gear_growth(&self, location: (u32, u32), level: u8, completed: &[u32]) -> bool {
        self.areas.get(&location).and_then(|area| area.layout(level, completed, &[]))
            .is_some_and(|layout| layout.npcs.keys().any(|id| self.gear_growth.contains(id)))
    }

    pub fn offers_gear_upgrade(&self, location: (u32, u32), level: u8, completed: &[u32], active: &[u32]) -> bool {
        self.areas.get(&location).and_then(|area| area.layout(level, completed, active))
            .is_some_and(|layout| layout.npcs.keys().any(|id| self.gear_upgrade.contains(id)))
    }

    pub fn offers_town_disassembly(&self, location: (u32, u32), level: u8, completed: &[u32], active: &[u32], npc: u32) -> bool {
        self.disassembly.contains(&npc)
            && self.areas.get(&location).and_then(|area| area.layout(level, completed, active))
                .is_some_and(|layout| layout.npcs.contains_key(&npc))
    }

    pub fn offers_clear_disassembly(&self, npc: u32) -> bool {
        npc == 1000 && self.clear_disassembly
    }

    pub fn places_npc(&self, npc: u32) -> bool {
        self.areas.keys().any(|&location| self.places_npc_in(location, npc))
    }

    pub fn places_npc_in(&self, location: (u32, u32), npc: u32) -> bool {
        self.areas.get(&location).is_some_and(|area| {
            area.base.quest_positions(npc).is_some()
                || area
                    .phases
                    .iter()
                    .any(|(_, layout)| layout.quest_positions(npc).is_some())
        })
    }
}

fn visit(
    archive: &mut Archive,
    paths: BTreeSet<String>,
    visit: impl FnMut(&str, &[Token]),
) -> Result<()> {
    let paths: Vec<_> = paths.into_iter().collect();
    archive.index(&paths)?;
    let mut present = Vec::new();
    for path in paths {
        if archive.contains(&path)? {
            present.push(path);
        }
    }
    let mut visit = visit;
    archive.visit_tokens(&present, |path, tokens| {
        visit(path, tokens);
        Ok(())
    })
}

fn town_areas(town: u32, tokens: &[Token]) -> Vec<AreaResource> {
    let phases = blocks(tokens, "[phase shift]", "[/phase shift]")
        .map(|block| {
            let mut quests = Vec::new();
            let (rows, tail) = field(block, "[condition]").as_chunks::<2>();
            if rows.is_empty() || !tail.is_empty() {
                return None;
            }
            // Local town sessions have no area-event activation state.
            if let [[verb, value]] = rows
                && matches!(word(verb)?, "[depend townarea event]" | "[by event]")
            {
                u32::try_from(number(value)?).ok()?;
                return Some(None);
            }
            for [verb, quest] in rows {
                if word(verb)? != "[completed quest]" {
                    return None;
                }
                quests.push(positive(quest)?);
            }
            let [index] = field(block, "[phase index]") else {
                return None;
            };
            Some(Some((usize::try_from(number(index)?).ok()?, quests)))
        })
        .collect::<Option<Vec<_>>>()
        .map(|rules| rules.into_iter().flatten().collect::<Vec<_>>());
    blocks(tokens, "[area]", "[/area]")
        .filter_map(|block| {
            let [id, map, ..] = block else { return None };
            let area = u32::try_from(number(id)?).ok()?;
            let mut maps = vec![map_path(word(map)?)];
            for map in field(block, "[phase]") {
                maps.push(map_path(word(map)?));
            }
            let mut level = 0;
            let mut quests = QuestAdmission::default();
            for permission in blocks(block, "[permission]", "[/permission]") {
                for (tag, values) in sections(permission) {
                    let tag = tag.to_ascii_lowercase();
                    if tag == "[need level]" {
                        let [value] = values else { return None };
                        level = u8::try_from(number(value)?).ok()?;
                    } else if !quests.read(&tag, values)? {
                        return None;
                    }
                }
            }
            // 篇章收尾仍需在原区域会面。部分 TWN 只把最后一步写在 [off quest]，
            // 该任务进行中仍可见，完成后继续由 closed 关闭。副本选图单独读原始条件。
            if !quests.active.is_empty() {
                for id in fields(block, "[off quest]").flatten().filter_map(positive) {
                    if !quests.active.contains(&id) {
                        quests.active.push(id);
                    }
                }
            }
            let phases = phases.clone();
            Some(AreaResource {
                town,
                area,
                street: navigation::street_type(block),
                level,
                quests,
                maps,
                phases,
            })
        })
        .collect()
}

fn placed_npcs(tokens: &[Token]) -> (NpcPositions, NpcPositions) {
    let mut visible = NpcPositions::new();
    let mut story = NpcPositions::new();
    for values in fields(tokens, "[npc]") {
        if map_npcs(values, &mut visible, &mut story).is_none() {
            return Default::default();
        }
    }
    (visible, story)
}

fn map_npcs(mut tokens: &[Token], npcs: &mut NpcPositions, story: &mut NpcPositions) -> Option<()> {
    while let Some((id, row)) = tokens.split_first() {
        let id = positive(id)?;
        let conditional = row.first().and_then(word) == Some("[visible on dungeon if quest clear]");
        let row = if conditional { &row[1..] } else { row };
        let [direction, x, y, flags, tail @ ..] = row else { return None };
        let x = i16::try_from(number(x)?).ok()?;
        let y = i16::try_from(number(y)?).ok()?;
        if !matches!(word(direction)?, "[left]" | "[right]") {
            return None;
        }
        let flags = number(flags)?;
        if x >= 0 && y >= 0 && flags == 0 {
            // 此标记不带任务号。客户端根据任务快照控制显示，服务端仅对任务脚本目标使用该位置。
            let actors = if conditional { &mut *story } else { &mut *npcs };
            actors.entry(id).or_default().insert([x.into(), y.into()]);
        }
        tokens = tail;
    }
    Some(())
}

fn shelf(tokens: &[Token]) -> Option<Shelf> {
    let [owner] = field(tokens, "[npc]") else {
        return None;
    };
    if !matches!(
        field(tokens, "[type]").first().and_then(word),
        Some("[etc shop]" | "[equipment shop]")
    ) || !field(tokens, "[show account common inventory item on itemshop]").is_empty()
    {
        return None;
    }
    let npc = positive(owner)?;
    let hidden: BTreeSet<_> = field(tokens, "[hide tab list]")
        .iter()
        .map(number)
        .collect::<Option<_>>()?;
    let mut products = BTreeSet::new();
    let mut tab = -1;
    let mut hidden_tab = false;
    let mut in_category = false;
    let mut category = None;
    let mut selector = "";
    let mut selling = false;
    for (tag, values) in sections(tokens) {
        match tag.to_ascii_lowercase().as_str() {
            "[sell info]" => {
                selling = true;
                selector = "";
                category = None;
                hidden_tab = false;
            }
            "[/sell info]" => selling = false,
            "[tab]" => {
                tab += 1;
                hidden_tab = hidden.contains(&tab);
            }
            "[/tab]" => hidden_tab = false,
            "[use category]" => selector = word(values.first()?)?,
            "[category entry]" => {
                in_category = true;
                category = None;
            }
            "[/category entry]" => {
                in_category = false;
                category = None;
            }
            "[id]" if in_category => category = Some(u8::try_from(number(values.first()?)?).ok()?),
            "[index]" | "[item list]" if selling && !hidden_tab => {
                let job = match (in_category, selector) {
                    (true, "basic job") => Some(category?),
                    (true, "expert job non filter" | "") | (false, _) => None,
                    _ => continue,
                };
                for token in values {
                    let item = number(token)?;
                    if item > 0 {
                        products.insert((job, item as u32));
                    } else if !matches!(item, -1 | -2) {
                        return None;
                    }
                }
            }
            _ => {}
        }
    }
    Some(Shelf { npc, products })
}

fn regional(path: &str) -> Option<String> {
    let (directory, name) = path.rsplit_once('/')?;
    (!name.starts_with('(')).then(|| format!("{directory}/(r){name}"))
}

fn fields<'a>(tokens: &'a [Token], name: &'a str) -> impl Iterator<Item = &'a [Token]> {
    sections(tokens)
        .filter(move |(tag, _)| tag.eq_ignore_ascii_case(name))
        .map(|(_, values)| values)
}

fn field<'a>(tokens: &'a [Token], name: &str) -> &'a [Token] {
    sections(tokens)
        .find(|(tag, _)| tag.eq_ignore_ascii_case(name))
        .map_or(&[], |(_, values)| values)
}

fn disassembly_role(tokens: &[Token]) -> bool {
    if fields(tokens, "[role]").count() != 1 {
        return false;
    }
    let (roles, tail) = field(tokens, "[role]").as_chunks::<2>();
    let mut matches = roles.iter().filter(|row| word(&row[0]) == Some("[disjoint item]"));
    tail.is_empty()
        && matches.next().is_some_and(|row| matches!(number(&row[1]), Some(0 | 1)))
        && matches.next().is_none()
}

fn blocks<'a>(
    tokens: &'a [Token],
    open: &'a str,
    close: &'a str,
) -> impl Iterator<Item = &'a [Token]> {
    let mut rest = tokens;
    std::iter::from_fn(move || {
        let start = rest.iter().position(|token| tag(token, open))? + 1;
        let end = start + rest[start..].iter().position(|token| tag(token, close))?;
        let block = &rest[start..end];
        rest = &rest[end + 1..];
        Some(block)
    })
}

fn tag(token: &Token, name: &str) -> bool {
    token.kind == 3
        && token
            .text
            .as_deref()
            .is_some_and(|value| value.eq_ignore_ascii_case(name))
}
fn word(token: &Token) -> Option<&str> {
    (token.kind == 6).then_some(token.text.as_deref()).flatten()
}
fn number(token: &Token) -> Option<i32> {
    (token.kind == 0).then_some(token.value)
}
fn positive(token: &Token) -> Option<u32> {
    u32::try_from(number(token)?)
        .ok()
        .filter(|value| *value > 0)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn disassembly_role_accepts_both_native_parameters_but_requires_a_unique_pair() {
        let tag = Token { kind: 3, value: 0, text: Some("[role]".into()) };
        let role = Token { kind: 6, value: 0, text: Some("[disjoint item]".into()) };
        let n = |value| Token { kind: 0, value, text: None };
        for param in [0, 1] {
            assert!(disassembly_role(&[tag.clone(), role.clone(), n(param)]));
        }
        assert!(!disassembly_role(&[tag.clone(), role.clone(), n(2)]));
        assert!(!disassembly_role(&[tag.clone(), role.clone()]));
        assert!(!disassembly_role(&[tag, role.clone(), n(0), role, n(1)]));
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
    fn v50_disassembly_npcs_have_native_roles_and_separate_clear_service() -> Result<()> {
        let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
        let catalog = Catalog::load(&mut archive)?;
        for npc in [319, 317, 100001415, 100001906, 320, 612, 100001841, 100001959, 100002470, 100002535] {
            assert!(catalog.disassembly.contains(&npc), "缺少分解 NPC {npc}");
            assert!(catalog.places_npc(npc), "城镇未放置分解 NPC {npc}");
            assert!(!catalog.offers_clear_disassembly(npc));
            assert!(!catalog.offers_town_disassembly((u32::MAX, 0), 110, &[], &[], npc));
        }
        assert!(!catalog.disassembly.contains(&1000));
        assert!(catalog.offers_clear_disassembly(1000));
        assert!(!catalog.offers_clear_disassembly(0));
        Ok(())
    }

    #[test]
    fn town_history_covers_admission_and_phases_but_not_active_conditions() {
        let mut catalog = Catalog::default();
        catalog.areas.insert((7, 1), Area {
            level: 1,
            quests: QuestAdmission {
                completed: vec![10],
                completed_any: vec![11, 12],
                active: vec![13],
                closed: vec![14],
            },
            base: Layout::default(),
            phases: vec![(vec![15, 16], Layout::default())],
        });
        assert_eq!(catalog.town_history_quests().collect::<BTreeSet<_>>(), BTreeSet::from([10, 11, 12, 14, 15, 16]));
    }

    #[test]
    fn public_town_phase_requires_a_shared_map_and_current_admission() {
        let word = |text: &str| Token { kind: 6, value: 0, text: Some(text.into()) };
        let tag = |text: &str| Token { kind: 3, value: 0, text: Some(text.into()) };
        let number = |value| Token { kind: 0, value, text: None };
        assert!(navigation::street_type(&[word("[normal]")]));
        assert!(navigation::street_type(&[word("[dungeon gate]"), number(2)]));
        assert!(!navigation::street_type(&[word("[gate]"), number(561), number(234)]));
        assert!(!navigation::street_type(&[word("[unknown]")]));
        let map = |to, max| {
            navigation::street_exits(&[
                tag("[type]"), word("[normal]"), tag("[player number]"), number(2), number(max),
                tag("[town movable area]"), number(10), number(196), number(90), number(142),
                number(38), number(to), tag("[/town movable area]"),
            ])
        };
        assert!(map(0, 1).is_none());
        let links = BTreeMap::from([
            ((38, 0), map(2, 8).unwrap()),
            ((38, 2), map(0, 8).unwrap()),
            ((38, 3), map(0, 8).unwrap()),
        ]);
        let mut catalog = Catalog::fixture();
        catalog.public_regions = navigation::public_streets(&links, catalog.seria_outdoor.iter());
        assert_eq!(catalog.public_regions, BTreeSet::from([(38, 0), (38, 2)]));
        // 以双向连接的副本入口验证合成的等级、任务开闭和地图切换。
        catalog.areas.insert((38, 2), Area {
            level: 10,
            quests: QuestAdmission { active: vec![1], closed: vec![3], ..Default::default() },
            base: Layout::default(),
            phases: vec![(vec![2], Layout { phase: 1, ..Default::default() })],
        });
        let phase = |level, completed: &[u32], active: &[u32]| {
            catalog.public_town_phase((38, 2), level, completed, active)
        };
        assert_eq!(phase(9, &[], &[1]), None);
        assert_eq!(phase(10, &[], &[]), None);
        assert_eq!(phase(10, &[], &[1]), Some(0));
        assert_eq!(phase(10, &[2], &[1]), Some(1));
        assert_eq!(phase(10, &[2, 3], &[1]), None);
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
    fn v50_town_admission_does_not_require_the_merchant_lists() -> Result<()> {
        let source = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&source)?;
        let towns = archive.read_list("list/town.lst")?;
        let npcs = archive.read_list("list/npc.lst")?;
        let empty = BTreeMap::new();
        let no_shops = Catalog::from_lists(&mut archive, &towns, &npcs, &empty)?;
        assert!(no_shops.has_quest_npc((38, 1), 1, &[], &[3145], 2));
        assert!(!no_shops.has_quest_npc((38, 0), 1, &[], &[3145], 2));
        assert!(no_shops.shelves.is_empty());
        let streets = Catalog::from_lists(&mut archive, &towns, &empty, &empty)?;
        assert!(streets.seria_outdoor.is_some());
        assert_eq!(streets.seria_outdoor, no_shops.seria_outdoor);
        assert_eq!(streets.seria_warps, no_shops.seria_warps);
        assert!(streets.has_region((38, 2)));
        assert!(!streets.has_region((u32::MAX, 2)));
        assert!(!streets.has_quest_npc((38, 1), 1, &[], &[3145], 2));
        assert!(streets.reinforcement.is_empty());
        assert!(streets.shelves.is_empty());
        Ok(())
    }

    #[test]
    fn shelf_follows_active_area_quests_and_visible_phase() {
        let layout = |shop| Layout {
            phase: 0,
            airship: None,
            shops: [shop].into(),
            npcs: NpcPositions::new(),
            story_npcs: NpcPositions::new(),
        };
        let area = |active| Area {
            level: 10,
            quests: QuestAdmission {
                completed: vec![1],
                active,
                closed: vec![4],
                ..Default::default()
            },
            base: layout(11),
            phases: vec![(vec![5], layout(12))],
        };
        let mut catalog = Catalog::default();
        catalog.areas.insert((7, 1), area(vec![2, 3]));
        catalog.areas.insert((7, 2), area(vec![]));
        catalog.shelves.insert(
            11,
            Shelf {
                npc: 20,
                products: [(None, 30), (Some(6), 31)].into(),
            },
        );

        let region = (7, 1);
        let shelf = catalog.shelf(region, 10, &[1], &[3], 20, 11).unwrap();
        assert!(shelf.sells(7, 30));
        assert!(shelf.sells(6, 31));
        assert!(!shelf.sells(7, 31));
        assert!(catalog.shelf((7, 2), 10, &[1], &[], 20, 11).is_some());
        assert!(catalog.shelf(region, 10, &[1], &[], 20, 11).is_none());
        assert!(catalog.shelf(region, 10, &[1], &[8], 20, 11).is_none());
        assert!(catalog.shelf(region, 10, &[], &[2], 20, 11).is_none());
        assert!(catalog.shelf(region, 10, &[1, 4], &[2], 20, 11).is_none());
        assert!(catalog.shelf(region, 10, &[1, 5], &[2], 20, 11).is_none());
        assert!(catalog.shelf(region, 9, &[1], &[2], 20, 11).is_none());
        assert!(catalog.shelf(region, 10, &[1], &[2], 21, 11).is_none());
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
    fn v50_seria_room_import_places_quest_npc() {
        let source = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&source).unwrap();
        let catalog = Catalog::load(&mut archive).unwrap();
        assert!(catalog.has_quest_npc((38, 1), 1, &[], &[3145], 2));
        assert!(!catalog.has_quest_npc((38, 0), 1, &[], &[3145], 2));
        assert!(catalog.has_quest_npc((38, 0), 1, &[], &[3145], 1));
        assert!(!catalog.has_quest_npc((38, 1), 1, &[], &[3145], 400001082));
        let starting = town_maps(&mut archive, 38, 1, &[], &[3145]).unwrap();
        let room = starting.iter().find(|map| map.area == 1).unwrap();
        assert!(room.npc_positions.contains_key(&2));
        assert!(!room.npcs.contains(&400001082));
        let gate = starting.iter().find(|map| map.area == 2).unwrap();
        assert_eq!(gate.dungeon_exits, [[1, 193, 80, 160]]);
        assert_eq!(gate.exits, [[1040, 157, 90, 185, 38, 0]]);
        assert_eq!(catalog.public_town_phase((38, 2), 1, &[], &[]), Some(0));
        assert_eq!(catalog.public_town_phase((38, 1), 1, &[], &[]), None);
        assert_eq!(catalog.public_town_phase((38, 3), 1, &[], &[]), None);
        assert_eq!(catalog.seria_outdoor, Some(TownSpawn { town: 38, area: 0, x: 622, y: 196 }));
        assert!(!catalog.seria_warps.contains_key(&38));
        assert_eq!(catalog.seria_warps[&60], TownSpawn { town: 60, area: 1, x: 1275, y: 168 });
        let coast = town_maps(&mut archive, 40, 21, &[3156], &[]).unwrap();
        let street = coast.iter().find(|map| map.area == 0).unwrap();
        assert!(street.exits.contains(&[473, 127, 100, 30, 38, 1]));
        assert!(!street.walkable.contains(&[2301, 244, 150, 100]));
        let coast = town_maps(&mut archive, 40, 21, &[3156, 3161], &[]).unwrap();
        let street = coast.iter().find(|map| map.area == 0).unwrap();
        assert!(street.walkable.contains(&[2301, 244, 150, 100]));
        for (completed, y) in [(&[3195][..], 253), (&[3195, 12151][..], 256)] {
            let coast = town_maps(&mut archive, 40, 110, completed, &[]).unwrap();
            let gate = coast.iter().find(|map| map.area == 4).unwrap();
            assert_eq!(gate.dungeon_exits, [[1090, y, 30, 180]]);
        }
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
    fn v50_quest_npc_regions_follow_town_branches_and_phases() {
        let source = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&source).unwrap();
        let catalog = Catalog::load(&mut archive).unwrap();
        assert!(!catalog.has_quest_npc((60, 1), 86, &[], &[6202], 8002));
        for branch in [6201, 6212] {
            assert!(catalog.quest_npc_regions(8002, 86, &[branch], &[6202]).any(|r| r == (60, 1)));
            assert!(catalog.quest_npc_positions((60, 1), 8002, 86, &[branch], &[6202]).any(|p| p == [1830, 175]));
        }
        for branch in [12353, 12363] {
            assert!(!catalog.allows_region((92, 0), 96, &[branch], &[]));
            assert!(catalog.quest_npc_positions((92, 0), 100000601, 97, &[branch], &[]).any(|p| p == [1482, 166]));
        }
        assert!(!catalog.has_quest_npc((80, 0), 100, &[12124], &[12884], 100000664));
        for phase in [12384, 12394] {
            assert!(catalog.quest_npc_positions((80, 0), 100000664, 100, &[12124, phase], &[12884]).any(|p| p == [1074, 157]));
        }
        assert!(catalog.has_quest_npc((157, 0), 110, &[21006], &[21015], 100001762));
        assert!(!catalog.has_npc((157, 0), 110, &[21006], 100001762));
        assert!(catalog.has_quest_npc((182, 0), 110, &[21271], &[21274], 100002029));
        assert!(!catalog.has_quest_npc((182, 0), 110, &[], &[21274], 100002029));
        for (town, area, level, start, previous, finish, npc) in [
            (194, 51, 75, 22156, 22158, 22159, 100002241),
            (194, 53, 75, 22164, 22166, 22167, 100002335),
            (194, 54, 75, 22168, 22170, 22171, 100002336),
            (195, 51, 100, 22417, 22419, 22420, 100002337),
            (195, 52, 100, 22421, 22423, 22424, 100002338),
            (195, 53, 100, 22425, 22427, 22428, 100002339),
            (195, 54, 100, 22429, 22431, 22432, 100002340),
        ] {
            let region = (town, area);
            assert!(catalog.has_quest_npc(region, level, &[start, previous], &[finish], npc));
            assert!(!catalog.allows_region(region, level, &[start, previous], &[]));
            assert!(!catalog.allows_region(region, level, &[start, previous, finish], &[finish]));
        }
        let completed = [12124, 12384, 12411, 12881, 12422];
        for (history, open) in [(&completed[..4], true), (&completed[..], false)] {
            let town = town_maps(&mut archive, 80, 110, history, &[]).unwrap();
            let road = town.iter().find(|map| map.area == 0).unwrap();
            assert_eq!(road.exits.iter().any(|r| r[4..] == [97, 0]), open);
            assert!(road.exits.iter().any(|r| r[4..] == [143, 1]));
        }
    }

    #[test]
    fn crafting_npcs_follow_area_quests_and_phases() {
        let region = (1, 2);
        let layout = |phase, npcs: &[u32]| Layout {
            phase,
            airship: None,
            shops: BTreeSet::new(),
            npcs: npcs
                .iter()
                .map(|&id| (id, BTreeSet::from([[1, 2]])))
                .collect(),
            story_npcs: BTreeMap::new(),
        };
        let area = Area {
            level: 10,
            quests: QuestAdmission {
                completed: vec![1],
                completed_any: vec![2, 3],
                active: vec![4, 5],
                closed: vec![6],
            },
            base: layout(0, &[11, 13]),
            phases: vec![(vec![7], layout(1, &[12, 14, 15]))],
        };
        let catalog = Catalog {
            areas: BTreeMap::from([(region, area)]),
            public_regions: BTreeSet::from([region]),
            reinforcement: BTreeSet::from([11]),
            amplification: BTreeSet::from([12]),
            forging: BTreeSet::from([13]),
            inheritance: BTreeSet::from([14]),
            gear_upgrade: BTreeSet::from([15]),
            disassembly: BTreeSet::from([11, 12]),
            clear_disassembly: true,
            ..Catalog::default()
        };
        let offers = |level, completed: &[u32], active: &[u32]| {
            [
                catalog.offers_enhancement(region, level, completed, active, false),
                catalog.offers_enhancement(region, level, completed, active, true),
                catalog.offers_forging(region, level, completed, active),
                catalog.offers_inheritance(region, level, completed, active),
                catalog.offers_gear_upgrade(region, level, completed, active),
            ]
        };
        assert_eq!(catalog.public_town_phase(region, 10, &[1, 2], &[4]), Some(0));
        assert_eq!(catalog.public_town_phase(region, 10, &[1, 3, 7], &[5]), Some(1));
        assert_eq!(catalog.public_town_phase(region, 10, &[1, 3, 7], &[]), None);
        assert_eq!(offers(10, &[1, 2], &[4]), [true, false, true, false, false]);
        assert_eq!(
            offers(10, &[1, 3, 7], &[5]),
            [false, true, false, true, true]
        );
        assert_eq!(offers(10, &[1, 2], &[]), [false; 5]);
        assert_eq!(offers(10, &[1, 3, 7], &[8]), [false; 5]);
        assert_eq!(offers(9, &[1, 2], &[4]), [false; 5]);
        assert_eq!(offers(10, &[2], &[4]), [false; 5]);
        assert_eq!(offers(10, &[1], &[4]), [false; 5]);
        assert_eq!(offers(10, &[1, 3, 6, 7], &[5]), [false; 5]);
        assert!(catalog.offers_town_disassembly(region, 10, &[1, 2], &[4], 11));
        assert!(!catalog.offers_town_disassembly(region, 10, &[1, 2], &[4], 12));
        assert!(!catalog.offers_town_disassembly(region, 10, &[1, 2], &[4], 13));
        assert!(catalog.offers_town_disassembly(region, 10, &[1, 3, 7], &[5], 12));
        assert!(!catalog.offers_town_disassembly(region, 10, &[1, 3, 7], &[], 12));
        assert!(!catalog.offers_town_disassembly(region, 9, &[1, 3, 7], &[5], 12));
        assert!(!catalog.offers_town_disassembly(region, 10, &[1, 3, 6, 7], &[5], 12));
        assert!(!catalog.offers_town_disassembly(region, 10, &[1, 2], &[4], 1000));
        assert!(catalog.offers_clear_disassembly(1000));
        assert!(!catalog.offers_clear_disassembly(11));
    }
}
