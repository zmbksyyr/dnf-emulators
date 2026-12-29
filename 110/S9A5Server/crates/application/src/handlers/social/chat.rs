use crate::{TownPresence, parties::Peer};
use anyhow::{Context, Result, ensure};
use game::parties::Member;
use std::collections::VecDeque;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ChatScope {
    Area,
    Private,
}

/// 只交给接收者，不把正文和显示名加入诊断。
pub struct ChatMessage {
    pub scope: ChatScope,
    pub speaker: u16,
    pub name: String,
    pub text: String,
}

/// 双账号下每名收件人只有一个对端。换角、断开或接管时销毁原收件箱。
pub struct ChatInbox {
    owner: (u64, Member),
    source: Option<(u64, Member)>,
    area: Option<TownPresence>,
    capacity: usize,
    text_budget: usize,
    bytes: usize,
    pending: VecDeque<ChatMessage>,
}

impl ChatInbox {
    pub fn new(receiver: Peer<'_>, capacity: usize, text_budget: usize) -> Result<Self> {
        ensure!(capacity > 0 && text_budget > 0, "收件箱容量无效");
        Ok(Self {
            owner: (receiver.connection, receiver.member()?),
            source: None,
            area: None,
            capacity,
            text_budget,
            bytes: 0,
            pending: VecDeque::new(),
        })
    }

    /// 换区和屏蔽生效时可立即清理。发送和领取也会复核。
    pub fn refresh(&mut self, receiver: Peer<'_>, sender: Peer<'_>) -> Result<()> {
        let to = receiver.member()?;
        ensure!(self.owner == (receiver.connection, to), "收件角色已变化");
        let from = sender.member()?;
        ensure!(from.account != to.account, "不能向本账号投递玩家消息");
        let contact = sender
            .session
            .contact(sender.app, receiver.app, to.character)?;
        let source = Some((sender.connection, from));
        if self.source != source || !contact.can_contact {
            self.pending.clear();
            self.bytes = 0;
            self.source = source;
        }
        ensure!(contact.can_contact, "不可向该角色投递");
        let area = sender
            .session
            .town_presence(sender.app)
            .zip(receiver.session.town_presence(receiver.app))
            .and_then(|(a, b)| a.same_area(b).then_some(a));
        // 双方一起换图也不能把旧区域的发言带到新区域。先释放容量，保留私聊顺序。
        if let Some(old) = self.area
            && !area.is_some_and(|p| p.same_area(old))
        {
            self.pending.retain(|m| m.scope == ChatScope::Private);
            self.bytes = self.pending.iter().map(|m| m.text.len()).sum();
        }
        self.area = area;
        Ok(())
    }

    pub fn send(
        &mut self,
        sender: Peer<'_>,
        receiver: Peer<'_>,
        scope: ChatScope,
        text: &str,
    ) -> Result<()> {
        ensure!(
            !text.trim().is_empty() && !text.chars().any(char::is_control),
            "普通消息正文无效"
        );
        self.refresh(receiver, sender)?;
        ensure!(
            scope == ChatScope::Private || self.area.is_some(),
            "双方不在同一公开区域"
        );
        let speaker = sender
            .session
            .session
            .role
            .as_ref()
            .context("缺少发送角色")?;
        ensure!(
            self.pending.len() < self.capacity && text.len() <= self.text_budget - self.bytes,
            "收件箱已满"
        );
        self.pending.push_back(ChatMessage {
            scope,
            speaker: speaker.id,
            name: speaker.name.clone(),
            text: text.to_owned(),
        });
        self.bytes += text.len();
        Ok(())
    }

    /// 每次取一条，过期的区域消息不阻塞后面的私聊。
    pub fn receive(&mut self, receiver: Peer<'_>, sender: Peer<'_>) -> Result<Option<ChatMessage>> {
        self.refresh(receiver, sender)?;
        let next = self.pending.pop_front();
        if let Some(message) = &next {
            self.bytes -= message.text.len();
        }
        Ok(next)
    }
}
