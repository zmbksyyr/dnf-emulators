use game::legions::Island;
use wire::{Packet, island};

pub(crate) fn clear(i: &Island) -> [Packet; 2] {
    [island::primary(i), island::additional()]
}
