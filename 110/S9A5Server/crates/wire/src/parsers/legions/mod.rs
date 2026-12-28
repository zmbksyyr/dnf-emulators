use crate::u32at;
use anyhow::{Context, Result, ensure};
use game::legions::Recruitment;

pub fn party_fields(b: &[u8]) -> Result<Recruitment> {
    ensure!(b.len() >= 15, "incomplete party");
    let p = if b[1] == 0 {
        let n = u32at(b, 2)?;
        ensure!(n <= 63, "party name too long");
        6 + n as usize
    } else {
        2
    };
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
