use super::{Change, Contents, Letter, inbox::list};
use crate::{Store, accounts::require_role, characters, inventory};
use anyhow::{Context, Result, ensure};
use game::{
    Role,
    inventory::{Assets, BAG_EQUIPMENT_PAGE, Container},
};
use rusqlite::{Transaction, params};
use std::collections::{BTreeMap, BTreeSet};

fn unique(keys: &[u64], limit: usize) -> Result<()> {
    ensure!(
        (1..=limit).contains(&keys.len())
            && !keys.contains(&0)
            && keys.iter().copied().collect::<BTreeSet<_>>().len() == keys.len(),
        "信件或附件键数量无效或重复"
    );
    Ok(())
}

fn settle_part(tx: &Transaction<'_>, key: u64, value: &Contents) -> Result<()> {
    let id = key / 4;
    let (before, after) = if key & 2 == 0 {
        ("pending", "claimed")
    } else {
        ("returning", "returned")
    };
    let changed = match value {
        Contents::Grant(_) => tx.execute(
            "UPDATE system_mail SET state='claimed' WHERE state='pending' AND
             (character_id, source)=(SELECT system_owner,system_source FROM mailbox_parts WHERE id=?)",
            [id])?,
        Contents::Escrow(_) => tx.execute(
            "UPDATE player_mail SET state=? WHERE state=? AND source=
             (SELECT player_source FROM mailbox_parts WHERE id=?)",params![after,before,id])?,
        Contents::Gold(_) => tx.execute(
            "UPDATE mailbox_parts SET gold_state=? WHERE gold_state=? AND id=? AND gold>0",
            params![after,before,id])?,
    };
    ensure!(changed == 1, "信件附件状态已变化");
    Ok(())
}

fn quantity(assets: &Assets, template: u32) -> u64 {
    assets
        .items
        .iter()
        .filter(|item| {
            item.template == template
                && matches!(
                    item.position.container,
                    Container::Bag | Container::SharedMaterial
                )
        })
        .map(|item| u64::from(item.quantity))
        .sum()
}

impl Store {
    /// 先在持久当前角色的可见信件中解析附件键。入账、原单状态和成功回执必须全部可提交。
    pub fn extract_mailbox<T>(
        &self,
        who: u16,
        keys: &[u64],
        now: u64,
        grant: impl Fn(&Role, &mut Assets, &Contents) -> Result<()>,
        project: impl FnOnce(&Role, &Assets, &Assets, &[(u64, u64)], &[Letter]) -> Result<T>,
    ) -> Result<T> {
        unique(keys, 255)?;
        self.settle_mailbox(who, now)?;
        self.write(|tx| {
            let role = characters::load_role(tx, self.account_id(), who)?;
            let letters = list(tx, who)?;
            let visible = super::page(&letters);
            let by_key: BTreeMap<_, _> = visible
                .iter()
                .flat_map(|&l| l.claims().map(move |(a, coins)| (a.key, (l, a, coins))))
                .collect();
            let scope = inventory::AssetScope {
                now_secs: now,
                ..self.asset_scope()
            };
            let before = inventory::load(tx, scope, who)?;
            let mut after = before.clone();
            let mut pairs = Vec::with_capacity(keys.len());
            let mut items = BTreeMap::<u32, u64>::new();
            let mut gold = 0i64;
            for &key in keys {
                let &(letter, part, coins) = by_key.get(&key).context("附件不在当前角色待领页")?;
                ensure!(letter.valid_at(now), "邮件已到期");
                for entry in std::iter::once(part).chain(coins) {
                    let contents = &entry.contents;
                    let equipment = matches!(contents, Contents::Escrow(item) if item.position.slot < BAG_EQUIPMENT_PAGE);
                    let original = equipment.then(|| after.clone());
                    grant(&role, &mut after, contents)?;
                    match contents {
                        Contents::Grant(g) => {
                            *items.entry(g.template).or_default() += u64::from(g.quantity)
                        }
                        Contents::Escrow(item) => {
                            if let Some(mut expected) = original {
                                let received = after.items.iter()
                                    .find(|i| i.identity() == item.identity())
                                    .context("寄件装备未按原实例入包")?;
                                let position = received.position;
                                ensure!(position.container == Container::Bag && position.slot < BAG_EQUIPMENT_PAGE
                                    && !expected.items.iter().any(|i| i.position == position || i.identity() == item.identity()),
                                    "寄件装备的目标背包格或来源无效");
                                let mut restored = item.clone();
                                restored.position = position;
                                expected.items.push(restored);
                                expected.items.sort_by_key(|i| i.position);
                                ensure!(after == expected, "领取后的装备或背包与托管原件不符");
                            }
                            *items.entry(item.template).or_default() += u64::from(item.quantity)
                        }
                        Contents::Gold(value) => gold += i64::from(*value),
                    }
                    settle_part(tx, entry.key, contents)?;
                }
                if !letter.opened {
                    update(tx, who, letter, Change::Read)?;
                }
                pairs.push((letter.key, key));
            }
            ensure!(
                before.gold.checked_add(gold) == Some(after.gold)
                    && items
                        .into_iter()
                        .all(|(id, n)| quantity(&before, id) + n == quantity(&after, id)),
                "信件金币或附件入包数量不符"
            );
            let output = project(&role, &before, &after, &pairs, &list(tx, who)?)?;
            inventory::save(tx, scope, who, before, after)?;
            Ok(output)
        })
    }

    /// 移除详情不删除来源单据，保留已收和已退的收据。
    pub fn remove_mailbox<T>(
        &self,
        who: u16,
        keys: &[u64],
        now: u64,
        project: impl FnOnce(&[Letter]) -> Result<T>,
    ) -> Result<T> {
        self.change_mailbox(who, keys, now, Change::Remove, project)
    }

    /// 已读、收藏与领取权分开。整批只允许操作当前打开页，不因逐个移除而补入新键。
    pub fn change_mailbox<T>(
        &self,
        who: u16,
        keys: &[u64],
        now: u64,
        change: Change,
        project: impl FnOnce(&[Letter]) -> Result<T>,
    ) -> Result<T> {
        unique(keys, 100)?;
        self.settle_mailbox(who, now)?;
        self.write(|tx| {
            require_role(tx, self.account_id(), who)?;
            let letters = list(tx, who)?;
            let page = super::page(&letters);
            let mut saved = page.iter().filter(|l| l.saved).count();
            for &key in keys {
                let l = page
                    .iter()
                    .find(|l| l.key == key)
                    .context("信件不在当前角色列表")?;
                ensure!(l.valid_at(now), "邮件已到期");
                if change == Change::Save && !l.saved {
                    saved += 1;
                    ensure!(saved <= 10, "收藏信件数量超限");
                }
                ensure!(
                    change != Change::Remove || l.attachments.is_empty(),
                    "信件仍有待领附件"
                );
                update(tx, who, l, change)?;
            }
            project(&list(tx, who)?)
        })
    }
}

pub(super) fn update(tx: &Transaction<'_>, who: u16, l: &Letter, change: Change) -> Result<()> {
    let sql = match (l.key & 2 != 0, change) {
        (false, Change::Remove) => {
            "UPDATE mailbox_letters SET hidden=1 WHERE id=? AND recipient=? AND hidden=0"
        }
        (false, Change::Read) => {
            "UPDATE mailbox_letters SET opened=1 WHERE id=? AND recipient=? AND hidden=0"
        }
        (false, Change::Save) => {
            "UPDATE mailbox_letters SET opened=1,saved=1 WHERE id=? AND recipient=? AND hidden=0"
        }
        (true, Change::Remove) => {
            "UPDATE mailbox_letters SET return_hidden=1 WHERE id=? AND sender=? AND return_hidden=0"
        }
        (true, Change::Read) => {
            "UPDATE mailbox_letters SET return_opened=1 WHERE id=? AND sender=? AND return_hidden=0"
        }
        (true, Change::Save) => {
            "UPDATE mailbox_letters SET return_opened=1,return_saved=1 WHERE id=? AND sender=? AND return_hidden=0"
        }
    };
    ensure!(tx.execute(sql, params![l.id, who])? == 1, "信件状态已变化");
    Ok(())
}
