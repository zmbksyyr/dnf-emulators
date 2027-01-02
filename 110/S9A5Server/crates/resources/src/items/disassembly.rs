use crate::pvf::{Archive, Token, tokens::{integer, resource_path, sections, text}};
use anyhow::{Context, Result, ensure};
use std::collections::{BTreeMap, BTreeSet};

/// 每件实际装备对应一项。融合升阶须来自调用方可信的实例状态，缺失值保持 None。
#[derive(Clone, Copy, Debug)]
pub struct DisassemblyInput {
    pub template: u32,
    pub amalgam_reinforce: Option<u8>,
}

/// 仅核对独立的固定子项和普通候选材料集合，不表示完整产出或可执行交易。
#[derive(Debug, PartialEq, Eq)]
pub struct DisassemblyPreview {
    pub ordinary_candidates: BTreeSet<u32>,
    pub fixed_amalgam_outputs: BTreeMap<u32, u32>,
}

pub fn preview_disassembly_materials(archive: &mut Archive, inputs: &[DisassemblyInput]) -> Result<DisassemblyPreview> {
    ensure!(!inputs.is_empty(), "未提供装备");
    let table = archive.read_tokens("etc/disjoint.etc")?;
    let fields = sections(&table).collect::<Vec<_>>();
    let event = fields.iter().find(|(tag, _)| *tag == "[event result]").context("缺少活动分解表")?.1;
    let (events, tail) = event.as_chunks::<3>();
    ensure!(tail.is_empty(), "活动分解表不完整");
    let fixed = fixed_amalgam_recipes(&fields)?;
    let list = archive.shared_list("list/equipment.lst")?;
    let mut ordinary = Vec::new();
    let mut fixed_amalgam_outputs = BTreeMap::<u32, u32>::new();
    for input in inputs {
        let Some(recipe) = fixed.get(&input.template) else {
            ensure!(input.amalgam_reinforce.is_none(), "普通核对不接受融合升阶");
            ordinary.push(input.template);
            continue;
        };
        let id = i32::try_from(input.template)?;
        ensure!(!events.iter().any(|row| integer(row.first()) == Some(id))
            && fields.iter().filter(|(tag, row)| *tag == "[input index]"
            && row.iter().any(|value| integer(Some(value)) == Some(id))).count() == 1,
            "融合石存在其他特殊分解输入");
        let path = list.get(&id).context("融合石未登记")?;
        let tokens = archive.read_tokens(&resource_path("equipment", path))?;
        validate_fixed_amalgam(&tokens)?;
        let rank = input.amalgam_reinforce.context("缺少可信融合升阶")?;
        let (template, count) = *recipe.get(usize::from(rank)).context("未知融合升阶")?;
        let sum = fixed_amalgam_outputs.entry(template).or_default();
        *sum = sum.checked_add(count).context("固定分解子产物数量超界")?;
    }
    let ordinary_candidates = if ordinary.is_empty() {
        BTreeSet::new()
    } else {
        ordinary_disassembly_materials(archive, &ordinary)?
    };
    Ok(DisassemblyPreview { ordinary_candidates, fixed_amalgam_outputs })
}

type FixedByRank = [(u32, u32); 4];

