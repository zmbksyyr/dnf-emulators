use crate::{checked, u16at, u32at};
use anyhow::{Result, ensure};

pub fn reset(b: &[u8]) -> Result<()> {
    ensure!(b == [0, 1], "技能重置仅支持主技能页和模式 1");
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

pub fn changes(b: &[u8]) -> Result<Vec<(u16, i16)>> {
    ensure!(b.len() >= 3, "技能请求不完整");
    let base = 3 + 4 * usize::from(b[1]);
    let len = if b.len() == base + 1 || b.len() == base + 5 {
        base + 1
    } else {
        base
    };
    let fields = checked(b, len)?;
    ensure!(
        fields[0] == 0 && fields[base - 1..].iter().all(|v| *v == 0),
        "无效技能页"
    );
    let mut changes = vec![];
    for row in fields[2..base - 1].as_chunks::<4>().0 {
        ensure!(row[2] <= 1 && row[3] > 0, "无效技能等级");
        changes.push((
            u16at(row, 0)?,
            if row[2] == 1 {
                -i16::from(row[3])
            } else {
                i16::from(row[3])
            },
        ))
    }
    Ok(changes)
}

#[test]
fn skill_fields_preserve_slot_order_signed_ranks_and_tails() {
    assert_eq!(shortcut(&[0, 4, 9, 255, 255, 255, 255]).unwrap(), (4, 9));
    assert_eq!(shortcut(&[0, 4, 9, 255, 255, 255, 255, 0]).unwrap(), (4, 9));
    assert!(shortcut(&[0, 4, 9, 255, 255, 255, 255, 1]).is_err());
    assert_eq!(
        changes(&[0, 2, 6, 0, 0, 2, 7, 0, 1, 3, 0]).unwrap(),
        vec![(6, 2), (7, -3)]
    );
    assert_eq!(changes(&[0, 1, 6, 0, 0, 1, 0, 0]).unwrap(), vec![(6, 1)]);
    assert!(changes(&[0, 1, 6, 0, 1, 0, 0]).is_err());
    assert!(changes(&[0, 1, 6, 0, 0, 1, 0, 1]).is_err());
}
