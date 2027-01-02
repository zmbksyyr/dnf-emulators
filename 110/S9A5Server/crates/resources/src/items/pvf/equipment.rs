use super::*;
use std::borrow::Cow;
use Field::*;

#[derive(Clone, Copy)]
enum Field {
    Name,
    AttachType,
    Icon,
    EquipmentType,
    AmalgamationPart,
    Durability,
    SubType,
    Rarity,
    Grade,
    MountingSlot,
    MinimumLevel,
    MaximumLevel,
    UsableJob,
    UsableGrowtype,
    RequiredJobSkill,
    CreatureSpecies,
    CreatureMinimumLevel,
    ItemCategory,
    AvatarFuncFilter,
    AvatarSelectAbility,
    AvatarTypeSelect,
    UniqueAvatarType,
    EffectPartSetIndex,
    EmblemSocketDefault,
    CreateRandomOption,
    FixedOptionLevel,
    Count,
}

#[derive(Default)]
pub(super) struct Fields<'a> {
    values: [Option<Cow<'a, [Token]>>; Field::Count as usize],
    pub(super) parent: Option<String>,
    unsupported: bool,
    discard_blocked: bool,
    personal_warehouse_blocked: bool,
    account_warehouse_blocked: bool,
    special_shop_cost: bool,
    repair: Vec<(&'static str, i32)>,
    fame: Option<i32>,
    kill_experience_bp: Option<u32>,
    fame_addition: Option<i32>,
    fame_table: Option<(String, i32)>,
    fame_excluded: bool,
    reinforcement_blocked: bool,
    forging_blocked: bool,
    dimensional_blocked: bool,
    dimensional_role_levels: Option<[u8; 2]>,
    reinforcement_discount: Option<f32>,
    amplification_discount: Option<f32>,
    enhancement_level_curve: bool,
    enchant_blocked: bool,
    inheritance_blocked: bool,
    pub(super) growth_parent: Option<String>,
    creation_rate: Option<u32>,
    special_creation: bool,
    random_option: Option<bool>,
    mail_equipment: bool,
}

fn lowercase(value: &str) -> Cow<'_, str> {
    if value.bytes().any(|b| b.is_ascii_uppercase()) {
        Cow::Owned(value.to_ascii_lowercase())
    } else {
        Cow::Borrowed(value)
    }
}

// 检查完整原始分段，避免解析后覆盖同名交易限制或丢失未支持的特殊声明。
fn permanent_free_mail(tokens: &[Token]) -> bool {
    let (mut free, mut ordinary, mut parsed) = (false, false, 0);
    let mut jobs_open = false;
    for (key, values) in sections(tokens) {
        parsed += 1 + values.len();
        let key = lowercase(key);
        if jobs_open {
            if key != "[/usable job]" || !values.is_empty() {
                return false;
            }
            jobs_open = false;
            continue;
        }
        match (key.as_ref(), values) {
            ("[attach type]", [mode]) if !free && text(Some(mode), 6) == Some("[free]") => {
                free = true;
            }
            ("[equipment type]", [kind, mode]) if !ordinary => {
                ordinary = text(Some(kind), 6).and_then(|kind| slot(&lowercase(kind)))
                    .is_some_and(|(category, _)| category == Category::Ordinary)
                    && matches!(integer(Some(mode)), Some(16 | 20 | 22));
                if !ordinary {
                    return false;
                }
            }
            ("[usable job]", values) if !values.is_empty()
                && values.iter().all(|value| text(Some(value), 6).is_some()) => {
                jobs_open = true;
            }
            ("[name]" | "[name2]" | "[explain]" | "[basic explain]" | "[explain detail]"
                | "[flavor text]" | "[grade]" | "[rarity]"
                | "[minimum level]" | "[maximum level]" | "[physical attack]" | "[add physical attack]"
                | "[magical attack]" | "[add magical attack]" | "[physical defense]" | "[add physical defense]"
                | "[magical defense]" | "[add magical defense]" | "[fame value]"
                | "[price]" | "[repair price]" | "[add repair price]" | "[value]" | "[add value]"
                | "[creation rate]" | "[equipment physical attack]" | "[equipment magical attack]"
                | "[add equipment physical attack]" | "[add equipment magical attack]"
                | "[equipment physical defense]" | "[add equipment physical defense]"
                | "[equipment magical defense]" | "[add equipment magical defense]"
                | "[separate attack]" | "[physical critical hit]" | "[magical critical hit]"
                | "[icon]" | "[field image]" | "[animation job]" | "[variation]" | "[layer variation]"
                | "[equipment ani script]" | "[sub type]" | "[move wav]" | "[durability]"
                | "[weight]" | "[item group name]" | "[cool time]", _) => (),
            // 包括父脚本、交易限制、绑定、期限、成长和其他尚未解释的字段。
            _ => return false,
        }
    }
    free && ordinary && !jobs_open && parsed == tokens.len()
}

impl<'a> Fields<'a> {
    pub(super) fn creation(&self, template: u32) -> Option<EquipmentCreation> {
        let weight = self.creation_rate.filter(|&weight| weight > 0)?;
        let field = |key: Field| self.values[key as usize].as_deref().unwrap_or_default();
        let kind = lowercase(text(field(EquipmentType).first(), 6)?);
        if slot(&kind)?.0 != Category::Ordinary {
            return None;
        }
        let ([grade], [rarity]) = (field(Grade), field(Rarity)) else { return None };
        let grade = u32::try_from(integer(Some(grade))?).ok()?;
        let rarity = u8::try_from(integer(Some(rarity))?).ok()?;
        let plain = !self.unsupported && !self.special_creation
            && matches!(field(AttachType), [mode] if text(Some(mode), 6) == Some("[free]"));
        (grade > 0).then_some(EquipmentCreation { template, grade, rarity, weight, plain })
    }

    pub(super) fn parse(tokens: &'a [Token]) -> Self {
        Self::parse_with(tokens, Cow::Borrowed)
    }

