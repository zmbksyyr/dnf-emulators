use game::dungeons::Run;
use resources::dungeons::SoloDungeon;
use wire::{Packet, solo, solo_result};

pub(crate) fn clear_packets(
    run: &Run,
    definition: &SoloDungeon,
    last_kill: Option<u16>,
) -> impl Iterator<Item = Packet> {
    let room = &definition.rooms[run.room];
    let actors = run.current_monsters(room);
    let result = if room.tournament.is_some() {
        Some(solo::tournament_result(room.monsters.len() as u8, run.experience.clear_total()))
    } else if definition.tutorial.is_none()
        && actors.iter().any(|m| m.boss && m.nonblocking && m.cinematic_retirement)
        && !actors.iter().any(|m| m.boss && !m.nonblocking)
    {
        // 首领仅参与演出时，不能把最后击杀的普通怪物当成首领通报。
        None
    } else {
        Some(solo::boss_defeated(run, definition, last_kill))
    };
    result.into_iter().chain(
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
