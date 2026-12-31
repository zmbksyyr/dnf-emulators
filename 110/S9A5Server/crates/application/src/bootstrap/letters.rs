//! 受信本地部署者的系统信件离线投递。命令只打开已有当前版本存档。
use super::LOCAL_ACCOUNT;
use crate::{AccountId, App, Config, MailDraft, MailGift};
use anyhow::{Result, anyhow, ensure};
use game::Repository;
use serde::Deserialize;
use std::{
    fs::File,
    io::Read,
    path::Path,
    time::{SystemTime, UNIX_EPOCH},
};

const MAX_LETTER_JSON: usize = 512 * 1024;

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct LetterInput {
    source: String,
    account_id: u16,
    character_id: u16,
    sender_code: u32,
    sender_name: String,
    message: String,
    display_time: u32,
    expires_at: u64,
    gold: u32,
    gifts: Vec<GiftInput>,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct GiftInput {
    template: u32,
    quantity: u32,
}

impl LetterInput {
    fn read(path: &Path) -> Result<Self> {
        let file_type = std::fs::metadata(path).map_err(|_| anyhow!("无法读取系统信件文件"))?;
        ensure!(
            file_type.is_file() && file_type.len() <= MAX_LETTER_JSON as u64,
            "系统信件必须是限长的普通文件"
        );
        let file = File::open(path).map_err(|_| anyhow!("无法读取系统信件文件"))?;
        ensure!(
            file.metadata()
                .map_err(|_| anyhow!("无法读取系统信件文件"))?
                .is_file(),
            "系统信件必须是普通文件"
        );
        let mut bytes = Vec::new();
        file.take(MAX_LETTER_JSON as u64 + 1)
            .read_to_end(&mut bytes)
            .map_err(|_| anyhow!("无法读取系统信件文件"))?;
        ensure!(bytes.len() <= MAX_LETTER_JSON, "系统信件文件超出长度限制");
        let text = std::str::from_utf8(&bytes).map_err(|_| anyhow!("系统信件文件不是 UTF-8"))?;
        ensure!(
            text.trim_ascii_start().starts_with('{'),
            "系统信件需要具名字段"
        );
        serde_json::from_str(text).map_err(|_| anyhow!("系统信件 JSON 字段无效"))
    }

    fn draft(self) -> Result<(AccountId, MailDraft, Vec<MailGift>)> {
        ensure!(
            self.account_id != 0
                && self.character_id != 0
                && (1..=128).contains(&self.source.len())
                && !self
                    .source
                    .chars()
                    .any(|ch| ch.is_control() || ch.is_whitespace())
                && self.display_time != 0
                && (1..=i64::MAX as u64).contains(&self.expires_at)
                && self.gold <= i32::MAX as u32
                && self.gifts.len() <= wire::mailbox::MAX_ATTACHMENTS
                && self
                    .gifts
                    .iter()
                    .all(|item| item.template != 0 && item.quantity != 0),
            "系统信件身份、来源、时间或附件字段无效"
        );
        ensure!(
            !self.sender_name.trim().is_empty() && !self.sender_name.chars().any(char::is_control),
            "系统信件发件展示名称无效"
        );
        let sender_name = wire::mailbox::encode_text(&self.sender_name)
            .map_err(|_| anyhow!("系统信件发件展示名称无法编码"))?;
        let message = wire::mailbox::encode_text(&self.message)
            .map_err(|_| anyhow!("系统信件正文无法编码"))?;
        ensure!(
            (1..=255).contains(&sender_name.len())
                && message.len() <= u16::MAX as usize
                && (!message.is_empty() || self.gold != 0 || !self.gifts.is_empty()),
            "系统信件展示长度或内容无效"
        );
        let gifts = self
            .gifts
            .into_iter()
            .map(|item| MailGift {
                template: item.template,
                quantity: item.quantity,
            })
            .collect();
        Ok((
            AccountId(self.account_id),
            MailDraft {
                source: self.source,
                sender: 0,
                recipient: self.character_id,
                sender_code: self.sender_code,
                sender_name,
                recipient_name: Vec::new(),
                message,
                display_time: self.display_time,
                expires_at: self.expires_at,
                postage: 0,
                gold: self.gold,
            },
            gifts,
        ))
    }
}

impl App {
    /// 仅用于显式离线命令。所有失败信息均为脱敏摘要；首次提交与相同来源重试由持久业务决定。
    pub fn deliver_mail_file(config: &Config, letter: &Path) -> Result<bool> {
        let (account, draft, gifts) = LetterInput::read(letter)?.draft()?;
        ensure!(
            account == LOCAL_ACCOUNT
                || config
                    .secondary
                    .is_some_and(|entry| entry.account_id == account.0),
            "目标账号没有配置为本地账号"
        );
        config
            .validate_local_accounts()
            .map_err(|_| anyhow!("本地账号配置无效"))?;
        let check_stopped = || {
            ensure!(
                !config
                    .run_directory
                    .join("ready.json")
                    .try_exists()
                    .map_err(|_| anyhow!("无法核对目标实例就绪状态"))?,
                "请先确认目标实例已停止并核对就绪回执"
            );
            Ok::<(), anyhow::Error>(())
        };
        check_stopped()?;
        let database =
            store::Database::open_existing(&config.database, account, config.shared_materials)
                .map_err(|_| anyhow!("已有正式存档或目标账号不可用"))?;
        database
            .bind(account)
            .and_then(|db| db.get(draft.recipient))
            .map_err(|_| anyhow!("目标角色不属于当前本地账号"))?;
        // 使用已有连接装配原版资源，屏蔽初始化日志中的详细数据。
        let mut quiet = |_: crate::diagnostics::Startup| {};
        let (primary, secondary) = Self::load_observed(
            config,
            |_, _| Ok(Vec::new()),
            false,
            Some(&mut quiet),
            Some(database),
        )
        .map_err(|_| anyhow!("系统信件资源或账号装配失败"))?;
        let app = if account == LOCAL_ACCOUNT {
            &primary
        } else {
            secondary
                .as_ref()
                .ok_or_else(|| anyhow!("目标账号未装配"))?
        };
        ensure!(app.db.account_id() == account, "目标账号装配不符");
        check_stopped()?;
        let now = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map_err(|_| anyhow!("系统时钟无效"))?
            .as_secs();
        app.deliver_system_letter(&draft, &gifts, now)
            .map_err(|_| anyhow!("系统信件投递未提交"))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::SecondaryAccount;
    use game::{Role, inventory::AssetRepository};
    use serde_json::{Value, json};
    use std::{fs, path::PathBuf};
    use store::{Database, mailbox::Contents};

    fn scratch() -> Result<PathBuf> {
        let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
        let root = std::env::temp_dir().join(format!("s9-system-letter-{nonce}"));
        fs::create_dir(&root)?;
        Ok(root)
    }

    fn example(account: u16, character: u16, until: u64) -> Value {
        json!({
            "source": "test-delivery-note",
            "account_id": account,
            "character_id": character,
            "sender_code": 7,
            "sender_name": "服务通知",
            "message": "测试内容",
            "display_time": 123,
            "expires_at": until,
            "gold": 10,
            "gifts": [{"template": 201, "quantity": 2}]
        })
    }

    #[test]
    fn deliver_mail_input_requires_bounded_utf8_explicit_system_fields() -> Result<()> {
        let root = scratch()?;
        let path = root.join("letter.json");
        let input = example(LOCAL_ACCOUNT.0, 1, 12345);
        fs::write(&path, serde_json::to_vec(&input)?)?;
        let (account, draft, gifts) = LetterInput::read(&path)?.draft()?;
        assert_eq!(account, LOCAL_ACCOUNT);
        assert_eq!(
            (
                draft.sender,
                draft.recipient,
                draft.sender_code,
                draft.postage
            ),
            (0, 1, 7, 0)
        );
        assert!(draft.recipient_name.is_empty());
        assert_eq!(draft.sender_name, wire::mailbox::encode_text("服务通知")?);
        assert_eq!(draft.message, wire::mailbox::encode_text("测试内容")?);
        assert_eq!(
            (draft.display_time, draft.expires_at, draft.gold),
            (123, 12345, 10)
        );
        assert_eq!(
            gifts,
            [MailGift {
                template: 201,
                quantity: 2
            }]
        );

        for (key, value) in [
            ("sender", json!(123)),
            ("recipient_name", json!("player")),
            ("postage", json!(1)),
            ("sender_name", json!("")),
            ("message", json!("坏\0内容")),
            ("source", json!("bad source")),
            ("character_id", json!(0)),
            (
                "gifts",
                json!([{"template": 201, "quantity": 2, "instance_id": 4}]),
            ),
            ("gifts", json!([{"template": 201, "quantity": 0}])),
            ("gold", json!(i32::MAX as u32 + 1)),
        ] {
            let mut invalid = input.clone();
            invalid[key] = value;
            fs::write(&path, serde_json::to_vec(&invalid)?)?;
            assert!(
                LetterInput::read(&path)
                    .and_then(LetterInput::draft)
                    .is_err()
            );
        }
        let positional = json!(["source", 1, 2, 0, "sender", "test", 10, 30, 0, []]);
        fs::write(&path, serde_json::to_vec(&positional)?)?;
        assert!(LetterInput::read(&path).is_err());
        let mut missing = input;
        missing.as_object_mut().unwrap().remove("display_time");
        fs::write(&path, serde_json::to_vec(&missing)?)?;
        assert!(LetterInput::read(&path).is_err());
        fs::write(&path, [0xff, 0xff])?;
        assert!(LetterInput::read(&path).is_err());
        fs::write(&path, vec![b'x'; MAX_LETTER_JSON + 1])?;
        assert!(LetterInput::read(&path).is_err());
        fs::remove_file(path)?;
        fs::remove_dir(root)?;
        Ok(())
    }

    #[test]
    fn deliver_mail_uses_existing_bound_accounts_and_keeps_source_idempotent() -> Result<()> {
        let root = scratch()?;
        let path = root.join("letter.json");
        let items = root.join("items.json");
        fs::write(&items, br#"[{"template":201,"name":"Ink","max_stack":10,"client_material":810201,"bag_page":"materials"}]"#)?;
        let cfg = Config {
            database: root.join("test.sqlite"),
            run_directory: root.clone(),
            directory: 40701,
            ordinary: 40702,
            gm: 40703,
            island: 40704,
            secondary: Some(SecondaryAccount {
                account_id: 42,
                directory: 40711,
                ordinary: 40712,
                island: 40714,
            }),
            items: Some(items.clone()),
            ..Config::default()
        };
        let now = SystemTime::now().duration_since(UNIX_EPOCH)?.as_secs();
        let first = example(LOCAL_ACCOUNT.0, 1, now + 3600);
        fs::write(&path, serde_json::to_vec(&first)?)?;
        assert!(App::deliver_mail_file(&cfg, &path).is_err());
        assert!(!cfg.database.exists());
        let role = Role {
            id: 1,
            name: "Fixture".into(),
            job: 16,
            grow: 1,
            level: 1,
            experience: None,
            stage: 0,
            bonus_sp: 0,
            bonus_tp: 0,
            skills: Vec::new(),
            skill_commands: Default::default(),
            claimed_milestones: Vec::new(),
            created: true,
            last_town: None,
            story_digest_level: None,
            selected_collection_box: None,
            read_synopses: Default::default(),
            dungeon_life_opening_seen: false,
            pending_tutorial: None,
            skipped_cinematics: Default::default(),
            offer_skill_guides: Default::default(),
            clear_potion: None,
        };
        let database = Database::open_with_secondary(
            &cfg.database,
            LOCAL_ACCOUNT,
            &[(role.clone(), None)],
            false,
            Some(AccountId(42)),
            None,
        )?;
        let second = database.bind(AccountId(42))?.create_role(
            Role {
                id: 0,
                name: "Other".into(),
                ..role
            },
            10,
            None,
            |_, role, _| Ok(role.id),
        )?;
        let primary = database.bind(LOCAL_ACCOUNT)?;
        let secondary = database.bind(AccountId(42))?;
        let primary_assets = primary.assets(1)?;
        let secondary_assets = secondary.assets(second)?;
        drop(primary);
        drop(secondary);
        drop(database);

        let ready = cfg.run_directory.join("ready.json");
        fs::write(&ready, b"{}")?;
        assert!(App::deliver_mail_file(&cfg, &path).is_err());
        fs::remove_file(ready)?;
        assert!(App::deliver_mail_file(&cfg, &path)?);
        assert!(!App::deliver_mail_file(&cfg, &path)?);
        let mut wrong = first.clone();
        wrong["account_id"] = json!(42);
        fs::write(&path, serde_json::to_vec(&wrong)?)?;
        assert!(App::deliver_mail_file(&cfg, &path).is_err());
        wrong["account_id"] = json!(43);
        fs::write(&path, serde_json::to_vec(&wrong)?)?;
        assert!(App::deliver_mail_file(&cfg, &path).is_err());

        let mut other = example(42, second, now + 3600);
        other["source"] = json!("test-second-delivery");
        fs::write(&path, serde_json::to_vec(&other)?)?;
        assert!(App::deliver_mail_file(&cfg, &path)?);
        let database = Database::open_existing(&cfg.database, LOCAL_ACCOUNT, false)?;
        for (account, character, original) in [
            (LOCAL_ACCOUNT, 1, primary_assets),
            (AccountId(42), second, secondary_assets),
        ] {
            let db = database.bind(account)?;
            assert_eq!(db.assets(character)?, original);
            let inbox = db.mailbox(character, now)?;
            assert_eq!(inbox.len(), 1);
            let letter = &inbox[0];
            assert_eq!(letter.sender_code, 7);
            assert_eq!(letter.message, wire::mailbox::encode_text("测试内容")?);
            assert_eq!(letter.attachments.len(), 2);
            assert!(
                letter
                    .attachments
                    .iter()
                    .any(|part| part.contents == Contents::Gold(10))
            );
            assert!(letter.attachments.iter().any(|part| part.contents
                == Contents::Grant(MailGift {
                    template: 201,
                    quantity: 2
                })));
        }
        drop(database);
        // 模拟现存非当前版本文件，离线入口不得尝试迁移。
        let db = rusqlite::Connection::open(&cfg.database)?;
        let old = store::Store::SCHEMA_VERSION - 1;
        db.pragma_update(None, "user_version", old)?;
        drop(db);
        assert!(App::deliver_mail_file(&cfg, &path).is_err());
        let db = rusqlite::Connection::open(&cfg.database)?;
        assert_eq!(
            db.query_row("PRAGMA user_version", [], |row| row.get::<_, i32>(0))?,
            old
        );
        drop(db);
        fs::remove_file(path)?;
        fs::remove_file(items)?;
        fs::remove_file(&cfg.database)?;
        fs::remove_dir(root)?;
        Ok(())
    }
}
