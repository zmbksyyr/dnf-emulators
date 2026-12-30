use crate::u32at;
use anyhow::{Context, Result, ensure};
use game::legions::Recruitment;

fn settings_offset(b: &[u8]) -> Result<usize> {
    ensure!(b.len() >= 15, "incomplete party");
    if b[1] != 0 {
        return Ok(2);
    }
    let n = u32at(b, 2)?;
    ensure!(n <= 63, "party name too long");
    Ok(6 + n as usize)
}

/// 已确认的高阶建队失败请求，仅解析选图、档位和尾段边界。标题不参与资格判断。
pub fn advanced_party_request(body: &[u8]) -> Option<(u32, u8)> {
    if !body.starts_with(&[0, 0]) {
        return None;
    }
    let pos = settings_offset(body).ok()?;
    let (settings, tail) = body.get(pos..)?.split_at_checked(12)?;
    if pos == 6
        || settings[0] != 4
        || settings[5..9] != [2, 0, 0, 0]
        || settings[10..] != [0, 0]
        || tail.len() != 13
        || tail[..8] != [4, 1, 1, 2, 7, 7, 7, 7]
        || tail[12] != 0
    {
        return None;
    }
    // 尾段中间四字节意义未明，仅核对取值形态，不作为角色或队伍编号。
    let extra = u32at(tail, 8).ok()?;
    let kind = settings[9];
    match kind {
        18 | 19 if (1..u32::from(u16::MAX)).contains(&extra) => {}
        20 if extra == u32::MAX => {}
        _ => return None,
    }
    Some((u32at(settings, 1).ok()?, kind))
}

pub fn party_fields(b: &[u8]) -> Result<Recruitment> {
    let p = settings_offset(b)?;
    let settings = b.get(p..p + 12).context("party data")?.try_into()?;
    let tail = &b[p + 12..];
    let fields = Recruitment {
        flags: [b[0], b[1]],
        name: if b[1] == 0 { b[6..p].to_vec() } else { Vec::new() },
        settings,
        extra: if matches!(tail.len(), 12 | 13) { tail[..8].try_into()? } else { [0; 8] },
    };
    validate_party(&fields)?;
    Ok(fields)
}

pub(crate) fn validate_party(fields: &Recruitment) -> Result<()> {
    ensure!(fields.name.len() <= 63 && (fields.flags[1] == 0 || fields.name.is_empty()), "invalid party name");
    ensure!(
        (1..=4).contains(&fields.settings[0]) && fields.settings[9] == 16,
        "not a Dusky party"
    );
    Ok(())
}
