use super::load;
use crate::{Store, accounts::require_role, characters, inventory};
use anyhow::{Context, Result, ensure};
use game::{
    Role,
    guilds::gold::{Entry, Holding, Ledger, Order},
    inventory::Assets,
};
use rusqlite::{Connection, OptionalExtension, Transaction, params};

/// 退会只划出尚未退回的本金，不能依赖离线角色当前的钱包容量。
pub(super) fn detach(tx: &Transaction<'_>, guild: u32, character: u16) -> Result<()> {
    let count: usize = tx.query_row(
        "SELECT count(*) FROM guild_gold_escrow
         WHERE guild_id=? AND character_id=? AND remaining>0 AND detached=0",
        (guild, character),
        |row| row.get(0),
    )?;
    if count != 0 {
        let changed = tx.execute(
            "UPDATE guild_gold_escrow SET detached=remaining
             WHERE guild_id=? AND character_id=? AND remaining>0 AND detached=0",
            (guild, character),
        )?;
        ensure!(changed == count, "退出公会的待退款转存失败");
    }
    Ok(())
}

pub(super) fn require_empty(tx: &Transaction<'_>, guild: u32) -> Result<()> {
    let active: bool = tx.query_row(
        "SELECT EXISTS(SELECT 1 FROM guild_gold_escrow
         WHERE guild_id=? AND remaining>0 AND detached=0)",
        [guild],
        |row| row.get(0),
    )?;
    ensure!(!active, "公会仍有未转出的暂存金币");
    Ok(())
}

pub(super) fn require_settled(tx: &Transaction<'_>, character: u16) -> Result<()> {
    let pending: bool = tx.query_row(
        "SELECT EXISTS(SELECT 1 FROM guild_gold_escrow WHERE character_id=? AND remaining>0)",
        [character],
        |row| row.get(0),
    )?;
    ensure!(!pending, "请先退回本人暂存的公会金币");
    Ok(())
}

fn receipt(db: &Connection, character: u16, order: Order<'_>) -> Result<Option<bool>> {
    Ok(db
        .query_row(
            "SELECT guild_id=? AND character_id=? AND roster_revision IS ? AND asset_revision=?
                AND amount=? AND original IS ? FROM guild_gold_escrow WHERE source=?",
            params![
                order.guild,
                character,
                order.roster_revision(),
                order.asset_revision,
                order.amount,
                order.original(),
                order.source
            ],
            |row| row.get(0),
        )
        .optional()?)
}

impl Store {
    /// 查询当前公会的本金流水。公会余额只由仍归本会的未结本金构成。
    pub fn guild_gold_ledger(&self, character: u16) -> Result<Ledger> {
        self.snapshot(|db| {
            require_role(db, self.account_id(), character)?;
            let (guild, roster_revision) = db.query_row(
                "SELECT g.id,g.revision FROM guild_members m JOIN guilds g ON g.id=m.guild_id
                 WHERE m.character_id=?",
                [character], |row| Ok((row.get(0)?, row.get(1)?)),
            ).optional()?.context("角色未入会")?;
            let mut ledger = Ledger { guild, roster_revision, balance: 0, entries: Vec::new() };
            let mut statement = db.prepare(
                "SELECT character_id,amount,original IS NULL,remaining,detached
                 FROM guild_gold_escrow WHERE guild_id=? AND roster_revision IS NOT NULL ORDER BY id",
            )?;
            let mut rows = statement.query([guild])?;
            while let Some(row) = rows.next()? {
                let character = row.get(0)?;
                let amount = row.get(1)?;
                let entry = if row.get::<_, bool>(2)? {
                    let detached = row.get(4)?;
                    if detached == 0 {
                        ledger.balance = ledger.balance.checked_add(row.get(3)?).context("公会暂存总额溢出")?;
                    }
                    Entry::Hold { character, amount, detached }
                } else {
                    Entry::Refund { character, amount }
                };
                ledger.entries.push(entry);
            }
            Ok(ledger)
        })
    }

    pub fn personal_guild_gold(&self, character: u16) -> Result<Vec<Holding>> {
        self.snapshot(|db| {
            require_role(db, self.account_id(), character)?;
            let mut statement = db.prepare(
                "SELECT source,guild_id,remaining,detached>0 FROM guild_gold_escrow
                 WHERE character_id=? AND remaining>0 ORDER BY id",
            )?;
            Ok(statement
                .query_map([character], |row| {
                    Ok(Holding {
                        source: row.get(0)?,
                        guild: row.get(1)?,
                        remaining: row.get(2)?,
                        detached: row.get(3)?,
                    })
                })?
                .collect::<rusqlite::Result<_>>()?)
        })
    }

    /// 当前角色的原额暂存或分次退回。个人资产与收据在同一写事务内提交。
    pub fn escrow_guild_gold(
        &self,
        character: u16,
        order: Order<'_>,
        limit: impl FnOnce(&Role) -> Result<Option<u32>>,
        preflight: impl FnOnce(&Assets, &Role) -> Result<()>,
    ) -> Result<bool> {
        self.write(|tx| {
            let role = characters::load_role(tx, self.account_id(), character)?;
            if let Some(matches) = receipt(tx, character, order)? {
                ensure!(matches, "同一公会金币来源的参数不符");
                return Ok(false);
            }
            if let Some(revision) = order.roster_revision() {
                load(tx, order.guild, Some(character))?.check_gold_member(character, revision)?;
            }
            let remaining = if let Some(original) = order.original() {
                ensure!(
                    tx.execute(
                        "UPDATE guild_gold_escrow SET remaining=remaining-?1
                         WHERE source=?2 AND guild_id=?3 AND character_id=?4 AND original IS NULL
                           AND remaining>=?1 AND (detached=0)=?5",
                        params![
                            order.amount,
                            original,
                            order.guild,
                            character,
                            order.roster_revision().is_some()
                        ],
                    )? == 1,
                    "暂存单归属、待退状态或可退金额不符"
                );
                0
            } else {
                order.amount
            };
            inventory::edit_at_revision(
                tx,
                self.asset_scope(),
                character,
                order.asset_revision,
                |bag| {
                    let cap = if order.original().is_some() {
                        limit(&role)?
                    } else {
                        None
                    };
                    order.apply(bag, cap)?;
                    preflight(bag, &role)
                },
            )?;
            ensure!(
                tx.execute(
                    "INSERT INTO guild_gold_escrow(source,guild_id,character_id,roster_revision,
                     asset_revision,amount,original,remaining) VALUES(?,?,?,?,?,?,?,?)",
                    params![
                        order.source,
                        order.guild,
                        character,
                        order.roster_revision(),
                        order.asset_revision,
                        order.amount,
                        order.original(),
                        remaining
                    ],
                )? == 1,
                "公会金币流水未保存"
            );
            Ok(true)
        })
    }
}
