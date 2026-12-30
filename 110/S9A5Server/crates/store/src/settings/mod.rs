use crate::Store;
use anyhow::{Context, Result, ensure};
use game::{
    accounts::AccountId,
    settings::{
        AccountOptions, CharacterOptions, QUICK_CHAT_SLOTS, QuickChat, validate_hotkey_options,
        validate_quick_chat_slot,
    },
};
use rusqlite::{Connection, OptionalExtension, params};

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
        crate::database::write_on(&mut db, |tx| {
            if read_account(tx, self.account_id())?.as_ref() != Some(options) {
                tx.execute(
                    "INSERT INTO account_options VALUES(?,?)
                 ON CONFLICT(account_id) DO UPDATE SET options=excluded.options",
                    params![self.account_id().0, options.as_slice()],
                )?;
                ensure!(
                    read_account(tx, self.account_id())?.as_ref() == Some(options),
                    "账号设置写入结果不一致"
                );
            }
            Ok(())
        })
    }

    pub fn hotkey_options(&self) -> Result<Option<Vec<u8>>> {
        let db = self.conn()?;
        read_hotkeys(&db, self.account_id())
    }

    pub fn save_hotkey_options(&self, hotkeys: &[u8]) -> Result<()> {
        validate_hotkey_options(hotkeys)?;
        let account = self.account_id();
        let mut db = self.conn()?;
        if read_hotkeys(&db, account)?.as_deref() == Some(hotkeys) {
            return Ok(());
        }
        crate::database::write_on(&mut db, |tx| {
            if read_hotkeys(tx, account)?.as_deref() != Some(hotkeys) {
                tx.execute(
                    "INSERT INTO account_hotkeys(account_id,hotkeys) VALUES(?,?)
                     ON CONFLICT(account_id) DO UPDATE SET hotkeys=excluded.hotkeys",
                    params![account.0, hotkeys],
                )?;
                ensure!(
                    read_hotkeys(tx, account)?.as_deref() == Some(hotkeys),
                    "账号热键写入结果不一致"
                );
            }
            Ok(())
        })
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
        crate::database::write_on(&mut db, |tx| {
            if read(tx, self.account_id(), character)?.as_ref() != Some(options) {
                tx.execute(
                    "INSERT INTO character_options VALUES(?,?)
                 ON CONFLICT(character_id) DO UPDATE SET options=excluded.options",
                    params![character, options.as_slice()],
                )?;
                ensure!(
                    read(tx, self.account_id(), character)?.as_ref() == Some(options),
                    "角色设置写入结果不一致"
                );
            }
            Ok(())
        })
    }

    pub fn quick_chat(&self, character: u16) -> Result<[Option<QuickChat>; QUICK_CHAT_SLOTS]> {
        self.snapshot(|tx| {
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
            Ok(result)
        })
    }

    pub fn save_quick_chat(
        &self,
        character: Option<u16>,
        slot: u8,
        content: &QuickChat,
    ) -> Result<()> {
        validate_quick_chat_slot(slot)?;
        let account = self.account_id().0;
        // 角色值可能恰好与账号值相同，检查实际保存范围，不能只比较生效内容。
        let saved = |db: &Connection| -> rusqlite::Result<bool> {
            match character {
                Some(id) => db.query_row(
                    "SELECT EXISTS(
                       SELECT 1 FROM character_quick_chat q JOIN characters c ON c.id=q.character_id
                       WHERE c.account=?1 AND q.slot=?2 AND q.content=?3 AND c.id=?4)",
                    params![account, slot, content.as_slice(), id],
                    |row| row.get(0),
                ),
                None => db.query_row(
                    "SELECT EXISTS(
                       SELECT 1 FROM account_quick_chat WHERE account_id=?1 AND slot=?2 AND content=?3)
                     AND NOT EXISTS(
                       SELECT 1 FROM character_quick_chat q JOIN characters c ON c.id=q.character_id
                       WHERE c.account=?1 AND q.slot=?2)",
                    params![account, slot, content.as_slice()],
                    |row| row.get(0),
                ),
            }
        };
        let mut db = self.conn()?;
        if saved(&db)? {
            return Ok(());
        }
        crate::database::write_on(&mut db, |tx| {
            if saved(tx)? {
                return Ok(());
            }
            match character {
                Some(character) => {
                    tx.execute(
                        "INSERT INTO character_quick_chat SELECT id,?1,?2 FROM characters
                     WHERE id=?3 AND account=?4
                     ON CONFLICT(character_id,slot) DO UPDATE SET content=excluded.content
                     WHERE content<>excluded.content",
                        params![slot, content.as_slice(), character, account],
                    )?;
                }
                None => {
                    tx.execute(
                        "INSERT INTO account_quick_chat VALUES(?,?,?)
                     ON CONFLICT(account_id,slot) DO UPDATE SET content=excluded.content
                     WHERE content<>excluded.content",
                        params![account, slot, content.as_slice()],
                    )?;
                    tx.execute(
                        "DELETE FROM character_quick_chat WHERE slot=? AND character_id IN
                     (SELECT id FROM characters WHERE account=?)",
                        params![slot, account],
                    )?;
                }
            }
            ensure!(saved(tx)?, "快捷聊天写入结果不一致");
            Ok(())
        })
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

fn read_hotkeys(db: &Connection, account: AccountId) -> Result<Option<Vec<u8>>> {
    let hotkeys: Option<Vec<u8>> = db.query_row(
        "SELECT hotkeys FROM account_hotkeys WHERE account_id=?",
        [account.0],
        |row| row.get(0),
    ).optional()?;
    if let Some(hotkeys) = &hotkeys {
        validate_hotkey_options(hotkeys)?;
    }
    Ok(hotkeys)
}
