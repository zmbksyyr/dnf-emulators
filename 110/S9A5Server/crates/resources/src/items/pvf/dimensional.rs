use super::{DimensionalBook, Jobs, integer, sections, text};
use crate::pvf::{Archive, Token};
use crate::items::AmplificationProtection;
use anyhow::Result;
use std::collections::{BTreeMap, BTreeSet};

#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) struct Registration {
    fixed_attribute: u8,
    count: u32,
    maximum_rank: Option<u8>,
}

pub(super) fn registrations(archive: &mut Archive) -> Result<BTreeMap<u32, Registration>> {
    const PATH: &str = "etc/amplifyitem.etc";
    if !archive.contains(PATH)? {
        return Ok(BTreeMap::new());
    }
    let tokens = archive.read_tokens(PATH)?;
    let fields: BTreeMap<_, _> = sections(&tokens).collect();
    let Some(mapping) = fields.get("[option mapping table]") else {
        return Ok(BTreeMap::new());
    };
    let (mapping, tail) = mapping.as_chunks::<2>();
    if !tail.is_empty() {
        return Ok(BTreeMap::new());
    }
    let mut options = BTreeMap::new();
    for [tag, kind] in mapping {
        let Some(name) = text(Some(tag), 6) else { return Ok(BTreeMap::new()); };
        let Some(kind) = integer(Some(kind)).and_then(|kind| u8::try_from(kind).ok()) else {
            return Ok(BTreeMap::new());
        };
        if options.insert(name, kind).is_some() {
            return Ok(BTreeMap::new());
        }
    }
    if options.get("[all]") != Some(&5) {
        return Ok(BTreeMap::new());
    }
    let mut books = BTreeMap::new();
    let mut conflicts = BTreeSet::new();
    for (tag, width) in [("[invest option]", 3), ("[reinvest option]", 4)] {
        let rows = fields.get(tag).copied().unwrap_or_default().chunks_exact(width);
        if !rows.remainder().is_empty() {
            continue;
        }
        for row in rows {
            let Some(&kind) = text(row.first(), 6).and_then(|name| options.get(name)) else { continue };
            let Some(id) = integer(row.get(1)).and_then(|value| u32::try_from(value).ok()).filter(|&id| id > 0) else { continue };
            let Some(count) = integer(row.get(2)).and_then(|value| u32::try_from(value).ok()).filter(|&count| count > 0) else { continue };
            let maximum_rank = integer(row.get(3)).and_then(|value| u8::try_from(value).ok());
            if !(1..=5).contains(&kind) || (width == 4 && maximum_rank.is_none()) {
                conflicts.insert(id);
                continue;
            }
            let fixed_attribute = if kind == 5 { 0 } else { kind };
            let definition = Registration { fixed_attribute, count, maximum_rank };
            if books.insert(id, definition).is_some_and(|old| old != definition) {
                conflicts.insert(id);
            }
        }
    }
    books.retain(|id, _| !conflicts.contains(id));
    Ok(books)
}

