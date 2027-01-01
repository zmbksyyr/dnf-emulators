use super::{
    BagPage, ClientEquipment, DimensionalBook, EquipmentCreation, EquipmentSale, INITIAL_WAREHOUSE_CAPACITY, ItemCatalog,
    FixedEnhancementTicket, ItemDefinition, RepairPrice, UniqueAvatarSet, WarehouseTicket, jade::JadePools,
};
use crate::pvf::{Archive, Token, tokens::{resource_path, sections, integer, text}};
use anyhow::{Context, Result, ensure};
use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet};
use std::sync::Arc;

mod dimensional;
mod enchant;
mod sockets;
mod equipment;
mod gems;
mod stackables;

#[derive(Debug, Default)]
pub struct EquipmentImport {
    pub ordinary: usize,
    pub fusion_stones: usize,
    pub titles: usize,
    pub avatars: usize,
    pub pets: usize,
    pub pet_equipment: usize,
    pub talismans: usize,
    pub jades: usize,
    pub medals: usize,
    pub charms: usize,
}

#[derive(Debug, Default, PartialEq, Eq)]
struct Jobs {
    labels: HashMap<String, u8>,
    ordinary_level_limit: BTreeSet<u8>,
    weapon_skills: BTreeMap<(u8, u8, i32), Option<u16>>,
    offhand_weapons: BTreeMap<(u8, u8), BTreeSet<i32>>,
}

impl Jobs {
    fn load(archive: &mut Archive) -> Result<Self> {
        let mut jobs = Self::default();
        for (id, path) in archive.read_list("list/character.lst")? {
            let job = u8::try_from(id).context("PVF 角色编号超出范围")?;
            let path = resource_path("character", &path);
            let tokens = archive.read_tokens(&path)?;
            let mut grow = None;
            let mut label = None;
            let mut check_limit = true;
            let mut offhand_enabled = BTreeSet::new();
            let mut offhand_subtypes = BTreeMap::new();
            for (tag, values) in sections(&tokens) {
                if let Some(branch) = tag
                    .strip_prefix("[growtype ")
                    .and_then(|value| value.strip_suffix(']'))
                    .and_then(|value| value.parse::<u8>().ok())
                {
                    grow = branch.checked_sub(1);
                } else {
                    match tag {
                        "[job]" => label = text(values.first(), 6).map(str::to_ascii_lowercase),
                        "[check accountitem]" => {
                            check_limit = integer(values.first()).unwrap_or(1) == 1;
                        }
                        "[support weapon use]" => {
                            if let Some(grow) = grow {
                                offhand_enabled.insert(grow);
                            }
                        }
                        "[support weapon sub type]" => {
                            if let Some(grow) = grow {
                                let subtypes = values.iter()
                                    .map(|token| integer(Some(token)))
                                    .collect::<Option<BTreeSet<_>>>();
                                if let Some(subtypes) = subtypes {
                                    offhand_subtypes.insert(grow, subtypes);
                                }
                            }
                        }
                        "[usable weapon sub type]" => {
                            let Some(grow) = grow else { continue };
                            for pair in values.as_chunks::<2>().0 {
                                let Some(subtype) = integer(pair.first()) else {
                                    break;
                                };
                                let Some(skill) = integer(pair.get(1)) else {
                                    break;
                                };
                                // Keep the first declaration, including -1 (no skill).
                                let skill = if skill < 0 {
                                    None
                                } else {
                                    Some(u16::try_from(skill)?)
                                };
                                jobs.weapon_skills
                                    .entry((job, grow, subtype))
                                    .or_insert(skill);
                            }
                        }
                        _ => {}
                    }
                }
            }
            if let Some(label) = label {
                jobs.labels.insert(label, job);
            }
            if check_limit {
                jobs.ordinary_level_limit.insert(job);
            }
            for (grow, subtypes) in offhand_subtypes {
                if offhand_enabled.contains(&grow) {
                    jobs.offhand_weapons.insert((job, grow), subtypes);
                }
            }
        }
        ensure!(!jobs.labels.is_empty(), "PVF 角色职业表为空");
        Ok(jobs)
    }
}

#[derive(Clone, Debug, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub(super) struct WearRequirements {
    #[serde(skip)]
    jobs: Arc<Jobs>,
    allowed_jobs: Option<Vec<u8>>,
    grows: Vec<u8>,
    skills: Vec<(u8, u16)>,
    weapon_subtype: Option<i32>,
    maximum_level: Option<u8>,
    ordinary: bool,
    pub(super) pet_level: u8,
    pub(super) fusion_part: Option<u8>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub(super) magic_seal: bool,
    #[serde(default)]
    pub(super) unique_avatar_set: Option<UniqueAvatarSet>,
}

