use super::{Archive, ENTRY_SIZE, Entry, normalize, word};
use anyhow::{Result, ensure};
use std::{
    borrow::Cow,
    collections::{HashMap, HashSet},
    io::{Read, Write},
};

const MAX_INDEX_BYTES: usize = 64 * 1024 * 1024;
const MAX_KEYS: usize = MAX_INDEX_BYTES / size_of::<u64>();
const BLOCK_KEYS: usize = 1024;

#[derive(Default)]
pub(super) enum PathIndex {
    #[default]
    Pending,
    Sorted(Vec<u64>),
    Scan,
}

// Stable FNV-1a over normalized UTF-8. 0xff cannot occur inside either component.
fn mix(state: u32, byte: u8) -> u32 {
    (state ^ u32::from(byte)).wrapping_mul(0x0100_0193)
}

fn parent_seed(parent: &str) -> u32 {
    mix(parent.bytes().fold(0x811c_9dc5, mix), 0xff)
}

// High bits select candidates. Low bits preserve the first matching directory record.
fn key(parent: &str, name: &str) -> u64 {
    u64::from(name.bytes().fold(parent_seed(parent), mix)) << 32
}

fn ascii_path(text: &str) -> impl Iterator<Item = u8> {
    text.trim_matches(['/', '\\']).bytes().map(|b| {
        if b == b'\\' {
            b'/'
        } else {
            b.to_ascii_lowercase()
        }
    })
}

fn matches_component(raw: &str, expected: &str) -> bool {
    if raw == expected {
        true
    } else if raw.is_ascii() {
        ascii_path(raw).eq(expected.bytes())
    } else {
        normalize(raw) == expected
    }
}

impl Archive {
    fn parent_name(&self, reference: i32) -> Result<String> {
        if reference == -1 {
            Ok(String::new())
        } else {
            Ok(normalize(&self.pool_text(reference)?))
        }
    }

    fn build_index(&self) -> Option<Vec<u64>> {
        let count = self.file_count();
        if count > MAX_KEYS {
            return None;
        }
        let mut keys = Vec::new();
        keys.try_reserve_exact(count).ok()?;
        let mut seed = parent_seed("");
        let mut previous = -1;
        for (i, record) in self
            .directory
            .as_chunks::<ENTRY_SIZE>()
            .0
            .iter()
            .enumerate()
        {
            let reference = word(record, 4) as i32;
            if previous != reference {
                seed = parent_seed(&self.parent_name(reference).ok()?);
                previous = reference;
            }
            let name = self.pool_text(word(record, 0) as i32).ok()?;
            let hash = if name.is_ascii() {
                ascii_path(&name).fold(seed, mix)
            } else {
                normalize(&name).bytes().fold(seed, mix)
            };
            keys.push((u64::from(hash) << 32) | (i * ENTRY_SIZE) as u64);
        }
        keys.sort_unstable();
        Some(keys)
    }

    fn indexed_entry(&self, keys: &[u64], path: &str) -> Result<Option<Entry>> {
        let (parent, name) = path.rsplit_once('/').unwrap_or(("", path));
        let prefix = key(parent, name);
        let first = keys.partition_point(|&candidate| candidate < prefix);
        for &candidate in &keys[first..] {
            if candidate >> 32 != prefix >> 32 {
                break;
            }
            let offset = candidate as u32 as usize;
            let record = &self.directory[offset..offset + ENTRY_SIZE];
            let reference = word(record, 4) as i32;
            let same_parent = if reference == -1 {
                parent.is_empty()
            } else {
                matches_component(&self.pool_text(reference)?, parent)
            };
            if same_parent && matches_component(&self.pool_text(word(record, 0) as i32)?, name) {
                return Ok(Some(Entry::parse(offset / ENTRY_SIZE, record)));
            }
        }
        Ok(None)
    }

    pub fn prepare_index(&mut self) {
        if matches!(self.path_index, PathIndex::Pending) {
            // An invalid, unrelated name may be past the original scan's stopping point.
            // Fall back once so only errors on the requested scan are surfaced.
            self.path_index = match self.build_index() {
                Some(keys) => {
                    self.stats.index_builds += 1;
                    PathIndex::Sorted(keys)
                }
                None => PathIndex::Scan,
            };
        }
    }

    /// Little-endian count followed by sorted (path hash, directory offset) keys.
    pub fn write_index(&self, out: &mut dyn Write) -> Result<()> {
        let PathIndex::Sorted(keys) = &self.path_index else {
            anyhow::bail!("没有可保存的 PVF 路径索引");
        };
        out.write_all(&(keys.len() as u32).to_le_bytes())?;
        let mut bytes = [[0u8; 8]; BLOCK_KEYS];
        for chunk in keys.chunks(BLOCK_KEYS) {
            for (dst, &key) in bytes.iter_mut().zip(chunk) {
                *dst = key.to_le_bytes();
            }
            out.write_all(bytes[..chunk.len()].as_flattened())?;
        }
        Ok(())
    }

