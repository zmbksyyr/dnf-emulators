mod packet_types;

pub use packet_types::{CmdPacketType, NotiPacketType, UdpPacketType};

use anyhow::{Context, Result, ensure};
use serde::Deserialize;

#[derive(Clone, Debug, PartialEq, Deserialize)]
pub struct Packet {
    pub kind: u8,
    pub id: u16,
    #[serde(deserialize_with = "from_hex")]
    pub body: Vec<u8>,
}
pub(crate) fn from_hex<'de, D: serde::Deserializer<'de>>(
    d: D,
) -> std::result::Result<Vec<u8>, D::Error> {
    hex::decode(String::deserialize(d)?).map_err(serde::de::Error::custom)
}
pub fn a(id: u16, body: impl Into<Vec<u8>>) -> Packet {
    Packet {
        kind: 1,
        id,
        body: body.into(),
    }
}
pub fn n(id: u16, body: impl Into<Vec<u8>>) -> Packet {
    Packet {
        kind: 0,
        id,
        body: body.into(),
    }
}

pub fn u16at(v: &[u8], p: usize) -> Result<u16> {
    Ok(u16::from_le_bytes(
        v.get(p..p + 2).context("short word")?.try_into()?,
    ))
}
pub fn u32at(v: &[u8], p: usize) -> Result<u32> {
    Ok(u32::from_le_bytes(
        v.get(p..p + 4).context("short dword")?.try_into()?,
    ))
}

pub(crate) fn var(out: &mut Vec<u8>, mut v: u32) {
    while v >= 128 {
        out.push((v as u8) | 128);
        v >>= 7;
    }
    out.push(v as u8)
}
pub(crate) fn message(out: &mut Vec<u8>, key: u8, b: &[u8]) {
    out.push(key);
    var(out, b.len() as u32);
    out.extend(b)
}
pub(crate) fn read_var(data: &mut &[u8]) -> Result<u32> {
    let mut acc = 0;
    for shift in (0..=28).step_by(7) {
        let (&byte, rest) = data.split_first().context("short protobuf")?;
        *data = rest;
        ensure!(shift < 28 || byte <= 15, "invalid varint");
        acc |= u32::from(byte & 127) << shift;
        if byte < 128 {
            return Ok(acc);
        }
    }
    anyhow::bail!("invalid protobuf")
}

pub mod character {
    pub use crate::{builders::characters::*, parsers::characters::*, templates::capacity};
    pub const CREATE: u16 = super::CmdPacketType::CREATE_CHARACTER as u16;
    pub const DELETE: u16 = super::CmdPacketType::DELETE_CHARACTER as u16;
    pub const CHECK_NAME: u16 = super::CmdPacketType::CHECK_DOUBLE_CHARACTER_NAME as u16;
    pub const CONFIRM_NAME: u16 = super::CmdPacketType::CHECK_PVP_PRIVATE_CHARACTER as u16;
    pub const CHANGE_GROW_TYPE: u16 = super::CmdPacketType::CHANGE_GROW_TYPE as u16;
    pub const CHANGE_SLOT: u16 = super::CmdPacketType::CHANGE_CHARAC_SLOT as u16;
    pub const CHANGE_UNIQUE_AVATAR: u16 = super::CmdPacketType::CHNANGE_UNIQUE_AVATAR_STATE as u16;
    pub const SKILL_INIT: u16 = super::CmdPacketType::SKILL_INIT as u16;
    pub const SKILL_QUICK_SLOT_SORT: u16 = super::CmdPacketType::SKILL_QUICK_SLOT_SORT as u16;
}

pub mod town {
    pub use crate::{builders::skills::*, builders::towns::*};
    #[derive(Clone, Copy, Debug, PartialEq)]
    pub struct Location {
        pub town: u32,
        pub area: u32,
        pub x: u16,
        pub y: u16,
        pub movement: u8,
    }
    impl Location {
        pub const fn new(town: u32, area: u32, x: u16, y: u16) -> Self {
            Self {
                town,
                area,
                x,
                y,
                movement: 0,
            }
        }
    }
}