impl std::hash::Hash for WearRequirements {
    fn hash<H: std::hash::Hasher>(&self, state: &mut H) {
        // The job catalog is common to all requirements in this import.
        (&self.allowed_jobs, &self.grows, &self.skills, self.weapon_subtype,
         self.maximum_level, self.ordinary, self.pet_level, self.fusion_part,
         self.magic_seal, self.unique_avatar_set).hash(state);
    }
}

pub(super) fn restore_jobs(archive: &mut Archive, rules: &mut [WearRequirements]) -> Result<()> {
    let jobs = Arc::new(Jobs::load(archive)?);
    for rule in rules {
        rule.jobs = jobs.clone();
    }
    Ok(())
}

impl WearRequirements {
    pub(super) fn same_weapon_category(&self, other: &Self) -> bool {
        self.weapon_subtype == other.weapon_subtype && self.weapon_subtype.is_some()
            && self.allowed_jobs.as_ref().and_then(|jobs| jobs.iter().min())
                == other.allowed_jobs.as_ref().and_then(|jobs| jobs.iter().min())
    }

    pub(super) fn fits_offhand(&self) -> bool {
        self.fusion_part.is_none() && self.weapon_subtype.is_some_and(|subtype| {
            self.jobs.offhand_weapons.values().any(|subtypes| subtypes.contains(&subtype))
        })
    }

    pub(super) fn allows_offhand(&self, job: u8, grow: u8) -> bool {
        self.fusion_part.is_none() && self.weapon_subtype.is_some_and(|subtype| {
            self.jobs.offhand_weapons.get(&(job, grow)).is_some_and(|subtypes| subtypes.contains(&subtype))
        })
    }

