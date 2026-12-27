use super::{Category, Jobs, integer, sections, slot, text};
use crate::{items::EnchantBead, pvf::Token};
use std::collections::BTreeMap;

pub(super) fn bead(tokens: &[Token], jobs: &Jobs) -> Option<EnchantBead> {
    let mut fields = BTreeMap::new();
    for (tag, values) in sections(tokens) {
        match tag {
            "[name]" | "[name2]" | "[explain]" | "[explain detail]" | "[flavor text]" | "[grade]"
            | "[rarity]" | "[weight]" | "[icon]" | "[icon marks]" | "[/icon marks]" | "[field image]"
            | "[move wav]" | "[price]" | "[value]" | "[attach type]" | "[stack limit]"
            | "[item group name]" | "[/usable job]" | "[/monster card id]" | "[/action usable place]"
            | "[/bead limited usable item]" | "[/target item id]" | "[expert type]" | "[need material]"
            | "[/need material]" | "[daily purchase limit]" => (),
            "[stackable type]" | "[monster card id]" | "[minimum level]" | "[maximum level]"
            | "[usable job]" | "[cool time]" | "[cooltime group]" | "[check usable itemlevel]"
            | "[bead limited usable item]" | "[target item id]" | "[action usable place]" | "[usable period]" => {
                if fields.insert(tag, values).is_some() {
                    return None;
                }
            }
            _ => return None,
        }
    }
    if !super::permanent_period(fields.get("[usable period]").copied()) {
        return None;
    }
    let field = |tag| fields.get(tag).copied().unwrap_or_default();
    let scalar = |tag, default| match field(tag) {
        [] if !fields.contains_key(tag) => Some(default),
        [value] => integer(Some(value)),
        _ => None,
    };
    if !matches!(field("[stackable type]"), [kind, tab] if text(Some(kind), 6) == Some("[enchant waste]") && integer(Some(tab)) == Some(0)) {
        return None;
    }
    let card = u32::try_from(scalar("[monster card id]", 0)?).ok().filter(|&id| id != 0)?;
    let minimum = u8::try_from(scalar("[minimum level]", 0)?).ok()?;
    let maximum = u8::try_from(scalar("[maximum level]", 255)?).ok()?;
    if maximum < minimum {
        return None;
    }
    let places = field("[action usable place]");
    if !places.is_empty() && !super::allows_town_use(places) {
        return None;
    }
    let equipment_levels = match field("[check usable itemlevel]") {
        [] => None,
        [min, max] => {
            let min = u8::try_from(integer(Some(min))?).ok()?;
            let max = u8::try_from(integer(Some(max))?).ok()?;
            Some((min <= max).then_some([min, max])?)
        }
        _ => return None,
    };
    let uses = field("[usable job]");
    let jobs = if matches!(uses, [entry] if text(Some(entry), 6) == Some("[all]")) {
        Vec::new()
    } else {
        uses.iter().map(|entry| {
            jobs.labels.get(&text(Some(entry), 6)?.to_ascii_lowercase()).copied()
        }).collect::<Option<Vec<_>>>()?
    };
    let target_list = |tag| -> Option<Vec<u32>> {
        field(tag).iter().map(|entry| u32::try_from(integer(Some(entry))?).ok().filter(|&id| id > 0)).collect()
    };
    let mut targets = target_list("[target item id]")?;
    let also = target_list("[bead limited usable item]")?;
    if targets.is_empty() {
        targets = also;
    } else if !also.is_empty() {
        targets.retain(|id| also.contains(id));
        if targets.is_empty() {
            return None;
        }
    }
    targets.sort_unstable();
    targets.dedup();
    let cooldown_seconds = u32::try_from(scalar("[cool time]", 0)?).ok()?.div_ceil(1000);
    let cooldown_group = match scalar("[cooltime group]", -1)? {
        -1 => None,
        group => Some(u16::try_from(group).ok()?),
    };
    Some(EnchantBead { card, slots: Vec::new(), maximum, jobs, equipment_levels, targets, cooldown_seconds, cooldown_group })
}

