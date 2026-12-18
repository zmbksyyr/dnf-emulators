use anyhow::Result;
use wire::{Packet, quests};

pub(crate) fn snapshots(
    level: u8,
    completed: &[u32],
    active: &[(u16, u32)],
    available: &[u16],
) -> Result<[Packet; 3]> {
    Ok([
        quests::completed(completed)?,
        quests::active_progress(active)?,
        quests::available(level, available)?,
    ])
}
