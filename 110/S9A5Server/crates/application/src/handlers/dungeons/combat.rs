use super::BattleProgress;
use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::inventory::Assets;
use resources::dungeons::SoloDungeon;
use wire::{
    Packet, a, inventory, n, solo as solo_wire,
    solo::{DeathReport, layer_packet, map_packet, monster_drops},
    town::{book, crystals},
};

impl Session {
    pub fn solo_death_deadline(&self) -> Option<u64> {
        self.solo_death_deadline.filter(|_| {
            self.scene == Scene::Solo
                && self.solo.as_ref().is_some_and(|run| run.loaded && run.dead)
        })
    }
}

impl App {
    pub(super) fn solo_combat(
        &self,
        next: &mut Session,
        op: u16,
        body: &[u8],
        definition: &SoloDungeon,
        now: u64,
        progress: &mut BattleProgress,
    ) -> Result<Option<Vec<Packet>>> {
        let role = next.role.as_ref().context("缺少战斗角色")?;
        let id = role.id;
        let items = &self.resources.items;
        let run = next.solo.as_mut().context("缺少当前副本")?;
        let packets = match op {
            37 => {
                let mut packets = vec![a(37, [1])];
                if run.confirm_loaded() {
                    // 重新入场须再次加载，同一房间重发确认不重置计时。
                    next.solo_room_loaded_at = definition.rooms[run.room].scripted_warp.map(|_| now);
                    if run.current_map() == definition.rooms[run.room].map {
                        next.solo_rebuild_original = false;
                    }
                    packets.extend([book(role, &self.resources.catalog)?, n(30, [0; 5])]);
                    if run.recover_story_retirements(definition, now) {
                        progress.cleared = true;
                        progress.cleared_map = Some(run.current_map());
                    }
                    for (key, drops) in run.defeated() {
                        packets.push(monster_drops(id, key, &drops, items)?);
                    }
                    if let Some(key) = run.display_retirement() {
                        packets.push(monster_drops(id, key, &[], items)?);
                    }
                    if run.dead {
                        next.solo_death_deadline = run.revival_deadline(definition, now);
                        let [lo, hi] = id.to_le_bytes();
                        packets.push(n(32, [lo, hi, 0, 0]));
                    }
                    if run.cleared.is_some() {
                        packets.extend(crate::projection::dungeons::clear_packets(
                            run, definition, None,
                        ));
                    }
                }
                packets
            }
            117 if run.loaded && !run.dead => {
                let room = &definition.rooms[run.room];
                let boss = solo_wire::boss_report_key(body, id).and_then(|key| {
                    run.keys().iter().copied().zip(run.current_monsters(room))
                        .find(|(k, m)| *k == key && m.boss && room.tournament.is_none())
                });
                match boss {
                    // 末房还有后续战斗层时，当前首领不代表最终清场对象。
                    Some((_, m)) if !m.nonblocking
                        && definition.tutorial.is_none()
                        && run.room + 1 == definition.rooms.len()
                        && !room.return_to_original
                        && run.current_map() != room.final_map() => vec![n(115, [0, 0])],
                    Some((key, m)) if !m.nonblocking => {
                        vec![solo_wire::boss_status(key, run.cleared.is_some())]
                    }
                    Some((_, m)) if m.cinematic_retirement && run.cleared.is_some()
                        && definition.tutorial.is_none() => vec![n(115, [0, 0])],
                    _ => {
                        crate::diagnostics::reject("validate", "invalid_boss_report");
                        vec![]
                    }
                }
            }
            38 if run.loaded && !run.dead => vec![],
            18 if run.loaded && !run.dead => vec![crystals(body)?],
            45 => {
                let (cell, next_layer) =
                    crate::diagnostics::parsed(solo_wire::room_destination(body))?;
                let mut packets = vec![a(op, [1])];
                if next_layer {
                    if run.switch_layer(definition, cell)? {
                        packets.push(layer_packet(run, definition, items, next.solo_rebuild_original)?);
                    }
                } else {
                    let elapsed = next.solo_room_loaded_at.map_or(0, |start| now.saturating_sub(start));
                    run.walk_after_loading(definition, cell, elapsed)?;
                    next.solo_room_loaded_at = None;
                    if definition.adjacent_hunt().is_some_and(|hunt| run.room == hunt.boss_room) {
                        // 只有本次连接已创建原房，才能复用客户端保留的对象。
                        if next.solo_hunt_room_seen && run.adjacent_hunt_ready(definition) {
                            packets.push(solo_wire::reused_map_packet(run, definition, 0));
                        } else {
                            packets.push(map_packet(run, definition, items)?);
                        }
                        next.solo_hunt_room_seen = true;
                    } else {
                        packets.push(map_packet(run, definition, items)?);
                    }
                }
                packets
            }
            39 => {
                let DeathReport {
                    object,
                    grants_drops,
                    credits_experience,
                    quest_object_candidate,
                    reporter,
                } = crate::diagnostics::parsed(DeathReport::parse(body, id))?;
                let key = u16::try_from(object)?;
                if quest_object_candidate && run.can_acknowledge_quest_object(&definition.rooms[run.room], key) {
                    return Ok(Some(vec![a(39, [1])]));
                }
                let cinematic = !grants_drops && reporter == u16::MAX;
                let defeat = run.kill(definition, key, now, grants_drops, cinematic)?;
                let drops = defeat.as_ref().map_or(&[][..], |defeat| &defeat.drops);
                let mut packets = vec![a(39, [1]), monster_drops(id, key, drops, items)?];
                if let Some(defeat) = defeat {
                    for retired in defeat.retired_keys {
                        packets.push(monster_drops(id, retired, &[], items)?);
                    }
                    if grants_drops {
                        progress.killed = Some((key, defeat.template));
                        progress.collection_retirements = defeat.collection_retirements;
                        if credits_experience {
                            progress.experience = defeat.experience;
                        }
                        progress.boss = defeat.boss;
                    } else {
                        progress.retired_actor = Some(defeat.template);
                    }
                    progress.cleared = defeat.cleared;
                    progress.cleared_map = defeat.cleared_map;
                    if defeat.cleared {
                        if defeat.cinematic_retirement && let Some(destination) = definition.tutorial {
                            progress.tutorial_exit = Some((destination, key));
                        }
                        // 末次击杀可以没有经验，通关仍须记下这一刻是否有药效。
                        progress.capture_clear_potion = definition.clear_reward(run.difficulty) != 0;
                        packets.extend(crate::projection::dungeons::clear_packets(
                            run,
                            definition,
                            Some(key),
                        ));
                    } else if run.finish_requested_layer(definition)? {
                        packets.push(layer_packet(run, definition, items, next.solo_rebuild_original)?);
                    }
                }
                packets
            }
            40 => {
                let mut packets = vec![a(40, [1])];
                if run.die()? {
                    next.solo_death_deadline = run.revival_deadline(definition, now);
                    let [lo, hi] = id.to_le_bytes();
                    packets.push(n(32, [lo, hi, 0, 0]));
                }
                packets
            }
            41 => {
                if definition.tutorial.is_none() {
                    ensure!(
                        solo_wire::revival_target(body)? == id,
                        "复活目标与当前角色不符"
                    );
                }
                run.revive(definition, now, next.solo_death_deadline)?;
                next.solo_death_deadline = None;
                let [lo, hi] = id.to_le_bytes();
                vec![a(41, [1, lo, hi]), n(32, [lo, hi, 1, 0])]
            }
            449 | 450 if definition.rooms[run.room].tournament.is_some()
                && run.can_confirm_result() =>
            {
                crate::diagnostics::parsed(wire::checked(body, if op == 449 { 0 } else { 2 }))?;
                self.check_solo_result(next.selected, run)?;
                if op == 449 {
                    vec![solo_wire::tournament_cards(true)]
                } else {
                    // 两组牌均为空，无论选哪一组、哪一张都不产生奖励。
                    crate::diagnostics::reject("validate", "tournament_cards_empty");
                    vec![a(450, [0, 0, 0])]
                }
            }
            _ => return Ok(None),
        };
        Ok(Some(packets))
    }