    // A leaf borrows the current script. Only imported parents survive the visitor.
    fn parse_with<'t>(tokens: &'t [Token], keep: impl Fn(&'t [Token]) -> Cow<'a, [Token]>) -> Self {
        let mut fields = Self {
            mail_equipment: permanent_free_mail(tokens),
            ..Self::default()
        };
        let mut block_tags: Vec<_> = tokens
            .iter()
            .filter_map(|token| text(Some(token), 3)?.strip_prefix("[/"))
            .collect();
        block_tags.sort_unstable();
        block_tags.dedup();
        let mut blocks = Vec::new();
        for (key, values) in sections(tokens) {
            let key = lowercase(key);
            let key = key.as_ref();
            fields.discard_blocked |= blocks_discard(key, values);
            fields.personal_warehouse_blocked |= blocks_warehouse(key, values, false);
            fields.account_warehouse_blocked |= blocks_warehouse(key, values, true);
            fields.special_shop_cost |= special_shop_cost(key);
            match key {
                "[level section ability]" | "[level linear ability]" => fields.enhancement_level_curve = true,
                "[impossible contents]" => {
                    for value in values.iter().filter_map(|token| text(Some(token), 6)) {
                        match value {
                            "upgrade" => fields.reinforcement_blocked = true,
                            "enchant upgrade" => fields.enchant_blocked = true,
                            "separate upgrade" => fields.forging_blocked = true,
                            "amplify upgrade" => fields.dimensional_blocked = true,
                            "succession" | "inherit" => (),
                            _ => continue,
                        }
                        fields.inheritance_blocked = true;
                    }
                }
                "[remodel group]" | "[rental type]" | "[usable period]"
                    if integer(values.first()).is_some_and(|value| value > 0) =>
                {
                    fields.inheritance_blocked = true;
                    fields.forging_blocked |= key == "[remodel group]";
                }
                "[expiration date]" if !values.is_empty() => fields.inheritance_blocked = true,
                "[limit upgradable level]" => match dimensional::role_levels(values) {
                    Some(levels) if fields.dimensional_role_levels.is_none() => fields.dimensional_role_levels = levels,
                    Some(_) => (),
                    None => fields.dimensional_blocked = true,
                },
                _ => (),
            }
            if let Some(end) = key.strip_prefix("[/") {
                if blocks.last() == Some(&end) {
                    blocks.pop();
                }
            } else {
                if blocks.is_empty() {
                    match (key, values) {
                        ("[creation rate]", [value]) if fields.creation_rate.is_none() => {
                            fields.creation_rate = Some(integer(Some(value)).unwrap_or_default().max(0) as u32);
                        }
                        ("[creation rate]", _) => fields.creation_rate = Some(0),
                        ("[generation type]", _) => fields.special_creation = true,
                        ("[random option]", values) => {
                            fields.random_option = Some(fields.random_option.is_none()
                                && matches!(values, [v] if integer(Some(v)) == Some(1)));
                            fields.special_creation |= !matches!(values, [v] if integer(Some(v)) == Some(0));
                        }
                        ("[rental type]", values) => {
                            fields.special_creation |= !matches!(values, [v] if integer(Some(v)) == Some(0));
                        }
                        ("[fame value]", [value]) => fields.fame = integer(Some(value)),
                        ("[exp advantage]", [value]) => {
                            fields.kill_experience_bp = crate::dungeons::basis_points(value, 100);
                        }
                        ("[add fame value]", [value]) => fields.fame_addition = integer(Some(value)),
                        ("[fame table]", [name, index]) => {
                            fields.fame_table = text(Some(name), 6)
                                .zip(integer(Some(index)))
                                .map(|(name, index)| (name.to_ascii_lowercase(), index));
                        }
                        ("[fame value exclusion]", _) => fields.fame_excluded = true,
                        ("[upgrade cost discount]", [rate, reinforcement, amplification]) => {
                            let discount = |mode| match integer(Some(mode)) {
                                Some(0) => Some(0.0),
                                Some(1) => crate::equipment::reinforcement::factor(rate).ok(),
                                _ => None,
                            };
                            fields.reinforcement_discount = discount(reinforcement);
                            fields.amplification_discount = discount(amplification);
                        }
                        _ => ()
                    }
                    let op = match key {
                        "[grade]" => "grade",
                        "[price]" => "price",
                        "[value]" => "value",
                        "[repair price]" => "repair",
                        "[add price]" => "add_price",
                        "[add value]" => "add_value",
                        "[add repair price]" => "add_repair",
                        "[import script]" => "import",
                        "[level section ability]" | "[level linear ability]" => "level",
                        _ => "",
                    };
                    if !op.is_empty() {
                        let value = match values {
                            [token] if token.kind == 0 => token.value,
                            _ => i32::MIN,
                        };
                        fields.repair.push((op, value));
                    }
                }
                if let Some(tag) = key.strip_prefix('[')
                    && let Ok(index) = block_tags.binary_search(&tag)
                {
                    blocks.push(block_tags[index]);
                }
            }
            // Retain only fields this equipment model actually interprets.
            let stored = match key {
                "[name]" => Name,
                "[attach type]" => AttachType,
                "[icon]" => Icon,
                "[equipment type]" => EquipmentType,
                "[amalgamation part]" => AmalgamationPart,
                "[durability]" => Durability,
                "[sub type]" => SubType,
                "[rarity]" => Rarity,
                "[grade]" => Grade,
                "[mounting slot]" => MountingSlot,
                "[minimum level]" => MinimumLevel,
                "[maximum level]" => MaximumLevel,
                "[usable job]" => UsableJob,
                "[usable growtype]" | "[useable growtype]" => UsableGrowtype,
                "[required job skill]" => RequiredJobSkill,
                "[creature species]" => CreatureSpecies,
                "[creature minimum level]" => CreatureMinimumLevel,
                "[item category]" => ItemCategory,
                "[avatar func filter]" => AvatarFuncFilter,
                "[avatar select ability]" => AvatarSelectAbility,
                "[avatar type select]" => AvatarTypeSelect,
                "[unique avatar type]" => UniqueAvatarType,
                "[effect part set index]" => EffectPartSetIndex,
                "[emblem socket default]" => EmblemSocketDefault,
                "[create random option]" => CreateRandomOption,
                "[fixed option level]" => FixedOptionLevel,
                "[expiration date]" => {
                    fields.unsupported |= !values.is_empty();
                    continue;
                }
                "[usable period]" | "[daily delete item]" => {
                    fields.unsupported |= !values.is_empty() && integer(values.first()) != Some(0);
                    continue;
                }
                "[fatiguetime monthly delete]"
                | "[monthly delete]"
                | "[weekly delete item]"
                | "[clear avatar]"
                | "[random clear avatar]"
                | "[spectrum avatar]" => {
                    fields.unsupported = true;
                    continue;
                }
                "[import script]" => {
                    if let Some(parent) = text(values.first(), 6) {
                        fields.parent = Some(resource_path("equipment", parent));
                    } else {
                        fields.unsupported = true;
                    }
                    continue;
                }
                "[import ability script]" => {
                    if let [id, path] = values
                        && integer(Some(id)).is_some_and(|id| id > 0)
                        && let Some(path) = text(Some(path), 6)
                    {
                        fields.growth_parent = Some(resource_path("equipment", path));
                    }
                    continue;
                }
                _ => continue,
            };
            let slot = &mut fields.values[stored as usize];
            if matches!(stored, UniqueAvatarType | EffectPartSetIndex) && slot.is_some() {
                *slot = Some(Cow::Borrowed(&[]));
                continue;
            }
            if matches!(stored, UsableJob | UsableGrowtype | RequiredJobSkill | CreateRandomOption)
                && let Some(existing) = slot
            {
                existing.to_mut().extend_from_slice(values);
            } else {
                *slot = Some(keep(values));
            }
        }
        fields
    }
}

