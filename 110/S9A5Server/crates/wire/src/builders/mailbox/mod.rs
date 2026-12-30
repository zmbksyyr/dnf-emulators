//! 邮箱列表、提醒和收件回执。邮件内容及附件对象均由上游持有。
mod send;
pub use send::*;

use crate::{
    Packet, a,
    builders::inventory::{append_stack_or_gear, client_material},
    equipment::client_equipment,
    mailbox::{
        ALARM, EXTRACT, LIST, LetterChange, MAX_ATTACHMENTS, MAX_LETTERS, OPEN, REMOVE, decode_text,
    },
    n,
};
use anyhow::{Context, Result, ensure};
use game::inventory::Item;
use resources::items::{BagPage, ItemCatalog};
use std::collections::{BTreeMap, BTreeSet};

const CORE_BYTES: usize = 203;
const ATTACHMENT_BYTES: usize = 256; // 不含来源文本字节，包含其长度。
const LETTER_BYTES: usize = 27; // 不含两段文本字节，包含其长度。
/// 本地构包上限沿用请求帧的一兆字节保护，包含服务端帧头。
pub const MAX_LIST_BODY: usize = (1 << 20) - 16;

#[derive(Clone, Copy)]
pub struct Attachment<'a> {
    pub mail_key: u64,
    pub attachment_key: u64,
    pub source: u32,
    /// 由调用方持有本版编码的来源文本。
    pub source_text: &'a [u8],
    /// 来自邮件附件的实际物品定义和属性，位置不投影到邮件。
    pub item: Option<&'a Item>,
    /// 默认独立金币行；显式兼容列表可将金额随首个物品投影。
    pub gold: u32,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum LetterState {
    Pending,
    Extracted,
    /// 参考兼容的无附件未读和已读详情。
    TextUnread,
    TextRead,
}

impl LetterState {
    pub fn wire_status(self) -> u16 {
        match self {
            Self::Pending | Self::TextUnread => 1,
            Self::Extracted | Self::TextRead => 2,
        }
    }
}

#[derive(Clone, Copy)]
pub struct Letter<'a> {
    pub mail_key: u64,
    pub source: u32,
    pub source_text: &'a [u8],
    pub message: &'a [u8],
    /// 保留来源提供的展示时间字段，不从资产生命周期推导。
    pub time: u32,
    pub state: LetterState,
}

/// 兼容显示页的读与收藏状态独立于待领附件。基础 letter.state 用于核对资产关联。
#[derive(Clone, Copy)]
pub struct CompatLetter<'a> {
    pub letter: Letter<'a>,
    pub read: bool,
    pub saved: bool,
}

impl CompatLetter<'_> {
    fn status(self) -> u16 {
        if self.saved {
            3
        } else if self.read {
            2
        } else {
            1
        }
    }
}

pub fn open_ack() -> Packet {
    compat_open_ack(0)
}

/// 第一栏参考兼容的未加载信件数；默认打开仍为 0。
pub fn compat_open_ack(not_loaded: u16) -> Packet {
    let [lo, hi] = not_loaded.to_le_bytes();
    a(OPEN, [1, 0, lo, hi])
}

/// 每条依次为信件键、附件键。多附件同属一封信时保留原请求顺序。
pub fn extract_ack(pairs: &[(u64, u64)]) -> Result<Packet> {
    ensure!(
        (1..=MAX_ATTACHMENTS).contains(&pairs.len()),
        "邮箱提取应答数量不符"
    );
    let mut body = Vec::with_capacity(6 + 20 * pairs.len());
    body.extend([1, 0]);
    body.extend((pairs.len() as u32).to_le_bytes());
    let mut seen = BTreeSet::new();
    for &(mail, attachment) in pairs {
        ensure!(
            mail != 0 && attachment != 0 && seen.insert(attachment),
            "邮箱提取应答键无效或重复"
        );
        body.extend(mail.to_le_bytes());
        body.extend(attachment.to_le_bytes());
        body.extend(0u32.to_le_bytes());
    }
    Ok(a(EXTRACT, body))
}

/// 实测装备背包满导致的 C95 拒绝。
pub fn extract_full_bag() -> Packet {
    a(EXTRACT, [0, 4, 0])
}

pub fn remove_ack(mail_keys: &[u64]) -> Result<Packet> {
    compat_change_ack(mail_keys, LetterChange::Remove)
}