    pub(crate) fn expire_solo_death(
        &self,
        session: &mut Session,
        now: u64,
    ) -> Result<Option<Vec<Packet>>> {
        if !session
            .solo_death_deadline()
            .is_some_and(|deadline| now >= deadline)
        {
            return Ok(None);
        }
        let character = session.selected.context("缺少死亡返城角色")?;
        let mut next = session.clone();
        let mut packets = next.exit_solo(&self.resources.catalog)?;
        self.append_town_updates(session, &mut next, None, false, &mut packets)?;
        self.db
            .checkpoint_solo(character, session.solo.as_ref(), None)?;
        *session = next;
        Ok(Some(packets))
    }

    pub(crate) fn pickup_solo(&self, s: &mut Session, b: &[u8], now: u64) -> Result<Vec<Packet>> {
        let character = s.selected.context("缺少拾取角色")?;
        let run = s.solo.as_mut().context("缺少当前副本")?;
        let drop = run.pickup(crate::diagnostics::parsed(solo_wire::pickup_key(b))?)?;
        crate::diagnostics::record(|f| {
            f.item = Some(drop.template);
            f.quantity = Some(drop.quantity);
        });
        let mut next = run.clone();
        next.collected(drop.key);
        next.mark_checkpoint(now);
        let packets = self.db.collect_solo_drop(
            character,
            run,
            &next,
            drop.key,
            |before, assets, role| {
                if drop.template == 0 {
                    let limit = self
                        .resources
                        .account_warehouse_rules
                        .as_ref()
                        .map(|rules| rules.carry_limit(role.level))
                        .transpose()?;
                    assets.credit_pickup(drop.quantity, limit)?;
                    return Ok(vec![
                        wire::a(43, [1]),
                        solo_wire::gold_picked_up(drop.key, character, drop.quantity),
                        inventory::gold_update(assets),
                    ]);
                }
                let definition = self.resources.items.get(drop.template)?;
                // 续局只发落地时已确定的装备。缺少词条时不能让 grant 按新模板补发或重抽。
                if drop.durability.is_some() || definition.client_equipment.is_some() {
                    ensure!(
                        drop.durability.is_some()
                            && drop.quantity == 1
                            && definition.ordinary_shop_equipment()
                            && definition.has_growth_options() == drop.fixed_growth.is_some()
                            && (drop.growth_exp.is_none() || drop.fixed_growth.is_some()),
                        "地面装备与当前定义不一致"
                    );
                }
                assets.grant(
                    definition,
                    drop.quantity,
                    drop.fixed_growth
                        .map_or(serde_json::Value::Null, |options| {
                            Assets::growth_metadata(options, drop.growth_exp.unwrap_or_default())
                        }),
                )?;
                if let Some(durability) = drop.durability {
                    let item = assets
                        .items
                        .iter_mut()
                        .find(|item| item.identity() == (character, before.next_item_id))
                        .context("掉落装备缺少背包实例")?;
                    item.durability = Some(durability);
                }
                assets.items.sort_by_key(|entry| entry.position);
                let (update, slot) = inventory::pickup_inventory(
                    before,
                    assets,
                    &self.resources.items,
                    drop.template,
                    drop.quantity,
                )?;
                Ok(vec![
                    wire::a(43, [1]),
                    solo_wire::picked_up(drop.key, character, slot),
                    update,
                ])
            },
        )?;
        if drop.template == 0 {
            crate::diagnostics::record(|f| f.gold_delta = Some(i64::from(drop.quantity)));
        }
        *run = next;
        Ok(packets)
    }
}