fn fixed_amalgam_recipes(fields: &[(&str, &[Token])]) -> Result<BTreeMap<u32, FixedByRank>> {
    let mut recipes = BTreeMap::new();
    for (index, &(tag, _)) in fields.iter().enumerate() {
        if tag != "[fixed output item by amalgam reinforce]" {
            continue;
        }
        let start = index.checked_sub(3).context("融合石固定表起始边界缺失")?;
        let block = fields.get(start..index + 3).context("融合石固定表结束边界缺失")?;
        let [begin, inputs, input_end, output, output_end, end] = block else {
            anyhow::bail!("融合石固定表边界无效")
        };
        ensure!(begin.0 == "[particular item]" && begin.1.is_empty()
            && inputs.0 == "[input index]" && !inputs.1.is_empty()
            && input_end.0 == "[/input index]" && input_end.1.is_empty()
            && output_end.0 == "[/fixed output item by amalgam reinforce]" && output_end.1.is_empty()
            && end.0 == "[/particular item]" && end.1.is_empty(), "融合石固定表边界无效");
        let (rows, tail) = output.1.as_chunks::<3>();
        ensure!(rows.len() == 4 && tail.is_empty(), "融合石固定表升阶记录不完整");
        let mut recipe = [(0, 0); 4];
        for row in rows {
            let rank = integer(row.first()).and_then(|n| usize::try_from(n).ok())
                .filter(|&rank| rank < recipe.len()).context("融合石固定表升阶无效")?;
            ensure!(recipe[rank] == (0, 0), "融合石固定表升阶重复");
            recipe[rank] = (positive(row.get(1))?, positive(row.get(2))?);
        }
        for input in inputs.1 {
            ensure!(recipes.insert(positive(Some(input))?, recipe).is_none(), "融合石固定表输入重复");
        }
    }
    Ok(recipes)
}

fn validate_fixed_amalgam(tokens: &[Token]) -> Result<()> {
    ensure!(ordinary_rank(tokens)? == 4, "当前固定核对仅支持已核实的稀有度4融合石");
    let field = |name: &str| -> Result<&[Token]> {
        let mut fields = sections(tokens).filter(|(tag, _)| tag.eq_ignore_ascii_case(name));
        let row = fields.next().context("融合石缺少原生分类字段")?.1;
        ensure!(fields.next().is_none(), "融合石原生分类字段重复");
        Ok(row)
    };
    ensure!(matches!(field("[equipment type]")?, [kind, mode]
        if text(Some(kind), 6) == Some("[amalgamation stone]") && integer(Some(mode)) == Some(21))
        && matches!(field("[grade]")?, [value] if integer(Some(value)) == Some(116))
        && matches!(field("[minimum level]")?, [value] if integer(Some(value)) == Some(110))
        && matches!(field("[attach type]")?, [value] if text(Some(value), 6) == Some("[trade]"))
        && matches!(field("[amalgamation part]")?, [part]
            if matches!(text(Some(part), 6), Some("[amulet]" | "[wrist]" | "[ring]"))),
        "尚未核实该类融合石固定分解子产物");
    Ok(())
}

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

