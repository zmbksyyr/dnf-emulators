use crate::handlers::characters::TownEntry;
use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result};
use wire::{Packet, character, equipment, inventory, settings, trade_locks};
impl App {
    pub(crate) fn roster_packet(&self, roles: &[store::RosterEntry]) -> Result<Packet> {
        character::roster(
            &self.wire,
            roles.iter().map(|(slot, role, templates, showcase)| {
                (
                    *slot,
                    role,
                    role.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        templates.iter().copied(),
                    ),
                    *showcase,
                )
            }),
        )
    }

    pub(crate) fn project_character_transition(
        &self,
        s: &Session,
        next: &mut Session,
        op: u16,
        now: u64,
        entry: Option<&TownEntry>,
        packets: &mut Vec<Packet>,
    ) -> Result<()> {
        let entering_town = s.scene == Scene::Selection && next.scene == Scene::Town;
        let selecting = op == 4 && s.selected.is_none() && next.selected.is_some();
        let mut hotkey_notice = None;
        if entering_town || selecting {
            // 收集箱只由普通频道入城时的当前角色和原生目录投影。
            packets.retain(|packet| {
                (packet.kind, packet.id) != (0, wire::NotiPacketType::COLLECT_BOX as u16)
            });
            hotkey_notice = self.db.hotkey_options()?.as_deref()
                .map(settings::hotkey_options).transpose()?;
            // 无保存值只保留现有的空热键模板，已保存时由当前账号完整投影。
            packets.retain(|packet| {
                (packet.kind, packet.id) != (0, wire::NotiPacketType::HOTKEY_OPTION as u16)
                    || (hotkey_notice.is_none() && packet.body == [0; 5])
            });
        }
        if op == 4
            && s.selected.is_none()
            && let Some(character) = next.selected
        {
            let options = self.db.character_options(character)?;
            let account = self.db.account_options()?;
            if let Some(packet) = packets
                .iter_mut()
                .find(|packet| packet.kind == 0 && packet.id == 173)
            {
                settings::account_options(
                    packet,
                    account.as_ref(),
                    &self.db.quick_chat(character)?,
                )?;
            }
            let index = packets
                .iter()
                .position(|packet| packet.kind == 1 && packet.id == 4)
                .context("缺少选角成功回包")?;
            packets.insert(index + 1, settings::character_options(&options));
            if let Some(packet) = hotkey_notice.take() {
                packets.insert(index + 2, packet);
            }
        }
        if entering_town {
            let entry = entry.context("缺少入城数据")?;
            let role = entry.role.as_ref();
            let id = role.id;
            let assets = &entry.assets;
            next.epic_fame_floor = self.epic_fame_floor(role, &entry.quests);
            let fame = entry.fame.max(next.epic_fame_floor);
            next.equipment_slot_unlocks = equipment::slot_unlocks(&entry.quests.completed);
            if role.experience.is_some() && !self.resources.catalog.experience.is_empty() {
                packets.extend(crate::projection::experience::experience(
                    role,
                    &self.resources.catalog,
                    false,
                )?);
            }
            if let Some(pets) = equipment::pet_registration(id, assets, &self.resources.items)? {
                let inventory = packets
                    .iter()
                    .position(|p| p.kind == 0 && matches!(p.id, 2 | 13))
                    .context("缺少入城角色和背包包")?;
                packets.insert(inventory, pets);
            }
            if let Some(packet) = packets
                .iter_mut()
                .find(|p| p.kind == 0 && p.id == 13 && p.body.first() == Some(&0))
            {
                *packet = inventory::main_inventory(&packet.body, assets, &self.resources.items)?;
            }
            if let Some(packet) = packets
                .iter_mut()
                .find(|p| p.kind == 0 && p.id == 13 && p.body.first() == Some(&2))
            {
                *packet = inventory::warehouse(assets, &self.resources.items);
            }
            if let Some(packet) = packets
                .iter_mut()
                .find(|p| p.kind == 0 && p.id == 13 && p.body.first() == Some(&12))
            {
                *packet = inventory::account_warehouse(assets, &self.resources.items)?;
            }
            if let Some(packet) = packets
                .iter_mut()
                .find(|p| p.kind == 0 && p.id == 13 && p.body.first() == Some(&1))
            {
                *packet = inventory::avatar_inventory(assets, &self.resources.items);
            }
            let pet_bag = inventory::pet_inventory(id, assets, &self.resources.items)?;
            if let Some(packet) = packets
                .iter_mut()
                .find(|p| p.kind == 0 && p.id == 13 && p.body.first() == Some(&7))
            {
                *packet = pet_bag;
            } else if pet_bag.body.len() > 3 {
                let index = packets
                    .iter()
                    .position(|p| p.kind == 0 && p.id == 13)
                    .context("缺少入城背包包")?;
                packets.insert(index, pet_bag);
            }
            let talismans = inventory::talisman_inventory(assets, &self.resources.items);
            if let Some(packet) = packets
                .iter_mut()
                .find(|p| p.kind == 0 && p.id == 13 && p.body.first() == Some(&46))
            {
                *packet = talismans;
            } else if talismans.body.len() > 3
                || assets.items.iter().any(|item| {
                    item.position.container == game::inventory::Container::Worn
                        && (u16::from(resources::items::TALISMAN_WORN_START)
                            ..u16::from(resources::items::TALISMAN_WORN_END))
                            .contains(&item.position.slot)
                })
            {
                let index = packets
                    .iter()
                    .position(|p| p.kind == 0 && p.id == 2)
                    .context("缺少入城装备包")?;
                packets.insert(index, talismans);
            }
            let medals = inventory::medal_inventory(assets, &self.resources.items);
            if let Some(packet) = packets
                .iter_mut()
                .find(|p| p.kind == 0 && p.id == 13 && p.body.first() == Some(&38))
            {
                *packet = medals;
            } else if medals.body.len() > 3 {
                let index = packets
                    .iter()
                    .position(|p| p.kind == 0 && p.id == 13)
                    .context("缺少入城背包包")?;
                packets.insert(index, medals);
            }
            let jades = inventory::jade_inventory(assets, &self.resources.items)?;
            let previous = packets
                .iter()
                .position(|p| p.kind == 0 && p.id == 13 && p.body.first() == Some(&47));
            if jades.body.len() > 3 {
                if let Some(index) = previous {
                    packets.remove(index);
                }
                let equipment = packets
                    .iter()
                    .position(|p| p.kind == 0 && p.id == 2 && p.body.first() == Some(&1))
                    .context("缺少入城装备包")?;
                packets.insert(equipment, jades);
            } else if let Some(index) = previous {
                packets[index] = jades;
            }
            let shape = self.unique_avatar_shape(next, assets);
            for packet in packets.iter_mut().filter(|p| p.kind == 0 && p.id == 2) {
                equipment::project_slot_unlocks(packet, next.equipment_slot_unlocks)?;
                equipment::project_actor(packet, id, assets, &self.resources.items)?;
                equipment::project_unique_avatar(packet, shape)?;
                character::project_fame(packet, fame)?;
            }
            if let Some(packet) = packets.iter_mut().find(|p| p.kind == 0 && p.id == 2265) {
                *packet = character::fame(id, fame);
            }
            next.trade_unlock_deadline = assets.next_trade_unlock(now);
            packets.extend(trade_locks::snapshot(trade_locks::rows(assets, now)));
            if !self.resources.quests.client_quests.is_empty()
                || next.equipment_slot_unlocks != 0
                || role.created
            {
                let updates = self.project_quest_snapshots(role, &entry.quests, Some(assets))?;
                if let Some(index) = packets.iter().position(|p| p.kind == 0 && p.id == 342) {
                    packets.retain(|p| p.kind != 0 || !matches!(p.id, 21 | 291 | 342));
                    packets.splice(index..index, updates);
                } else {
                    packets.extend(updates);
                }
            }
            if next.channel == 11 && next.solo.is_none() {
                self.append_collection_boxes(role, now, packets)?;
            }
            // 首次入城的完整角色初始化后恢复账号保存值。
            if let Some(packet) = hotkey_notice.take() {
                packets.push(packet);
            }
        }
        Ok(())
    }
}
