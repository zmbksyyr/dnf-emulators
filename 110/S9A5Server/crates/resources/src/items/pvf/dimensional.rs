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
    random_minimum: Option<u8>,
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
    let random_minimum = match fields.get("[equip level const]").copied() {
        Some([level]) => integer(Some(level)).and_then(|v| u8::try_from(v).ok()).filter(|&v| v > 0),
        _ => None,
    };
    let random_minimum = random_minimum.filter(|_| sections(&tokens).filter(|(tag, _)| *tag == "[equip level const]").count() == 1);
    for (tag, width) in [("[invest option]", 3), ("[reinvest option]", 4), ("[random invest upgrade option]", 3)] {
        let random = tag == "[random invest upgrade option]";
        if random && sections(&tokens).filter(|(declared, _)| *declared == tag).count() != 1 { continue; }
        let rows = fields.get(tag).copied().unwrap_or_default().chunks_exact(width);
        if !rows.remainder().is_empty() {
            continue;
        }
        for row in rows {
            let Some(&kind) = text(row.first(), 6).and_then(|name| options.get(name)) else { continue };
            let Some(id) = integer(row.get(1)).and_then(|value| u32::try_from(value).ok()).filter(|&id| id > 0) else { continue };
            let Some(count) = integer(row.get(2)).and_then(|value| u32::try_from(value).ok()).filter(|&count| count > 0) else { continue };
            if random && (conflicts.contains(&id)
                || books.get(&id).is_some_and(|book: &Registration| book.random_minimum.is_none())) {
                // 新注册不能覆盖或淘汰已有普通书。多类声明尚待解释。
                continue;
            }
            let maximum_rank = integer(row.get(3)).and_then(|value| u8::try_from(value).ok());
            if !(1..=5).contains(&kind) || (width == 4 && maximum_rank.is_none()) {
                conflicts.insert(id);
                continue;
            }
            let fixed_attribute = if kind == 5 { 0 } else { kind };
            // 该子集只支持原生明确声明任意属性、扣一本的随机升级书。
            if random && (kind != 5 || count != 1 || random_minimum.is_none()) {
                conflicts.insert(id);
                continue;
            }
            let definition = Registration { fixed_attribute, count, maximum_rank,
                random_minimum: if random { random_minimum } else { None } };
            if books.insert(id, definition).is_some_and(|old| old != definition) {
                conflicts.insert(id);
            }
        }
    }
    books.retain(|id, _| !conflicts.contains(id));
    Ok(books)
}

pub(super) fn book(tokens: &[Token], jobs: &Jobs, registration: Registration) -> Option<DimensionalBook> {
    if let Some(minimum_equipment_level) = registration.random_minimum {
        return random_book(tokens, minimum_equipment_level);
    }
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
        amplification_random: Vec::new(),
    })
}