#[test]
fn fixed_amalgam_disassembly_requires_unique_rank_rows_and_complete_block() {
    let n = |value| Token { kind: 0, value, text: None };
    let inputs = [n(1), n(2)];
    let mut rows = [n(0), n(10), n(3), n(1), n(10), n(3), n(2), n(10), n(18), n(3), n(10), n(63)];
    let parse = |rows: &[Token], end: &str, inputs: &[Token]| fixed_amalgam_recipes(&[
        ("[particular item]", &[]), ("[input index]", inputs), ("[/input index]", &[]),
        ("[fixed output item by amalgam reinforce]", rows), (end, &[]), ("[/particular item]", &[]),
    ]);
    assert_eq!(parse(&rows, "[/fixed output item by amalgam reinforce]", &inputs).unwrap()[&2],
        [(10, 3), (10, 3), (10, 18), (10, 63)]);
    assert!(parse(&rows, "[/output index]", &inputs).is_err());
    assert!(parse(&rows[..9], "[/fixed output item by amalgam reinforce]", &inputs).is_err());
    assert!(parse(&rows, "[/fixed output item by amalgam reinforce]", &[n(1), n(1)]).is_err());
    rows[9] = n(2);
    assert!(parse(&rows, "[/fixed output item by amalgam reinforce]", &inputs).is_err());
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
fn v50_disassembly_mixed_preview_uses_only_verified_amalgam_suboutputs() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let templates = [100301798, 100301799, 100301801, 100301802, 100313511, 100313512,
        100313513, 100313515, 100323395, 100323396, 100323397, 100323398];
    let ordinary = DisassemblyInput { template: 31062, amalgam_reinforce: None };
    let ordinary_candidates = ordinary_disassembly_materials(&mut archive, &[ordinary.template])?;
    assert!(!ordinary_candidates.contains(&10360622));
    for group in [&templates[..6], &templates[6..11], &templates[11..]] {
        let mut inputs = vec![ordinary];
        inputs.extend(group.iter().enumerate().map(|(index, &template)| DisassemblyInput {
            template, amalgam_reinforce: Some((index % 2) as u8),
        }));
        let preview = preview_disassembly_materials(&mut archive, &inputs)?;
        assert_eq!(preview.ordinary_candidates, ordinary_candidates);
        assert_eq!(preview.fixed_amalgam_outputs, BTreeMap::from([(10360622, group.len() as u32 * 3)]));
    }
    for (rank, count) in [(2, 18), (3, 63)] {
        let input = DisassemblyInput { template: templates[0], amalgam_reinforce: Some(rank) };
        assert_eq!(preview_disassembly_materials(&mut archive, &[input, input])?, DisassemblyPreview {
            ordinary_candidates: BTreeSet::new(), fixed_amalgam_outputs: BTreeMap::from([(10360622, count * 2)]),
        });
    }
    for rank in [None, Some(4)] {
        assert!(preview_disassembly_materials(&mut archive, &[ordinary, DisassemblyInput {
            template: templates[0], amalgam_reinforce: rank,
        }]).is_err());
    }
    for template in [100301804, 100345946, 100345950] {
        assert!(preview_disassembly_materials(&mut archive, &[DisassemblyInput {
            template, amalgam_reinforce: Some(0),
        }]).is_err());
    }
    assert!(ordinary_disassembly_materials(&mut archive, &[templates[0]]).is_err());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对史诗分解基础倍率与完整材料边界"]
fn v50_disassembly_epic_table_lacks_observed_extra_material() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let table = archive.read_tokens("etc/disjoint.etc")?;
    let fields: Vec<_> = sections(&table).collect();
    let field = |name| fields.iter().find(|(tag, _)| *tag == name).map(|(_, row)| *row)
        .context("分解表缺少字段");
    let constants = field("[cube creation const]")?;
    assert_eq!(integer(constants.first()), Some(150));
    let epic = &constants[5];
    assert_eq!(epic.kind, 2);
    let ratio = f64::from(f32::from_bits(epic.value as u32)) / 150.0;
    assert!((ratio - 0.012).abs() < 1e-7);
    assert!(pools(field("[additional result]")?)?[4].is_empty());
    assert_eq!(pools(field("[additional result expand]")?)?[4], [10158124]);
    assert!(table.iter().all(|token| integer(Some(token)) != Some(10327283)));
    // 两笔同版单件实际输入，按各自脚本取 value 而非 price。
    let list = archive.read_list("list/equipment.lst")?;
    for (template, subtype) in [(100120915, 20), (100110984, 19)] {
        let path = list.get(&(template as i32)).context("缺少实证装备")?;
        let tokens = archive.read_tokens(&resource_path("equipment", path))?;
        let attr = |name| sections(&tokens).find(|(tag, _)| *tag == name).map(|(_, row)| row)
            .context("装备原生字段缺失");
        assert_eq!(ordinary_rank(&tokens)?, 4);
        assert_eq!(integer(attr("[grade]")?.first()), Some(111));
        assert_eq!(integer(attr("[minimum level]")?.first()), Some(105));
        assert_eq!(integer(attr("[price]")?.first()), Some(133200));
        assert!(matches!(attr("[equipment type]")?, [kind, value]
            if text(Some(kind), 6) == Some("[pants]") && integer(Some(value)) == Some(subtype)));
        let value = positive(attr("[value]")?.first())?;
        assert_eq!(value, 106560);
        assert_eq!((f64::from(value) * ratio).floor() as u32, 1278);
        assert_eq!(ordinary_disassembly_materials(&mut archive, &[template])?, BTreeSet::from([3037, 10158124]));
    }
    Ok(())
}
