use anyhow::Result;
use game::Role;
use resources::Catalog;
use wire::{
    CharacterTemplate, Packet, character, quests,
    town::{self, Location, actor, book, permission},
};

/// 仅供同场目录使用。连接归属由宿主复核，角色号不能代替连接号。
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct TownPresence {
    pub channel: u8,
    pub character: u16,
    pub phase: usize,
    pub location: Location,
}

impl TownPresence {
    pub fn same_area(self, other: Self) -> bool {
        self.channel == other.channel
            && self.phase == other.phase
            && self.location.town == other.location.town
            && self.location.area == other.location.area
    }
}

impl crate::ClientSession {
    pub fn town_presence(&self, app: &crate::App) -> Option<TownPresence> {
        let s = &self.session;
        let region = s.town_region()?;
        let character = s.selected?;
        let role = s.role.as_ref()?;
        if app.check_account(s).is_err()
            || role.id != character
            || role.pending_tutorial.is_some()
            || s.tutorial_skip.is_some()
            || s.solo.is_some()
            || region == resources::shops::STARTING_ROOM
        {
            return None;
        }
        let (completed, active) = s.town_quests.as_deref()?;
        let phase = match s.channel {
            11 => app.resources.town_shops.public_town_phase(region, role.level, completed, active)?,
            91 => {
                let entrance = &app.resources.catalog.island_entrance;
                let recruit = entrance.recruit;
                if region != (recruit.town, recruit.area)
                    || s.island.stage != game::legions::Stage::Recruiting
                    || !entrance.allows_channel_entry(role.level, completed, active)
                {
                    return None;
                }
                0
            }
            _ => return None,
        };
        Some(TownPresence {
            channel: s.channel,
            character,
            phase,
            location: s.loc,
        })
    }
}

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
    if !r.skipped_cinematics.is_empty() {
        out.push(wire::settings::skipped_cinematics(r)?);
    }
    out.push(character::story_digest(r.story_digest_level.unwrap_or(0)));
    if !r.read_synopses.is_empty() {
        out.push(wire::settings::read_synopses(&r.read_synopses)?);
    }
    for base in &t.town {
        if base.id == 1352
            || (base.kind, base.id) == (0, wire::NotiPacketType::OFFER_SKILL_GUIDE as u16)
            || (base.kind == 0 && base.id == 1370)
            || (base.kind == 0 && base.id == wire::NotiPacketType::SYNOPSIS_TABLE_INFO as u16)
            || (base.kind, base.id) == (0, wire::NotiPacketType::DUNGEON_AND_LIFE_NPC as u16)
        {
            continue;
        }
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
    // 首次空通知使用已观察到的最早入城等级作为兼容下限，既有记录不受此限制。
    if r.offer_skill_guide_branch()
        && (!r.offer_skill_guides.is_empty()
            || channel == 11 && r.stage == 0 && r.level >= 43
                && r.offer_skill_guide_candidates(c).next().is_some())
    {
        let notice = wire::settings::offer_skill_guides(&r.offer_skill_guides)?;
        // 实际先完成技能书与城镇同步；现有模板没有 N402 时在入城通知末尾发送。
        let after_sync = out.iter()
            .rposition(|packet| packet.kind == 0 && matches!(packet.id, 19 | 23))
            .map_or(0, |index| index + 1);
        let index = out[after_sync..].iter()
            .position(|packet| packet.kind == 0 && packet.id == 402)
            .map_or(out.len(), |index| after_sync + index + 1);
        out.insert(index, notice);
    }
    if r.dungeon_life_opening_seen {
        out.push(wire::settings::dungeon_life_opening());
    }
    Ok(out)
}
