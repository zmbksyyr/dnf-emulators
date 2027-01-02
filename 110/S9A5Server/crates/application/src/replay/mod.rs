use super::{
    App,
    handlers::inventory::AssetRoute,
    session::{Scene, Session},
};
use anyhow::Result;
use std::collections::VecDeque;
use wire::rejected;

// TCP request numbers wrap. Keep only recent committed mutations and replay
// their acknowledgements without publishing obsolete town or dungeon changes.
#[derive(Default)]
pub(crate) struct RecentRequests {
    receipts: VecDeque<(u16, u16, Vec<u8>, ReceiptProjection)>,
    pending_walk: Option<LoadingRoom>,
}

struct ReceiptProjection {
    ack: Vec<wire::Packet>,
    warehouse_shared_slots: Vec<u16>,
}

#[derive(PartialEq)]
struct LoadingRoom {
    character: u16,
    run: u64,
    room: usize,
    map: u32,
}

impl LoadingRoom {
    fn current(s: &Session) -> Option<Self> {
        let run = s.solo.as_ref()?;
        if s.scene != Scene::Solo || run.loaded || run.dead || run.cleared.is_some() {
            return None;
        }
        Some(Self {
            character: s.selected?,
            run: run.id,
            room: run.room,
            map: run.current_map(),
        })
    }
}

