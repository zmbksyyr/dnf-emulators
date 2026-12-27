use super::{Category, Jobs, integer, sections, slot, text};
use crate::{items::SocketMaterial, pvf::{Archive, Token}};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeMap;

pub(super) fn equipment(archive: &mut Archive) -> Result<BTreeMap<u8, Vec<u16>>> {
    const PATH: &str = "etc/chn_equipmentsockettypelist.etc";
    if !archive.contains(PATH)? {
        return Ok(BTreeMap::new());
    }
    let tokens = archive.read_tokens(PATH)?;
    let mut current = None;
    let mut equipment = BTreeMap::new();
    for (tag, values) in sections(&tokens) {
        match (tag, values) {
            ("[equipment type]", [part]) => {
                let (category, index) = text(Some(part), 6).and_then(slot).context("装备徽章部位无效")?;
                ensure!(category == Category::Ordinary && current.replace(index).is_none(), "装备徽章部位重复");
            }
            ("[socket info]", values) if (1..=2).contains(&values.len()) => {
                let index = current.take().context("装备徽章孔缺少部位")?;
                let colors = values.iter().map(color).collect::<Option<Vec<_>>>().context("装备徽章孔色无效")?;
                ensure!(equipment.insert(index, colors).is_none(), "装备徽章孔重复");
            }
            ("[equipment list]" | "[/equipment list]" | "[/socket info]" | "[/socket]", []) => (),
            _ => anyhow::bail!("装备徽章孔资源字段无效"),
        }
    }
    ensure!(current.is_none() && !equipment.is_empty(), "装备徽章孔资源不完整");
    Ok(equipment)
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) enum Kind { Equipment, Avatar, Emblem }

pub(super) fn avatar_layout(default: &[Token], mut models: &[Token]) -> Option<Vec<u16>> {
    if models.is_empty() {
        return (default.len() <= 5).then(|| default.iter().map(color).collect())?;
    }
    let mut permanent = None;
    while !models.is_empty() {
        let [key, a, b, price, c, d, count, rest @ ..] = models else { return None };
        integer(Some(price))?;
        let count = usize::try_from(integer(Some(count))?).ok()?;
        if count > 5 { return None; }
        let (colors, next) = rest.split_at_checked(count)?;
        let colors = colors.iter().map(color).collect::<Option<Vec<_>>>()?;
        if integer(Some(key))? == 0 && [a, b, c, d].iter().all(|token| integer(Some(token)) == Some(0)) {
            permanent = Some(colors);
        }
        models = next;
    }
    permanent
}

pub(super) fn material(tokens: &[Token], jobs: &Jobs, kind: Kind) -> Option<SocketMaterial> {
    let mut minimum = None;
    let mut maximum = None;
    let mut owners = None;
    let mut mask = 0;
    let mut action = None;
    let mut stack = None;
    let mut places = None;
    let mut period = None;
    for (tag, values) in sections(tokens) {
        match tag {
            "[minimum level]" => {
                let [level] = values else { return None };
                if minimum.replace(u8::try_from(integer(Some(level))?).ok()?).is_some() { return None; }
            }
            "[maximum level]" => {
                let [level] = values else { return None };
                if maximum.replace(u8::try_from(integer(Some(level))?).ok()?).is_some() { return None; }
            }
            "[usable job]" if owners.is_none() => owners = Some(values),
            "[stackable type]" if stack.is_none() => stack = Some(values),
            "[action type]" if action.is_none() => action = Some(values),
            "[action usable place]" if places.is_none() => places = Some(values),
            "[usable period]" if period.is_none() => period = Some(values),
            "[usable job]" | "[stackable type]" | "[action type]" | "[action usable place]" => return None,
            "[avatar emblem target type]" if kind == Kind::Emblem && !values.is_empty() => {
                for value in values { mask |= color(value)?; }
            }
            "[check usable itemlevel]" | "[possible job and grow type]" | "[trade limit]"
                | "[expiration date]" | "[usable period]" | "[fatiguetime monthly delete]"
                | "[daily delete item]" | "[weekly delete item]" => return None,
            _ => (),
        }
    }
    let [system, tab] = stack? else { return None };
    if integer(Some(tab)) != Some(0) || !super::permanent_period(period) {
        return None;
    }
    let valid = match (kind, text(Some(system), 6)?, action) {
        (Kind::Equipment, "[etc]", Some([tag])) => text(Some(tag), 6) == Some("[add equipment socket]"),
        (Kind::Avatar, "[waste]", Some([tag, restriction])) => {
            text(Some(tag), 6) == Some("[add avatar socket]") && integer(Some(restriction)) == Some(2)
        }
        (Kind::Emblem, "[avatar emblem]", None) => mask != 0,
        _ => false,
    };
    if !valid || places.is_some_and(|values| !super::allows_town_use(values)) {
        return None;
    }
    if maximum.is_some_and(|level| level < minimum.unwrap_or(0)) {
        return None;
    }
    let owners = owners.unwrap_or_default();
    let jobs = if matches!(owners, [job] if text(Some(job), 6) == Some("[all]")) {
        Vec::new()
    } else {
        owners.iter().map(|job| jobs.labels.get(&text(Some(job), 6)?.to_ascii_lowercase()).copied())
            .collect::<Option<Vec<_>>>()?
    };
    Some(SocketMaterial { mask, avatar_drill: kind == Kind::Avatar, maximum, jobs })
}

