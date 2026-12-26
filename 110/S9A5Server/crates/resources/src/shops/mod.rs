use crate::{
    pvf::tokens::{resource_path, sections},
    pvf::{Archive, Token},
    towns::{QuestAdmission, map_path},
};
use anyhow::Result;
use std::collections::{BTreeMap, BTreeSet};

mod navigation;
pub use navigation::{TownMap, town_maps};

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
    shelves: BTreeMap<u32, Shelf>,
    reinforcement: BTreeSet<u32>,
    amplification: BTreeSet<u32>,
    inheritance: BTreeSet<u32>,
    forging: BTreeSet<u32>,
    gear_growth: BTreeSet<u32>,
    gear_upgrade: BTreeSet<u32>,
}

struct Area {
    level: u8,
    quests: QuestAdmission,
    base: Layout,
    phases: Vec<(Vec<u32>, Layout)>,
}

struct Layout {
    shops: BTreeSet<u32>,
    npcs: BTreeSet<u32>,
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
    level: u8,
    quests: QuestAdmission,
    maps: Vec<String>,
    phases: Option<Vec<(usize, Vec<u32>)>>,
}

impl Catalog {
    pub fn load(archive: &mut Archive) -> Result<Self> {
        for path in ["list/town.lst", "list/npc.lst", "list/itemshop.lst"] {
            if !archive.contains(path)? {
                return Ok(Self::default());
            }
        }
        let towns = archive.read_list("list/town.lst")?;
        let npcs = archive.read_list("list/npc.lst")?;
        let shops = archive.read_list("list/itemshop.lst")?;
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
        let mut placed = BTreeMap::new();
        let mut seria_rooms = Vec::new();
        visit(archive, map_paths, |path, tokens| {
            if fields(tokens, "[import script]")
                .flatten()
                .filter_map(word)
                .any(|import| map_path(import) == SERIA_ROOM_IMPORT)
            {
                seria_rooms.push(path.to_owned());
            }
            placed.insert(path.to_owned(), placed_npcs(tokens));
        })?;
        if !seria_rooms.is_empty() {
            // The client chooses a Seria room variant. Only NPCs common to the variants are guaranteed.
            let mut shared = None::<BTreeSet<u32>>;
            let variants = SERIA_ROOM_VARIANTS.into_iter().map(str::to_owned).collect();
            visit(archive, variants, |_, tokens| {
                let visible = placed_npcs(tokens);
                if let Some(shared) = &mut shared {
                    shared.retain(|npc| visible.contains(npc));
                } else {
                    shared = Some(visible);
                }
            })?;
            if let Some(shared) = shared {
                for path in seria_rooms {
                    placed.entry(path).or_default().extend(shared.iter().copied());
                }
            }
        }
        let present: BTreeSet<_> = placed
            .values()
            .flat_map(|npcs| npcs.iter().copied())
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
                shops: links
                    .iter()
                    .filter_map(|(&shop, merchants)| {
                        (shelves.contains_key(&shop)
                            && actors.is_some_and(|actors| !actors.is_disjoint(merchants)))
                        .then_some(shop)
                    })
                    .collect(),
                npcs: actors
                    .into_iter()
                    .flatten()
                    .filter(|id| static_npcs.contains(*id))
                    .copied()
                    .collect(),
            }
        };
        let mut areas = BTreeMap::new();
        for entry in resources {
            let mut base = layout(&entry.maps[0]);
            let mut phases = Vec::new();
            if let Some(rules) = entry.phases {
                for (index, quests) in rules {
                    if let Some(map) = entry.maps.get(index + 1) {
                        phases.push((quests, layout(map)));
                    }
                }
            } else {
                for map in &entry.maps[1..] {
                    let variant = layout(map);
                    base.shops.retain(|shop| variant.shops.contains(shop));
                    base.npcs.retain(|npc| variant.npcs.contains(npc));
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
        Ok(Self { areas, shelves, reinforcement, amplification, inheritance, forging,
            gear_growth, gear_upgrade })
    }

    pub fn has_shop(&self, shop: u32) -> bool {
        self.shelves.contains_key(&shop)
    }

    pub fn shelf(
        &self,
        location: (u32, u32),
        level: u8,
        completed: &[u32],
        npc: u32,
        shop: u32,
    ) -> Option<&Shelf> {
        let area = self.areas.get(&location)?;
        let visible = area.layout(level, completed, &[])?;
        let shelf = self.shelves.get(&shop)?;
        (shelf.npc == npc && visible.shops.contains(&shop)).then_some(shelf)
    }

    pub fn has_npc(&self, location: (u32, u32), level: u8, completed: &[u32], npc: u32) -> bool {
        self.has_quest_npc(location, level, completed, &[], npc)
    }

    pub fn has_quest_npc(
        &self, location: (u32, u32), level: u8, completed: &[u32], active: &[u32], npc: u32,
    ) -> bool {
        self.areas
            .get(&location)
            .and_then(|area| area.layout(level, completed, active))
            .is_some_and(|layout| layout.npcs.contains(&npc))
    }

    pub fn has_region(&self, location: (u32, u32)) -> bool {
        self.areas.contains_key(&location)
    }

    pub fn allows_region(&self, location: (u32, u32), level: u8, completed: &[u32], active: &[u32]) -> bool {
        self.areas.get(&location).and_then(|area| area.layout(level, completed, active)).is_some()
    }

    pub fn offers_enhancement(&self, location: (u32, u32), level: u8, completed: &[u32], amplify: bool) -> bool {
        let npcs = if amplify { &self.amplification } else { &self.reinforcement };
        self.areas.get(&location).and_then(|area| area.layout(level, completed, &[]))
            .is_some_and(|layout| !layout.npcs.is_disjoint(npcs))
    }

    pub fn offers_forging(&self, location: (u32, u32), level: u8, completed: &[u32]) -> bool {
        self.areas.get(&location).and_then(|area| area.layout(level, completed, &[]))
            .is_some_and(|layout| !layout.npcs.is_disjoint(&self.forging))
    }

    pub fn offers_inheritance(&self, location: (u32, u32), level: u8, completed: &[u32]) -> bool {
        self.areas.get(&location).and_then(|area| area.layout(level, completed, &[]))
            .is_some_and(|layout| !layout.npcs.is_disjoint(&self.inheritance))
    }

    pub fn offers_gear_growth(&self, location: (u32, u32), level: u8, completed: &[u32]) -> bool {
        self.areas.get(&location).and_then(|area| area.layout(level, completed, &[]))
            .is_some_and(|layout| !layout.npcs.is_disjoint(&self.gear_growth))
    }

    pub fn offers_gear_upgrade(&self, location: (u32, u32), level: u8, completed: &[u32]) -> bool {
        self.areas.get(&location).and_then(|area| area.layout(level, completed, &[]))
            .is_some_and(|layout| !layout.npcs.is_disjoint(&self.gear_upgrade))
    }

    pub fn places_npc(&self, npc: u32) -> bool {
        self.areas.keys().any(|&location| self.places_npc_in(location, npc))
    }

    pub fn places_npc_in(&self, location: (u32, u32), npc: u32) -> bool {
        self.areas.get(&location).is_some_and(|area| {
            area.base.npcs.contains(&npc)
                || area
                    .phases
                    .iter()
                    .any(|(_, layout)| layout.npcs.contains(&npc))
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
                    } else if tag == "[level acc enter force level]" {
                        // The ordinary channel uses the normal requirements without level acceleration.
                        let [min, max] = values else { return None };
                        if u8::try_from(number(min)?).ok()? > u8::try_from(number(max)?).ok()? {
                            return None;
                        }
                    } else if !quests.read(&tag, values)? {
                        return None;
                    }
                }
            }
            let phases = phases.clone();
            Some(AreaResource {
                town,
                area,
                level,
                quests,
                maps,
                phases,
            })
        })
        .collect()
}

fn placed_npcs(tokens: &[Token]) -> BTreeSet<u32> {
    let mut visible = BTreeSet::new();
    for values in fields(tokens, "[npc]") {
        let Some(ids) = map_npcs(values) else {
            return BTreeSet::new();
        };
        visible.extend(ids);
    }
    visible
}

fn map_npcs(mut tokens: &[Token]) -> Option<BTreeSet<u32>> {
    let mut npcs = BTreeSet::new();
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
        if x >= 0 && y >= 0 && flags == 0 && !conditional {
            npcs.insert(id);
        }
        tokens = tail;
    }
    Some(npcs)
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
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
    fn v50_seria_room_import_places_quest_npc() {
        let source = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&source).unwrap();
        let catalog = Catalog::load(&mut archive).unwrap();
        assert!(catalog.has_quest_npc((38, 1), 1, &[], &[3145], 2));
        assert!(!catalog.has_quest_npc((38, 0), 1, &[], &[3145], 2));
        assert!(catalog.has_quest_npc((38, 0), 1, &[], &[3145], 1));
        assert!(!catalog.has_quest_npc((38, 1), 1, &[], &[3145], 400001082));
    }
}