    pub(super) fn allows(
        &self,
        level: u8,
        job: u8,
        grow: u8,
        has_skill: impl Fn(u16) -> bool,
    ) -> bool {
        self.fusion_part.is_none() && self.allowed_jobs
            .as_ref()
            .is_none_or(|jobs| jobs.contains(&job))
            && (self.grows.is_empty() || self.grows.contains(&grow))
            && (!self.ordinary || self.jobs.ordinary_level_limit.contains(&job))
                .then_some(self.maximum_level)
                .flatten()
                .is_none_or(|maximum| level <= maximum)
            && self
                .skills
                .iter()
                .filter(|(owner, _)| *owner == job)
                .all(|(_, skill)| has_skill(*skill))
            && self
                .weapon_subtype
                .and_then(|subtype| self.jobs.weapon_skills.get(&(job, grow, subtype)))
                .is_none_or(|skill| skill.is_none_or(has_skill))
    }
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum Category {
    Ordinary,
    FusionStone,
    Title,
    Avatar,
    Pet,
    Artifact,
    Talisman,
    Jade,
    Medal,
    Charm,
}

fn slot(kind: &str) -> Option<(Category, u8)> {
    use Category::*;
    Some(match kind {
        "[weapon]" => (Ordinary, 0),
        "[title name]" => (Title, 1),
        "[coat]" => (Ordinary, 2),
        "[shoulder]" => (Ordinary, 3),
        "[pants]" => (Ordinary, 4),
        "[shoes]" => (Ordinary, 5),
        "[waist]" => (Ordinary, 6),
        "[amulet]" => (Ordinary, 7),
        "[wrist]" => (Ordinary, 8),
        "[ring]" => (Ordinary, 9),
        "[support]" => (Ordinary, 10),
        "[magic stone]" => (Ordinary, 11),
        "[earring]" => (Ordinary, 13),
        "[hat avatar]" => (Avatar, 0),
        "[hair avatar]" => (Avatar, 1),
        "[face avatar]" => (Avatar, 2),
        "[coat avatar]" => (Avatar, 3),
        "[pants avatar]" => (Avatar, 4),
        "[shoes avatar]" => (Avatar, 5),
        "[breast avatar]" => (Avatar, 6),
        "[waist avatar]" => (Avatar, 7),
        "[skin avatar]" => (Avatar, 8),
        "[aurora avatar]" => (Avatar, 9),
        "[weapon avatar]" => (Avatar, 10),
        "[aura skin avatar]" => (Avatar, 11),
        "[creature]" => (Pet, 26),
        "[artifact red]" => (Artifact, 27),
        "[artifact blue]" => (Artifact, 28),
        "[artifact green]" => (Artifact, 29),
        "[talisman]" => (Talisman, 34),
        "[odd]" => (Jade, 37),
        "[flag]" => (Medal, 32),
        "[charm]" => (Charm, 31),
        _ => return None,
    })
}

type FameTables = BTreeMap<String, BTreeMap<i32, i32>>;

fn fame_tables(tokens: &[Token]) -> FameTables {
    let mut tables = FameTables::new();
    let mut name = None;
    let mut inside = false;
    for (tag, fields) in sections(tokens) {
        match (tag, fields) {
            ("[info]", _) => inside = true,
            ("[/info]", _) => {
                inside = false;
                name = None;
            }
            ("[type]", [label]) if inside => name = text(Some(label), 6),
            ("[table]", rows) if inside => {
                let (pairs, remaining) = rows.as_chunks::<2>();
                if let Some(name) = name
                    && remaining.is_empty()
                {
                    tables.insert(name.to_ascii_lowercase(), pairs.iter().filter_map(|[key, value]| {
                        Some((integer(Some(key))?, integer(Some(value))?))
                    }).collect());
                }
            }
            _ => (),
        }
    }
    tables
}

impl ItemCatalog {
    pub fn merge_from_pvf(&mut self, archive: &mut Archive) -> Result<EquipmentImport> {
        let jobs = Arc::new(Jobs::load(archive)?);
        let equipment_sockets = sockets::equipment(archive)?;
        let jade_pools = JadePools::load(archive)?;
        let price_table = archive
            .read_tokens("equipment/pricetable.tbl")
            .unwrap_or_default();
        let repair_rate = sections(&price_table)
            .find(|(tag, _)| *tag == "[repair cost]")
            .and_then(|(_, values)| match values {
                [token] if token.kind == 2 => Some(f32::from_bits(token.value as u32)),
                _ => None,
            })
            .filter(|rate| *rate > 0.0 && *rate <= 1.0);
        let sale_rate = sections(&price_table)
            .find(|(tag, _)| *tag == "[rate]")
            .and_then(|(_, values)| integer(values.first()))
            .filter(|rate| *rate > 0);
        let fame_tokens = if archive.contains("etc/famevalueinfo.etc")? {
            archive.read_tokens("etc/famevalueinfo.etc")?
        } else {
            Vec::new()
        };
        let fame = fame_tables(&fame_tokens);
        self.2 = super::growth::Curves::load(archive, &fame_tokens)?;
        let equipment_names = archive
            .read_list("list/n_string.lst")
            .ok()
            .and_then(|registry| registry.get(&3).cloned())
            .and_then(|path| archive.read_text(&path).ok())
            .unwrap_or_default();
        let names = equipment_names
            .lines()
            .filter(|line| !line.starts_with("//"))
            .filter_map(|line| line.split_once('>'))
            .map(|(key, value)| (key.trim().trim_start_matches('\u{feff}'), value.trim()))
            .filter(|(key, value)| !key.is_empty() && !value.is_empty() && key != value)
            .collect();
        let configured: BTreeSet<_> = self
            .0
            .values()
            .filter_map(|item| {
                item.client_material
                    .or(item.client_equipment.map(|gear| gear.template))
            })
            .collect();
        let entries = archive.load_list("list/equipment.lst")?;
        let mut ids = HashMap::<String, Vec<u32>>::with_capacity(entries.len());
        for (&id, path) in entries.iter() {
            let Ok(id) = u32::try_from(id) else { continue };
            if id > 1 && !configured.contains(&id) && !self.0.contains_key(&id) {
                let path = resource_path("equipment", path);
                let path = if path.is_ascii() { path } else { path.to_lowercase() };
                ids.entry(path).or_default().push(id);
            }
        }
        let mut flags = BTreeSet::new();
        for path in archive.members_in("equipment/character/common/flag", ".equ")? {
            if let Some(id) = member_id(&path, ".equ")
                && !entries.contains_key(&(id as i32))
                && !configured.contains(&id)
                && !self.0.contains_key(&id)
                && flags.insert(id)
            {
                let aliases = ids.entry(path).or_default();
                aliases.insert(aliases.partition_point(|&old| old < id), id);
            }
        }
        drop(entries);
        // Keep only imported definitions across scripts. A leaf's tokens and parsed
        // fields can be released as soon as all IDs that name it have been built.
        let mut sources = HashMap::new();
        let mut summary = EquipmentImport::default();
        let mut wear_rules = HashSet::<Arc<WearRequirements>>::new();
        archive.visit_paths(ids.keys(), |archive, path, tokens| {
            let root = equipment::Fields::parse(&tokens);
            // 普通生成权重属于被登记的 EQU 本身。无法构造实例的候选仍占用原来的抽取区间。
            self.4.extend(ids[path].iter().filter_map(|&id| root.creation(id))
                .filter(|row| !flags.contains(&row.template)));
            equipment::load_imports(archive, &root, &mut sources)?;
            let Some(chain) = equipment::layers(&root, &sources) else {
                return Ok(());
            };
            for &id in &ids[path] {
                let Some((category, item)) = equipment::definition(
                    id,
                    &chain,
                    &sources,
                    &jobs,
                    &mut wear_rules,
                    jade_pools.as_ref(),
                    &names,
                    repair_rate,
                    sale_rate,
                    &fame,
                    &self.2,
                ) else {
                    continue;
                };
                self.0.insert(item.template, item);
                match category {
                    Category::Ordinary => summary.ordinary += 1,
                    Category::FusionStone => summary.fusion_stones += 1,
                    Category::Title => summary.titles += 1,
                    Category::Avatar => summary.avatars += 1,
                    Category::Pet => summary.pets += 1,
                    Category::Artifact => summary.pet_equipment += 1,
                    Category::Talisman => summary.talismans += 1,
                    Category::Jade => summary.jades += 1,
                    Category::Medal => summary.medals += 1,
                    Category::Charm => summary.charms += 1,
                }
            }
            Ok(())
        })?;
        // 只认本次原生装配完成的装备，后追加的调试模板不能补成可抽取实例。
        for row in &mut self.4 {
            row.plain &= self.0.get(&row.template).is_some_and(|item| {
                item.ordinary_shop_equipment()
                    && item.client_equipment.is_some_and(|gear| gear.template == row.template)
            });
        }
        self.4.sort_unstable_by_key(|row| (row.rarity, row.grade, row.template));
        self.4.dedup_by_key(|row| (row.rarity, row.grade, row.template));
        drop(ids);
        drop(sources);
        drop(wear_rules);
        drop(names);
        drop(equipment_names);
        self.merge_runes(archive, &jobs, &configured)?;
        for item in self.0.values_mut().filter(|item| !configured.contains(&item.template)) {
            if let Some(colors) = item.equipment_slot.and_then(|slot| equipment_sockets.get(&slot))
                && let Some(equipment) = item.client_equipment
                && equipment.avatar_ability.is_none() && !equipment.creature {
                item.socket_colors.clone_from(colors);
            }
        }
        self.merge_stackables(archive, &configured, &jobs, &fame)?;
        self.merge_guardian_gems(archive, &configured)?;
        Ok(summary)
    }

}

fn member_id(path: &str, extension: &str) -> Option<u32> {
    let id = path
        .rsplit_once('/')?
        .1
        .strip_suffix(extension)?
        .parse()
        .ok()?;
    (1 < id && id <= i32::MAX as u32).then_some(id)
}

fn permanent_period(period: Option<&[Token]>) -> bool {
    matches!(period, None | Some([Token { kind: 0, value: 0, .. }]))
}

fn allows_town_use(places: &[Token]) -> bool {
    let mut town = false;
    for place in places {
        match text(Some(place), 6) {
            Some("[all]" | "[village]") => town = true,
            Some("[seria room]" | "[dungeon]" | "[dont use assult]") => (),
            _ => return false,
        }
    }
    town
}

fn blocks_discard(tag: &str, values: &[Token]) -> bool {
    if matches!(
        tag,
        "[not drop]" | "[not delete]" | "[no drop]" | "[no discard]"
    ) {
        return values.is_empty() || integer(values.first()) != Some(0);
    }
    tag == "[impossible contents]"
        && values.iter().any(|token| {
            text(Some(token), 6).is_some_and(|value| {
                let value = value.trim_matches(['[', ']']).to_ascii_lowercase();
                matches!(
                    value.as_str(),
                    "drop" | "discard" | "delete" | "item delete"
                )
            })
        })
}

fn special_shop_cost(tag: &str) -> bool {
    matches!(
        tag,
        "[need material]"
            | "[purchase limit]"
            | "[daily purchase limit]"
            | "[reset daily purchase item]"
            | "[coin price]"
            | "[cera price]"
            | "[dungeon and life]"
            | "[trade limit]"
            | "[purchase requirements]"
    )
}

fn warehouse_attach_allowed(values: &[Token]) -> bool {
    match values {
        [] => true,
        [token] => matches!(text(Some(token), 6), Some("[free]" | "[account]")),
        _ => false,
    }
}

fn blocks_warehouse(tag: &str, values: &[Token], account: bool) -> bool {
    tag == "[dungeon and life]"
        || (account && matches!(tag, "[trade limit]" | "[trade limit max]"))
        || tag == "[impossible contents]"
            && values.iter().any(|token| {
                text(Some(token), 6).is_some_and(|value| {
                    let value = value.trim_matches(['[', ']']);
                    value.eq_ignore_ascii_case("charac cargo")
                        || (account && value.eq_ignore_ascii_case("account cargo"))
                })
            })
}
