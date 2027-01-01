//! 收件和投递投影。只从当前角色的持久信箱解析两种业务编号。
use crate::{
    App, diagnostics,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::inventory::{Assets, BagFull, Item, Position};
use serde_json::Value;
use store::mailbox::{Contents, Draft, Gift, Letter};
use wire::{
    Packet, inventory,
    mailbox::{self, LetterState},
};

impl Session {
    pub(crate) fn mailbox_character(&self) -> Option<u16> {
        self.selected.filter(|&who| {
            self.account.is_some()
                && self.scene != Scene::Selection
                && self.role.as_ref().is_some_and(|role| role.id == who)
        })
    }

    // 被动提醒遵循客户端已有的城镇触发条件，主动收件独立核对本人信箱。
    pub(crate) fn mailbox_notice_character(&self) -> Option<u16> {
        self.mailbox_character().filter(|_| {
            self.scene == Scene::Town
                && (matches!(self.channel, 11 | 16)
                    || self.channel == 94 && self.town_region() == Some((197, 0)))
                && self.solo.is_none()
                && self
                    .role
                    .as_ref()
                    .is_some_and(|role| role.pending_tutorial.is_none())
        })
    }

    // 其他已确认的收件场景没有玩家寄件和收件人查找的业务合同。
    pub(crate) fn mailbox_sender_character(&self) -> Option<u16> {
        self.mailbox_notice_character().filter(|_| self.channel == 11)
    }
}

fn pending(letters: &[Letter]) -> usize {
    letters
        .iter()
        .filter(|l| !l.attachments.is_empty() || l.text_only && !l.opened)
        .count()
}

impl App {
    /// 系统物品的确定性预览不占用任何背包或实物编号。待领旧单的展示不授予领取许可。
    fn gift_preview(&self, gift: Gift) -> Result<Item> {
        let d = self.resources.items.get(gift.template)?;
        ensure!(
            gift.quantity > 0 && d.epic_period_days.is_none(),
            "系统附件有误或需专用时效"
        );
        let metadata = if d.ordinary_shop_equipment() && !d.is_known_system_mail_single_gift() {
            ensure!(
                gift.quantity == 1 && d.custom_options.is_none(),
                "系统装备须为单件且能确定初始属性"
            );
            let gear = d.client_equipment.context("缺少装备定义")?;
            gear.fixed_growth.map_or(Value::Null, |v| {
                Assets::growth_metadata(v, gear.initial_growth_exp)
            })
        } else {
            ensure!(d.system_mail_stack(gift.quantity) || d.system_mail_single_gift_shape(gift.quantity),
                "系统附件缺少可投影的实际物品定义");
            Value::Null
        };
        Ok(Item {
            id: 0,
            origin_character: 0,
            template: gift.template,
            quantity: gift.quantity,
            position: Position::bag(0)?,
            durability: None,
            metadata,
            sort_locked: false,
            trade_lock_until: None,
        })
    }

    fn mail_list(&self, letters: &[Letter]) -> Result<Packet> {
        let page = store::mailbox::page(letters);
        self.project_letters(&page, u16::try_from(letters.len() - page.len())?)
    }

    fn project_letters(&self, letters: &[&Letter], not_loaded: u16) -> Result<Packet> {
        let mut details = Vec::with_capacity(letters.len());
        let mut previews = Vec::new();
        for &letter in letters {
            let state = match (
                letter.text_only,
                letter.opened,
                letter.attachments.is_empty(),
            ) {
                (true, false, _) => LetterState::TextUnread,
                (true, true, _) => LetterState::TextRead,
                (_, _, false) => LetterState::Pending,
                _ => LetterState::Extracted,
            };
            let item = mailbox::Letter {
                mail_key: letter.key,
                source: letter.sender_code,
                source_text: &letter.sender_name,
                message: &letter.message,
                time: letter.display_time,
                state,
            };
            let read = if self.mail_policy.is_some() {
                letter.opened
            } else {
                state.wire_status() == 2
            };
            details.push(mailbox::CompatLetter {
                letter: item,
                read,
                saved: letter.saved,
            });
            for (part, coins) in letter.claims() {
                let mut gold = match coins.map(|a| &a.contents) {
                    Some(Contents::Gold(n)) => *n,
                    None => 0,
                    _ => anyhow::bail!("附带金币的附件无效"),
                };
                let item = match &part.contents {
                    Contents::Grant(g) => Some(self.gift_preview(*g)?),
                    // 已托管实物按原件展示。当前资源失去交易许可时，领取仍须重新检查。
                    Contents::Escrow(item) => {
                        ensure!(item.id > 0 && item.origin_character > 0, "已托管原物身份无效");
                        Some(item.clone())
                    }
                    Contents::Gold(n) => {
                        gold = *n;
                        None
                    }
                };
                previews.push((letter, part.key, item, gold));
            }
        }
        let rows = previews
            .iter()
            .map(|(letter, key, item, gold)| mailbox::Attachment {
                mail_key: letter.key,
                attachment_key: *key,
                source: letter.sender_code,
                source_text: &letter.sender_name,
                item: item.as_ref(),
                gold: *gold,
            })
            .collect::<Vec<_>>();
        mailbox::compat_list(0, not_loaded, &rows, &details, &self.resources.items)
    }

    pub(super) fn check_mail_projection(&self, letters: &[Letter]) -> Result<()> {
        self.project_letters(&letters.iter().collect::<Vec<_>>(), 0)?;
        Ok(())
    }

    /// 仅接受服务端确定的来源、显示资料和实际到期时间。已存在的无展示信件保持原接口。
    pub fn deliver_system_letter(&self, draft: &Draft, gifts: &[Gift], now: u64) -> Result<bool> {
        let fresh = self.db.deliver_letter_checked(draft, gifts, now, |inbox| {
            // 仅复核新投递的单附件。既有信件与同源重试保持原单，不要求收件人当前有空格。
            for gift in gifts {
                let definition = self.resources.items.get(gift.template)?;
                if definition.client_equipment.is_none() || definition.is_known_system_mail_single_gift() {
                    self.mail_item(gift.template, gift.quantity)?;
                    ensure!(
                        u64::from(gift.quantity)
                            <= Assets::system_mail_stack_capacity(
                                definition,
                                self.shared_materials
                            ),
                        "系统单附件超出背包理论容量"
                    );
                }
            }
            self.check_mail_projection(inbox)
        })?;
        if fresh {
            self.mark_mailbox_changed(draft.recipient);
        }
        Ok(fresh)
    }

    pub(crate) fn mailbox_alarm(&self, who: u16, now: u64) -> Result<Option<Packet>> {
        let count = self
            .db
            .mailbox_count(who, now, self.mail_policy.is_some())?;
        (count != 0).then(|| mailbox::alarm(count)).transpose()
    }

    pub(super) fn append_mail_refresh(
        &self,
        out: &mut Vec<Packet>,
        letters: &[Letter],
    ) -> Result<()> {
        out.push(self.mail_list(letters)?);
        let count = if self.mail_policy.is_some() {
            letters.iter().filter(|l| !l.opened).count()
        } else {
            pending(letters)
        };
        out.push(mailbox::alarm(count)?);
        Ok(())
    }

    fn extract_letter_items(&self, who: u16, keys: &[u64], now: u64) -> Result<Vec<Packet>> {
        let items = &self.resources.items;
        self.db.extract_mailbox(
            who,
            keys,
            now,
            |role, assets, contents| match contents {
                Contents::Escrow(item) => assets.receive_mail(items, item.clone(), now),
                Contents::Gold(n) => {
                    let cap = self
                        .resources
                        .account_warehouse_rules
                        .as_ref()
                        .map(|c| c.carry_limit(role.level))
                        .transpose()?;
                    assets.credit_pickup(*n, cap)
                }
                Contents::Grant(g) => {
                    let d = items.get(g.template)?;
                    if d.client_equipment.is_none() || d.is_known_system_mail_single_gift() {
                        self.mail_item(g.template, g.quantity)?;
                    }
                    let preview = self.gift_preview(*g)?;
                    assets.grant(d, g.quantity, preview.metadata)
                }
            },
            |role, before, after, pairs, inbox| {
                self.main_bag_packet(role, after)?;
                let mut packets = vec![mailbox::extract_ack(pairs)?];
                if let Some(p) = inventory::acquired_bag_items(before, after, items)? {
                    packets.push(p);
                }
                if after.gold != before.gold {
                    packets.push(inventory::gold_update(after));
                }
                self.append_mail_refresh(&mut packets, inbox)?;
                Ok(packets)
            },
        )
    }

    pub(crate) fn mailbox_request(
        &self,
        s: &Session,
        op: u16,
        b: &[u8],
        now: u64,
    ) -> Result<Vec<Packet>> {
        self.check_account(s)?;
        if s.account.is_none() || s.selected.is_none() {
            diagnostics::reject("validate", "mail_no_character");
            return Ok(Vec::new());
        }
        let who = if matches!(op, mailbox::QUERY_RECIPIENT | mailbox::SEND | mailbox::MULTI_SEND) {
            s.mailbox_sender_character()
        } else {
            s.mailbox_character()
        }.context("邮件操作需要当前角色及相应业务资格")?;
        match op {
            mailbox::OPEN => {
                diagnostics::route("mail_open");
                diagnostics::parsed(mailbox::open_request(b))?;
                self.with_mailbox_notice_read(s, now, || {
                    self.db
                        .open_mailbox(who, now, self.mail_policy.is_none(), |letters, marked| {
                            let unloaded = letters.len() - store::mailbox::page(letters).len();
                            let mut out = vec![
                                mailbox::compat_open_ack(u16::try_from(unloaded)?),
                                self.mail_list(letters)?,
                            ];
                            if marked {
                                out.push(mailbox::alarm(pending(letters))?);
                            }
                            Ok(out)
                        })
                })
            }
            mailbox::EXTRACT => {
                diagnostics::route("mail_extract");
                let keys = diagnostics::parsed(mailbox::extract_request(b))?;
                ensure!(
                    self.mail_policy.is_none() || keys.len() <= 100,
                    "参考兼容领取一次最多一百项"
                );
                let result = self.with_mailbox_notice_refresh(s, now, || {
                    self.extract_letter_items(who, &keys, now)
                });
                match result {
                    Err(e) if e.is::<BagFull>() => {
                        diagnostics::reject("validate", "mail_inventory_full");
                        Ok(vec![mailbox::extract_full_bag()])
                    }
                    other => other,
                }
            }
            mailbox::REMOVE => {
                diagnostics::route("mail_change");
                let request = diagnostics::parsed(mailbox::compat_change_request(b))?;
                let change = match request.state {
                    mailbox::LetterChange::Remove => store::mailbox::Change::Remove,
                    mailbox::LetterChange::Read => store::mailbox::Change::Read,
                    mailbox::LetterChange::Save => store::mailbox::Change::Save,
                };
                ensure!(
                    request.state == mailbox::LetterChange::Remove
                        || self.mail_policy.is_some() && s.mailbox_sender_character().is_some(),
                    "未配置扩展读信规则"
                );
                let keys = &request.mail_keys;
                self.with_mailbox_notice_refresh(s, now, || {
                    self.db.change_mailbox(who, keys, now, change, |letters| {
                        let mut out = vec![mailbox::compat_change_ack(keys, request.state)?];
                        self.append_mail_refresh(&mut out, letters)?;
                        Ok(out)
                    })
                })
            }
            mailbox::QUERY_RECIPIENT | mailbox::SEND | mailbox::MULTI_SEND => {
                let policy = self.mail_policy.context("当前服务器未配置玩家寄件规则")?;
                self.send_mailbox(who, op, b, now, policy)
            }
            _ => anyhow::bail!("不支持的邮件操作"),
        }
    }
}
