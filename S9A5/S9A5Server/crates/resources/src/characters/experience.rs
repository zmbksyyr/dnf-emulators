use crate::pvf::Token;
use anyhow::{Result, ensure};

pub const MAX_LEVEL: u8 = 110;

pub(crate) fn boundaries(tokens: &[Token]) -> Result<Vec<u64>> {
    let mut levels = vec![0];
    let mut remaining = tokens;
    while let Some((token, rest)) = remaining.split_first() {
        remaining = rest;
        let threshold = match token.kind {
            0 => u64::try_from(token.value)?,
            9 => {
                let (low, tail) = remaining
                    .split_first()
                    .filter(|(low, _)| low.kind == 9)
                    .ok_or_else(|| anyhow::anyhow!("经验表的 64 位数值缺少低位"))?;
                remaining = tail;
                (u64::from(token.value as u32) << 32) | u64::from(low.value as u32)
            }
            _ => anyhow::bail!("经验表字段类型无效"),
        };
        levels.push(threshold);
    }
    levels.truncate(usize::from(MAX_LEVEL));
    validate(&levels)?;
    Ok(levels)
}

pub(crate) fn validate(levels: &[u64]) -> Result<()> {
    ensure!(
        (2..=usize::from(MAX_LEVEL)).contains(&levels.len())
            && levels[0] == 0
            && levels.windows(2).all(|pair| pair[0] < pair[1]),
        "累计经验门槛应从零开始并逐级递增"
    );
    Ok(())
}
