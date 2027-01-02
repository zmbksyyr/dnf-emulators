use super::{Packet, a, character, u16at};

pub fn rejected(op: u16, request: &[u8]) -> Vec<Packet> {
    match op {
        super::gift_boxes::OPEN => vec![super::gift_boxes::rejected(false)],
        35 | 38 | 48 | 197 | 368 | 439 | 623 | 863 | 1426 | super::settings::OFFER_SKILL_GUIDE_CHANGE => vec![],
        15 => vec![a(15, [0, 9, 0])],
        16 => vec![a(16, [0, 9, 0, 0])],
        character::CREATE | character::DELETE => vec![a(op, [0, 2, 0])],
        character::CHANGE_GROW_TYPE => vec![a(op, [0, 7, 0])],
        character::CONFIRM_NAME => vec![a(op, [0, 0x97, 0])],
        45 => vec![a(45, [0, 18, 0])],
        1633 => vec![a(1633, [0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0])],
        18 => vec![a(18, [0, 123, 0, 4, 0, 0, 0, 8, 0, 24, 123])],
        19 => vec![super::inventory::move_rejected(request)],
        20 => vec![super::sorting::acknowledgment(
            request.first().copied().unwrap_or_default(),
            false,
        )],
        23 => vec![a(23, [0, 17, 0])],
        super::sorting::LOCK | super::sorting::UNLOCK => vec![a(op, [0, 19])],
        super::trade_locks::LOCK..=super::trade_locks::CANCEL_UNLOCK => {
            vec![super::trade_locks::rejected(op)]
        }
        super::runes::MOUNT | super::runes::REMOVE => vec![a(op, [0, 0, 0])],
        super::fusion::FUSE | super::fusion::SEPARATE => vec![super::fusion::failed(op, 19)],
        29 => vec![a(29, [0, 217, 0])],
        super::consumables::USE => super::consumables::UseItem::parse(request)
            .map(|use_item| vec![use_item.ack(false)])
            .unwrap_or_else(|_| vec![a(op, [0, 123, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0])]),
        39 => {
            let [lo, hi] = u16at(request, 0).unwrap_or_default().to_le_bytes();
            vec![a(39, [0, 18, 0, lo, hi])]
        }
        70 | 71 => vec![super::solo_result::card_ack(op, false)],
        449 => vec![super::solo::tournament_cards(false)],
        507 => vec![super::town::stackable_action_failure(request, 19)],
        super::reinforcement::USE_TICKET | super::forging::FORGE | super::sockets::AVATAR_OPEN => {
            vec![a(op, [0, 0, 0])]
        }
        2043..=2046 | 2143 => vec![a(op, [0, 0x55, 1])],
        _ => vec![a(op, [0, 19, 0])],
    }
}