pub mod asrahan {
    pub use crate::{builders::asrahan::*, parsers::asrahan::*};
    pub const COST_QUERY: u16 = super::CmdPacketType::RAID_ENTRY_COST_INFO as u16;
    pub const COST_INFO: u16 = super::NotiPacketType::RAID_ENTRY_COST_INFO as u16;
}

pub mod gift_boxes {
    pub use crate::{builders::gift_boxes::*, parsers::gift_boxes::*};
    pub const OPEN: u16 = super::CmdPacketType::USE_BOOSTER_ITEM as u16;
}

pub mod solo {
    pub use crate::{builders::dungeons::*, parsers::dungeons::*};
    pub const MAX_PERMISSION_ROUTES: usize = u8::MAX as usize - 1;
}

pub use crate::builders::{dungeons::result as solo_result, legions as island};

pub mod quests {
    pub use crate::{builders::quests::*, parsers::quests::*, templates::known_completed};
}

pub mod mailbox {
    pub use crate::{builders::mailbox::*, parsers::mailbox::*};
    pub const SEND: u16 = super::CmdPacketType::MAILBOX_SEND as u16;
    pub const MULTI_SEND: u16 = super::CmdPacketType::MULTI_MAILBOX_SEND as u16;
    pub const QUERY_RECIPIENT: u16 = super::CmdPacketType::QUERY_CHARAC_INFO_MAILBOX as u16;
    pub const EXTRACT: u16 = super::CmdPacketType::MAILBOX_EXTRACT_ITEM as u16;
    pub const OPEN: u16 = super::CmdPacketType::MAILBOX_OPEN as u16;
    pub const REMOVE: u16 = super::CmdPacketType::CHANGE_LETTER_STAT as u16;
    pub const LIST: u16 = super::NotiPacketType::MAILBOX_MAIL_LIST as u16;
    pub const ALARM: u16 = super::NotiPacketType::MAILBOX_ALARM as u16;
    pub const MAX_ATTACHMENTS: usize = u8::MAX as usize;
    pub const MAX_LETTERS: usize = u16::MAX as usize;
}

pub mod settings {
    pub use crate::{builders::settings::*, parsers::settings::*};
    pub const OFFER_SKILL_GUIDE_CHANGE: u16 = super::CmdPacketType::OFFER_SKILL_GUIDE_CHANGE as u16;
    pub const SYNOPSIS_READ: u16 = super::CmdPacketType::SYNOPSIS_READ as u16;
}

pub mod shop {
    pub use crate::{builders::shops::*, parsers::shops::*};
}

pub mod inventory {
    pub use crate::builders::inventory::*;
    pub use crate::parsers::inventory::{
        BagMove, GuardianGemMount, RepairRequest, position, warehouse_ticket_slot,
    };
    use game::inventory::{BAG_EQUIPMENT_PAGE, SHORTCUT_SLOTS};
    pub const MOUNT_GUARDIAN_GEM: u16 = super::CmdPacketType::USE_GEM as u16;
    pub(crate) const FIRST_SLOT: u16 = 9;
    pub(crate) const LAST_SLOT: u16 = FIRST_SLOT + BAG_EQUIPMENT_PAGE as u16 - 1;
    pub(crate) const FIRST_SHORTCUT: u16 = FIRST_SLOT - SHORTCUT_SLOTS as u16;
}

pub use crate::builders::equipment;

pub mod consumables {
    pub use crate::parsers::inventory::consumables::*;
    pub const USE: u16 = super::CmdPacketType::USE_STACKABLE as u16;
}

pub mod discard {
    pub use crate::parsers::inventory::discard::*;
}

pub mod disassembly {
    pub use crate::parsers::inventory::disassembly::NpcDisassembly;
    pub const DISJOINT_ITEM: u16 = super::CmdPacketType::DISJOINT_ITEM as u16;
}

