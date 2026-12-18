use crate::{App, ClientSession};
use anyhow::{Result, ensure};
use game::inventory::Position;
use serde::Deserialize;
use wire::{Packet, builders::inventory::bag_slot_update};

#[derive(Clone, Debug, PartialEq, serde::Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Binding {
    pub connection: u64,
    pub role: Option<u16>,
    pub scene: String,
}

impl ClientSession {
    pub fn binding(&self, connection: u64) -> Binding {
        Binding {
            connection,
            role: self.session.selected,
            scene: format!("{:?}", self.session.scene),
        }
    }
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Frame {
    slot: u16,
    #[serde(default)]
    empty: bool,
    packet: Option<Packet>,
}

impl App {
    /// Build both views from one account-scoped read so the comparison cannot race an edit.
    pub fn preview_inventory(
        &self,
        role: u16,
        frames: &[Frame],
    ) -> Result<(Vec<Packet>, Vec<Packet>)> {
        let assets = self.assets(role)?;
        let mut packets = vec![];
        let mut official = vec![];
        for frame in frames {
            ensure!((9..=64).contains(&frame.slot), "equipment bag slot only");
            let pos = Position::bag(frame.slot - 9)?;
            let base = bag_slot_update(frame.slot, pos, &assets, &self.resources.items)?;
            let packet = if let Some(p) = &frame.packet {
                ensure!(
                    !frame.empty
                        && p.kind == 0
                        && p.id == base.id
                        && p.body.len() == base.body.len()
                        && p.body.get(..5) == base.body.get(..5),
                    "invalid notification shape"
                );
                p.clone()
            } else if frame.empty {
                let mut copy = assets.clone();
                copy.items.retain(|i| i.position != pos);
                bag_slot_update(frame.slot, pos, &copy, &self.resources.items)?
            } else {
                base.clone()
            };
            official.push(base);
            packets.push(packet);
        }
        Ok((packets, official))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use resources::items::ItemCatalog;
    use std::path::Path;

    #[test]
    fn empty_slot_preview_preserves_official_frame_and_inventory() -> Result<()> {
        let mut app = App::fixture(Path::new(":memory:"), None)?;
        app.resources.items = ItemCatalog::parse(
            br#"[{"template":12,"name":"Title","max_stack":1,
            "equipment_slot":1,"client_equipment":{"template":812000,"durability":25}}]"#,
        )?;
        let edit = serde_json::from_str(
            r#"{"revision":0,"operation":{"action":"grant","template":12,"quantity":1}}"#,
        )?;
        let saved = app.edit_assets(2, edit, 0)?;
        let frames: Vec<Frame> = serde_json::from_str(r#"[{"slot":9,"empty":true},{"slot":9}]"#)?;
        let (test, official) = app.preview_inventory(2, &frames)?;
        assert_eq!(official[0], official[1]);
        assert_ne!(test[0], official[0]);
        assert_eq!(test[1], official[1]);
        assert_eq!(app.assets(2)?, saved);
        Ok(())
    }
}