    /// The cache container checks the archive, format and digest before installation.
    pub fn read_index(&self, input: &mut dyn Read) -> Result<Vec<u64>> {
        let mut count = [0; 4];
        input.read_exact(&mut count)?;
        let count = u32::from_le_bytes(count) as usize;
        ensure!(
            count == self.file_count() && count <= MAX_KEYS,
            "PVF 路径索引数量不符"
        );
        let mut keys = Vec::new();
        keys.try_reserve_exact(count)?;
        let mut seen = vec![0u64; count.div_ceil(64)];
        let mut bytes = [[0u8; 8]; BLOCK_KEYS];
        while keys.len() < count {
            let chunk = &mut bytes[..BLOCK_KEYS.min(count - keys.len())];
            input.read_exact(chunk.as_flattened_mut())?;
            for &raw in chunk.iter() {
                let key = u64::from_le_bytes(raw);
                let offset = key as u32 as usize;
                ensure!(self.valid_offset(offset), "PVF 路径索引偏移无效");
                let id = offset / ENTRY_SIZE;
                let mask = 1u64 << (id % 64);
                ensure!(seen[id / 64] & mask == 0, "PVF 路径索引偏移重复");
                seen[id / 64] |= mask;
                keys.push(key);
            }
        }
        ensure!(keys.is_sorted(), "PVF 路径索引顺序无效");
        Ok(keys)
    }

    fn valid_offset(&self, offset: usize) -> bool {
        offset.is_multiple_of(ENTRY_SIZE) && offset < self.file_count() * ENTRY_SIZE
    }

    pub fn install_index(&mut self, keys: Vec<u64>) -> Result<()> {
        ensure!(
            keys.len() == self.file_count()
                && keys.len() <= MAX_KEYS
                && keys.is_sorted()
                && keys
                    .iter()
                    .all(|&key| self.valid_offset(key as u32 as usize)),
            "PVF 路径索引无效"
        );
        self.path_index = PathIndex::Sorted(keys);
        Ok(())
    }

    pub(super) fn resolve_members<'a>(
        &mut self,
        requested: impl Iterator<Item = Cow<'a, str>>,
    ) -> Result<Vec<(Cow<'a, str>, Entry)>> {
        self.prepare_index();
        // 批量访问借用调用方的路径。仅小批量或扫描回退时建立常驻查询表。
        let count = requested.size_hint().0;
        if count <= 64 || !matches!(self.path_index, PathIndex::Sorted(_)) {
            let paths: Vec<_> = requested.collect();
            self.resolve(paths.iter().map(|p| p.to_string()))?;
            return paths
                .into_iter()
                .map(|path| {
                    let entry = self.lookup(&path)?;
                    Ok((path, entry))
                })
                .collect();
        }
        let mut members = Vec::with_capacity(count);
        for path in requested {
            if let PathIndex::Sorted(keys) = &self.path_index
                && !self.entries.contains_key(path.as_ref())
                && !self.missing.contains(path.as_ref())
            {
                self.stats.index_lookups += 1;
                if let Some(entry) = self.indexed_entry(keys, &path)? {
                    members.push((path, entry));
                    continue;
                }
                self.missing.insert(path.to_string());
            }
            let entry = self.lookup(&path)?;
            members.push((path, entry));
        }
        Ok(members)
    }

    pub(super) fn resolve(&mut self, paths: impl IntoIterator<Item = String>) -> Result<()> {
        self.prepare_index();
        let PathIndex::Sorted(keys) = &self.path_index else {
            return self.scan_paths(paths);
        };
        for path in paths {
            if self.entries.contains_key(&path) || self.missing.contains(&path) {
                continue;
            }
            self.stats.index_lookups += 1;
            if let Some(entry) = self.indexed_entry(keys, &path)? {
                self.entries.insert(path, entry);
            } else {
                self.missing.insert(path);
            }
        }
        Ok(())
    }

    fn scan_paths(&mut self, paths: impl IntoIterator<Item = String>) -> Result<()> {
        let pending: HashSet<_> = paths
            .into_iter()
            .filter(|path| !self.entries.contains_key(path) && !self.missing.contains(path))
            .collect();
        if pending.is_empty() {
            return Ok(());
        }
        self.stats.scans += 1;
        let parents: HashSet<_> = pending
            .iter()
            .map(|path| path.rsplit_once('/').map_or("", |(parent, _)| parent))
            .collect();
        let mut directories = HashMap::<i32, Option<&str>>::new();
        let mut found = HashMap::new();
        let mut previous = None;
        for (index, record) in self
            .directory
            .as_chunks::<ENTRY_SIZE>()
            .0
            .iter()
            .enumerate()
        {
            let reference = word(record, 4) as i32;
            let parent = if let Some((_, parent)) = previous.filter(|(id, _)| *id == reference) {
                parent
            } else {
                let parent = match directories.get(&reference) {
                    Some(parent) => *parent,
                    None => {
                        let parent = self.parent_name(reference)?;
                        let chosen = parents.get(parent.as_str()).copied();
                        directories.insert(reference, chosen);
                        chosen
                    }
                };
                previous = Some((reference, parent));
                parent
            };
            let Some(parent) = parent else {
                continue;
            };
            let name = normalize(&self.pool_text(word(record, 0) as i32)?);
            let path = if parent.is_empty() {
                name
            } else {
                format!("{parent}/{name}")
            };
            if pending.contains(&path) {
                found
                    .entry(path)
                    .or_insert_with(|| Entry::parse(index, record));
                if found.len() == pending.len() {
                    break;
                }
            }
        }
        self.missing
            .extend(pending.into_iter().filter(|path| !found.contains_key(path)));
        self.entries.extend(found);
        Ok(())
    }
}