pub mod sorting {
    pub use crate::builders::inventory::sorting::*;
    pub use crate::parsers::inventory::sorting::*;
    pub const LOCK: u16 = super::CmdPacketType::REQUEST_ITEM_SORT_LOCK as u16;
    pub const UNLOCK: u16 = super::CmdPacketType::REQUEST_ITEM_SORT_UNLOCK as u16;
}

pub mod trade_locks {
    pub use crate::builders::inventory::trade_locks::*;
    pub use crate::parsers::inventory::trade_locks::*;
    pub const LOCK: u16 = super::CmdPacketType::REQUEST_ITEM_LOCK as u16;
    pub const REQUEST_UNLOCK: u16 = super::CmdPacketType::REQUEST_ITEM_UNLOCK as u16;
    pub const CANCEL_UNLOCK: u16 = super::CmdPacketType::REQUEST_ITEM_UNLOCK_CANCEL as u16;
}

pub mod dimensional {
    pub use crate::parsers::equipment::dimensional::*;
    pub const INVEST: u16 = super::CmdPacketType::INVEST_ITEM_AMPLIFY_OPTION as u16;
}

pub mod enchant {
    pub use crate::parsers::equipment::enchant::*;
    pub const APPLY_BEAD: u16 = super::CmdPacketType::ENCHANT_BY_BEAD as u16;
}

pub mod forging {
    pub use crate::parsers::equipment::forging::*;
    pub const FORGE: u16 = super::CmdPacketType::UPGRADE_ITEM_SEPARATE as u16;
}

pub mod fusion {
    pub use crate::builders::equipment::fusion::*;
    pub use crate::parsers::equipment::fusion::*;
    pub const FUSE: u16 = super::CmdPacketType::EQUIPMENT_AMALGAMATION as u16;
    pub const SEPARATE: u16 = super::CmdPacketType::EQUIPMENT_DIVISION as u16;
}

pub mod gear_growth {
    pub use crate::builders::equipment::gear_growth::*;
    pub use crate::parsers::equipment::gear_growth::*;
    pub const GROW: u16 = super::CmdPacketType::GROW_NEW_RANDOM_OPTION_IMPROVE as u16;
}

pub mod gear_upgrade {
    pub use crate::parsers::equipment::gear_upgrade::*;
    pub const UPGRADE: u16 = super::CmdPacketType::REQUEST_EQUIPMENT_SEON_UPGRADE as u16;
}

pub mod inheritance {
    pub use crate::parsers::equipment::inheritance::*;
    pub const INHERIT: u16 = super::CmdPacketType::EQUIPMENT_CARVING as u16;
}

pub mod quality_box {
    pub use crate::parsers::equipment::quality_box::*;
    pub const USE: u16 = super::CmdPacketType::RESET_ITEM_ATTR as u16;
}

pub mod reinforcement {
    pub use crate::parsers::equipment::reinforcement::*;
    pub const USE_TICKET: u16 = super::CmdPacketType::UPGRADE_ITEM as u16;
}

pub mod runes {
    pub use crate::parsers::equipment::runes::*;
    pub const MOUNT: u16 = super::CmdPacketType::EQUIP_RUNE as u16;
    pub const REMOVE: u16 = super::CmdPacketType::REMOVE_RUNE as u16;
}

pub mod sockets {
    pub use crate::parsers::equipment::sockets::*;
    pub const INLAY: u16 = super::CmdPacketType::USE_EMBLEM_FOR_EQUIPMENT as u16;
    pub const OPEN: u16 = super::CmdPacketType::ADD_EQUIPMENT_SOCKET as u16;
    pub const AVATAR_INLAY: u16 = super::CmdPacketType::USE_EMBLEM as u16;
    pub const AVATAR_OPEN: u16 = super::CmdPacketType::ADD_AVATAR_SOCKET as u16;
}
