use anyhow::Result;
use game::Role;
use resources::Catalog;
use wire::{
    CharacterTemplate, Packet, character, quests,
    town::{self, Location, actor, book, permission},
};

pub(crate) fn loading() -> [Packet; 2] {
    [town::begin_loading(), town::end_loading()]
}

pub(crate) fn location(loc: Location, id: u16) -> Vec<Packet> {
    vec![loc.area_update(id), loc.users(id)]
}

pub(crate) fn enter(
    t: &CharacterTemplate,
    r: &Role,
    c: &Catalog,
    channel: u8,
    loc: Location,
    island_available: bool,
) -> Result<Vec<Packet>> {
    let mut out = vec![];
    for base in &t.town {
        let mut p = base.clone();
        match p.id {
            2 => actor(&mut p, r, c, channel)?,
            19 => p = book(r, c)?,
            5 => p = permission(c, island_available),
            23 => {
                out.extend(location(loc, r.id));
                continue;
            }
            24 => continue,
            22 => town::spawn(&mut p, r.id, loc)?,
            342 if r.created => p = quests::completed(&[])?,
            21 if r.created => p = quests::available(r.level, &[])?,
            2265 => p = character::fame(r.id, r.fame_floor(c)),
            _ => {}
        }
        out.push(p)
    }
    Ok(out)
}
