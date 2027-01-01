//! 已提交信件的在线更新提醒。共享表只保存活动角色绑定及待重读标记。
use crate::{App, ClientSession, session::Session};
use anyhow::{Context, Result};
use std::{
    collections::BTreeMap,
    sync::{Arc, Mutex, MutexGuard},
};
use wire::Packet;

#[derive(Default)]
pub(crate) struct MailNotices {
    online: BTreeMap<u16, Online>,
}

struct Online {
    binding: u64,
    dirty: bool,
    retry_after: u64,
    expires_at: Option<u64>,
}

pub(crate) struct MailSubscription {
    notices: Arc<Mutex<MailNotices>>,
    character: u16,
    binding: u64,
}

fn lock(notices: &Mutex<MailNotices>) -> MutexGuard<'_, MailNotices> {
    notices
        .lock()
        .unwrap_or_else(std::sync::PoisonError::into_inner)
}

impl Drop for MailSubscription {
    fn drop(&mut self) {
        let mut notices = lock(&self.notices);
        if notices
            .online
            .get(&self.character)
            .is_some_and(|entry| entry.binding == self.binding)
        {
            notices.online.remove(&self.character);
        }
    }
}

impl MailNotices {
    fn current(&mut self, session: &Session) -> Option<&mut Online> {
        self.online
            .get_mut(&session.selected?)
            .filter(|entry| entry.binding == session.binding)
    }
}

impl App {
    /// 仅由已提交且首次创建信件的业务路径调用。离线收件人依靠持久信箱读回。
    pub(super) fn mark_mailbox_changed(&self, recipient: u16) {
        if let Some(entry) = lock(&self.mail_notices).online.get_mut(&recipient) {
            entry.dirty = true;
        }
    }

    pub(super) fn schedule_return_check(&self, sender: u16, at: u64) {
        if let Some(entry) = lock(&self.mail_notices).online.get_mut(&sender) {
            entry.expires_at = Some(entry.expires_at.map_or(at, |old| old.min(at)));
        }
    }

    /// 读回前消费旧标记，让同时提交的新信件仍可触发下一次读回。
    pub(crate) fn with_mailbox_notice_read<T>(
        &self,
        session: &Session,
        now: u64,
        read: impl FnOnce() -> Result<T>,
    ) -> Result<T> {
        self.with_mailbox_notice(session, now, false, read)
    }

    /// 成功的领取或管理已经完整刷新视图。失败恢复原标记，后续调度失败不改变已提交的回执。
    pub(crate) fn with_mailbox_notice_refresh<T>(
        &self,
        session: &Session,
        now: u64,
        refresh: impl FnOnce() -> Result<T>,
    ) -> Result<T> {
        self.with_mailbox_notice(session, now, true, refresh)
    }

    fn with_mailbox_notice<T>(
        &self,
        session: &Session,
        now: u64,
        committed_refresh: bool,
        read: impl FnOnce() -> Result<T>,
    ) -> Result<T> {
        let pending = {
            let mut state = lock(&self.mail_notices);
            state
                .current(session)
                .map(|entry| (std::mem::take(&mut entry.dirty), entry.expires_at.take()))
        };
        let Some((dirty, expires_at)) = pending else {
            return read();
        };
        let who = session.selected.context("缺少收件角色")?;
        let result = read();
        let deadline = result
            .as_ref()
            .ok()
            .map(|_| self.db.next_mailbox_expiry(who));
        if let Some(entry) = lock(&self.mail_notices).current(session) {
            match &deadline {
                Some(Ok(deadline)) => {
                    entry.retry_after = 0;
                    entry.expires_at = entry.expires_at.into_iter().chain(*deadline).min();
                }
                None if committed_refresh => {
                    entry.dirty |= dirty;
                    entry.expires_at = entry.expires_at.into_iter().chain(expires_at).min();
                }
                _ => {
                    entry.dirty = true;
                    entry.retry_after = now.saturating_add(5);
                }
            }
        }
        // 刷新事务已经成功时，调度读回失败只触发稍后重试，不能把原回执改为失败。
        if committed_refresh {
            return result;
        }
        let _ = deadline.transpose()?;
        result
    }
}

impl ClientSession {
    pub(crate) fn sync_mail_subscription(&mut self, app: &App) {
        let character = self.session.selected.filter(|id| {
            self.session.account.is_some()
                && self.session.role.as_ref().is_some_and(|r| r.id == *id)
                && app.check_account(&self.session).is_ok()
        });
        let binding = self.session.binding;
        if self.mail_subscription.as_ref().is_some_and(|s| {
            character == Some(s.character)
                && s.binding == binding
                && Arc::ptr_eq(&s.notices, &app.mail_notices)
        }) {
            return;
        }
        self.mail_subscription = None;
        if let Some(character) = character {
            let mut notices = lock(&app.mail_notices);
            let dirty = notices
                .online
                .get(&character)
                .is_some_and(|entry| entry.dirty);
            notices.online.insert(
                character,
                Online {
                    binding,
                    dirty,
                    retry_after: 0,
                    expires_at: None,
                },
            );
            self.mail_subscription = Some(MailSubscription {
                notices: Arc::clone(&app.mail_notices),
                character,
                binding,
            });
        }
    }

    /// 无待重读标记时不访问仓储，也无需进入账号事务队列。
    pub(crate) fn mailbox_deadline(&self) -> Option<u64> {
        let s = self.mail_subscription.as_ref()?;
        if self.session.mailbox_notice_character() != Some(s.character)
            || self.session.binding != s.binding
        {
            return None;
        }
        lock(&s.notices).current(&self.session).and_then(|entry| {
            if entry.dirty {
                Some(entry.retry_after)
            } else {
                entry.expires_at.map(|at| at.max(entry.retry_after))
            }
        })
    }

    pub(crate) fn has_mailbox_notice(&self, now: u64) -> bool {
        self.mailbox_deadline().is_some_and(|at| at <= now)
    }

    /// 宿主只在本连接的账号串行入口调用。收件数据永远从本人当前信箱按需重读。
    pub(crate) fn take_mailbox_notice(
        &mut self,
        app: &App,
        now: u64,
    ) -> Result<Option<Vec<Packet>>> {
        app.check_account(&self.session)?;
        if !self.has_mailbox_notice(now)
            || !self
                .mail_subscription
                .as_ref()
                .is_some_and(|s| Arc::ptr_eq(&s.notices, &app.mail_notices))
        {
            return Ok(None);
        }
        crate::diagnostics::route("mail_notice");
        let who = self.session.selected.context("缺少提醒的当前角色")?;
        app.with_mailbox_notice_read(&self.session, now, || {
            let mut packets = Vec::new();
            app.append_mail_refresh(&mut packets, &app.db.mailbox(who, now)?)?;
            Ok(Some(packets))
        })
    }
}