#[test]
fn ordinary_creation_requires_one_explicit_rate_and_preserves_special_weight() {
    let tag = |key: &str| Token { kind: 3, value: 0, text: Some(key.into()) };
    let word = |key: &str| Token { kind: 6, value: 0, text: Some(key.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let mut script = vec![
        tag("[equipment type]"), word("[weapon]"), int(0),
        tag("[attach type]"), word("[free]"),
        tag("[grade]"), int(5), tag("[rarity]"), int(1),
    ];
    assert!(Fields::parse(&script).creation(77).is_none());
    script.extend([tag("[creation rate]"), int(375)]);
    let entry = Fields::parse(&script).creation(77).unwrap();
    assert_eq!((entry.grade, entry.rarity, entry.weight, entry.plain), (5, 1, 375, true));
    script.extend([tag("[random option]"), int(1)]);
    let entry = Fields::parse(&script).creation(77).unwrap();
    assert_eq!((entry.weight, entry.plain), (375, false));
    script.extend([tag("[creation rate]"), int(375)]);
    assert!(Fields::parse(&script).creation(77).is_none());
}

#[test]
fn magic_seal_support_requires_native_ordinary_rare_free_and_unique_marker() {
    let tag = |key: &str| Token { kind: 3, value: 0, text: Some(key.into()) };
    let word = |key: &str| Token { kind: 6, value: 0, text: Some(key.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let base = [
        tag("[equipment type]"), word("[coat]"), int(16),
        tag("[attach type]"), word("[free]"), tag("[grade]"), int(5),
        tag("[rarity]"), int(2), tag("[minimum level]"), int(15),
        tag("[name]"), word("Coat"), tag("[durability]"), int(60),
    ];
    let parse = |tokens: &[Token]| {
        definition(
            77, &[&Fields::parse(tokens)], &HashMap::new(), &Arc::default(),
            &mut HashSet::new(), None, &HashMap::new(), None, None,
            &FameTables::new(), &Default::default(),
        ).map(|(_, item)| item.supports_magic_seal()).unwrap_or(false)
    };
    assert!(!parse(&base));
    let mut valid = base.to_vec();
    valid.extend([tag("[random option]"), int(1)]);
    assert!(parse(&valid));
    for extra in [
        vec![tag("[random option]"), int(1)],
        vec![tag("[rarity]"), int(3)],
        vec![tag("[attach type]"), word("[trade]")],
    ] {
        let mut invalid = valid.clone();
        invalid.extend(extra);
        assert!(!parse(&invalid));
    }
}

#[test]
fn mailable_equipment_requires_complete_native_free_definition() -> Result<()> {
    let tag = |key: &str| Token { kind: 3, value: 0, text: Some(key.into()) };
    let word = |value: &str| Token { kind: 6, value: 0, text: Some(value.into()) };
    let number = |value| Token { kind: 0, value, text: None };
    let valid = vec![
        tag("[attach type]"), word("[free]"),
        tag("[equipment type]"), word("[coat]"), number(16),
        tag("[name]"), word("Coat"), tag("[grade]"), number(5),
        tag("[rarity]"), number(0), tag("[minimum level]"), number(5),
        tag("[durability]"), number(60),
    ];
    let parse = |tokens: &[Token]| {
        definition(
            77, &[&Fields::parse(tokens)], &HashMap::new(), &Arc::default(),
            &mut HashSet::new(), None, &HashMap::new(), None, None,
            &FameTables::new(), &Default::default(),
        ).map(|(_, item)| item)
    };
    let item = parse(&valid).unwrap();
    assert!(item.mailable_equipment() && !item.transferable_stack());
    assert!(!parse(&valid[2..]).unwrap().mailable_equipment());
    assert!(!parse(&valid[..5]).unwrap().mailable_equipment());
    for attach in ["[trade]", "[account]", "[seal]", "[unknown]"] {
        let mut other = valid.clone();
        other[1] = word(attach);
        assert!(!parse(&other).unwrap().mailable_equipment());
    }
    for restriction in [
        "[attach type]", "[equipment type]", "[import script]", "[import ability script]",
        "[trade limit]", "[trade limit max]", "[seal count]", "[bind on equip]", "[rental type]",
        "[expiration date]", "[usable period]", "[weekly delete item]", "[auction only]",
        "[impossible contents]", "[random option]", "[create random option]", "[fixed option level]",
        "[generation type]", "[if]", "[unknown restriction]",
    ] {
        let mut other = valid.clone();
        other.extend([tag(restriction), number(1)]);
        assert!(!parse(&other).is_some_and(|item| item.mailable_equipment()), "{restriction}");
    }
    for extra in [
        vec![tag("[attach type]"), word("[free]")],
        vec![tag("[attach type]")],
        vec![tag("[usable job]"), word("[all]")],
    ] {
        let mut other = valid.clone();
        other.extend(extra);
        assert!(!parse(&other).is_some_and(|item| item.mailable_equipment()));
    }
    let mut wrong_mode = valid.clone();
    wrong_mode[4] = number(0);
    assert!(!parse(&wrong_mode).unwrap().mailable_equipment());

    // 旧命名快照没有独立许可，即便恢复原生穿戴规则后也不得授予。
    let mut old = serde_json::to_value(&item)?;
    old.as_object_mut().unwrap().remove("mail_equipment");
    let mut restored: ItemDefinition = rmp_serde::from_slice(&rmp_serde::to_vec_named(&old)?)?;
    restored.pvf_wear = item.pvf_wear.clone();
    assert!(!restored.mailable_equipment());
    let explicit = serde_json::to_vec(&[item])?;
    assert!(ItemCatalog::parse(&explicit).is_err());
    assert!(ItemCatalog::default().append_debug_items(&explicit).is_err());
    Ok(())
}

#[test]
#[ignore = "需要本版原生装备目录"]
fn v50_mailable_equipment_matches_native_free_and_bound_templates() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let paths = archive.read_list("list/equipment.lst")?;
    let jobs = Arc::new(Jobs::load(&mut archive)?);
    let mut catalog = ItemCatalog::default();
    for (id, expected) in [(31062, true), (400070176, true), (100390990, false)] {
        let resource = resource_path("equipment", &paths[&(id as i32)]);
        let tokens = archive.read_tokens(&resource)?;
        let root = Fields::parse(&tokens);
        assert_eq!(root.mail_equipment, expected, "{id}");
        let (_, item) = definition(
            id, &[&root], &HashMap::new(), &jobs, &mut HashSet::new(),
            None, &HashMap::new(), None, None, &FameTables::new(), &Default::default(),
        ).unwrap();
        assert_eq!(item.mailable_equipment(), expected, "{id}");
        assert!(!item.transferable_stack());
        catalog.0.insert(id, item);
    }
    let mut snapshot = Vec::new();
    catalog.write_snapshot(&mut snapshot)?;
    let restored = ItemCatalog::read_snapshot(&mut archive, snapshot.as_slice())?;
    for id in [31062, 400070176] {
        assert!(restored.get(id)?.mailable_equipment());
    }
    assert!(!restored.get(100390990)?.mailable_equipment());
    Ok(())
}

#[test]
fn equipment_fields_preserve_overrides_and_inheritance() {
    let tag = |key: &str| Token { kind: 3, value: 0, text: Some(key.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let parent = Fields::parse_with(
        &[tag("[fixed option level]"), int(4), tag("[grade]"), int(9)],
        |v| Cow::Owned(v.to_vec()),
    );
    let sources = HashMap::from([("equipment/base.equ".into(), parent)]);
    let tokens = [
        tag("[import script]"), Token { kind: 6, value: 0, text: Some("base.equ".into()) },
        tag("[grade]"), int(1), tag("[GRADE]"), int(2),
        tag("[usable growtype]"), int(3), tag("[useable growtype]"), int(4),
        tag("[scope]"), tag("[fame value]"), int(99), tag("[/scope]"),
    ];
    let root = Fields::parse(&tokens);
    assert_eq!(root.fame, None);
    assert!(matches!(root.values[Grade as usize], Some(Cow::Borrowed(_))));
    assert_eq!(root.values[UsableGrowtype as usize].as_deref().unwrap(), [int(3), int(4)]);
    let chain = layers(&root, &sources).unwrap();
    assert_eq!(growth_field(&chain, &sources, Grade).unwrap(), [int(2)]);
    assert_eq!(growth_field(&chain, &sources, FixedOptionLevel).unwrap(), [int(4)]);
}

#[test]
fn unique_avatar_native_fields_require_complete_permanent_grade_four_parts() {
    let tag = |key: &str| Token { kind: 3, value: 0, text: Some(key.into()) };
    let word = |key: &str| Token { kind: 6, value: 0, text: Some(key.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let parse = |part: &str, grade, extra: &[Token]| {
        let mut tokens = vec![
            tag("[equipment type]"), word(part), int(0),
            tag("[grade]"), int(grade), tag("[minimum level]"), int(1),
        ];
        tokens.extend_from_slice(extra);
        let fields = Fields::parse(&tokens);
        let sources = HashMap::new();
        let chain = layers(&fields, &sources)?;
        definition(1, &chain, &sources, &Arc::default(), &mut HashSet::new(),
            None, &HashMap::new(), None, None, &FameTables::new(), &Default::default())
            .and_then(|(_, item)| item.unique_avatar_set())
    };
    let fields = [tag("[unique avatar type]"), int(42), tag("[effect part set index]"), int(1045)];
    assert_eq!(parse("[hat avatar]", 4, &fields), Some(UniqueAvatarSet { type_id: 42, part_set: 1045 }));
    assert_eq!(parse("[hat avatar]", 2, &fields), None);
    assert_eq!(parse("[weapon avatar]", 4, &fields), None);
    assert_eq!(parse("[hat avatar]", 4, &fields[..2]), None);
    assert_eq!(parse("[hat avatar]", 4, &[]), None);
    for bad in [0, -1, 256] {
        let mut invalid = fields.clone();
        invalid[1] = int(bad);
        assert_eq!(parse("[hat avatar]", 4, &invalid), None);
    }
    let mut duplicate = fields.to_vec();
    duplicate.extend([tag("[unique avatar type]"), int(43)]);
    assert_eq!(parse("[hat avatar]", 4, &duplicate), None);
    let mut period = fields.to_vec();
    period.extend([tag("[usable period]"), int(30)]);
    assert_eq!(parse("[hat avatar]", 4, &period), None);
}

#[test]
fn fusion_stone_npc_trade_requires_a_quote_for_each_direction() {
    let tag = |key: &str| Token { kind: 3, value: 0, text: Some(key.into()) };
    let word = |key: &str| Token { kind: 6, value: 0, text: Some(key.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let parse = |kind: &str, part: &str, price, value, special, rate| {
        let mut tokens = vec![
            tag("[equipment type]"), word(kind),
            tag("[amalgamation part]"), word(part),
            tag("[price]"), int(price), tag("[value]"), int(value),
            tag("[durability]"), int(48),
        ];
        if special {
            tokens.extend([tag("[coin price]"), int(1)]);
        }
        let root = Fields::parse(&tokens);
        let sources = HashMap::new();
        let chain = layers(&root, &sources)?;
        definition(
            810005, &chain, &sources, &Arc::new(Jobs::default()), &mut HashSet::new(),
            None, &HashMap::new(), None, rate, &FameTables::new(), &Default::default(),
        ).map(|(_, item)| item)
    };
    let stone = "[amalgamation stone]";
    let both = parse(stone, "[coat]", 100, 80, false, Some(1000)).unwrap();
    assert!(both.npc_purchase_equipment() && both.npc_sale_equipment());
    assert_eq!(both.buy_price, Some(100));
    assert_eq!(both.equipment_sale.unwrap().value, 80);
    assert_eq!(both.client_equipment.unwrap().template, both.template);
    assert_eq!(both.worn_slot(), None);
    assert!(!both.ordinary_shop_equipment() && !both.can_wear(110, 0, 0, |_| true));

    for (price, value, special, rate, buy, sell) in [
        (100, 0, false, Some(1000), true, false),
        (100, 80, false, None, true, false),
        (0, 80, false, Some(1000), false, true),
        (100, 80, true, Some(1000), false, true),
        (0, 0, false, Some(1000), false, false),
    ] {
        let item = parse(stone, "[weapon]", price, value, special, rate).unwrap();
        assert_eq!((item.npc_purchase_equipment(), item.npc_sale_equipment()), (buy, sell));
    }
    assert!(parse(stone, "[charm]", 100, 80, false, Some(1000)).is_none());
    let charm = parse("[charm]", "[coat]", 100, 80, false, Some(1000)).unwrap();
    assert!(!charm.is_fusion_stone() && !charm.npc_purchase_equipment() && !charm.npc_sale_equipment());
}

fn item_fame(chain: &[&Fields], tables: &FameTables) -> u32 {
    if chain.iter().any(|layer| layer.fame_excluded) {
        return 0;
    }
    let base = chain.iter().find_map(|layer| {
        layer.fame.or_else(|| {
            let (name, index) = layer.fame_table.as_ref()?;
            tables.get(name)?.get(index).copied()
        })
    }).unwrap_or(0);
    let additional = chain.iter().find_map(|layer| layer.fame_addition).unwrap_or(0);
    base.saturating_add(additional).max(0) as u32
}

pub(super) fn load_imports(
    archive: &mut Archive,
    root: &Fields,
    sources: &mut HashMap<String, Fields<'static>>,
) -> Result<()> {
    let mut pending = Vec::new();
    pending.extend(root.parent.iter().chain(&root.growth_parent).cloned());
    while let Some(path) = pending.pop() {
        if sources.contains_key(&path) {
            continue;
        }
        let fields = Fields::parse_with(&archive.read_tokens(&path)?, |v| Cow::Owned(v.to_vec()));
        pending.extend(fields.parent.iter().chain(&fields.growth_parent).cloned());
        sources.insert(path, fields);
    }
    Ok(())
}

pub(super) fn layers<'a>(
    mut fields: &'a Fields<'a>,
    sources: &'a HashMap<String, Fields<'static>>,
) -> Option<Vec<&'a Fields<'a>>> {
    let mut chain: Vec<&Fields> = Vec::new();
    loop {
        if fields.unsupported
            || chain.len() >= 32
            || chain.iter().any(|&old| std::ptr::eq(old, fields))
        {
            return None;
        }
        chain.push(fields);
        match fields.parent.as_deref() {
            Some(parent) => fields = sources.get(parent)?,
            None => return Some(chain),
        }
    }
}

fn growth_field<'a>(
    chain: &[&'a Fields<'a>],
    sources: &'a HashMap<String, Fields<'static>>,
    tag: Field,
) -> Option<&'a [Token]> {
    let mut visited = HashSet::new();
    for mut layer in chain.iter().copied() {
        loop {
            if let Some(tokens) = layer.values[tag as usize].as_deref() {
                return Some(tokens);
            }
            let Some(path) = &layer.growth_parent else { break };
            if !visited.insert(path) || visited.len() > 32 {
                break;
            }
            let Some(parent) = sources.get(path) else { break };
            layer = parent;
        }
    }
    None
}

fn prices_for(chain: &[&Fields]) -> Option<[i32; 4]> {
    fn read(chain: &[&Fields], state: &mut [i32; 4]) -> Option<()> {
        let (file, parent) = chain.split_first()?;
        if let Some(index) = file.repair.iter().position(|(op, _)| *op == "import") {
            for &(op, value) in &file.repair[..index] {
                apply(state, op, value)?;
            }
            read(parent, state)?;
        }
        for &(op, value) in &file.repair {
            if op != "import" {
                apply(state, op, value)?;
            }
        }
        if state[3] == -1 {
            state[3] = if state[2] == -1 { state[1] } else { state[2] };
        }
        if state[2] == -1 {
            state[2] = state[1];
        }
        Some(())
    }
    fn apply(state: &mut [i32; 4], op: &str, value: i32) -> Option<()> {
        if value == i32::MIN {
            return None;
        }
        match op {
            "grade" => state[0] = value,
            "price" => state[1] = value,
            "value" => state[2] = value,
            "repair" => state[3] = value,
            "add_price" => state[1] = state[1].checked_add(value)?,
            "add_value" => state[2] = state[2].checked_add(value)?,
            "add_repair" => state[3] = state[3].checked_add(value)?,
            _ => return None,
        }
        Some(())
    }
    let mut state = [-1, 0, -1, -1];
    read(chain, &mut state)?;
    Some(state)
}

pub(super) fn definition(
    id: u32,
    chain: &[&Fields],
    sources: &HashMap<String, Fields<'static>>,
    jobs: &Arc<Jobs>,
    wear_rules: &mut HashSet<Arc<WearRequirements>>,
    jade_pools: Option<&Arc<JadePools>>,
    names: &HashMap<&str, &str>,
    repair_rate: Option<f32>,
    sale_rate: Option<i32>,
    fame: &FameTables,
    growth: &crate::items::growth::Curves,
) -> Option<(Category, ItemDefinition)> {
    let field = |tag: Field| {
        chain
            .iter()
            .find_map(|layer| layer.values[tag as usize].as_deref())
            .unwrap_or(&[])
    };
    let number = |tag: Field, default: i32| {
        if let Some(token) = field(tag).first() {
            integer(Some(token))
        } else {
            Some(default)
        }
    };
    let kind = lowercase(text(field(EquipmentType).first(), 6)?);
    let fusion_part = if kind == "[amalgamation stone]" {
        let [part] = field(AmalgamationPart) else { return None };
        let (Category::Ordinary, part) = slot(&lowercase(text(Some(part), 6)?))? else { return None };
        Some(part)
    } else {
        None
    };
    let (category, slot) = if let Some(part) = fusion_part {
        (Category::FusionStone, part)
    } else {
        slot(&kind)?
    };
    let minimum_level = u8::try_from(number(MinimumLevel, 0)?).ok()?;
    let mut initial_growth_exp = 0;
    let growth_values = |tag| growth_field(chain, sources, tag).unwrap_or_default();
    let (fixed_growth, custom_options) = match growth_values(CreateRandomOption) {
        [] if growth_values(FixedOptionLevel).is_empty() => (None, None),
        values if category == Category::Ordinary && values.len() == 12 => {
            let level = match growth_values(FixedOptionLevel) {
                [] => 1,
                [first, rest @ ..] if matches!(rest.len(), 0 | 3) => {
                    let level = integer(Some(first))?;
                    if level <= 0 || rest.iter().any(|value| integer(Some(value)) != Some(level)) {
                        return None;
                    }
                    u8::try_from(level).ok()?
                }
                _ => return None,
            };
            if level > 1 {
                initial_growth_exp = growth.experience(minimum_level, level)?;
            } else if minimum_level >= 110 {
                initial_growth_exp = growth.experience(minimum_level, 1).unwrap_or_default();
            }
            let (fixed, custom) = crate::items::CustomOptions::parse(values, growth)?;
            (custom.is_none().then_some(fixed), custom)
        }
        _ => return None,
    };
    let durability = u16::try_from(number(Durability, 0)?).ok()?;
    let mail_equipment = category == Category::Ordinary
        && chain.len() == 1 && chain[0].mail_equipment
        && matches!(field(Name), [name] if matches!(name.kind, 6 | 8)
            && name.text.as_deref().is_some_and(|name| !name.trim().is_empty()))
        && matches!(field(Grade), [grade] if integer(Some(grade)).is_some_and(|grade| grade > 0))
        && matches!(field(Rarity), [rarity] if integer(Some(rarity)).is_some_and(|rarity| rarity >= 0))
        && matches!(field(MinimumLevel), [level] if integer(Some(level)).is_some_and(|level| level > 0));
    let subtype = number(SubType, 0)?;
    let jade = if category == Category::Jade {
        if integer(field(EquipmentType).get(1)) != Some(16) {
            return None;
        }
        Some(jade_pools?.definition(subtype, number(Rarity, 0)?, field(MountingSlot))?)
    } else {
        None
    };
    let mut pet_level = 0;
    match category {
        Category::Pet => {
            if subtype != 0
                || integer(field(EquipmentType).get(1)) != Some(0)
                || (field(SubType).is_empty() && number(CreatureSpecies, 0)? <= 0)
            {
                return None;
            }
        }
        Category::Artifact => {
            pet_level = u8::try_from(number(CreatureMinimumLevel, 0)?).ok()?;
            if durability != 0 || pet_level > 1 {
                return None;
            }
        }
        Category::Talisman if integer(field(EquipmentType).get(1)) != Some(16) => {
            return None;
        }
        Category::Medal if integer(field(EquipmentType).get(1)) != Some(21) => return None,
        Category::Avatar
            if integer(field(EquipmentType).get(1)) != Some(0)
                || !(0..=2).contains(&number(AvatarFuncFilter, 0)?)
                || field(ItemCategory)
                    .iter()
                    .any(|token| text(Some(token), 6) == Some("clear avatar"))
                || (!field(AvatarSelectAbility).is_empty()
                    && integer(field(AvatarSelectAbility).first()) != Some(0)) =>
        {
            return None;
        }
        _ => {}
    }
    let declared_jobs = field(UsableJob);
    let allowed_jobs = if declared_jobs.is_empty()
        || declared_jobs
            .iter()
            .any(|token| text(Some(token), 6).is_some_and(|job| job.eq_ignore_ascii_case("[all]")))
    {
        None
    } else {
        let allowed: Vec<_> = declared_jobs
            .iter()
            .filter_map(|token| {
                jobs.labels.get(lowercase(text(Some(token), 6)?).as_ref()).copied()
            })
            .collect();
        if allowed.is_empty() {
            return None;
        }
        Some(allowed)
    };
    let grows = field(UsableGrowtype)
        .iter()
        .map(|token| u8::try_from(integer(Some(token))?).ok())
        .collect::<Option<Vec<_>>>()?;
    let mut skills = Vec::new();
    let required = field(RequiredJobSkill);
    if !required.len().is_multiple_of(2) {
        return None;
    }
    for pair in required.as_chunks::<2>().0 {
        let label = lowercase(text(pair.first(), 6)?);
        let value = integer(pair.get(1))?;
        if value >= 0
            && let Some(&job) = jobs.labels.get(label.as_ref())
        {
            skills.push((job, u16::try_from(value).ok()?));
        }
    }
    let ordinary = matches!(category, Category::Ordinary | Category::Title);
    let prices = prices_for(chain);
    let buy_price = prices.and_then(|[_, price, _, _]| {
        (matches!(category, Category::Ordinary | Category::FusionStone)
            && price > 0
            && !chain.iter().any(|layer| layer.special_shop_cost))
        .then_some(i64::from(price))
    });
    let equipment_sale = prices.and_then(|[_, _, value, _]| {
        (matches!(category, Category::Ordinary | Category::FusionStone) && value > 0).then_some(EquipmentSale {
            value,
            rate: sale_rate?,
        })
    });
    let repair = prices.and_then(|[grade, _, _, price]| {
        (price >= 0 && durability > 0 && matches!(category, Category::Ordinary | Category::Charm))
            .then_some(RepairPrice {
                grade: u8::try_from(grade).ok()?,
                price,
                rate: repair_rate?,
            })
    });
    let maximum = number(MaximumLevel, if ordinary { 110 } else { 0 })?;
    let name = field(Name)
        .first()
        .and_then(|token| match token.kind {
            6 | 8 => token.text.as_deref(),
            _ => None,
        })
        .and_then(|name| {
            if name.starts_with('<') {
                names
                    .get(name.strip_prefix("<3::")?.strip_suffix('>')?)
                    .copied()
            } else {
                Some(name)
            }
        })
        .filter(|name| !name.trim().is_empty())
        .map_or_else(|| format!("装备 {id}"), str::to_owned);
    let avatar_socket_colors = if category == Category::Avatar {
        sockets::avatar_layout(field(EmblemSocketDefault), field(AvatarTypeSelect))
            .unwrap_or_default()
    } else {
        Vec::new()
    };
    let avatar_drill_required = !avatar_socket_colors.is_empty() && slot <= 7 && number(Grade, 0) == Some(3);
    let avatar_requires_source = category == Category::Avatar
        && text(field(Icon).first(), 6)
            .and_then(|icon| icon.rsplit(['/', '\\']).next())
            .is_some_and(|icon| icon.eq_ignore_ascii_case("IconClone.img"));
    let unique_avatar_set = if category == Category::Avatar && slot <= 7
        && let [grade] = field(Grade)
        && integer(Some(grade)) == Some(4)
        && let [kind] = field(UniqueAvatarType)
        && let [set] = field(EffectPartSetIndex)
    {
        integer(Some(kind)).and_then(|value| u8::try_from(value).ok())
            .zip(integer(Some(set)).and_then(|value| u32::try_from(value).ok()))
            .filter(|&(kind, set)| kind > 0 && set > 0)
            .map(|(type_id, part_set)| UniqueAvatarSet { type_id, part_set })
    } else {
        None
    };
    let enhancement_fame_rarity = if category == Category::Ordinary
        && !chain.iter().any(|layer| layer.fame_excluded)
    {
        number(Rarity, 0).and_then(|value| u8::try_from(value).ok()).filter(|&value| value < 8)
    } else {
        None
    };
    let enhancement_grade = if category == Category::Ordinary && !chain.iter().any(|layer| layer.enhancement_level_curve) {
        prices.and_then(|[grade, ..]| u8::try_from(grade).ok()).filter(|&grade| grade < 113)
    } else {
        None
    };
    let wear = WearRequirements {
        jobs: jobs.clone(),
        allowed_jobs,
        grows,
        skills,
        weapon_subtype: (kind == "[weapon]" || fusion_part == Some(0)).then_some(subtype),
        maximum_level: if maximum > 0 {
            Some(u8::try_from(maximum).ok()?)
        } else {
            None
        },
        ordinary,
        pet_level,
        fusion_part,
        magic_seal: category == Category::Ordinary
            && matches!(slot, 0 | 2..=9)
            && chain.len() == 1 && !chain[0].unsupported
            && chain[0].growth_parent.is_none()
            && chain[0].random_option == Some(true)
            && matches!(field(Rarity), [rarity] if integer(Some(rarity)) == Some(2))
            && matches!(field(AttachType), [mode] if text(Some(mode), 6) == Some("[free]"))
            && fixed_growth.is_none() && custom_options.is_none(),
        unique_avatar_set,
    };
    let wear = if let Some(shared) = wear_rules.get(&wear) {
        shared.clone()
    } else {
        let rule = Arc::new(wear);
        wear_rules.insert(rule.clone());
        rule
    };
    Some((
        category,
        ItemDefinition {
            template: id,
            name,
            max_stack: 1,
            epic_period_days: None,
            equipment_slot: (!matches!(category, Category::Jade | Category::Charm | Category::FusionStone)).then_some(slot),
            fame: item_fame(chain, fame),
            kill_experience_bp: chain.iter().find_map(|layer| layer.kill_experience_bp).unwrap_or_default(),
            enhancement_fame_rarity,
            enhancement_grade,
            reinforcement_blocked: category == Category::FusionStone || chain.iter().any(|layer| layer.reinforcement_blocked),
            forging_blocked: category == Category::FusionStone || chain.iter().any(|layer| layer.forging_blocked),
            reinforcement_discount: chain.iter().find_map(|layer| layer.reinforcement_discount),
            amplification_discount: chain.iter().find_map(|layer| layer.amplification_discount),
            reinforcement_ticket: None,
            amplification_ticket: None,
            forging_ticket: None,
            dimensional_book: None,
            amplification_protection: None,
            enchant_bead: None,
            enchant_blocked: category == Category::FusionStone || chain.iter().any(|layer| layer.enchant_blocked),
            inheritance_rarity: (category == Category::Ordinary
                && !chain.iter().any(|layer| layer.inheritance_blocked)
                && text(field(AttachType).first(), 6) == Some("[trade]"))
                .then(|| number(Rarity, 0).and_then(|value| u8::try_from(value).ok())).flatten(),
            socket_colors: avatar_socket_colors,
            avatar_drill_required,
            socket_material: None,
            dimensional_blocked: category == Category::FusionStone || chain.iter().any(|layer| layer.dimensional_blocked),
            dimensional_role_levels: chain.iter().find_map(|layer| layer.dimensional_role_levels),
            minimum_level,
            consumable: false,
            use_recipe: None,
            buy_price,
            sell_price: None,
            equipment_sale,
            client_material: None,
            bag_page: None,
            bind_on_equip: false,
            personal_warehouse_blocked: chain.iter().any(|layer| layer.personal_warehouse_blocked),
            free_transfer: false,
            mail_equipment,
            system_mail_single_gift: false,
            account_warehouse_allowed: matches!(
                category,
                Category::Ordinary | Category::Title | Category::Charm | Category::FusionStone
            ) && warehouse_attach_allowed(field(AttachType))
                && !chain.iter().any(|layer| layer.account_warehouse_blocked),
            discard_blocked: chain.iter().any(|layer| layer.discard_blocked),
            warehouse_ticket: None,
            golden_weapon_quality_box: false,
            level_up_ticket_maximum: None,
            client_equipment: Some(ClientEquipment {
                template: id,
                durability: if matches!(
                    category,
                    Category::Pet | Category::Avatar | Category::Talisman | Category::Medal
                ) {
                    0
                } else {
                    durability
                },
                avatar_ability: (category == Category::Avatar).then_some(0),
                creature: matches!(category, Category::Pet | Category::Artifact),
                fixed_growth,
                initial_growth_exp,
            }),
            custom_options,
            rune_color: None,
            guardian_gem: false,
            charm: category == Category::Charm,
            avatar_requires_source,
            repair,
            jade,
            wear_job: None,
            wear_grow: None,
            pvf_wear: Some(wear),
        },
    ))
}

#[test]
fn fixed_option_levels_use_one_growth_curve() -> Result<()> {
    let growth = serde_json::from_value(serde_json::json!({
        "levels": {"110": [0, 20, 90]}, "fame": {}, "pools": {}
    }))?;
    let parse = |minimum, levels: &[i32]| {
        let tag = |key: &str| Token { kind: 3, value: 0, text: Some(key.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let mut tokens = vec![
            tag("[equipment type]"), Token { kind: 6, value: 0, text: Some("[coat]".into()) },
            tag("[minimum level]"), int(minimum), tag("[create random option]"),
        ];
        for index in 1..=4 {
            tokens.extend([int(index), int(-1), int(10 + index)]);
        }
        tokens.push(tag("[fixed option level]"));
        tokens.extend(levels.iter().copied().map(int));
        let (_, item) = definition(
            1, &[&Fields::parse(&tokens)], &HashMap::new(), &Arc::default(),
            &mut HashSet::new(), None, &HashMap::new(), None, None, &FameTables::new(), &growth,
        )?;
        item.client_equipment
    };
    for levels in [&[2][..], &[2; 4]] {
        let gear = parse(110, levels).unwrap();
        assert_eq!(gear.initial_growth_exp, 90);
        assert_eq!(gear.fixed_growth, Some([11, 12, 13, 14]));
    }
    for levels in [&[][..], &[1; 4]] {
        assert_eq!(parse(110, levels).unwrap().initial_growth_exp, 20);
    }
    assert!(parse(105, &[2; 4]).is_none());
    for levels in [&[0; 4][..], &[2, 1, 2, 2], &[2; 2], &[2; 3], &[2; 5], &[3; 4], &[258; 4]] {
        assert!(parse(110, levels).is_none(), "{levels:?}");
    }
    Ok(())
}

#[test]
fn offhand_weapon_keeps_main_slot_and_checks_job_branch_and_skill() {
    use crate::items::{EnchantBead, OFFHAND_WORN_SLOT};

    let jobs = Arc::new(Jobs {
        labels: HashMap::from([("[gunner]".into(), 1)]),
        offhand_weapons: BTreeMap::from([
            ((1, 2), BTreeSet::from([3])),
            ((2, 2), BTreeSet::from([3])),
        ]),
        weapon_skills: BTreeMap::from([((1, 2, 3), Some(17))]),
        ..Default::default()
    });
    let parse = |kind: &str| {
        let tag = |key: &str| Token { kind: 3, value: 0, text: Some(key.into()) };
        let word = |key: &str| Token { kind: 6, value: 0, text: Some(key.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let tokens = [
            tag("[equipment type]"), word(kind), int(0),
            tag("[sub type]"), int(3), tag("[usable job]"), word("[gunner]"),
        ];
        definition(
            1, &[&Fields::parse(&tokens)], &HashMap::new(), &jobs, &mut HashSet::new(),
            None, &HashMap::new(), None, None, &FameTables::new(), &Default::default(),
        ).unwrap().1
    };
    let weapon = parse("[weapon]");
    let bead: EnchantBead = serde_json::from_str(r#"{"card":3600,"slots":[0]}"#).unwrap();
    let accepts = |item: &ItemDefinition, job, grow, learned: bool| {
        bead.allows_slot(item, Some(OFFHAND_WORN_SLOT), |slot| {
            item.can_wear_in_slot(slot, 110, job, grow, |skill| learned && skill == 17)
        })
    };
    assert_eq!(weapon.equipment_slot, Some(0));
    assert!(weapon.fits_worn_slot(OFFHAND_WORN_SLOT));
    assert!(accepts(&weapon, 1, 2, true));
    assert!(!accepts(&weapon, 2, 2, true));
    assert!(!accepts(&weapon, 1, 1, true));
    assert!(!accepts(&weapon, 1, 2, false));
    assert!(!bead.allows_slot(&weapon, Some(2), |_| true));
    for avatar in [parse("[hat avatar]"), parse("[weapon avatar]")] {
        assert!(!avatar.fits_worn_slot(OFFHAND_WORN_SLOT));
        assert!(!accepts(&avatar, 1, 2, true));
    }
}
