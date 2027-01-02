//! 原生商城普通点券商品目录。商品显示资料不提供购买、交付或余额授权。
use crate::pvf::{Archive, Token, tokens::sections};
use anyhow::{Context, Result, ensure};
use std::collections::{BTreeMap, BTreeSet};

const PATH: &str = "etc/(r)cerashop.etc";
const ORDINARY_SECTIONS: &[&str] = &[
    "[coin]",
    "[item]",
    "[item etc]",
    "[item second]",
    "[extend]",
    "[avatar cube]",
    "[item event second category]",
    "[item event]",
    "[item mod or ext]",
    "[avatar dye]",
    "[recoveryitem]",
];

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Restriction {
    /// 原生第 1 列仍待释义，其余保留原周期、数量及归属代码。
    pub first: i32,
    pub period: i32,
    pub count: i32,
    pub owner: i32,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Product {
    pub goods_id: u32,
    pub template: u32,
    pub units: u32,
    pub price: u32,
    pub section: String,
    pub label: String,
    /// 原生末两列保留原值，当前查询不解释其业务条件。
    pub tail: [i32; 2],
    /// 原生名单中的成员关系；名单未提供时为 None。
    pub in_gift_disallowance: Option<bool>,
    pub in_not_stackable_buy: Option<bool>,
    /// 原生限购表中的显式记录。缺失不表示实际无限购买。
    pub restriction: Option<Restriction>,
}

pub struct Catalog {
    products: BTreeMap<u32, Product>,
}

fn positive(token: &Token) -> Option<u32> {
    (token.kind == 0 && token.value > 0).then_some(token.value as u32)
}

impl Catalog {
    pub fn load(archive: &mut Archive) -> Result<Option<Self>> {
        if !archive.contains(PATH)? {
            return Ok(None);
        }
        Ok(Some(Self::parse(&archive.read_tokens(PATH)?)?))
    }

    fn parse(tokens: &[Token]) -> Result<Self> {
        let mut products = BTreeMap::new();
        let mut goods = BTreeSet::new();
        let mut restrictions = BTreeMap::new();
        let mut gift_disallowance = None;
        let mut not_stackable_buy = None;
        for (section, values) in sections(tokens) {
            if let Some(list) = match section {
                "[gift disallowance]" => Some(&mut gift_disallowance),
                "[not stackable buy]" => Some(&mut not_stackable_buy),
                _ => None,
            } {
                let ids = values
                    .iter()
                    .map(positive)
                    .collect::<Option<BTreeSet<_>>>()
                    .context("商城限制名单编号无效")?;
                ensure!(list.replace(ids).is_none(), "商城限制名单重复");
                continue;
            }
            if section == "[buy restrict item]" {
                let (rows, tail) = values.as_chunks::<5>();
                ensure!(tail.is_empty(), "商城限购资料不完整");
                for [first, id, period, count, owner] in rows {
                    ensure!(
                        [first, period, count, owner].iter().all(|t| t.kind == 0),
                        "商城限购字段不是整数"
                    );
                    let goods_id = positive(id).context("商城限购编号无效")?;
                    let rule = Restriction {
                        first: first.value,
                        period: period.value,
                        count: count.value,
                        owner: owner.value,
                    };
                    ensure!(
                        restrictions.insert(goods_id, rule).is_none(),
                        "商城限购记录重复"
                    );
                }
                continue;
            }
            if !ORDINARY_SECTIONS.contains(&section) {
                continue;
            }
            let (rows, tail) = values.as_chunks::<9>();
            ensure!(tail.is_empty(), "商城 {section} 商品资料不完整");
            for [
                id,
                template,
                units,
                alternate,
                other,
                price,
                label,
                tail_a,
                tail_b,
            ] in rows
            {
                let Some(goods_id) = positive(id) else {
                    continue;
                };
                ensure!(goods.insert(goods_id), "商城商品编号 {goods_id} 重复");
                if ![alternate, other, tail_a, tail_b]
                    .iter()
                    .all(|t| t.kind == 0)
                    || alternate.value != 0
                    || other.value != 0
                    || label.kind != 6
                {
                    continue;
                }
                let (Some(template), Some(units), Some(price), Some(label)) = (
                    positive(template),
                    positive(units),
                    positive(price),
                    label.text.as_deref(),
                ) else {
                    continue;
                };
                products.insert(
                    goods_id,
                    Product {
                        goods_id,
                        template,
                        units,
                        price,
                        section: section.to_owned(),
                        label: label.to_owned(),
                        tail: [tail_a.value, tail_b.value],
                        in_gift_disallowance: None,
                        in_not_stackable_buy: None,
                        restriction: None,
                    },
                );
            }
        }
        ensure!(!products.is_empty(), "商城缺少已识别的普通点券商品");
        for product in products.values_mut() {
            product.in_gift_disallowance = gift_disallowance
                .as_ref()
                .map(|ids| ids.contains(&product.goods_id));
            product.in_not_stackable_buy = not_stackable_buy
                .as_ref()
                .map(|ids| ids.contains(&product.goods_id));
            product.restriction = restrictions.remove(&product.goods_id);
        }
        Ok(Self { products })
    }

    pub fn get(&self, goods_id: u32) -> Option<&Product> {
        self.products.get(&goods_id)
    }
}

#[cfg(test)]
mod tests;
