//! 收集箱原生格位与可确认的实物模板资料。托管、有效期与加成由对应业务处理。
use crate::{
    items::{BagPage, ItemCatalog, ItemDefinition},
    pvf::{
        Archive, Token,
        tokens::{integer, resource_path, sections, text},
    },
};
use anyhow::{Context, Result, ensure};
use std::collections::{BTreeMap, BTreeSet};

const SOURCE: &str = "localization/collectbox/collectboxinfo.etc";

#[derive(Clone)]
pub struct Catalog {
    indexes: BTreeSet<u8>,
    slots: BTreeMap<u8, Vec<Slot>>,
    items: BTreeMap<u32, ItemRule>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Slot {
    /// 原生模板整数，包括 -1、0 空位声明。
    pub raw_template: i32,
    pub effect: u32,
}

impl Slot {
    pub fn template(self) -> Option<u32> {
        u32::try_from(self.raw_template).ok().filter(|&id| id > 0)
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Binding {
    Free,
    Account,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ItemKind {
    Bead { card: u32 },
    ExpertMaterial,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct ItemRule {
    pub binding: Binding,
    pub kind: ItemKind,
    pub minimum_level: u8,
    /// 缺省表示原生脚本没有声明；收集箱不补写默认堆叠上限。
    pub stack_limit: Option<u32>,
}

impl Catalog {
    pub fn load(archive: &mut Archive) -> Result<Option<Self>> {
        if !archive.contains(SOURCE)? {
            return Ok(None);
        }
        let mut catalog = Self::parse(&archive.read_tokens(SOURCE)?)?;
        if archive.contains("list/stackable.lst")? {
            let paths = archive.shared_list("list/stackable.lst")?;
            for id in catalog
                .slots
                .values()
                .flatten()
                .filter_map(|slot| slot.template())
            {
                let Some(path) = paths.get(&(id as i32)) else {
                    continue;
                };
                let path = resource_path("stackable", path);
                // 无法读取或解释个别实物时仍保留目录格位，但不提供托管资格。
                if archive.contains(&path)?
                    && let Ok(tokens) = archive.read_tokens(&path)
                    && let Ok(rule) = read_item(&tokens)
                {
                    catalog.items.insert(id, rule);
                }
            }
        }
        Ok(Some(catalog))
    }

    pub fn indexes(&self) -> &BTreeSet<u8> {
        &self.indexes
    }

    pub fn latest(&self) -> u8 {
        *self.indexes.last().expect("收集箱目录为空")
    }

    pub fn contains(&self, index: u8) -> bool {
        self.indexes.contains(&index)
    }

    /// 原生从零开始的序位，空位也是有效的目录位置。
    pub fn slot(&self, index: u8, position: u16) -> Option<Slot> {
        self.slots.get(&index)?.get(usize::from(position)).copied()
    }

    pub fn template(&self, index: u8, position: u16) -> Option<u32> {
        self.slot(index, position)?.template()
    }

    pub fn slots(&self, index: u8) -> Option<&[Slot]> {
        self.slots.get(&index).map(Vec::as_slice)
    }

    pub fn item_rule(&self, template: u32) -> Option<&ItemRule> {
        self.items.get(&template)
    }

    /// 只允许已有标准库存定义与原生模板相符的实物进入收集箱。
    pub fn storage_definition<'a>(
        &self,
        index: u8,
        position: u16,
        items: &'a ItemCatalog,
    ) -> Option<&'a ItemDefinition> {
        let template = self.template(index, position)?;
        let rule = self.item_rule(template)?;
        let item = items.get(template).ok()?;
        rule.matches(template, item).then_some(item)
    }

    pub fn parse(tokens: &[Token]) -> Result<Self> {
        let mut indexes = BTreeSet::new();
        let mut slots = BTreeMap::new();
        let mut templates = BTreeSet::new();
        let mut block = None;
        for (tag, values) in sections(tokens) {
            match tag {
                "[Collect Box Info]" => {
                    ensure!(
                        block.is_none() && values.is_empty(),
                        "收集箱目录起始边界无效"
                    );
                    block = Some(Vec::new());
                }
                "[/Collect Box Info]" => {
                    let fields = block.take().context("收集箱目录缺少起始边界")?;
                    ensure!(values.is_empty(), "收集箱目录结束边界无效");
                    let (index, grid) = read_box(&fields)?;
                    ensure!(indexes.insert(index), "重复收集箱编号 {index}");
                    ensure!(
                        grid.iter()
                            .filter_map(|slot| slot.template())
                            .all(|id| templates.insert(id)),
                        "收集箱目录存在重复实物模板"
                    );
                    slots.insert(index, grid);
                }
                _ => block
                    .as_mut()
                    .context("收集箱字段位于记录之外")?
                    .push((tag, values)),
            }
        }
        ensure!(
            block.is_none() && !indexes.is_empty(),
            "收集箱目录不完整或为空"
        );
        Ok(Self {
            indexes,
            slots,
            items: BTreeMap::new(),
        })
    }
}

fn read_box(fields: &[(&str, &[Token])]) -> Result<(u8, Vec<Slot>)> {
    let field = |name: &str| -> Result<&[Token]> {
        let mut values = fields
            .iter()
            .filter(|(tag, _)| *tag == name)
            .map(|(_, row)| *row);
        let row = values
            .next()
            .with_context(|| format!("收集箱缺少 {name}"))?;
        ensure!(values.next().is_none(), "收集箱字段 {name} 重复");
        Ok(row)
    };
    let index = field("[Index]")?;
    let [index] = index else {
        anyhow::bail!("收集箱编号格式无效")
    };
    let index = integer(Some(index))
        .and_then(|id| u8::try_from(id).ok())
        .filter(|id| *id != 0)
        .context("收集箱编号无效")?;
    let image = field("[UI Back Image]")?;
    let [path, frame] = image else {
        anyhow::bail!("收集箱界面图像格式无效")
    };
    ensure!(
        matches!(path.kind, 6 | 8)
            && path.text.as_ref().is_some_and(|path| {
                let path = path.replace('\\', "/").to_ascii_lowercase();
                path.starts_with("interface2/collectbox/") && path.ends_with(".img")
            })
            && integer(Some(frame)).is_some_and(|frame| frame >= 0),
        "收集箱界面图像无效"
    );
    let grid = field("[Item Position Info]")?;
    let [width, height, rows @ ..] = grid else {
        anyhow::bail!("收集箱格子格式无效")
    };
    let (pairs, tail) = rows.as_chunks::<2>();
    let count = integer(Some(width))
        .zip(integer(Some(height)))
        .filter(|(w, h)| *w > 0 && *h > 0)
        .and_then(|(w, h)| w.checked_mul(h))
        .and_then(|count| usize::try_from(count).ok());
    ensure!(
        count == Some(pairs.len())
            && tail.is_empty()
            && pairs.len() <= usize::from(u16::MAX) + 1
            && field("[/Item Position Info]")?.is_empty(),
        "收集箱格子记录无效"
    );
    let mut slots = Vec::with_capacity(pairs.len());
    for [template, effect] in pairs {
        let template = integer(Some(template)).context("收集箱物品模板无效")?;
        let effect = integer(Some(effect))
            .and_then(|id| u32::try_from(id).ok())
            .context("收集箱效果编号无效")?;
        ensure!(
            template >= -1 && (template <= 0 || effect > 0),
            "收集箱格位物品与效果记录无效"
        );
        slots.push(Slot {
            raw_template: template,
            effect,
        });
    }
    Ok((index, slots))
}

fn read_item(tokens: &[Token]) -> Result<ItemRule> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let field = |name: &str| -> Result<Option<&[Token]>> {
        let mut rows = fields
            .iter()
            .filter(|(tag, _)| *tag == name)
            .map(|(_, row)| *row);
        let row = rows.next();
        ensure!(rows.next().is_none(), "收集箱实物字段 {name} 重复");
        Ok(row)
    };
    let required = |name: &str| field(name)?.with_context(|| format!("收集箱实物缺少 {name}"));
    let [binding] = required("[attach type]")? else {
        anyhow::bail!("收集箱实物绑定字段无效")
    };
    let binding = match text(Some(binding), 6) {
        Some("[free]") => Binding::Free,
        Some("[account]") => Binding::Account,
        _ => anyhow::bail!("收集箱实物绑定类型未支持"),
    };
    let [kind, mode] = required("[stackable type]")? else {
        anyhow::bail!("收集箱实物类型无效")
    };
    let kind = match (text(Some(kind), 6), integer(Some(mode))) {
        (Some("[enchant waste]"), Some(0)) => {
            let [card] = required("[monster card id]")? else {
                anyhow::bail!("收集箱宝珠卡片编号无效")
            };
            let card = integer(Some(card))
                .and_then(|id| u32::try_from(id).ok())
                .filter(|&id| id > 0)
                .context("收集箱宝珠卡片编号无效")?;
            ItemKind::Bead { card }
        }
        (Some("[material expert job]"), Some(1)) => ItemKind::ExpertMaterial,
        _ => anyhow::bail!("收集箱实物类型未支持"),
    };
    let [level] = required("[minimum level]")? else {
        anyhow::bail!("收集箱实物等级字段无效")
    };
    let minimum_level = integer(Some(level))
        .and_then(|value| u8::try_from(value).ok())
        .context("收集箱实物等级无效")?;
    let stack_limit = match field("[stack limit]")? {
        None => None,
        Some([value]) => Some(
            integer(Some(value))
                .and_then(|value| u32::try_from(value).ok())
                .filter(|&value| value > 0)
                .context("收集箱实物堆叠声明无效")?,
        ),
        _ => anyhow::bail!("收集箱实物堆叠声明无效"),
    };
    ensure!(
        !fields.iter().any(|(tag, _)| matches!(
            *tag,
            "[usable period]"
                | "[expiration date]"
                | "[daily delete item]"
                | "[weekly delete item]"
                | "[monthly delete]"
                | "[fatiguetime monthly delete]"
                | "[stack in account inventory]"
                | "[stack in account common item inventory]"
        )),
        "收集箱实物另有未支持的期限或容器声明"
    );
    Ok(ItemRule {
        binding,
        kind,
        minimum_level,
        stack_limit,
    })
}

impl ItemRule {
    fn matches(&self, template: u32, item: &ItemDefinition) -> bool {
        item.template == template
            && item.client_material == Some(template)
            && item.minimum_level == self.minimum_level
            && (1..=i32::MAX as u32).contains(&item.max_stack)
            && self.stack_limit.is_none_or(|limit| item.max_stack == limit)
            && item.equipment_slot.is_none()
            && item.client_equipment.is_none()
            && item.epic_period_days.is_none()
            && item.use_recipe.is_none()
            && item.warehouse_ticket.is_none()
            && item.socket_material.is_none()
            && !item.bind_on_equip
            && !item.transferable_stack()
            && match self.kind {
                ItemKind::Bead { card } => {
                    matches!(item.bag_page, Some(BagPage::Consumables))
                        && item
                            .enchant_bead
                            .as_ref()
                            .is_none_or(|bead| bead.card == card)
                }
                ItemKind::ExpertMaterial => {
                    matches!(
                        item.bag_page,
                        Some(BagPage::Materials | BagPage::Consumables)
                    ) && item.enchant_bead.is_none()
                }
            }
    }
}

#[cfg(test)]
mod tests;
