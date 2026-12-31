use crate::{checked, u16at, u32at};
use anyhow::{Result, ensure};

pub fn commands(b: &[u8]) -> Result<Vec<(u16, Vec<u8>)>> {
    let Some((&count, mut rows)) = b.split_first() else {
        anyhow::bail!("技能指令请求不完整");
    };
    let mut changes = Vec::with_capacity(usize::from(count));
    let mut seen = std::collections::BTreeSet::new();
    for _ in 0..count {
        ensure!(rows.len() >= 3, "技能指令行不完整");
        let id = u16at(rows, 0)?;
        let length = usize::from(rows[2]);
        let (keys, rest) = rows[3..].split_at_checked(length)
            .ok_or_else(|| anyhow::anyhow!("技能指令序列不完整"))?;
        ensure!(id != 0 && seen.insert(id) && resources::skills::valid_command_keys(keys),
            "技能指令无效或重复");
        changes.push((id, keys.to_vec()));
        rows = rest;
    }
    ensure!(rows.is_empty(), "技能指令存在额外数据");
    Ok(changes)
}

pub fn switch_selection(b: &[u8]) -> Result<u16> {
    ensure!(b == [48, 0, 38, 50, 255, 255], "未支持的技能换装选择请求");
    Ok(48)
}

pub fn reset(b: &[u8]) -> Result<()> {
    ensure!(b == [0, 1], "技能重置仅支持主技能页和模式 1");
    Ok(())
}

pub fn shortcut_refresh(b: &[u8]) -> Result<()> {
    ensure!(
        b.len() == 28 && b[21..] == [0; 7],
        "技能快捷槽整理请求形态未支持"
    );
    Ok(())
}

pub fn shortcut(b: &[u8]) -> Result<(u8, u8)> {
    let fields = if matches!(b.len(), 7 | 11) {
        checked(b, 7)?
    } else {
        checked(b, 8)?
    };
    ensure!(
        fields[0] == 0 && u32at(fields, 3)? == u32::MAX && fields.get(7).is_none_or(|v| *v == 0),
        "技能页无效"
    );
    Ok((fields[1], fields[2]))
}

pub fn changes(b: &[u8]) -> Result<(Vec<(u16, i16)>, bool)> {
    ensure!(b.len() >= 3, "技能请求不完整");
    let base = 3 + 4 * usize::from(b[1]);
    let len = if b.len() == base + 1 || b.len() == base + 5 {
        base + 1
    } else {
        base
    };
    let fields = checked(b, len)?;
    let tail = &fields[base - 1..];
    let batch = fields[1] > 1 && tail == [1, 0];
    ensure!(fields[0] == 0 && (batch || matches!(tail, [0] | [0, 0])), "无效技能页或学习模式");
    let mut changes = vec![];
    for row in fields[2..base - 1].as_chunks::<4>().0 {
        ensure!(row[2] <= 1 && row[3] > 0, "无效技能等级");
        ensure!(!batch || row[2] == 0, "批量学习模式不能退还技能");
        changes.push((
            u16at(row, 0)?,
            if row[2] == 1 {
                -i16::from(row[3])
            } else {
                i16::from(row[3])
            },
        ))
    }
    Ok((changes, batch))
}

#[test]
fn skill_batch_flag_requires_multiple_positive_changes_on_the_main_page() {
    let batch = [0, 2, 6, 0, 0, 2, 7, 0, 0, 3, 1, 0];
    assert_eq!(changes(&batch).unwrap(), (vec![(6, 2), (7, 3)], true));
    for (at, value) in [(0, 1), (4, 1), (8, 1), (9, 0), (10, 2), (11, 1)] {
        let mut invalid = batch;
        invalid[at] = value;
        assert!(changes(&invalid).is_err());
    }
    assert!(changes(&batch[..11]).is_err());
    assert!(changes(&[0, 1, 6, 0, 0, 1, 1, 0]).is_err());
    assert!(changes(&[0, 0, 1, 0]).is_err());
    assert_eq!(changes(&[0, 2, 6, 0, 0, 2, 7, 0, 1, 3, 0, 0]).unwrap(), (vec![(6, 2), (7, -3)], false));
}

#[test]
fn skill_command_rows_check_exact_lengths_and_distinct_ids() -> Result<()> {
    assert_eq!(commands(&[2, 57, 0, 2, 9, 4, 36, 0, 0])?,
        [(57, vec![9, 4]), (36, vec![])]);
    assert!(commands(&[0])?.is_empty());
    for invalid in [
        &[][..], &[1, 0, 0, 1, 4], &[1, 57, 0, 2, 4], &[1, 57, 0, 1, 4, 0],
        &[2, 57, 0, 0, 57, 0, 1, 4], &[1, 57, 0, 2, 4, 4],
        &[1, 57, 0, 6, 0, 0, 0, 0, 0, 4], &[0, 1],
    ] {
        assert!(commands(invalid).is_err());
    }
    Ok(())
}

#[test]
fn skill_fields_preserve_slot_order_signed_ranks_and_tails() {
    assert_eq!(shortcut(&[0, 4, 9, 255, 255, 255, 255]).unwrap(), (4, 9));
    assert_eq!(shortcut(&[0, 4, 9, 255, 255, 255, 255, 0]).unwrap(), (4, 9));
    assert!(shortcut(&[0, 4, 9, 255, 255, 255, 255, 1]).is_err());
    assert_eq!(
        changes(&[0, 2, 6, 0, 0, 2, 7, 0, 1, 3, 0]).unwrap(),
        (vec![(6, 2), (7, -3)], false)
    );
    assert_eq!(changes(&[0, 1, 6, 0, 0, 1, 0, 0]).unwrap(), (vec![(6, 1)], false));
    assert!(changes(&[0, 1, 6, 0, 1, 0, 0]).is_err());
    assert!(changes(&[0, 1, 6, 0, 0, 1, 0, 1]).is_err());
}

#[test]
fn skill_shortcut_refresh_requires_the_exact_zero_tail() {
    let mut body = [0; 28];
    body[..21].fill(17);
    assert!(shortcut_refresh(&body).is_ok());
    assert!(shortcut_refresh(&body[..27]).is_err());
    assert!(shortcut_refresh(&[0; 32]).is_err());
    for at in 21..28 {
        body[at] = 1;
        assert!(shortcut_refresh(&body).is_err());
        body[at] = 0;
    }
}