#[test]
fn bead_accepts_known_places_that_include_town() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let jobs = Jobs::default();
    let base = [
        tag("[stackable type]"), word("[enchant waste]"), int(0),
        tag("[monster card id]"), int(3600),
    ];
    assert!(bead(&base, &jobs).is_some());
    let period = || tag("[usable period]");
    let read = |extra: &[Token]| bead(&[base.as_slice(), extra].concat(), &jobs);
    assert_eq!(read(&[period(), int(0)]).unwrap().card, 3600);
    assert!(read(&[period(), int(1)]).is_none());
    assert!(read(&[period(), int(0), period(), int(0)]).is_none());
    assert!(read(&[period(), int(0), tag("[expiration date]"), int(0)]).is_none());
    let accepts = |places: &[&str]| {
        let mut tokens = base.to_vec();
        tokens.push(tag("[action usable place]"));
        tokens.extend(places.iter().copied().map(word));
        bead(&tokens, &jobs).is_some()
    };
    assert!(accepts(&[]));
    assert!(accepts(&["[village]", "[dungeon]"]));
    assert!(accepts(&["[all]"]));
    assert!(!accepts(&["[dungeon]"]));
    assert!(!accepts(&["[village]", "[unknown]"]));
}

pub(super) fn card_slots(tokens: &[Token]) -> Option<Vec<u8>> {
    let mut parts = None;
    let mut within_table = false;
    let mut within_index = None;
    let mut has_base = false;
    for (index, token) in tokens.iter().enumerate() {
        match text(Some(token), 3) {
            Some("[string data]") => {
                let mut values = tokens[index + 1..].iter().take_while(|token| token.kind != 3);
                let image = text(values.next(), 6)?;
                if parts.is_some() || image.starts_with('[') {
                    return None;
                }
                let mut slots = Vec::new();
                for kind in values {
                    match slot(text(Some(kind), 6)?)? {
                        (Category::Ordinary | Category::Title, slot) => slots.push(slot),
                        (Category::Pet, _) => (),
                        _ => return None,
                    }
                }
                slots.sort_unstable();
                slots.dedup();
                parts = Some(slots);
            }
            Some("[enchant table]") if !within_table => within_table = true,
            Some("[enchant index]") if within_table && within_index.is_none() => {
                let stage = u8::try_from(integer(tokens.get(index + 1))?).ok()?;
                within_index = Some((stage, index));
            }
            Some("[/enchant index]") if within_table => {
                let (stage, begin) = within_index.take()?;
                if stage == 0 {
                    if has_base || index <= begin + 2 {
                        return None;
                    }
                    has_base = true;
                }
            }
            Some("[/enchant table]") if within_table && within_index.is_none() => within_table = false,
            Some("[enchant table]" | "[enchant index]" | "[/enchant index]" | "[/enchant table]") => return None,
            _ => (),
        }
    }
    parts.filter(|slots| has_base && !within_table && !slots.is_empty())
}

pub(super) fn base_fame(tokens: &[Token], table: Option<&BTreeMap<i32, i32>>) -> u32 {
    let mut stage = None;
    let mut rarity = None;
    let mut key = None;
    for (tag, values) in sections(tokens) {
        match (tag, values) {
            ("[rarity]", [value]) => rarity = integer(Some(value)),
            ("[enchant index]", [value]) => stage = integer(Some(value)),
            ("[/enchant index]" | "[/enchant table]", _) => stage = None,
            ("[fame table]", [name, value]) if stage == Some(0)
                && text(Some(name), 6).is_some_and(|name| name.eq_ignore_ascii_case("enchant")) => {
                key = integer(Some(value));
            }
            _ => (),
        }
    }
    key.and_then(|key| table?.get(&key).copied())
        .and_then(|value| u32::try_from(value).ok().filter(|&value| value != 0))
        .or_else(|| [69, 86, 130, 178].get(usize::try_from(rarity?.min(3)).ok()?).copied())
        .unwrap_or_default()
}

#[test]
fn base_fame_matches_enchant_table_case_only_at_stage_zero() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let table = BTreeMap::from([(7, 123)]);
    let fame = |stage, name: &str, key| {
        let tokens = [
            tag("[rarity]"), int(0), tag("[enchant index]"), int(stage),
            tag("[fame table]"), Token { kind: 6, value: 0, text: Some(name.into()) }, int(key),
            tag("[/enchant index]"),
        ];
        base_fame(&tokens, Some(&table))
    };
    assert_eq!(fame(0, "enchant", 7), 123);
    assert_eq!(fame(0, "Enchant", 7), 123);
    assert_eq!(fame(1, "Enchant", 7), 69);
    assert_eq!(fame(0, "other", 7), 69);
    assert_eq!(fame(0, "Enchant", 8), 69);
}