fn random_book(tokens: &[Token], minimum_equipment_level: u8) -> Option<DimensionalBook> {
    let mut fields = BTreeMap::new();
    for (tag, values) in sections(tokens) {
        match tag {
            "[name]" | "[name2]" | "[explain]" | "[explain detail]" | "[flavor text]"
            | "[grade]" | "[rarity]" | "[weight]" | "[icon]" | "[field image]"
            | "[move wav]" | "[item group name]" | "[attach type]" | "[stack limit]"
            | "[minimum level]" | "[usable job]" | "[/usable job]" | "[stackable type]"
            | "[action usable place]" | "[/action usable place]"
            | "[amplification random value]" | "[/amplification random value]" => (),
            // 暂不接入额外材料、活动/期限、交易次数或其他未证的专用书。
            _ => return None,
        }
        if fields.insert(tag, values).is_some() { return None; }
    }
    let field = |tag| fields.get(tag).copied().unwrap_or_default();
    let is_closed = |tag| fields.contains_key(tag) && field(tag).is_empty();
    if !matches!(field("[stackable type]"), [kind, mode] if text(Some(kind), 6) == Some("[etc]") && integer(Some(mode)) == Some(0))
        || !matches!(field("[usable job]"), [job] if text(Some(job), 6) == Some("[all]"))
        || !matches!(field("[attach type]"), [attach] if matches!(text(Some(attach), 6), Some("[free]" | "[trade]" | "[account]")))
        || !matches!(field("[minimum level]"), [min] if integer(Some(min)).is_some_and(|n| (1..=255).contains(&n)))
        || !matches!(field("[stack limit]"), [limit] if integer(Some(limit)).is_some_and(|n| n > 0))
        || !is_closed("[/usable job]") || !is_closed("[/action usable place]") || !is_closed("[/amplification random value]") {
        return None;
    }
    let places = field("[action usable place]").iter().map(|v| text(Some(v), 6)).collect::<Option<BTreeSet<_>>>()?;
    if places.len() != field("[action usable place]").len()
        || !places.contains("[village]") || !places.contains("[seria room]")
        || places.iter().any(|place| !matches!(*place, "[village]" | "[seria room]" | "[dont use assult]")) {
        return None;
    }
    let (pairs, tail) = field("[amplification random value]").as_chunks::<2>();
    if !tail.is_empty() { return None; }
    let amplification_random = pairs.iter().map(|[rank, weight]| Some([
        u8::try_from(integer(Some(rank))?).ok()?, u8::try_from(integer(Some(weight))?).ok()?,
    ])).collect::<Option<Vec<_>>>()?;
    let book = DimensionalBook {
        count: 1, fixed_attribute: 0, maximum_rank: None, role_maximum: None,
        equipment_levels: Some([minimum_equipment_level, u8::MAX]), jobs: Vec::new(),
        cooldown_seconds: 0, amplification_random,
    };
    book.valid_random_upgrade().then_some(book)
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
fn permanent_random_dimension_book_requires_complete_native_weight_table() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let mut script = vec![
        tag("[stackable type]"), word("[etc]"), int(0),
        tag("[usable job]"), word("[all]"), tag("[/usable job]"),
        tag("[attach type]"), word("[account]"),
        tag("[minimum level]"), int(1), tag("[stack limit]"), int(1000),
        tag("[action usable place]"), word("[village]"), word("[seria room]"), tag("[/action usable place]"),
    ];
    let table = |rows: &[(i32, i32)]| {
        let mut tokens = vec![tag("[amplification random value]")];
        for &(level, weight) in rows { tokens.extend([int(level), int(weight)]); }
        tokens.push(tag("[/amplification random value]"));
        tokens
    };
    let rows = table(&[(3, 50), (4, 30), (5, 15), (6, 5)]);
    script.extend(rows.clone());
    let result = random_book(&script, 55).unwrap();
    assert_eq!(result.equipment_levels, Some([55, 255]));
    let registration = Registration { fixed_attribute: 0, count: 1, maximum_rank: None, random_minimum: Some(55) };
    assert_eq!(book(&script, &Jobs::default(), registration).unwrap().amplification_random, result.amplification_random);
    assert!(book(&script, &Jobs::default(), Registration { random_minimum: None, ..registration }).is_none());
    let restored: DimensionalBook = rmp_serde::from_slice(&rmp_serde::to_vec_named(&result).unwrap()).unwrap();
    assert_eq!(restored.amplification_random, result.amplification_random);
    for (roll, level) in [(0, 3), (49, 3), (50, 4), (79, 4), (80, 5), (94, 5), (95, 6), (99, 6)] {
        assert_eq!(result.random_upgrade_level(roll), Some(level));
    }
    assert_eq!(result.random_upgrade_level(100), None);
    for extra in [
        vec![tag("[expiration date]"), word("2025-01-16 06:00:00")],
        vec![tag("[usable period]"), int(7)], vec![tag("[able expire by em]")],
        vec![tag("[need material]"), int(100), int(1)], vec![tag("[trade limit]"), int(1)],
        rows.clone(),
    ] {
        let mut invalid = script.clone(); invalid.extend(extra);
        assert!(random_book(&invalid, 55).is_none());
    }
    let base = &script[..script.len() - rows.len()];
    for weights in [vec![(3, 50), (3, 50)], vec![(3, 40), (4, 50)], vec![(3, 0), (4, 100)],
        vec![(3, 50), (7, 50)], vec![(12, 100)]] {
        assert!(random_book(&[base, &table(&weights)].concat(), 55).is_none());
    }
    assert!(random_book(&script[..script.len() - 1], 55).is_none());
}

#[test]
fn books_and_protection_accept_only_absent_or_single_zero_period() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let period = || tag("[usable period]");
    let jobs = Jobs::default();
    let registration = Registration { fixed_attribute: 0, count: 1, maximum_rank: None, random_minimum: None };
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