pub(super) fn book(tokens: &[Token], jobs: &Jobs, registration: Registration) -> Option<DimensionalBook> {
    let mut fields = BTreeMap::new();
    for (tag, values) in sections(tokens) {
        match tag {
            "[name]" | "[name2]" | "[explain]" | "[explain detail]" | "[flavor text]"
            | "[grade]" | "[rarity]" | "[attach type]" | "[price]" | "[value]" | "[icon]"
            | "[stackable type]" | "[move wav]" | "[stack limit]" | "[weight]" | "[field image]"
            | "[/usable job]" | "[/action usable place]" | "[item category]" | "[/item category]"
            | "[icon marks]" | "[/icon marks]" | "[item group name]"
            | "[need material]" | "[/need material]" | "[purchase limit]" | "[/purchase limit]"
            | "[mileage item version]" | "[daily purchase limit]" => (),
            "[minimum level]" | "[maximum level]" | "[cool time]" | "[check usable itemlevel]"
            | "[usable job]" | "[action usable place]" | "[usable period]" => {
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
    let field = |name| fields.get(name).copied().unwrap_or_default();
    let minimum = match field("[minimum level]") {
        [] => 0,
        [level] => u8::try_from(integer(Some(level))?).ok()?,
        _ => return None,
    };
    let role_maximum = match field("[maximum level]") {
        [] => None,
        [level] => Some(u8::try_from(integer(Some(level))?).ok().filter(|&level| level >= minimum)?),
        _ => return None,
    };
    let equipment_levels = match field("[check usable itemlevel]") {
        [] => None,
        [min, max] => Some(levels(integer(Some(min))?, integer(Some(max))?)?),
        _ => return None,
    };
    let cooldown_millis = match field("[cool time]") {
        [] => 0,
        [duration] => u32::try_from(integer(Some(duration))?).ok()?,
        _ => return None,
    };
    if let Some(places) = fields.get("[action usable place]") {
        if !places.iter().all(|place| {
            matches!(text(Some(place), 6), Some("[village]" | "[seria room]" | "[dungeon]" | "[all]"))
        }) || !places.iter().any(|place| matches!(text(Some(place), 6), Some("[village]" | "[all]"))) {
            return None;
        }
    }
    let filter = field("[usable job]");
    let jobs = if matches!(filter, [job] if text(Some(job), 6) == Some("[all]")) {
        Vec::new()
    } else {
        filter.iter().map(|job| {
            jobs.labels.get(&text(Some(job), 6)?.to_ascii_lowercase()).copied()
        }).collect::<Option<Vec<_>>>()?
    };
    Some(DimensionalBook {
        count: registration.count,
        fixed_attribute: registration.fixed_attribute,
        maximum_rank: registration.maximum_rank,
        role_maximum,
        equipment_levels,
        jobs,
        cooldown_seconds: cooldown_millis.div_ceil(1000),
    })
}

pub(super) fn role_levels(values: &[Token]) -> Option<Option<[u8; 2]>> {
    let (rows, tail) = values.as_chunks::<3>();
    if !tail.is_empty() {
        return None;
    }
    let mut result = None;
    for [kind, min, max] in rows {
        let kind = text(Some(kind), 6)?;
        let min = integer(Some(min))?;
        let max = integer(Some(max))?;
        match kind {
            "all upgrade" | "amplify upgrade" => {
                if (min, max) != (-1, -1) && result.is_none() {
                    result = Some(levels(if min == -1 { 1 } else { min }, if max == -1 { 110 } else { max })?);
                }
            }
            "normal upgrade" | "separate upgrade" | "3rd chronicle upgrade" => (),
            _ => return None,
        }
    }
    Some(result)
}

pub(super) fn protection(tokens: &[Token], jobs: &Jobs) -> Option<AmplificationProtection> {
    let mut fields = BTreeMap::new();
    for (tag, values) in sections(tokens) {
        match tag {
            "[name]" | "[name2]" | "[explain]" | "[explain detail]" | "[flavor text]" | "[grade]"
            | "[rarity]" | "[attach type]" | "[price]" | "[value]" | "[icon]" | "[move wav]"
            | "[stack limit]" | "[weight]" | "[field image]" | "[/usable job]"
            | "[/action usable place]" | "[/action type]" | "[icon marks]" | "[/icon marks]"
            | "[item category]" | "[/item category]" | "[need material]" | "[/need material]" => (),
            "[action type]" | "[action usable place]" | "[stackable type]" | "[minimum level]"
            | "[maximum level]" | "[check usable itemlevel]" | "[usable job]" | "[usable period]" => {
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
    if !matches!(field("[action type]"), [action] if text(Some(action), 6) == Some("[amplify protect equipment]"))
        || !matches!(field("[stackable type]"), [kind, tab] if text(Some(kind), 6) == Some("[material]") && integer(Some(tab)) == Some(0))
    {
        return None;
    }
    let places = field("[action usable place]");
    if !places.is_empty() && !super::allows_town_use(places) {
        return None;
    }
    let min = match field("[minimum level]") {
        [] => 0,
        [value] => u8::try_from(integer(Some(value))?).ok()?,
        _ => return None,
    };
    let role_maximum = match field("[maximum level]") {
        [] => None,
        [value] => Some(u8::try_from(integer(Some(value))?).ok().filter(|&level| level >= min)?),
        _ => return None,
    };
    let equipment_levels = match field("[check usable itemlevel]") {
        [] => None,
        [min, max] => Some(levels(integer(Some(min))?, integer(Some(max))?)?),
        _ => return None,
    };
    let filter = field("[usable job]");
    let jobs = if matches!(filter, [job] if text(Some(job), 6) == Some("[all]")) {
        Vec::new()
    } else {
        filter.iter().map(|job| {
            jobs.labels.get(&text(Some(job), 6)?.to_ascii_lowercase()).copied()
        }).collect::<Option<Vec<_>>>()?
    };
    Some(AmplificationProtection { role_maximum, equipment_levels, jobs })
}

fn levels(min: i32, max: i32) -> Option<[u8; 2]> {
    (min <= max).then_some([u8::try_from(min).ok()?, u8::try_from(max).ok()?])
}

#[test]
fn books_and_protection_accept_only_absent_or_single_zero_period() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let period = || tag("[usable period]");
    let jobs = Jobs::default();
    let registration = Registration { fixed_attribute: 0, count: 1, maximum_rank: None };
    let book_fields = [tag("[stackable type]"), word("[etc]"), int(0)];
    let guard_fields = [
        tag("[stackable type]"), word("[material]"), int(0),
        tag("[action type]"), word("[amplify protect equipment]"),
    ];
    for (extra, valid) in [
        (vec![], true),
        (vec![period(), int(0)], true),
        (vec![period()], false),
        (vec![period(), word("0")], false),
        (vec![period(), int(-1)], false),
        (vec![period(), int(7)], false),
        (vec![period(), int(0), int(0)], false),
        (vec![period(), int(0), period(), int(0)], false),
        (vec![period(), int(0), tag("[expiration date]"), int(0)], false),
    ] {
        let script = |base: &[Token]| [base, extra.as_slice()].concat();
        assert_eq!(book(&script(&book_fields), &jobs, registration).is_some(), valid, "{extra:?}");
        assert_eq!(protection(&script(&guard_fields), &jobs).is_some(), valid, "{extra:?}");
    }
}