pub(super) fn emblem_fame(tokens: &[Token], tables: &super::FameTables) -> u32 {
    let mut rarity = None;
    let mut base = 0;
    let mut additional = 0;
    for (tag, values) in sections(tokens) {
        match (tag, values) {
            ("[rarity]", [value]) => rarity = integer(Some(value)),
            ("[fame value]", [value]) => base = integer(Some(value)).unwrap_or(0),
            ("[add fame value]", [value]) => additional = integer(Some(value)).unwrap_or(0),
            ("[fame table]", [name, key]) => {
                if let Some(value) = text(Some(name), 6)
                    .and_then(|name| tables.get(&name.to_ascii_lowercase()))
                    .and_then(|table| table.get(&integer(Some(key))?)) {
                    base = *value;
                }
            }
            _ => (),
        }
    }
    let value = base.saturating_add(additional);
    if value > 0 {
        return value as u32;
    }
    match rarity {
        Some(0) => 12,
        Some(1) => 23,
        Some(2) => 35,
        Some(3) => 46,
        Some(4..) => 69,
        _ => 0,
    }
}

fn color(token: &Token) -> Option<u16> {
    Some(match text(Some(token), 6)? {
        "[A socket]" => 1,
        "[B socket]" => 2,
        "[C socket]" => 4,
        "[D socket]" => 8,
        "[S socket]" => 16,
        "[M socket]" => 0xffef,
        "[All socket]" => 0xffff,
        _ => return None,
    })
}

#[test]
fn socket_materials_accept_town_places_without_overriding_restrictions() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let place = || tag("[action usable place]");
    let period = || tag("[usable period]");
    let mut jobs = Jobs::default();
    jobs.labels.insert("[swordman]".into(), 0);
    for (kind, system, details, mask) in [
        (Kind::Equipment, "[etc]", vec![tag("[action type]"), word("[add equipment socket]")], 0),
        (Kind::Avatar, "[waste]", vec![tag("[action type]"), word("[add avatar socket]"), int(2)], 0),
        (Kind::Emblem, "[avatar emblem]", vec![
            tag("[avatar emblem target type]"), word("[A socket]"),
            tag("[avatar emblem target type]"), word("[C socket]"),
        ], 5),
    ] {
        let mut base = vec![
            tag("[stackable type]"), word(system), int(0),
            tag("[usable job]"), word("[swordman]"), tag("[maximum level]"), int(110),
        ];
        base.extend_from_slice(&details);
        let read = |extra: &[Token]| material(&[base.as_slice(), extra].concat(), &jobs, kind);
        for allowed in [
            vec![], vec![period(), int(0)], vec![place(), word("[all]")],
            vec![place(), word("[village]"), word("[dungeon]")],
        ] {
            let item = read(&allowed).unwrap();
            assert_eq!((item.mask, item.avatar_drill, item.maximum), (mask, kind == Kind::Avatar, Some(110)));
            assert_eq!(item.jobs, [0]);
        }
        for invalid in [
            vec![place()],
            vec![place(), word("[dungeon]")],
            vec![place(), word("[village]"), word("[unknown]")],
            vec![place(), word("[dungeon]"), place(), word("[village]")],
            vec![tag("[usable job]"), word("[all]")],
            vec![tag("[stackable type]"), word(system), int(0)],
            vec![period()],
            vec![period(), int(7)],
            vec![period(), int(0), period(), int(0)],
            vec![period(), int(0), tag("[expiration date]"), int(0)],
        ] {
            assert!(read(&invalid).is_none());
        }
        if kind != Kind::Emblem {
            assert!(read(&details).is_none());
        }
    }
}