/// 兼容状态操作按请求原序逐条确认相同状态。
pub fn compat_change_ack(mail_keys: &[u64], state: LetterChange) -> Result<Packet> {
    ensure!(
        (1..=MAX_LETTERS).contains(&mail_keys.len()),
        "邮箱移除应答数量不符"
    );
    let mut body = Vec::with_capacity(5 + 10 * mail_keys.len());
    body.push(1);
    body.extend((mail_keys.len() as u32).to_le_bytes());
    let mut seen = BTreeSet::new();
    for &key in mail_keys {
        ensure!(key != 0 && seen.insert(key), "邮箱移除应答键无效或重复");
        body.extend(key.to_le_bytes());
        body.extend((state as u16).to_le_bytes());
    }
    Ok(a(REMOVE, body))
}

pub fn alarm(pending_letters: usize) -> Result<Packet> {
    Ok(n(ALARM, u16::try_from(pending_letters)?.to_le_bytes()))
}

fn append_text(body: &mut Vec<u8>, bytes: &[u8]) -> Result<()> {
    decode_text(bytes)?;
    body.extend(u32::try_from(bytes.len())?.to_le_bytes());
    body.extend_from_slice(bytes);
    Ok(())
}

fn list_size<'a>(
    attachments: &[Attachment<'a>],
    letters: impl ExactSizeIterator<Item = (Letter<'a>, u16)>,
) -> Result<usize> {
    let mut size = 6 + ATTACHMENT_BYTES * attachments.len() + LETTER_BYTES * letters.len();
    for field in attachments
        .iter()
        .map(|attachment| attachment.source_text)
        .chain(letters.flat_map(|(letter, _)| [letter.source_text, letter.message]))
    {
        size = size.checked_add(field.len()).context("邮箱列表长度溢出")?;
        ensure!(size <= MAX_LIST_BODY, "邮箱列表超出单次构包上限");
    }
    ensure!(size <= MAX_LIST_BODY, "邮箱列表超出单次构包上限");
    Ok(size)
}

fn item_core(item: &Item, catalog: &ItemCatalog) -> Result<[u8; CORE_BYTES]> {
    let definition = catalog.get(item.template)?;
    ensure!(
        item.quantity != 0 && item.trade_lock_until.is_none(),
        "邮箱附件数量或锁定状态不可投影"
    );
    let client = if definition.ordinary_shop_equipment() {
        ensure!(
            item.quantity == 1 && definition.client_material.is_none(),
            "邮箱装备附件数量或类型不符"
        );
        client_equipment(catalog, item)
            .context("邮箱装备属性不可投影")?
            .template
    } else {
        ensure!(
            definition.client_equipment.is_none()
                && definition.equipment_slot.is_none()
                && definition.max_stack > 1
                && definition.epic_period_days.is_none()
                && matches!(
                    definition.bag_page,
                    Some(BagPage::Materials | BagPage::Consumables)
                )
                && item.metadata.is_null()
                && item.durability.is_none(),
            "邮箱附件不是当前支持的普通堆叠物或装备"
        );
        client_material(catalog, item).context("邮箱材料无法投影")?
    };
    ensure!(client != 0, "邮箱附件客户端模板无效");
    let mut core = Vec::with_capacity(CORE_BYTES);
    append_stack_or_gear(&mut core, 0, client, item, catalog);
    core.try_into()
        .map_err(|_| anyhow::anyhow!("邮箱附件核心长度不符"))
}

/// 按实际组装的 203B 核心导出外围重复字段，防止预览与领取对象形状不一致。
fn append_attachment(
    body: &mut Vec<u8>,
    attachment: &Attachment<'_>,
    catalog: &ItemCatalog,
    compatible: bool,
) -> Result<()> {
    let core = match (attachment.item, attachment.gold) {
        (Some(item), gold) if gold == 0 || compatible && gold <= i32::MAX as u32 => {
            item_core(item, catalog)?
        }
        (None, gold) if (1..=i32::MAX as u32).contains(&gold) => {
            // 参考的空物品预览使用此标记，核心长度仍由本版 203B 决定。
            let mut core = [0; CORE_BYTES];
            core[93] = 255;
            core
        }
        _ => anyhow::bail!("邮箱附件必须是单独物品或可表示的金币"),
    };
    body.extend(attachment.attachment_key.to_le_bytes());
    body.extend(attachment.source.to_le_bytes());
    append_text(body, attachment.source_text)?;
    body.extend(attachment.gold.to_le_bytes());
    body.extend_from_slice(&core[2..6]);
    body.push(u8::from(attachment.item.is_some()));
    body.extend_from_slice(&core[6..10]);
    for range in [11..13, 10..11, 14..18, 18..19, 19..20, 20..22] {
        body.extend_from_slice(&core[range]);
    }
    body.extend(core);
    body.extend(0u32.to_le_bytes());
    body.extend(attachment.mail_key.to_le_bytes());
    body.push(0);
    Ok(())
}

/// 原生两段列表。已提取的详情可单独保留，待领取的每个物品必须关联本页唯一待领信件。
/// 页标志仅透传已证的 0/1；本函数不选择页或分页时机。
pub fn list(
    page_flag: u8,
    attachments: &[Attachment<'_>],
    letters: &[Letter<'_>],
    catalog: &ItemCatalog,
) -> Result<Packet> {
    build_list(
        page_flag,
        0,
        attachments,
        letters
            .iter()
            .copied()
            .map(|letter| (letter, letter.state.wire_status())),
        catalog,
        false,
    )
}

/// 参考兼容显示页：由上层提供确定的信件组、未加载信件数和独立的读/收藏状态。
pub fn compat_list(
    page_flag: u8,
    not_loaded: u16,
    attachments: &[Attachment<'_>],
    letters: &[CompatLetter<'_>],
    catalog: &ItemCatalog,
) -> Result<Packet> {
    build_list(
        page_flag,
        not_loaded,
        attachments,
        letters
            .iter()
            .copied()
            .map(|letter| (letter.letter, letter.status())),
        catalog,
        true,
    )
}

fn build_list<'a>(
    page_flag: u8,
    not_loaded: u16,
    attachments: &[Attachment<'a>],
    letters: impl ExactSizeIterator<Item = (Letter<'a>, u16)> + Clone,
    catalog: &ItemCatalog,
    compatible: bool,
) -> Result<Packet> {
    let letter_count = letters.len();
    ensure!(
        attachments.len() <= MAX_ATTACHMENTS
            && letter_count <= MAX_LETTERS
            && (page_flag == 0
                || page_flag == 1
                    && (if compatible {
                        letter_count != 0
                    } else {
                        !attachments.is_empty()
                    })),
        "邮箱列表计数或页标志不符"
    );
    let size = list_size(attachments, letters.clone())?;
    let mut details = BTreeMap::new();
    for (letter, _) in letters.clone() {
        ensure!(
            letter.mail_key != 0 && details.insert(letter.mail_key, letter).is_none(),
            "邮箱列表信件键无效或重复"
        );
    }
    let mut attachment_keys = BTreeSet::new();
    let mut included = BTreeSet::new();
    let mut gold_only = BTreeSet::new();
    let mut body = Vec::with_capacity(size);
    body.extend([attachments.len() as u8, page_flag]);
    for attachment in attachments {
        ensure!(
            attachment.attachment_key != 0
                && attachment_keys.insert(attachment.attachment_key)
                && details
                    .get(&attachment.mail_key)
                    .is_some_and(|letter| letter.state == LetterState::Pending
                        && letter.source == attachment.source
                        && letter.source_text == attachment.source_text),
            "邮箱列表附件键无效、重复或没有待领信件"
        );
        if compatible {
            ensure!(
                !gold_only.contains(&attachment.mail_key)
                    && (attachment.gold == 0 || !included.contains(&attachment.mail_key)),
                "兼容金币只能附在首件且不能重复"
            );
            if attachment.item.is_none() {
                gold_only.insert(attachment.mail_key);
            }
        }
        included.insert(attachment.mail_key);
        append_attachment(&mut body, attachment, catalog, compatible)?;
    }
    ensure!(
        details.iter().all(|(mail, letter)| (letter.state == LetterState::Pending) == included.contains(mail)),
        "邮箱待领详情缺少附件或已提取详情仍有附件"
    );
    body.extend(not_loaded.to_le_bytes());
    body.extend((letter_count as u16).to_le_bytes());
    for (letter, status) in letters {
        body.extend(letter.mail_key.to_le_bytes());
        body.extend(letter.source.to_le_bytes());
        append_text(&mut body, letter.source_text)?;
        append_text(&mut body, letter.message)?;
        body.extend(letter.time.to_le_bytes());
        body.extend(status.to_le_bytes());
        body.push(0);
    }
    ensure!(body.len() == size, "邮箱列表构包长度不符");
    Ok(n(LIST, body))
}
#[cfg(test)]
mod tests;
