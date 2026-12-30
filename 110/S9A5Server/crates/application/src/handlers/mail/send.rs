use crate::{App, MailPolicy, session::Session};
use anyhow::{Context, Result, ensure};
use game::{
    Repository,
    inventory::{AssetRepository, Container, TradeLockState},
};
use store::mailbox::{DailyLimit, Draft, InsufficientGold, RecipientError};
use wire::{Packet, inventory, mailbox};

#[derive(Clone, Copy, Debug)]
struct Refusal(u16, &'static str);

impl std::fmt::Display for Refusal {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(self.1)
    }
}

impl std::error::Error for Refusal {}

impl Refusal {
    fn invalid(op: u16, reason: &'static str) -> Self {
        Self(
            if op == mailbox::QUERY_RECIPIENT {
                2
            } else {
                17
            },
            reason,
        )
    }

    fn check(self, allowed: bool) -> Result<()> {
        ensure!(allowed, self);
        Ok(())
    }

    fn classify(op: u16, error: &anyhow::Error) -> Option<Self> {
        if let Some(refusal) = error.downcast_ref::<Self>() {
            return Some(*refusal);
        }
        if let Some(recipient) = error.downcast_ref::<RecipientError>() {
            return Some(match recipient {
                RecipientError::Missing => Self(
                    if op == mailbox::QUERY_RECIPIENT {
                        21
                    } else {
                        3
                    },
                    "mail_recipient_missing",
                ),
                RecipientError::SelfSend => Self(7, "mail_self_send"),
                RecipientError::Ambiguous => Self::invalid(op, "mail_recipient_ambiguous"),
                RecipientError::Blocked => Self::invalid(op, "mail_recipient_blocked"),
                RecipientError::Invalid => Self::invalid(op, "mail_recipient_invalid"),
            });
        }
        if op != mailbox::QUERY_RECIPIENT {
            if error.is::<DailyLimit>() {
                return Some(Self(95, "mail_daily_gold_limit"));
            }
            if error.is::<InsufficientGold>() {
                return Some(Self(10, "mail_insufficient_gold"));
            }
        }
        None
    }
}

impl MailPolicy {
    pub(crate) fn postage(self, item_count: usize, gold: u32) -> Result<u32> {
        ensure!(
            item_count <= mailbox::COMPAT_MAX_SEND_ATTACHMENTS,
            "邮寄附件数量超限"
        );
        let base = if item_count == 0 {
            u64::from(self.base_fee)
        } else {
            u64::from(self.fee_per_item) * u64::try_from(item_count)?
        };
        let gold_fee = (u64::from(gold) * u64::from(self.gold_percent) / 100)
            .min(u64::from(self.gold_fee_cap));
        u32::try_from(base + gold_fee).context("邮寄费用超出范围")
    }
}

impl App {
    /// 寄件请求由显式参考兼容策略启用。实物、角色、时间与费用均由服务端确定。
    pub(super) fn send_mailbox(
        &self,
        sender: u16,
        op: u16,
        body: &[u8],
        now: u64,
        policy: MailPolicy,
    ) -> Result<Vec<Packet>> {
        match self.send_mailbox_checked(sender, op, body, now, policy) {
            Ok(packets) => Ok(packets),
            Err(error) => {
                let Some(refusal) = Refusal::classify(op, &error) else {
                    return Err(error);
                };
                crate::diagnostics::reject("validate", refusal.1);
                Ok(vec![mailbox::compat_rejected(op, refusal.0)?])
            }
        }
    }

