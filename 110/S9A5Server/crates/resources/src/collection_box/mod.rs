//! 原生收集箱的界面目录。物品托管、有效期与加成由对应业务另行处理。
use crate::pvf::{Archive, Token, tokens::{integer, sections}};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeSet;

const SOURCE: &str = "localization/collectbox/collectboxinfo.etc";

#[derive(Clone)]
pub struct Catalog {
    indexes: BTreeSet<u8>,
}

impl Catalog {
    pub fn load(archive: &mut Archive) -> Result<Option<Self>> {
        if !archive.contains(SOURCE)? {
            return Ok(None);
        }
        Ok(Some(Self::parse(&archive.read_tokens(SOURCE)?)?))
    }

    pub fn indexes(&self) -> &BTreeSet<u8> {
        &self.indexes
    }

    pub fn latest(&self) -> u8 {
        *self.indexes.last().expect("收集箱目录为空")
    }

    pub fn contains(&self, index: u8) -> bool {
        self.indexes.contains(&index)
    }

    pub fn parse(tokens: &[Token]) -> Result<Self> {
        let mut indexes = BTreeSet::new();
        let mut block = None;
        for (tag, values) in sections(tokens) {
            match tag {
                "[Collect Box Info]" => {
                    ensure!(block.is_none() && values.is_empty(), "收集箱目录起始边界无效");
                    block = Some(Vec::new());
                }
                "[/Collect Box Info]" => {
                    let fields = block.take().context("收集箱目录缺少起始边界")?;
                    ensure!(values.is_empty(), "收集箱目录结束边界无效");
                    let index = read_box(&fields)?;
                    ensure!(indexes.insert(index), "重复收集箱编号 {index}");
                }
                _ => block.as_mut().context("收集箱字段位于记录之外")?.push((tag, values)),
            }
        }
        ensure!(block.is_none() && !indexes.is_empty(), "收集箱目录不完整或为空");
        Ok(Self { indexes })
    }
}

fn read_box(fields: &[(&str, &[Token])]) -> Result<u8> {
    let field = |name: &str| -> Result<&[Token]> {
        let mut values = fields.iter().filter(|(tag, _)| *tag == name).map(|(_, row)| *row);
        let row = values.next().with_context(|| format!("收集箱缺少 {name}"))?;
        ensure!(values.next().is_none(), "收集箱字段 {name} 重复");
        Ok(row)
    };
    let index = field("[Index]")?;
    let [index] = index else { anyhow::bail!("收集箱编号格式无效") };
    let index = integer(Some(index)).and_then(|id| u8::try_from(id).ok())
        .filter(|id| *id != 0).context("收集箱编号无效")?;
    let image = field("[UI Back Image]")?;
    let [path, frame] = image else { anyhow::bail!("收集箱界面图像格式无效") };
    ensure!(matches!(path.kind, 6 | 8)
        && path.text.as_ref().is_some_and(|path| {
            let path = path.replace('\\', "/").to_ascii_lowercase();
            path.starts_with("interface2/collectbox/") && path.ends_with(".img")
        }) && integer(Some(frame)).is_some_and(|frame| frame >= 0),
        "收集箱界面图像无效");
    let grid = field("[Item Position Info]")?;
    let [width, height, rows @ ..] = grid else { anyhow::bail!("收集箱格子格式无效") };
    let (pairs, tail) = rows.as_chunks::<2>();
    let count = integer(Some(width)).zip(integer(Some(height)))
        .filter(|(w, h)| *w > 0 && *h > 0)
        .and_then(|(w, h)| w.checked_mul(h)).and_then(|count| usize::try_from(count).ok());
    ensure!(count == Some(pairs.len()) && tail.is_empty()
        && rows.iter().all(|token| integer(Some(token)).is_some())
        && field("[/Item Position Info]")?.is_empty(), "收集箱格子记录无效");
    Ok(index)
}

#[cfg(test)]
mod tests;
