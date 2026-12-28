use game::dungeons::Run;
use resources::dungeons::SoloDungeon;
use wire::{Packet, solo, solo_result};

pub(crate) fn clear_packets(
    run: &Run,
    definition: &SoloDungeon,
    last_kill: Option<u16>,
) -> impl Iterator<Item = Packet> {
    let room = &definition.rooms[run.room];
    let result = if room.tournament.is_some() {
        solo::tournament_result(room.monsters.len() as u8, run.experience.clear_total())
    } else {
        solo::boss_defeated(run, definition, last_kill)
    };
    std::iter::once(result).chain(
        (definition.tutorial.is_none() && room.tournament.is_none()).then(solo::cleared),
    )
}

pub(crate) fn settlement(
    started: u64,
    cleared: u64,
    earned: &game::dungeons::experience::Experience,
) -> [Packet; 3] {
    [
        solo_result::accepted(),
        solo_result::elapsed(started, cleared, earned.score),
        solo_result::rewards(earned),
    ]
}
