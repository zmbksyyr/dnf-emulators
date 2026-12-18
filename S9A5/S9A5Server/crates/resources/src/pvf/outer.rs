use aes::{
    Aes256,
    cipher::{BlockDecrypt, KeyInit},
};
use anyhow::{Result, ensure};
use std::{
    fs::File,
    io::{Read, Seek, SeekFrom},
};

const SEGMENT_BYTES: u64 = 0xa00000;
const PREFIX_BYTES: usize = 0x2800;
const KEY_BYTES: usize = 32;
const V50_SEGMENT_KEYS: &[u8; 57 * KEY_BYTES] = include_bytes!("v50_segment_keys.bin");

pub(super) struct Outer {
    prefixes: Vec<Vec<u8>>,
    length: u64,
}

impl Outer {
    pub(super) fn load(file: &mut File) -> Result<Self> {
        let length = file.metadata()?.len();
        let segments = length.div_ceil(SEGMENT_BYTES);
        ensure!(
            segments > 0 && length - (segments - 1) * SEGMENT_BYTES >= PREFIX_BYTES as u64,
            "PVF 分段前缀不完整"
        );
        let segments = usize::try_from(segments)?;
        let key_pages = V50_SEGMENT_KEYS.as_chunks::<KEY_BYTES>().0;
        ensure!(
            segments <= key_pages.len(),
            "PVF 分段数超出雾神版本包装格式的密钥表"
        );

        // The encrypted prefix is small. Archive body reads stay file-backed.
        let mut prefixes = Vec::with_capacity(segments);
        for (index, key) in key_pages.iter().take(segments).enumerate() {
            file.seek(SeekFrom::Start(index as u64 * SEGMENT_BYTES))?;
            let mut prefix = vec![0; PREFIX_BYTES];
            file.read_exact(&mut prefix)?;
            decrypt_cbc(&mut prefix, key);
            prefixes.push(prefix);
        }
        Ok(Self { prefixes, length })
    }

    pub(super) fn apply(&self, offset: u64, bytes: &mut [u8]) -> Result<()> {
        ensure!(
            offset <= self.length && bytes.len() as u64 <= self.length - offset,
            "PVF read lies outside the archive"
        );
        let end = offset + bytes.len() as u64;
        for (index, prefix) in self
            .prefixes
            .iter()
            .enumerate()
            .skip((offset / SEGMENT_BYTES) as usize)
        {
            let prefix_start = index as u64 * SEGMENT_BYTES;
            if prefix_start >= end {
                break;
            }
            let start = offset.max(prefix_start);
            let stop = end.min(prefix_start + PREFIX_BYTES as u64);
            if start < stop {
                bytes[(start - offset) as usize..(stop - offset) as usize].copy_from_slice(
                    &prefix[(start - prefix_start) as usize..(stop - prefix_start) as usize],
                );
            }
        }
        Ok(())
    }
}

fn decrypt_cbc(bytes: &mut [u8], key: &[u8; KEY_BYTES]) {
    let cipher = Aes256::new(key.into());
    let mut previous = [0; 16];
    let (blocks, rest) = bytes.as_chunks_mut::<16>();
    debug_assert!(rest.is_empty());
    for block in blocks {
        let encrypted = *block;
        cipher.decrypt_block(block.into());
        for (out, before) in block.iter_mut().zip(previous) {
            *out ^= before;
        }
        previous = encrypted;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn wrapper_replaces_only_encrypted_intersections() {
        let outer = Outer {
            prefixes: vec![vec![1; PREFIX_BYTES], vec![2; PREFIX_BYTES]],
            length: SEGMENT_BYTES + PREFIX_BYTES as u64 + 2,
        };
        let mut across = vec![9; PREFIX_BYTES + 4];
        outer.apply(SEGMENT_BYTES - 2, &mut across).unwrap();
        assert_eq!(&across[..2], &[9, 9]);
        assert!(across[2..2 + PREFIX_BYTES].iter().all(|&byte| byte == 2));
        assert_eq!(&across[2 + PREFIX_BYTES..], &[9, 9]);
        assert!(outer.apply(outer.length, &mut [9]).is_err());
        assert!(outer.apply(outer.length, &mut []).is_ok());

        let mut tail = [9; 3];
        outer.apply(PREFIX_BYTES as u64 - 1, &mut tail).unwrap();
        assert_eq!(tail, [1, 9, 9]);
    }
}
