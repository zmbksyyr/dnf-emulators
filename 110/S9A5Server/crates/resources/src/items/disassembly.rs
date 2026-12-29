use crate::pvf::{Archive, Token, tokens::{integer, resource_path, sections, text}};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeSet;

/// 只读核对普通装备分解可能出现的材料。不判断角色资格，不计算数量或随机权重。
pub fn ordinary_disassembly_materials(archive: &mut Archive, templates: &[u32]) -> Result<BTreeSet<u32>> {
    ensure!(!templates.is_empty(), "未提供装备");
    let list = archive.shared_list("list/equipment.lst")?;
    let table = archive.read_tokens("etc/disjoint.etc")?;
    let fields = sections(&table).collect::<Vec<_>>();
    let field = |name| fields.iter().find(|(key, _)| *key == name).map(|f| f.1)
        .with_context(|| format!("分解表缺少 {name}"));
    let cubes = fields.iter().find_map(|(tag, row)| {
        (*tag == "[cube index]" && text(row.first(), 6) == Some("[no element]")).then_some(row)
    }).context("缺少无属性晶块映射")?;
    let ordinary = pools(field("[additional result]")?)?;
    let expanded = pools(field("[additional result expand]")?)?;
    let excluded = field("[exclude additional result expand]")?;
    let (events, tail) = field("[event result]")?.as_chunks::<3>();
    ensure!(tail.is_empty(), "活动分解表不完整");
    let mut outputs = BTreeSet::new();
    for template in templates.iter().copied().collect::<BTreeSet<_>>() {
        let id = i32::try_from(template)?;
        let contains = |row: &[Token]| row.iter().any(|v| integer(Some(v)) == Some(id));
        ensure!(!events.iter().any(|row| integer(row.first()) == Some(id))
            && !fields.iter().any(|(tag, row)| *tag == "[input index]" && contains(row)),
            "特殊分解配方不能使用普通材料池");
        let path = list.get(&id).context("装备未登记")?;
        let item = archive.read_tokens(&resource_path("equipment", path))?;
        let rank = ordinary_rank(&item)?;
        outputs.insert(positive(cubes.get(rank + 1))?);
        outputs.extend(ordinary.get(rank).context("缺少分解附加材料行")?);
        if !contains(excluded) {
            outputs.extend(expanded.get(rank).context("缺少分解扩展材料行")?);
        }
    }
    Ok(outputs)
}

fn ordinary_rank(item: &[Token]) -> Result<usize> {
    let mut rarity = None;
    for (tag, row) in sections(item) {
        match tag.to_ascii_lowercase().as_str() {
            "[import script]" => anyhow::bail!("分解核对尚未解析装备父脚本"),
            "[rarity]" => {
                ensure!(rarity.is_none() && row.len() == 1, "分解装备稀有度不明确");
                rarity = Some(integer(row.first()).context("装备稀有度无效")?);
            }
            "[disjoint]" => ensure!(integer(row.first()).is_some_and(|n| n > 0), "装备禁止分解"),
            "[cannot disjoint]" => ensure!(integer(row.first()) == Some(0), "装备禁止分解"),
            "[impossible contents]" => ensure!(!row.iter().any(|v|
                text(Some(v), 6).is_some_and(|s| s.eq_ignore_ascii_case("disjoint"))), "装备禁止分解"),
            _ => (),
        }
    }
    Ok(usize::try_from(rarity.context("装备缺少稀有度")?)?)
}

fn positive(token: Option<&Token>) -> Result<u32> {
    Ok(integer(token).filter(|&n| n > 0).context("分解材料编号无效")? as u32)
}

fn pools(mut tokens: &[Token]) -> Result<Vec<Vec<u32>>> {
    let mut rows = Vec::new();
    while let Some((count, rest)) = tokens.split_first() {
        let count = usize::try_from(integer(Some(count)).context("材料池数量无效")?)?;
        let (row, next) = rest.split_at_checked(count).context("材料池不完整")?;
        rows.push(row.iter().map(|t| positive(Some(t))).collect::<Result<_>>()?);
        tokens = next;
    }
    Ok(rows)
}

#[test]
fn ordinary_rank_requires_unambiguous_local_equipment_fields() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
    let item = [tag("[RARITY]"), Token { kind: 0, value: 2, text: None }];
    assert_eq!(ordinary_rank(&item).unwrap(), 2);
    for fields in [
        [tag("[Import Script]"), word("base.equ")],
        [tag("[Impossible Contents]"), word("DISJOINT")],
        [tag("[Cannot Disjoint]"), item[1].clone()],
        item.clone(),
    ] {
        assert!(ordinary_rank(&[item.clone(), fields].concat()).is_err());
    }
}

#[test]
fn material_rows_preserve_empty_ranks_and_reject_bad_counts() {
    let n = |value| Token { kind: 0, value, text: None };
    assert_eq!(pools(&[n(0), n(2), n(5), n(8), n(0)]).unwrap(),
        [vec![], vec![5, 8], vec![]]);
    for bad in [vec![n(-1)], vec![n(2), n(7)], vec![n(1), n(0)]] {
        assert!(pools(&bad).is_err());
    }
}