#[cfg(test)]
#[test]
fn cached_index_round_trip_and_corruption() -> Result<()> {
    let file =
        std::env::temp_dir().join(format!("s9a5-pvf-cached-index-{}.pvf", std::process::id()));
    std::fs::write(&file, super::tests::small_archive()?)?;
    let mut archive = Archive::open(&file)?;
    archive.ansi[..5].copy_from_slice(b"SKILL");
    archive.prepare_index();
    let mut bytes = Vec::new();
    archive.write_index(&mut bytes)?;
    assert_eq!(key("list", "test.lst"), 0x68e3_c837_0000_0000);
    assert_eq!(bytes.len(), 4 + 3 * 8);
    assert_eq!(&bytes[..4], &3u32.to_le_bytes());
    let keys = archive.read_index(&mut bytes.as_slice())?;
    assert!(keys.contains(&(key("list", "test.lst") | ENTRY_SIZE as u64)));
    archive.path_index = PathIndex::Pending;
    assert!(archive.read_index(&mut &bytes[..bytes.len() - 1]).is_err());
    for (at, value) in [(0, u32::MAX), (4, 1), (4, (3 * ENTRY_SIZE) as u32)] {
        let mut bad = bytes.clone();
        bad[at..at + 4].copy_from_slice(&value.to_le_bytes());
        assert!(archive.read_index(&mut bad.as_slice()).is_err());
    }
    let mut duplicate = bytes.clone();
    duplicate.copy_within(4..8, 12);
    assert!(archive.read_index(&mut duplicate.as_slice()).is_err());
    bytes[4..20].rotate_left(8);
    assert!(archive.read_index(&mut bytes.as_slice()).is_err());
    assert!(archive.install_index(vec![u64::MAX; 3]).is_err());
    assert!(matches!(archive.path_index, PathIndex::Pending));
    archive.install_index(keys)?;
    assert!(archive.contains(r"SKILL\test.SKL")?);
    assert_eq!(archive.take_stats().index_builds, 1);
    drop(archive);
    std::fs::remove_file(file)?;
    Ok(())
}

#[cfg(test)]
#[test]
fn indexed_paths_check_collisions_priority_and_invalid_names() -> Result<()> {
    let file = std::env::temp_dir().join(format!("s9a5-pvf-index-{}.pvf", std::process::id()));
    std::fs::write(&file, super::tests::small_archive()?)?;
    let mut archive = Archive::open(&file)?;
    let second = ENTRY_SIZE;
    let third = 2 * ENTRY_SIZE;
    archive.directory.copy_within(second..second + 8, third);
    let mut batch = HashSet::new();
    for i in 0..65 {
        let name = format!("item{i}.skl");
        let reference = (2 * archive.ansi.len()) as u32;
        archive.ansi.extend(name.bytes().chain([0]));
        archive.directory.extend(reference.to_le_bytes());
        archive.directory.extend_from_within(4..ENTRY_SIZE);
        batch.insert(format!("skill/{name}"));
    }
    assert_eq!(
        archive
            .resolve_members(batch.into_iter().map(Cow::Owned))?
            .len(),
        65
    );
    assert!(archive.entries.is_empty());
    assert_eq!(archive.take_stats().index_builds, 1);
    let prefix = key("list", "test.lst");
    let collision = [prefix, prefix | second as u64, prefix | third as u64];
    let path = "list/test.lst";
    assert_eq!(archive.indexed_entry(&collision, path)?.unwrap().offset, 20);
    assert!(archive.contains(r"\LIST\Test.LST")?);
    assert_eq!(archive.lookup(path)?.offset, 20);
    assert!(!archive.contains("list/absent.lst")?);
    assert!(!archive.contains("list/absent.lst")?);
    assert_eq!(archive.stats.index_builds, 0);
    assert_eq!(archive.stats.index_lookups, 2);

    // A corrupt later name must not block a query resolved by the first record.
    archive.path_index = PathIndex::Pending;
    archive.directory[third..third + 4].fill(0xff);
    assert!(archive.contains("skill/test.skl")?);
    assert!(matches!(archive.path_index, PathIndex::Scan));
    assert!(archive.write_index(&mut Vec::new()).is_err());
    assert!(archive.contains("list/unknown.lst").is_err());
    drop(archive);
    std::fs::remove_file(file)?;
    Ok(())
}
