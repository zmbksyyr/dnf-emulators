use super::{App, handlers::inventory::AssetRoute, session::Session};
use anyhow::Result;
use std::collections::VecDeque;
use wire::rejected;

// TCP request numbers wrap. Keep only recent committed mutations and replay
// their acknowledgements without publishing obsolete town or dungeon changes.
#[derive(Default)]
pub(crate) struct RecentRequests(VecDeque<(u16, u16, Vec<u8>, Vec<wire::Packet>)>);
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
        let receipt_body = if matches!(asset, Some(AssetRoute::Discard)) {
            &body[..4 + wire::u32at(body, 0)? as usize]
        } else {
            body
        };
        let track = matches!(
            asset,
            Some(
                AssetRoute::Gear
                    | AssetRoute::Discard
                    | AssetRoute::Crafting
                    | AssetRoute::Inventory
                    | AssetRoute::Durability
                    | AssetRoute::Repair
            )
        ) || matches!(op, 21 | 22 | wire::character::CREATE | wire::character::DELETE
                | 12 | 13 | 15 | 16 | 28 | 29 | 39..=42 | 45 | 72 | 2043..=2046 | 2143);
        if track
            && let Some((_, _, _, ack)) = self
                .0
                .iter()
                .rev()
                .find(|(n, id, b, _)| *n == seq && *id == op && b == receipt_body)
        {
            crate::diagnostics::record(|f| f.replayed = true);
            match asset {
                Some(AssetRoute::Gear) => return app.restore_gear_retry(session, op, body),
                Some(
                    AssetRoute::Discard
                    | AssetRoute::Crafting
                    | AssetRoute::Shop
                    | AssetRoute::Inventory,
                ) => {
                    return app.restore_inventory_retry(session, op, body, at);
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
            return Ok(ack.clone());
        }
        let consumes_revival_coin = op == 41 && session.solo_death_deadline().is_some();
        let packets = app.dispatch_routed(session, op, body, at, asset)?;
        // 选角等场景可能静默忽略购买，未成交的请求不能占用入城后的订单序号。
        if op == 21
            && !packets
                .iter()
                .any(|p| p.kind == 1 && p.id == op && p.body.first() == Some(&1))
        {
            return Ok(packets);
        }
        if track {
            if self.0.len() == 64 {
                self.0.pop_front();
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
            self.0.push_back((seq, op, receipt_body.to_vec(), ack));
        } else if op == 7 {
            self.0.retain(|(_, id, body, _)| match *id {
                19 => {
                    body.first() == Some(&12)
                        || body.get(11) == Some(&12)
                        || wire::inventory::BagMove::parse(body)
                            .is_ok_and(|request| request.uses_shared_materials())
                }
                20 => body.first() == Some(&12),
                wire::sorting::LOCK | wire::sorting::UNLOCK => body.first() == Some(&12),
                wire::trade_locks::LOCK..=wire::trade_locks::CANCEL_UNLOCK => true,
                wire::character::CREATE | wire::character::DELETE => true,
                // 同一连接重选后，旧购买请求不能再次扣料、发货或占用新周期额度。
                _ => matches!(*id, 18 | 21 | 305..=308 | 400 | wire::consumables::USE),
            });
        } else if matches!(op, 1 | 3) {
            self.0.clear();
        }
        Ok(packets)
    }
}
