use crate::{Store, StoreError, characters, inventory};
use anyhow::{Result, ensure};
use game::{
    Role,
    inventory::{Assets, StackOffer},
};
use rusqlite::OptionalExtension;

impl Store {
    /// 固定双方顺序，先复核角色和收据。重发只投影最新资产，不再执行交换。
    /// 两个回调均在同一写事务内调用，不得重入仓储。返回值标记本次是否新成交。
    pub fn exchange_stacks<T>(
        &self,
        peer: &Store,
        event: &str,
        offers: [StackOffer; 2],
        exchange: impl FnOnce([&Assets; 2], [StackOffer; 2], u64) -> Result<[Assets; 2]>,
        project: impl FnOnce([&Role; 2], [&Assets; 2]) -> Result<T>,
    ) -> Result<(bool, T)> {
        ensure!(!event.trim().is_empty(), "交易事件不能为空");
        ensure!(
            self.same_database(peer)
                && self.account_id() != peer.account_id()
                && offers[0].character != offers[1].character,
            "交易双方无效"
        );
        let receipt = serde_json::to_string(&[
            (self.account_id().0, offers[0]),
            (peer.account_id().0, offers[1]),
        ])?;
        self.write(|tx| {
            let first = self.asset_scope();
            let second = inventory::AssetScope {
                account: peer.account_id(),
                ..first
            };
            let roles = [
                characters::load_role(tx, first.account, offers[0].character)?,
                characters::load_role(tx, second.account, offers[1].character)?,
            ];
            let previous: Option<String> = tx
                .query_row(
                    "SELECT offers FROM player_trade_receipts WHERE event=?",
                    [event],
                    |row| row.get(0),
                )
                .optional()?;
            ensure!(
                previous.as_ref().is_none_or(|saved| saved == &receipt),
                "交易事件与原报价不符"
            );
            let sources = [
                inventory::load(tx, first, roles[0].id)?,
                inventory::load(tx, second, roles[1].id)?,
            ];
            if previous.is_some() {
                return Ok((false, project(roles.each_ref(), sources.each_ref())?));
            }
            ensure!(
                sources.iter().zip(offers).all(|(a, o)| a.revision == o.revision),
                StoreError::AssetRevisionConflict
            );
            ensure!(
                crate::social::read(tx, roles[0].id, roles[1].id)?.can_contact,
                "接收者已拒绝交易邀请"
            );
            let next = exchange(sources.each_ref(), offers, first.now_secs)?;
            let output = project(roles.each_ref(), next.each_ref())?;
            for ((scope, before), after) in [first, second].into_iter().zip(sources).zip(next) {
                inventory::save(tx, scope, before.character, before, after)?;
            }
            ensure!(
                tx.execute(
                    "INSERT INTO player_trade_receipts(event,offers) VALUES(?,?)",
                    (event, receipt),
                )? == 1,
                "交易收据写入失败"
            );
            Ok((true, output))
        })
    }
}
