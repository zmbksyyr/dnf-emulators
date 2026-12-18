use crate::u32at;
use anyhow::{Context, Result, ensure};

pub(crate) fn party_fields(b: &[u8]) -> Result<(&[u8], &[u8], &[u8])> {
    ensure!(b.len() >= 15, "incomplete party");
    let p = if b[1] == 0 {
        let n = u32at(b, 2)?;
        ensure!(n <= 63, "party name too long");
        6 + n as usize
    } else {
        2
    };
    let base = b.get(p..p + 12).context("party data")?;
    ensure!(
        (1..=4).contains(&base[0]) && base[9] == 16,
        "not a Dusky party"
    );
    let tail = &b[p + 12..];
    Ok((&b[..p], base, tail))
}
