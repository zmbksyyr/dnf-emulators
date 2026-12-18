use super::{
    ARCHIVE_MAGIC, Archive, ENTRY_SIZE, Entry, GROUP_KEY, Group, HEADER_KEY, HEADER_SIZE, Outer,
    crypt, header_matches, pools::read_pools, read_bytes, word,
};
use anyhow::{Context, Result, ensure};
use std::{
    fs::File,
    io::{Read, Seek, SeekFrom},
    path::Path,
    thread,
};

impl Archive {
    pub fn open(path: &Path) -> Result<Self> {
        Self::open_with_digest(path, false).map(|(archive, _)| archive)
    }

    /// 摘要只用于选择缓存。无法取得完整摘要时仍可按原有格式读取归档。
    pub fn open_with_digest(path: &Path, enabled: bool) -> Result<(Self, Option<blake3::Hash>)> {
        Self::open_file(path, enabled).with_context(|| format!("读取 PVF {}", path.display()))
    }

    fn open_file(path: &Path, enabled: bool) -> Result<(Self, Option<blake3::Hash>)> {
        let mut file = File::open(path)?;
        let length = file.metadata()?.len();
        let mut header = [0u8; HEADER_SIZE];
        file.read_exact(&mut header)?;
        let mut hash = enabled.then(blake3::Hasher::new);
        if let Some(hash) = &mut hash {
            hash.update(&header);
        }
        let outer = if header_matches(&header, length) {
            None
        } else {
            let outer = Outer::load(&mut file)?;
            outer.apply(0, &mut header)?;
            ensure!(header_matches(&header, length), "PVF 内层 NKPI 文件头无效");
            Some(outer)
        };
        crypt(&mut header, HEADER_KEY, ARCHIVE_MAGIC);
        let directory_end = HEADER_SIZE as u64 + u64::from(word(&header, 24)) * ENTRY_SIZE as u64;
        let strings_start = directory_end + u64::from(word(&header, 40));
        let groups_start = strings_start + u64::from(word(&header, 44));
        let body_start = groups_start + u64::from(word(&header, 36)) * 8;

        // 前缀处理可能改变读取位置。与后续数据组共用同一个文件句柄。
        file.seek(SeekFrom::Start(HEADER_SIZE as u64))?;
        let mut directory = read_bytes(&mut file, directory_end - HEADER_SIZE as u64)?;
        if let Some(digest) = &mut hash {
            digest.update(&directory);
            if !hash_bytes(digest, &mut file, strings_start - directory_end) {
                hash = None;
            }
        }
        if hash.is_none() {
            file.seek(SeekFrom::Start(strings_start))?;
        }
        let mut names = read_bytes(&mut file, groups_start - strings_start)?;
        let mut group_bytes = read_bytes(&mut file, body_start - groups_start)?;
        if let Some(digest) = &mut hash {
            digest.update(&names).update(&group_bytes);
        }
        // 必须先累计磁盘上的原始字节，再应用包装层和区段转换。
        if let Some(outer) = &outer {
            outer.apply(HEADER_SIZE as u64, &mut directory)?;
            outer.apply(strings_start, &mut names)?;
            outer.apply(groups_start, &mut group_bytes)?;
        }

        let (ansi, wide, groups, digest) = thread::scope(|scope| -> Result<_> {
            let tail = hash.and_then(|mut digest| {
                let input = &mut file;
                thread::Builder::new()
                    .spawn_scoped(scope, move || {
                        hash_bytes(&mut digest, input, length - body_start)
                            .then(|| digest.finalize())
                    })
                    .ok()
            });
            let (ansi, wide) = read_pools(&mut names)?;
            drop(names);
            let groups = validate_groups(&directory, group_bytes, word(&header, 32))?;
            let digest = tail.and_then(|task| task.join().ok().flatten());
            Ok((ansi, wide, groups, digest))
        })?;
        let count = directory.len() / ENTRY_SIZE;
        let archive = Self {
            file,
            outer,
            length,
            directory,
            groups,
            ansi,
            wide,
            body_start,
            seen_scripts: vec![0; count.div_ceil(64)],
            entries: Default::default(),
            missing: Default::default(),
            path_index: Default::default(),
            recent: Default::default(),
            stats: Default::default(),
            symbols: Default::default(),
            lists: Default::default(),
        };
        Ok((archive, digest))
    }
}

fn hash_bytes(hash: &mut blake3::Hasher, file: &mut File, len: u64) -> bool {
    let mut input = file.take(len);
    hash.update_reader(&mut input).is_ok() && input.limit() == 0
}

fn validate_groups(
    directory: &[u8],
    mut group_bytes: Vec<u8>,
    body_length: u32,
) -> Result<Vec<Group>> {
    let mut groups = Vec::with_capacity(group_bytes.len() / 8);
    crypt(&mut group_bytes, GROUP_KEY, ARCHIVE_MAGIC);
    let mut previous = 0;
    for record in group_bytes.as_chunks::<8>().0 {
        let end = word(record, 0);
        ensure!(end > previous && end <= body_length, "PVF 数据组边界无效");
        groups.push(Group {
            end,
            expanded: word(record, 4),
        });
        previous = end;
    }
    ensure!(previous == body_length, "PVF 数据组未覆盖文件数据区");
    for (index, record) in directory.as_chunks::<ENTRY_SIZE>().0.iter().enumerate() {
        let entry = Entry::parse(index, record);
        ensure!(
            groups.get(entry.group).is_some_and(|group| {
                entry.offset as u64 + entry.size as u64 <= u64::from(group.expanded)
            }),
            "PVF 成员记录 {index} 超出所属数据组"
        );
    }
    Ok(groups)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::pvf::tests::small_archive;

    #[test]
    fn digest_includes_skipped_bytes_and_body_without_changing_lookups() -> Result<()> {
        let path = std::env::temp_dir().join(format!("pvf-digest-{}.pvf", std::process::id()));
        let mut bytes = small_archive()?;
        let pos = HEADER_SIZE + 3 * ENTRY_SIZE;
        bytes.splice(pos..pos, [0u8; 13]);
        crypt(&mut bytes[..HEADER_SIZE], HEADER_KEY, ARCHIVE_MAGIC);
        bytes[40..44].copy_from_slice(&13u32.to_le_bytes());
        crypt(&mut bytes[..HEADER_SIZE], HEADER_KEY, ARCHIVE_MAGIC);
        std::fs::write(&path, &bytes)?;
        assert!(Archive::open_with_digest(&path, false)?.1.is_none());
        let mut last = None;
        for i in [pos, pos + 1, bytes.len() - 1] {
            bytes[i] ^= 1;
            std::fs::write(&path, &bytes)?;
            let (mut archive, digest) = Archive::open_with_digest(&path, true)?;
            assert_eq!(digest, Some(blake3::hash(&bytes)));
            assert_ne!(last, digest);
            last = digest;
            assert_eq!(archive.read_list("list/test.lst")?[&41], "test.skl");
        }
        std::fs::remove_file(path)?;
        Ok(())
    }
}