impl RecentRequests {
    pub(crate) fn dispatch(
        &mut self,
        app: &App,
        session: &mut Session,
        op: u16,
        seq: u16,
        body: &[u8],
        at: u64,
    ) -> Result<Vec<wire::Packet>> {
        app.check_account(session)?;
        let asset = app.asset_route(op, body);
        if op == wire::gift_boxes::OPEN
            && self.receipts.iter().any(|(number, id, _, _)| *number == seq && *id == op)
        {
            crate::diagnostics::record(|facts| facts.replayed = true);
            return app.restore_gift_box_retry(session);
        }
        let mail_send = matches!(op, wire::mailbox::SEND | wire::mailbox::MULTI_SEND);
        let scoped;
        let receipt_body = if mail_send {
            let Some(sender) = session.mailbox_sender_character() else {
                return app.dispatch(session, op, body, at);
            };
            // 重选后仍保留寄件回执。只有原角色的同一请求才能重发确认。
            scoped = [sender.to_le_bytes().as_slice(), body].concat();
            if self.receipts.iter().any(|(n, id, b, _)| *n == seq && *id == op && b != &scoped) {
                crate::diagnostics::reject("validate", "mail_sequence_changed");
                return Ok(vec![wire::mailbox::compat_rejected(op, 17)?]);
            }
            scoped.as_slice()
        } else if matches!(asset, Some(AssetRoute::Discard)) {
            &body[..4 + wire::u32at(body, 0)? as usize]
        } else if op == 21 {
            wire::shop::Purchase::buy_body(body).unwrap_or(body)
        } else {
            body
        };
        // 选角时的旧卖单仍交给场景静默处理，入城后再核对成交记录。
        let track = mail_send || (op == 22 && session.scene != Scene::Selection)
            || (op == wire::character::SKILL_INIT && session.can_reset_skills())
            // C331 空列表只读当前角色的指令，不保留跨角色的旧读取回执。
            || (op == 331 && body != [0])
            || matches!(
                asset,
                Some(
                    AssetRoute::Gear
                        | AssetRoute::Discard
                        | AssetRoute::Crafting
                        | AssetRoute::Inventory
                        | AssetRoute::Durability
                        | AssetRoute::Repair
                )
            )
            || matches!(op, 21 | wire::character::CREATE | wire::character::DELETE | wire::character::CHANGE_SLOT
                | 12 | 13 | 15 | 16 | 28 | 29 | 39..=42 | 45 | 72 | 132 | 1422 | 2043..=2046 | 2143
                | wire::gift_boxes::OPEN);
        // 只重放本连接实际换房后、尚未确认加载的最后一条普通移动。
        // 同一地图可能连续用于不同格，换序号时仍要逐字核对原请求。
        let walk = op == 45
            && session.channel == 11
            && wire::solo::room_destination(body).is_ok_and(|(_, layer)| !layer);
        let pending = if walk
            && self.pending_walk.is_some()
            && self.pending_walk == LoadingRoom::current(session)
        {
            self.receipts
                .iter()
                .rev()
                .find(|(_, id, _, _)| *id == 45)
                .filter(|(_, _, request, _)| request == body)
        } else {
            None
        };
        // 普通副本和大会的下一局可以复用 C72 的序号和内容。局内重查当前结算，
        // 离场后同一请求仍可重发确认包。
        let solo_result = op == 72 && session.solo.is_some();
        if track && !solo_result
            && let Some((number, _, _, receipt)) = self
                .receipts
                .iter()
                .rev()
                .find(|(n, id, b, _)| *n == seq && *id == op && b == receipt_body)
                .or(pending)
        {
            crate::diagnostics::record(|f| f.replayed = true);
            if op == 1422 {
                return if session.batch_offer.is_some() {
                    app.dispatch(session, op, body, at)
                } else {
                    Ok(rejected(op, body))
                };
            }
            if walk && pending.is_none_or(|(n, _, _, _)| n != number) {
                return Ok(rejected(op, body));
            }
            match asset {
                Some(AssetRoute::Gear) => return app.restore_gear_retry(session, op, body),
                Some(
                    AssetRoute::Discard
                    | AssetRoute::Crafting
                    | AssetRoute::Shop
                    | AssetRoute::Inventory,
                ) => {
                    return app.restore_inventory_retry(
                        session,
                        op,
                        body,
                        at,
                        &receipt.warehouse_shared_slots,
                    );
                }
                Some(AssetRoute::Repair) => return Ok(rejected(op, body)),
                _ => {}
            }
            if matches!(op, wire::character::CREATE | wire::character::DELETE) {
                let mut packets = rejected(op, body);
                if session.can_manage_characters() {
                    packets.extend(app.dispatch(session, 8, &[], at)?);
                }
                return Ok(packets);
            }
            if op == 331 {
                // 先前请求已经提交，只读回同一角色的当前覆盖，避免晚到确认恢复旧指令。
                if receipt.ack.is_empty() || session.scene == Scene::Selection {
                    return Ok(Vec::new());
                }
                let Some(id) = session.selected.filter(|id| session.role.as_ref().is_some_and(|r| r.id == *id)) else {
                    return Ok(Vec::new());
                };
                let role = game::Repository::get(&app.db, id)?;
                return Ok(vec![wire::builders::skills::command_ack(&role, &app.resources.catalog)?]);
            }
            if op == wire::character::CHANGE_SLOT {
                if !session.can_manage_characters() {
                    return Ok(rejected(op, body));
                }
                let mut packets = receipt.ack.clone();
                packets.extend(app.dispatch(session, 8, &[], at)?);
                return Ok(packets);
            }
            return Ok(receipt.ack.clone());
        }
        let consumes_revival_coin = op == 41 && session.solo_death_deadline().is_some();
        let from = session
            .solo
            .as_ref()
            .filter(|run| walk && run.loaded)
            .map(|run| (run.id, run.room));
        let had_account = session.account.is_some();
        let packets = app.dispatch_routed(session, op, body, at, asset)?;
        if op == 45 {
            self.pending_walk = LoadingRoom::current(session)
                .filter(|next| from.is_some_and(|(id, room)| next.run == id && next.room != room));
        } else if self.pending_walk.is_some() && self.pending_walk != LoadingRoom::current(session)
        {
            self.pending_walk = None;
        }
        // 高阶建队失败或错区静默均须按当前资格重新判断，其他既有请求仍按成功应答记录。
        let advanced_party = op == wire::CmdPacketType::SET_PARTY_INFO as u16
            && wire::parsers::legions::advanced_party_request(body).is_some();
        if (advanced_party || mail_send || matches!(op, 19 | 21 | 22 | 28 | 29 | 132 | 331 | wire::character::SKILL_INIT | wire::gift_boxes::OPEN))
            && !packets
                .iter()
                .any(|p| p.kind == 1 && p.id == op && p.body.first() == Some(&1))
        {
            return Ok(packets);
        }
        // 预览未离场，不产生可在城镇重放的收据。
        if solo_result && session.solo.is_some() {
            return Ok(packets);
        }
        if track {
            if op == wire::character::SKILL_INIT {
                // 保留旧请求的防重记录，不再回送重置前的槽位、等级和点数。
                for (_, id, _, receipt) in &mut self.receipts {
                    if matches!(*id, 28 | 29) {
                        receipt.ack.clear();
                    }
                }
            }
            if self.receipts.len() == 64 {
                self.receipts.pop_front();
            }
            let ack = if consumes_revival_coin {
                // The client's success handler debits a coin before the balance update.
                rejected(op, body)
            } else {
                packets
                    .iter()
                    .filter(|p| p.kind == 1 && p.id == op)
                    .cloned()
                    .collect()
            };
            // 金库开通和升级正文不包含材料模板，记录成交时实际变动的共享槽。
            let warehouse_shared_slots = if matches!(op, 305 | 306) {
                packets
                    .iter()
                    .filter(|p| p.kind == 0 && p.id == 14 && p.body.starts_with(&[0, 1, 0]))
                    .filter_map(|p| wire::u16at(&p.body, 3).ok())
                    .filter(|&slot| resources::items::shared_material_template(slot).is_some())
                    .collect()
            } else {
                Vec::new()
            };
            self.receipts.push_back((
                seq,
                op,
                receipt_body.to_vec(),
                ReceiptProjection { ack, warehouse_shared_slots },
            ));
        } else if op == 7 {
            self.receipts.retain_mut(|(_, id, body, receipt)| match *id {
                // 重选后保留已执行技能操作的请求标记，不向新角色重放旧确认。
                28 | 29 | 331 | wire::character::SKILL_INIT => {
                    receipt.ack.clear();
                    true
                }
                19 => {
                    body.first() == Some(&12)
                        || body.get(11) == Some(&12)
                        || wire::inventory::BagMove::parse(body)
                            .is_ok_and(|request| request.uses_shared_materials())
                }
                20 => body.first() == Some(&12),
                // 重选后保留已成交的买卖记录，防止旧卖单再次卖出当前角色同格物品。
                21 | 22 | wire::quality_box::USE | wire::mailbox::SEND | wire::mailbox::MULTI_SEND | wire::gift_boxes::OPEN => true,
                wire::dimensional::INVEST => body.get(4) == Some(&2),
                wire::sorting::LOCK | wire::sorting::UNLOCK => body.first() == Some(&12),
                wire::trade_locks::LOCK..=wire::trade_locks::CANCEL_UNLOCK => true,
                wire::character::CREATE | wire::character::DELETE | wire::character::CHANGE_SLOT => true,
                _ => matches!(*id, 18 | 305..=308 | 400 | 1422 | wire::consumables::USE),
            });
        } else if matches!(op, 1 | 3) && had_account != session.account.is_some() {
            self.receipts.clear();
        }
        Ok(packets)
    }
}
