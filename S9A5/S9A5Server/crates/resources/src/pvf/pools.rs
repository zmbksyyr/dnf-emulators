use super::{STRING_MAGIC, crypt, inflate, inflate_stream, word};
use anyhow::{Context, Result, ensure};
use flate2::{FlushDecompress, Status};
use std::borrow::Cow;

const PAGE_UNITS: usize = 32 * 1024;
const PAGE_BYTES: usize = 2 * PAGE_UNITS;

enum Page {
    Ascii(Box<str>),
    Wide(Box<[u16]>),
}

/// 保留原始 UTF-16 码元偏移。路径密集的纯 ASCII 页可以直接借用字符串。
#[derive(Default)]
pub(super) struct WidePool(Vec<Page>);

impl WidePool {
    fn load(compressed: &[u8], expected: u32) -> Result<Self> {
        ensure!(expected.is_multiple_of(2), "PVF UTF-16 池长度不是偶数");
        let mut pages = Vec::new();
        let mut buf = vec![0; PAGE_BYTES];
        inflate_stream(compressed, expected, |decoder, input| {
            let before = decoder.total_out();
            let start = before as usize % PAGE_BYTES;
            let status = decoder.decompress(input, &mut buf[start..], FlushDecompress::None)?;
            let end = start + (decoder.total_out() - before) as usize;
            if end == PAGE_BYTES || (end > 0 && status == Status::StreamEnd) {
                let words = buf[..end].as_chunks::<2>().0;
                pages.push(if words.iter().all(|&[lo, hi]| hi == 0 && lo < 128) {
                    let bytes = words.iter().map(|w| w[0]).collect();
                    Page::Ascii(String::from_utf8(bytes)?.into_boxed_str())
                } else {
                    Page::Wide(words.iter().copied().map(u16::from_le_bytes).collect())
                });
            }
            Ok(status)
        })?;
        Ok(Self(pages))
    }

    pub(super) fn text(&self, index: usize) -> Result<Cow<'_, str>> {
        if let Some(Page::Ascii(page)) = self.0.get(index / PAGE_UNITS)
            && let Some(tail) = page.get(index % PAGE_UNITS..)
            && let Some(end) = memchr::memchr(0, tail.as_bytes())
        {
            return Ok(Cow::Borrowed(&tail[..end]));
        }
        // 非 ASCII 或跨页字符串逐码元读取，代理对和终止符也可跨页。
        let mut terminated = false;
        let words = (index..).map_while(|i| {
            let offset = i % PAGE_UNITS;
            let unit = match self.0.get(i / PAGE_UNITS)? {
                Page::Ascii(text) => u16::from(*text.as_bytes().get(offset)?),
                Page::Wide(words) => *words.get(offset)?,
            };
            terminated = unit == 0;
            (!terminated).then_some(unit)
        });
        let text = char::decode_utf16(words)
            .collect::<Result<String, _>>()
            .context("PVF UTF-16 数据无效")?;
        ensure!(terminated, "PVF UTF-16 字符串越界或缺少结束符");
        Ok(Cow::Owned(text))
    }
}

pub(super) fn read_pools(names: &mut [u8]) -> Result<(Vec<u8>, WidePool)> {
    let body = names.get_mut(8..).context("PVF 字符串池头部不完整")?;
    let (bytes, size, rest) = split_pool(body, 0xe7adf7ea, *b"stAs")?;
    let ansi = inflate(bytes, size)?;
    let (bytes, size, rest) = split_pool(rest, 0xb8dea7ac, *b"stWs")?;
    ensure!(rest.is_empty(), "PVF 字符串池区段边界无效");
    Ok((ansi, WidePool::load(bytes, size)?))
}

fn split_pool(data: &mut [u8], mask: u32, key: [u8; 4]) -> Result<(&[u8], u32, &mut [u8])> {
    ensure!(data.len() >= 8, "PVF 字符串池描述不完整");
    let size = word(data, 0) ^ mask;
    let expanded = word(data, 4) ^ size;
    let (compressed, rest) = data[8..]
        .split_at_mut_checked(size as usize)
        .context("PVF 字符串池超出区段")?;
    crypt(compressed, key, STRING_MAGIC);
    Ok((compressed, expanded, rest))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::pvf::tests::encode;

    fn pool(units: &[u16]) -> Result<WidePool> {
        let bytes: Vec<_> = units.iter().flat_map(|w| w.to_le_bytes()).collect();
        WidePool::load(&encode(&bytes)?, bytes.len() as u32)
    }

    #[test]
    fn compact_offsets_and_cross_page_strings() -> Result<()> {
        let mut words = vec![0; 3 * PAGE_UNITS];
        words[..4].copy_from_slice(&[65, 66, 67, 0]);
        let cross: Vec<_> = "map中文".encode_utf16().collect();
        words[PAGE_UNITS - 3..PAGE_UNITS + 2].copy_from_slice(&cross);
        let emoji: Vec<_> = "😀".encode_utf16().collect();
        words[2 * PAGE_UNITS - 1..2 * PAGE_UNITS + 1].copy_from_slice(&emoji);
        words[3 * PAGE_UNITS - 1] = 65;
        let pool = pool(&words)?;
        assert_eq!(pool.0.len(), 3);
        assert!(matches!(pool.text(1)?, Cow::Borrowed("BC")));
        assert_eq!(pool.text(PAGE_UNITS - 3)?, "map中文");
        assert_eq!(pool.text(2 * PAGE_UNITS - 1)?, "😀");
        assert!(pool.text(2 * PAGE_UNITS).is_err());
        assert!(pool.text(3 * PAGE_UNITS - 1).is_err());
        assert!(pool.text(3 * PAGE_UNITS).is_err());
        Ok(())
    }

    #[test]
    fn empty_and_malformed_wide_pools() -> Result<()> {
        assert!(pool(&[])?.text(0).is_err());
        let short = pool(&[97, 0, 98])?;
        assert_eq!(short.text(0)?, "a");
        assert!(short.text(2).is_err());
        assert!(short.text(3).is_err());
        let mut packed = encode(&[97, 0, 0, 0])?;
        for size in [2, 3, 6] {
            assert!(WidePool::load(&packed, size).is_err());
        }
        packed.pop();
        assert!(WidePool::load(&packed, 4).is_err());
        Ok(())
    }
}