    fn send_mailbox_checked(
        &self,
        sender: u16,
        op: u16,
        body: &[u8],
        now: u64,
        policy: MailPolicy,
    ) -> Result<Vec<Packet>> {
        let local_server = |server| server == 0 || server == policy.server;
        let role = self.db.get(sender)?;
        if op == mailbox::QUERY_RECIPIENT {
            crate::diagnostics::route("mail_recipient");
            let request = crate::diagnostics::parsed(mailbox::compat_recipient_request(body))
                .map_err(|_| Refusal::invalid(op, "mail_invalid_request"))?;
            Refusal::invalid(op, "mail_other_server")
                .check(local_server(request.recipient_server))?;
            let recipient = self.db.mail_recipient(sender, &request.name)?;
            return Ok(vec![mailbox::compat_recipient_ack(
                &recipient.name,
                policy.group,
                u16::from(recipient.level),
                recipient.job,
                recipient.grow | (recipient.stage << 4),
            )?]);
        }
        crate::diagnostics::route("mail_send");
        let request = crate::diagnostics::parsed(mailbox::compat_send_request(op, body))
            .map_err(|_| Refusal::invalid(op, "mail_invalid_request"))?;
        Refusal::invalid(op, "mail_other_or_special_recipient")
            .check(local_server(request.recipient_server) && request.special_recipient == 0)?;
        Refusal(227, "mail_sender_level").check(role.level >= 5)?;
        Refusal(22, "mail_empty").check(
            !request.attachments.is_empty() || request.gold != 0 || !request.message.is_empty(),
        )?;
        let recipient = self.db.mail_recipient(sender, &request.recipient)?;
        self.check_mail_gold_limit(recipient.level, request.gold)?;
        let assets = self.db.assets(sender)?;
        let postage = policy.postage(request.attachments.len(), request.gold)?;
        Refusal(10, "mail_insufficient_gold")
            .check(assets.gold >= i64::from(postage) + i64::from(request.gold))?;
        let mut offers = Vec::with_capacity(request.attachments.len());
        for row in &request.attachments {
            let invalid = Refusal::invalid(op, "mail_invalid_attachment");
            invalid.check(row.space == 0)?;
            let position = inventory::position(row.space, row.slot).map_err(|_| invalid)?;
            invalid.check(position.container == Container::Bag)?;
            let item = assets
                .items
                .iter()
                .find(|item| item.position == position)
                .ok_or(invalid)?;
            let definition = self.resources.items.get(item.template)?;
            invalid.check(
                inventory::client_bag_slot(item) == Some(row.slot)
                    && inventory::client_id(&self.resources.items, item) == Some(row.template)
                    && row.quantity <= item.quantity
                    && item.quantity <= definition.max_stack,
            )?;
            Refusal(214, "mail_item_locked")
                .check(!item.sort_locked && item.trade_lock(now) == TradeLockState::Unlocked)?;
            Refusal(23, "mail_item_not_tradable").check(
                definition.transferable_stack()
                    && (!assets.shared_materials || definition.shared_material_slot().is_none())
                    && item.metadata.is_null()
                    && item.durability.is_none(),
            )?;
            offers.push(assets.offer_stack(
                &self.resources.items,
                position.slot,
                row.quantity,
                now,
            )?);
        }
        let draft = Draft {
            source: format!(
                "player-mail-{sender}-{}-{now}-{}",
                assets.revision,
                Session::serial()
            ),
            sender,
            recipient: recipient.id,
            sender_code: u32::from(sender),
            sender_name: mailbox::encode_text(&role.name)?,
            recipient_name: mailbox::encode_text(&recipient.name)?,
            message: mailbox::encode_text(&request.message)?,
            display_time: u32::try_from(now)?,
            expires_at: now
                .checked_add(u64::from(policy.lifetime_seconds))
                .context("信件截止时间超出范围")?,
            postage,
            gold: request.gold,
        };
        let ack = mailbox::compat_send_ack(op)?;
        let mut inventory = None;
        let posted = self.db.post_player_letter_checked(
            &draft,
            assets.revision,
            &offers,
            now,
            |bag, offer| bag.escrow_stack(&self.resources.items, offer, now),
            |current, receiver, _, after| {
                Refusal(227, "mail_sender_level").check(current.level >= 5)?;
                self.check_mail_gold_limit(receiver.level, draft.gold)?;
                ensure!(
                    current.id == sender
                        && current.name == role.name
                        && mailbox::encode_text(&current.name)? == draft.sender_name,
                    "寄件角色资料已变化"
                );
                ensure!(
                    receiver.id == recipient.id
                        && receiver.name == recipient.name
                        && mailbox::encode_text(&receiver.name)? == draft.recipient_name,
                    "收件角色资料已变化"
                );
                inventory = Some(self.main_bag_packet(current, after)?);
                Ok(())
            },
            |inbox| self.check_mail_projection(inbox),
        )?;
        ensure!(posted, "寄件来源已存在");
        self.mark_mailbox_changed(recipient.id);
        if !offers.is_empty() || draft.gold != 0 {
            self.schedule_return_check(sender, draft.expires_at);
        }
        Ok(vec![ack, inventory.context("缺少已提交寄件背包回包")?])
    }

    fn check_mail_gold_limit(&self, level: u8, gold: u32) -> Result<()> {
        if gold != 0
            && let Some(rules) = &self.resources.account_warehouse_rules
        {
            Refusal(14, "mail_recipient_gold_limit").check(gold <= rules.carry_limit(level)?)?;
        }
        Ok(())
    }
}
