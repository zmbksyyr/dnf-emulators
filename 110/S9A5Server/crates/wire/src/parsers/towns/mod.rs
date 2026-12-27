use crate::{protocol::read_var, town::Location, u16at, u32at};
use anyhow::{Context, Result, ensure};

// V50 的 [move to airship] 动作类型与早期版本不同。
pub const MOVE_TO_AIRSHIP: u32 = 233;

pub fn airship_source(body: &[u8]) -> Result<game::inventory::Position> {
    ensure!(
        body.len() == 19
            && body[2] == 0
            && u32at(body, 3)? == 0
            && u32at(body, 7)? == MOVE_TO_AIRSHIP
            && body[11..] == [0; 8],
        "飞船道具请求无效"
    );
    super::inventory::position(body[2], u16at(body, 0)?)
}

pub(crate) fn destination(op: u16, body: &[u8]) -> Result<Location> {
    if op == 36 {
        ensure!(body.len() >= 13, "城镇坐标不完整");
        return Ok(Location {
            town: u32at(body, 0)?,
            area: u32at(body, 4)?,
            x: u16at(body, 8)?,
            y: u16at(body, 10)?,
            movement: body[12],
        });
    }

    let offset = match op {
        237 => 7,
        1633 => 13,
        _ => anyhow::bail!("未知城镇移动请求"),
    };
    let dest = body.get(offset..offset + 9).context("传送目标不完整")?;
    Ok(Location {
        town: u32at(dest, 0)?,
        area: dest[4].into(),
        x: u16at(dest, 5)?,
        y: u16at(dest, 7)?,
        movement: 5,
    })
}

pub(crate) fn crystal_rows(b: &[u8]) -> Result<Vec<(u32, u8)>> {
    let size = u32at(b, 0)? as usize;
    ensure!(
        b.len() == size + 4 || b.len() == size + 5 && b[size + 4] <= 1,
        "invalid material command"
    );
    let mut input = &b[4..4 + size];
    let mut rows = Vec::new();
    while !input.is_empty() {
        match read_var(&mut input)? {
            16 | 32 => ensure!(read_var(&mut input)? == 0, "invalid material source"),
            26 => {
                let len = read_var(&mut input)? as usize;
                let (mut row, rest) = input.split_at_checked(len).context("material row size")?;
                input = rest;
                let mut fields = [0; 4];
                while !row.is_empty() {
                    let key = read_var(&mut row)?;
                    ensure!([8, 16, 24, 32].contains(&key), "material field");
                    fields[(key / 8 - 1) as usize] = read_var(&mut row)?;
                }
                let [ty, slot, item, amount] = fields;
                ensure!(
                    matches!(ty, 2 | 5)
                        && (3033..=3037).contains(&item)
                        && slot == item - 2670
                        && (1..=10000).contains(&amount),
                    "invalid crystal"
                );
                rows.push((slot, ty as u8));
            }
            _ => anyhow::bail!("unexpected material field"),
        }
    }
    ensure!((1..=174).contains(&rows.len()), "invalid item count");
    Ok(rows)
}
