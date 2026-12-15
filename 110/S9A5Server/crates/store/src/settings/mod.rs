use crate::Store;
use anyhow::{Context, Result, ensure};
use game::{
    accounts::AccountId,
    settings::{
        AccountOptions, CharacterOptions, QUICK_CHAT_SLOTS, QuickChat, validate_quick_chat_slot,
    },
};
use rusqlite::{Connection, OptionalExtension, TransactionBehavior, params};

fn read(db: &Connection, account: AccountId, character: u16) -> Result<Option<CharacterOptions>> {
    db.query_row(
        "SELECT o.options FROM characters c
         LEFT JOIN character_options o ON o.character_id=c.id
         WHERE c.id=? AND c.account=?",
        [character, account.0],
        |row| row.get::<_, Option<CharacterOptions>>(0),
    )
    .optional()?
    .context("角色不存在")
}

impl Store {
    pub fn account_options(&self) -> Result<Option<AccountOptions>> {
        let db = self.conn()?;
        read_account(&db, self.account_id())
    }

    pub fn save_account_options(&self, options: &AccountOptions) -> Result<()> {
        let mut db = self.conn()?;
        if read_account(&db, self.account_id())?.as_ref() == Some(options) {
            return Ok(());
        }
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        if read_account(&tx, self.account_id())?.as_ref() != Some(options) {
            tx.execute(
                "INSERT INTO account_options VALUES(?,?)
                 ON CONFLICT(account_id) DO UPDATE SET options=excluded.options",
                params![self.account_id().0, options.as_slice()],
            )?;
            ensure!(
                read_account(&tx, self.account_id())?.as_ref() == Some(options),
                "账号设置写入结果不一致"
            );
        }
        tx.commit()?;
        Ok(())
    }

    pub fn character_options(&self, character: u16) -> Result<CharacterOptions> {
        let db = self.conn()?;
        Ok(read(&db, self.account_id(), character)?.unwrap_or([255; 1024]))
    }

    pub fn save_character_options(&self, character: u16, options: &CharacterOptions) -> Result<()> {
        let mut db = self.conn()?;
        if read(&db, self.account_id(), character)?.as_ref() == Some(options) {
            return Ok(());
        }
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        if read(&tx, self.account_id(), character)?.as_ref() != Some(options) {
            tx.execute(
                "INSERT INTO character_options VALUES(?,?)
                 ON CONFLICT(character_id) DO UPDATE SET options=excluded.options",
                params![character, options.as_slice()],
            )?;
            ensure!(
                read(&tx, self.account_id(), character)?.as_ref() == Some(options),
                "角色设置写入结果不一致"
            );
        }
        tx.commit()?;
        Ok(())
    }

    pub fn quick_chat(&self, character: u16) -> Result<[Option<QuickChat>; QUICK_CHAT_SLOTS]> {
        let mut db = self.conn()?;
        let tx = db.transaction()?;
        let mut result = [None; QUICK_CHAT_SLOTS];
        for (slot, content) in result.iter_mut().enumerate() {
            *content = tx
                .query_row(
                    "SELECT coalesce(cq.content,aq.content) FROM characters c
                 LEFT JOIN character_quick_chat cq ON cq.character_id=c.id AND cq.slot=?1
                 LEFT JOIN account_quick_chat aq ON aq.account_id=c.account AND aq.slot=?1
                 WHERE c.id=?2 AND c.account=?3",
                    params![slot, character, self.account_id().0],
                    |row| row.get(0),
                )
                .optional()?
                .context("角色不存在")?;
        }
        tx.commit()?;
        Ok(result)
    }

    pub fn save_quick_chat(
        &self,
        character: Option<u16>,
        slot: u8,
        content: &QuickChat,
    ) -> Result<()> {
        validate_quick_chat_slot(slot)?;
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        match character {
            Some(character) => {
                let count = tx.execute(
                    "INSERT INTO character_quick_chat SELECT id,?1,?2 FROM characters
                     WHERE id=?3 AND account=?4
                     ON CONFLICT(character_id,slot) DO UPDATE SET content=excluded.content
                     WHERE content<>excluded.content",
                    params![slot, content.as_slice(), character, self.account_id().0],
                )?;
                if count == 0 {
                    let saved = tx.query_row(
                        "SELECT q.content FROM character_quick_chat q JOIN characters c
                         ON q.character_id=c.id WHERE q.character_id=? AND q.slot=? AND c.account=?",
                        params![character, slot, self.account_id().0],
                        |row| row.get::<_, QuickChat>(0),
                    ).optional()?;
                    ensure!(saved.as_ref() == Some(content), "角色快聊设置未保存");
                }
            }
            None => {
                tx.execute(
                    "INSERT INTO account_quick_chat VALUES(?,?,?)
                     ON CONFLICT(account_id,slot) DO UPDATE SET content=excluded.content
                     WHERE content<>excluded.content",
                    params![self.account_id().0, slot, content.as_slice()],
                )?;
                tx.execute(
                    "DELETE FROM character_quick_chat WHERE slot=? AND character_id IN
                     (SELECT id FROM characters WHERE account=?)",
                    params![slot, self.account_id().0],
                )?;
            }
        }
        tx.commit()?;
        Ok(())
    }
}

fn read_account(db: &Connection, account: AccountId) -> Result<Option<AccountOptions>> {
    Ok(db
        .query_row(
            "SELECT options FROM account_options WHERE account_id=?",
            [account.0],
            |row| row.get(0),
        )
        .optional()?)
}
