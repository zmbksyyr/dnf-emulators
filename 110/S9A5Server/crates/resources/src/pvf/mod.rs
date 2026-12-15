//! Read-only NKPI archives. The game sees typed catalogs prepared from this reader.

mod groups;
mod index;
mod outer;
pub(crate) mod script;
pub(crate) mod tokens;

use anyhow::{Context, Result, ensure};
use encoding_rs::GB18030;
use flate2::{Decompress, FlushDecompress, Status};
use outer::Outer;
use std::{
    borrow::Cow,
    collections::{BTreeMap, HashMap, HashSet},
    fmt::Write as _,
    fs::File,
    io::{Read as _, Seek as _, SeekFrom},
    path::Path,
    str,
    sync::Arc,
};

const HEADER_SIZE: usize = 48;
const ENTRY_SIZE: usize = 24;
const TOKEN_SIZE: usize = 5;
const NKPI: u32 = u32::from_le_bytes(*b"nkpi");
const HEADER_KEY: [u8; 4] = *b"iNfO";
const GROUP_KEY: [u8; 4] = *b"Gidx";
const BODY_KEY: [u8; 4] = *b"mAIn";
const ARCHIVE_MAGIC: u32 = 0x269ec3;
const STRING_MAGIC: u32 = 0x269ec9;

pub struct Archive {
    file: File,
    outer: Option<Outer>,
    length: u64,
    directory: Vec<u8>,
    groups: Vec<Group>,
    ansi: Vec<u8>,
    wide: Vec<u8>,
    body_start: u64,
    entries: HashMap<String, Entry>,
    missing: HashSet<String>,
    path_index: index::PathIndex,
    recent: groups::Recent,
    stats: ReadStats,
    seen_scripts: Vec<u64>,
    symbols: Symbols,
    lists: HashMap<String, std::sync::Arc<BTreeMap<i32, String>>>,
}

#[derive(Default, Debug)]
pub struct ReadStats {
    pub scans: usize,
    pub index_builds: usize,
    pub index_lookups: usize,
    pub group_hits: usize,
    pub inflates: usize,
    pub scripts: usize,
    pub repeated_scripts: usize,
    pub texts: usize,
    pub parallel_groups: usize,
}

#[derive(Clone, Copy)]
struct Entry {
    ordinal: u32,
    group: usize,
    offset: usize,
    size: usize,
    kind: u32,
}

struct Group {
    end: u32,
    expanded: u32,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Token {
    pub kind: u8,
    pub value: i32,
    pub text: Option<Arc<str>>,
}

type Symbols = HashMap<i32, Arc<str>>;

impl Archive {
    /// Opens unwrapped NKPI and the client wrapper.
    pub fn open(path: &Path) -> Result<Self> {
        Self::open_file(path).with_context(|| format!("读取 PVF {}", path.display()))
    }

    fn open_file(path: &Path) -> Result<Self> {
        let mut file = File::open(path)?;
        let length = file.metadata()?.len();
        let mut header = [0u8; HEADER_SIZE];
        file.read_exact(&mut header)?;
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
        let mut archive = Self {
            file,
            outer,
            length,
            directory: Vec::new(),
            groups: Vec::new(),
            ansi: Vec::new(),
            wide: Vec::new(),
            body_start,
            entries: HashMap::new(),
            missing: HashSet::new(),
            path_index: index::PathIndex::default(),
            recent: groups::Recent::default(),
            stats: ReadStats::default(),
            seen_scripts: Vec::new(),
            symbols: Symbols::new(),
            lists: HashMap::new(),
        };
        archive.directory = archive.read_at(HEADER_SIZE as u64, directory_end)?;
        archive
            .seen_scripts
            .resize(archive.file_count().div_ceil(64), 0);
        [archive.ansi, archive.wide] =
            read_pools(&mut archive.read_at(strings_start, groups_start)?)?;

        let mut group_bytes = archive.read_at(groups_start, body_start)?;
        crypt(&mut group_bytes, GROUP_KEY, ARCHIVE_MAGIC);
        let body_length = word(&header, 32);
        let mut previous = 0;
        for record in group_bytes.as_chunks::<8>().0 {
            let end = word(record, 0);
            ensure!(end > previous && end <= body_length, "PVF 数据组边界无效");
            archive.groups.push(Group {
                end,
                expanded: word(record, 4),
            });
            previous = end;
        }
        ensure!(previous == body_length, "PVF 数据组未覆盖文件数据区");
        for (index, record) in archive
            .directory
            .as_chunks::<ENTRY_SIZE>()
            .0
            .iter()
            .enumerate()
        {
            let entry = Entry::parse(index, record);
            ensure!(
                archive.groups.get(entry.group).is_some_and(|group| {
                    entry.offset as u64 + entry.size as u64 <= u64::from(group.expanded)
                }),
                "PVF 成员记录 {index} 超出所属数据组"
            );
        }
        Ok(archive)
    }

    pub fn file_count(&self) -> usize {
        self.directory.len() / ENTRY_SIZE
    }

    pub fn take_stats(&mut self) -> ReadStats {
        std::mem::take(&mut self.stats)
    }

    fn record_script(&mut self, entry: Entry) {
        let id = entry.ordinal as usize;
        let word = &mut self.seen_scripts[id / 64];
        let bit = 1u64 << (id % 64);
        self.stats.scripts += 1;
        self.stats.repeated_scripts += usize::from(*word & bit != 0);
        *word |= bit;
    }

    pub fn contains(&mut self, path: &str) -> Result<bool> {
        let path = normalize(path);
        self.resolve(std::iter::once(path.clone()))?;
        Ok(self.entries.contains_key(&path))
    }

    /// Resolve the supplied paths in one directory pass before reading members individually.
    pub fn index(&mut self, paths: &[String]) -> Result<()> {
        self.resolve(paths.iter().map(|path| normalize(path)))
    }

    pub(crate) fn members_in(&mut self, directory: &str, extension: &str) -> Result<Vec<String>> {
        self.stats.scans += 1;
        let directory = normalize(directory);
        let mut parents = HashMap::new();
        let (mut previous, mut matches) = (-1, false);
        let mut found = BTreeMap::new();
        for (index, record) in self
            .directory
            .as_chunks::<ENTRY_SIZE>()
            .0
            .iter()
            .enumerate()
        {
            let reference = word(record, 4) as i32;
            if reference != previous {
                previous = reference;
                matches = match parents.entry(reference) {
                    std::collections::hash_map::Entry::Occupied(entry) => *entry.get(),
                    std::collections::hash_map::Entry::Vacant(entry) => *entry.insert(
                        reference != -1 && normalize(&self.pool_text(reference)?) == directory,
                    ),
                };
            }
            if !matches {
                continue;
            }
            let name = normalize(&self.resolve_string(word(record, 0) as i32)?);
            if name.ends_with(extension) {
                let path = format!("{directory}/{name}");
                found
                    .entry(path)
                    .or_insert_with(|| Entry::parse(index, record));
            }
        }
        let paths = found.keys().cloned().collect();
        for (path, entry) in found {
            self.entries.entry(path).or_insert(entry);
        }
        Ok(paths)
    }

    pub fn read_raw(&mut self, path: &str) -> Result<Vec<u8>> {
        let (path, entry) = self.find(path)?;
        let plain = self.load_group(entry.group).with_context(|| path)?;
        Ok(entry.raw(&plain).to_vec())
    }

    pub fn read_tokens(&mut self, path: &str) -> Result<Vec<Token>> {
        let (path, entry) = self.find(path)?;
        let plain = self.load_group(entry.group).with_context(|| path.clone())?;
        self.record_script(entry);
        self.tokens(&path, entry, &plain)
    }

    /// Stream selected scripts in archive-group order without retaining their decoded bodies.
    pub fn visit_tokens(
        &mut self,
        paths: &[String],
        mut visit: impl FnMut(&str, &[Token]) -> Result<()>,
    ) -> Result<()> {
        self.visit_owned_tokens(paths, |_, path, tokens| visit(path, &tokens))
    }

    pub(crate) fn visit_owned_tokens(
        &mut self,
        paths: &[String],
        visit: impl FnMut(&mut Archive, &str, Vec<Token>) -> Result<()>,
    ) -> Result<()> {
        self.visit_paths(paths, visit)
    }

    pub(crate) fn visit_paths<'a>(
        &mut self,
        paths: impl IntoIterator<Item = &'a String>,
        visit: impl FnMut(&mut Archive, &str, Vec<Token>) -> Result<()>,
    ) -> Result<()> {
        let requested = paths.into_iter().map(|path| normalize(path)).collect();
        let mut members = self.resolve_members(requested)?;
        members.sort_unstable_by(|(left_path, left), (right_path, right)| {
            (left.group, left.offset, left_path).cmp(&(right.group, right.offset, right_path))
        });
        self.visit_groups(&members, visit)
    }

    pub fn read_list(&mut self, path: &str) -> Result<BTreeMap<i32, String>> {
        Ok(self.shared_list(path)?.as_ref().clone())
    }

    pub(crate) fn shared_list(
        &mut self,
        path: &str,
    ) -> Result<std::sync::Arc<BTreeMap<i32, String>>> {
        let path = normalize(path);
        if let Some(list) = self.lists.get(&path) {
            return Ok(list.clone());
        }
        let items = Arc::new(self.load_list(&path)?);
        self.lists.insert(path, items.clone());
        Ok(items)
    }

    // Lists need only consecutive (integer, path) pairs. Validate the other string
    // references too, without retaining every token while building a large list.
    pub(crate) fn load_list(&mut self, path: &str) -> Result<BTreeMap<i32, String>> {
        let (path, entry) = self.find(path)?;
        let plain = self.load_group(entry.group).with_context(|| path.clone())?;
        self.record_script(entry);
        let mut items = BTreeMap::new();
        let mut previous = None;
        for record in entry.records(&path, &plain)? {
            let value = word(record, 1) as i32;
            if matches!(record[0], 3 | 6 | 8) {
                let text = self
                    .pool_text(value)
                    .with_context(|| format!("解析 PVF 脚本 {path}"))?;
                if record[0] == 6
                    && let Some(id) = previous
                {
                    ensure!(
                        items.insert(id, text.into_owned()).is_none(),
                        "PVF 列表 {path} 的编号 {id} 重复"
                    );
                }
            }
            previous = (record[0] == 0).then_some(value);
        }
        Ok(items)
    }

    pub fn read_text(&mut self, path: &str) -> Result<String> {
        let (path, entry) = self.find(path)?;
        let plain = self.load_group(entry.group).with_context(|| path.clone())?;
        self.stats.texts += 1;
        if entry.kind == 3 {
            return decode_utf16(entry.raw(&plain))
                .map(|mut text| {
                    text.drain(..text.len() - text.trim_start_matches('\u{feff}').len());
                    text
                })
                .with_context(|| path);
        }
        let mut output = String::from("#PVF_File\n");
        let mut values = false;
        self.record_script(entry);
        for token in self.tokens(&path, entry, &plain)? {
            if token.kind == 3 {
                if values {
                    output.push('\n');
                }
                output.push_str(token.text.as_deref().context("PVF 标签缺少名称")?);
                output.push('\n');
                values = false;
                continue;
            }
            if values {
                output.push('\t');
            }
            match token.kind {
                0 => write!(output, "{}", token.value)?,
                2 => write!(output, "{}", f32::from_bits(token.value as u32))?,
                6 | 8 => {
                    let text = token.text.as_deref().context("PVF token 缺少字符串")?;
                    write!(output, "`{}`", text.replace('`', "\\`"))?;
                }
                _ => write!(output, "{{type:{},value:{}}}", token.kind, token.value)?,
            }
            values = true;
        }
        if values {
            output.push('\n');
        }
        Ok(output)
    }

    pub fn resolve_string(&self, reference: i32) -> Result<String> {
        Ok(self.pool_text(reference)?.into_owned())
    }

    fn pool_text(&self, reference: i32) -> Result<Cow<'_, str>> {
        let reference = usize::try_from(reference).context("PVF 字符串偏移为负值")?;
        if reference & 1 != 0 {
            let tail = self
                .wide
                .get(reference - 1..)
                .context("PVF 字符串偏移超出 UTF-16 池")?;
            let end = tail
                .as_chunks::<2>()
                .0
                .iter()
                .position(|unit| *unit == [0, 0])
                .context("PVF UTF-16 字符串缺少结束符")?;
            decode_utf16(&tail[..end * 2]).map(Cow::Owned)
        } else {
            let tail = self
                .ansi
                .get(reference / 2..)
                .context("PVF 字符串偏移超出字节池")?;
            let end = memchr::memchr(0, tail).context("PVF 字节字符串缺少结束符")?;
            let bytes = &tail[..end];
            if let Ok(text) = str::from_utf8(bytes) {
                return Ok(Cow::Borrowed(text));
            }
            GB18030
                .decode_without_bom_handling_and_without_replacement(bytes)
                .context("PVF 字符串不是有效的 UTF-8 或 GB18030")
        }
    }

    fn read_at(&mut self, start: u64, end: u64) -> Result<Vec<u8>> {
        ensure!(start <= end && end <= self.length, "PVF 区段越界");
        self.file.seek(SeekFrom::Start(start))?;
        let mut bytes = vec![0; usize::try_from(end - start)?];
        self.file.read_exact(&mut bytes)?;
        if let Some(outer) = &self.outer {
            outer.apply(start, &mut bytes)?;
        }
        Ok(bytes)
    }

    fn lookup(&self, path: &str) -> Result<Entry> {
        self.entries
            .get(path)
            .copied()
            .with_context(|| format!("PVF 中找不到 {path}"))
    }

    fn find(&mut self, path: &str) -> Result<(String, Entry)> {
        let path = normalize(path);
        if !self.entries.contains_key(&path) {
            self.resolve(std::iter::once(path.clone()))?;
        }
        let entry = self.lookup(&path)?;
        Ok((path, entry))
    }

    fn tokens(&mut self, path: &str, entry: Entry, plain: &[u8]) -> Result<Vec<Token>> {
        let mut symbols = std::mem::take(&mut self.symbols);
        let result = self.decode_tokens(path, entry, plain, &mut symbols);
        self.symbols = symbols;
        result
    }

    fn decode_tokens(
        &self,
        path: &str,
        entry: Entry,
        plain: &[u8],
        symbols: &mut Symbols,
    ) -> Result<Vec<Token>> {
        let records = entry.records(path, plain)?;
        let mut tokens = Vec::with_capacity(records.len());
        for record in records {
            let kind = record[0];
            let value = word(record, 1) as i32;
            let text = if matches!(kind, 3 | 6 | 8) {
                if let Some(text) = symbols.get(&value) {
                    Some(text.clone())
                } else {
                    let raw = self
                        .pool_text(value)
                        .with_context(|| format!("解析 PVF 脚本 {path}"))?;
                    let text = Arc::<str>::from(raw.as_ref());
                    // Keep only short, repeatedly used symbols within this archive or worker.
                    if text.len() <= 80
                        && (kind == 3 || text.starts_with('['))
                        && symbols.len() < 8192
                    {
                        symbols.insert(value, text.clone());
                    }
                    Some(text)
                }
            } else {
                None
            };
            tokens.push(Token { kind, value, text });
        }
        Ok(tokens)
    }
}

impl Entry {
    fn records<'a>(&self, path: &str, plain: &'a [u8]) -> Result<&'a [[u8; TOKEN_SIZE]]> {
        ensure!(
            self.kind == 1,
            "PVF 成员 {path} 的类型 {} 不是脚本",
            self.kind
        );
        let (records, tail) = self.raw(plain).as_chunks::<TOKEN_SIZE>();
        ensure!(tail.is_empty(), "PVF 脚本 {path} 的 token 不完整");
        Ok(records)
    }

    fn raw(self, plain: &[u8]) -> &[u8] {
        &plain[self.offset..self.offset + self.size]
    }

    fn parse(index: usize, record: &[u8]) -> Self {
        Self {
            ordinal: index as u32,
            group: word(record, 8) as usize,
            offset: word(record, 12) as usize,
            size: word(record, 16) as usize,
            kind: word(record, 20),
        }
    }
}

fn header_matches(raw: &[u8; HEADER_SIZE], len: u64) -> bool {
    let mut header = *raw;
    crypt(&mut header, HEADER_KEY, ARCHIVE_MAGIC);
    let total = HEADER_SIZE as u64
        + u64::from(word(&header, 24)) * ENTRY_SIZE as u64
        + u64::from(word(&header, 32))
        + u64::from(word(&header, 36)) * 8
        + u64::from(word(&header, 40))
        + u64::from(word(&header, 44));
    word(&header, 0) == NKPI && total == len
}

fn word(bytes: &[u8], offset: usize) -> u32 {
    u32::from_le_bytes(bytes[offset..offset + 4].try_into().unwrap())
}

fn crypt(data: &mut [u8], key: [u8; 4], magic: u32) {
    let [a, b, c, d] = key.map(u32::from);
    let factor: u32 = 0x393;
    let mut seed = 0x339e9711u32
        .wrapping_mul(a)
        .wrapping_add(factor.wrapping_mul(d + factor * (c + factor * b)));
    for bytes in data.chunks_mut(4) {
        let next = 0x343fdu32.wrapping_mul(seed).wrapping_add(magic);
        seed = 0x343fdu32.wrapping_mul(next).wrapping_add(magic);
        let mask = ((next & 0xffff0000) | (seed >> 16)).to_le_bytes();
        for (byte, key) in bytes.iter_mut().zip(mask) {
            *byte ^= key;
        }
    }
}

fn read_pools(names: &mut [u8]) -> Result<[Vec<u8>; 2]> {
    let mut remaining = names.get_mut(8..).context("PVF 字符串池头部不完整")?;
    let mut pools = [Vec::new(), Vec::new()];
    for ((pool, mask), key) in pools
        .iter_mut()
        .zip([0xe7adf7ea, 0xb8dea7ac])
        .zip([*b"stAs", *b"stWs"])
    {
        ensure!(remaining.len() >= 8, "PVF 字符串池描述不完整");
        let size = word(remaining, 0) ^ mask;
        let expanded = word(remaining, 4) ^ size;
        let (compressed, rest) = remaining[8..]
            .split_at_mut_checked(size as usize)
            .context("PVF 字符串池超出区段")?;
        crypt(compressed, key, STRING_MAGIC);
        *pool = inflate(compressed, expanded)?;
        remaining = rest;
    }
    ensure!(
        remaining.is_empty() && pools[1].len().is_multiple_of(2),
        "PVF 字符串池区段边界无效"
    );
    Ok(pools)
}

fn inflate(compressed: &[u8], expected: u32) -> Result<Vec<u8>> {
    // One extra byte detects an overlong stream, including a nonempty "empty" group.
    // Grow implausibly large declarations in chunks instead of trusting the header.
    let limit = (expected as usize).saturating_add(1);
    let chunk = compressed
        .len()
        .saturating_mul(8)
        .clamp(64 * 1024, 512 * 1024 * 1024);
    let mut output = Vec::new();
    let mut inflater = Decompress::new(true);
    loop {
        let previous_in = inflater.total_in();
        let previous_out = inflater.total_out();
        if output.len() == output.capacity() {
            output.try_reserve_exact((limit - output.len()).min(chunk))?;
        }
        let status = inflater.decompress_vec(
            &compressed[previous_in as usize..],
            &mut output,
            FlushDecompress::None,
        )?;
        ensure!(
            inflater.total_out() <= u64::from(expected),
            "PVF zlib 解压结果超出区段长度"
        );
        if status == Status::StreamEnd {
            ensure!(
                inflater.total_in() == compressed.len() as u64
                    && inflater.total_out() == u64::from(expected),
                "PVF zlib 区段长度不符"
            );
            return Ok(output);
        }
        ensure!(
            inflater.total_in() != previous_in || inflater.total_out() != previous_out,
            "PVF zlib 数据不完整"
        );
    }
}

fn decode_utf16(bytes: &[u8]) -> Result<String> {
    let (words, tail) = bytes.as_chunks::<2>();
    ensure!(tail.is_empty(), "PVF UTF-16 长度不是偶数");
    char::decode_utf16(words.iter().copied().map(u16::from_le_bytes))
        .collect::<Result<String, _>>()
        .context("PVF UTF-16 数据无效")
}

fn normalize(path: &str) -> String {
    if path.contains('\\') {
        path.replace('\\', "/").trim_matches('/').to_lowercase()
    } else {
        path.trim_matches('/').to_lowercase()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use flate2::{Compression, write::ZlibEncoder};
    use std::io::Write as _;

    #[test]
    fn nkpi_reads_lists_scripts_and_text_from_groups() -> Result<()> {
        let archive_file =
            std::env::temp_dir().join(format!("s9a5-pvf-inner-{}.pvf", std::process::id()));
        let bytes = small_archive()?;
        std::fs::write(&archive_file, &bytes)?;
        let mut archive = Archive::open(&archive_file)?;
        assert_eq!(archive.file_count(), 3);
        assert!(archive.contains(r"\LIST\TEST.LST")?);
        assert!(!archive.contains("list/missing.lst")?);
        assert_eq!(
            archive.read_list("list/test.lst")?,
            BTreeMap::from([(41, "test.skl".to_owned())])
        );
        let list = archive.shared_list("list/test.lst")?;
        assert!(std::sync::Arc::ptr_eq(
            &list,
            &archive.shared_list(r"\LIST\TEST.LST")?
        ));
        let mut caller_copy = archive.read_list("list/test.lst")?;
        caller_copy.clear();
        assert_eq!(list.len(), 1);
        let mut read = Vec::new();
        archive.visit_tokens(
            &["/SKILL/test.skl".to_owned(), "list/test.lst".to_owned()],
            |path, tokens| {
                read.push((path.to_owned(), tokens.len()));
                Ok(())
            },
        )?;
        assert_eq!(
            read,
            [
                ("skill/test.skl".to_owned(), 4),
                ("list/test.lst".to_owned(), 2)
            ]
        );
        assert_eq!(
            archive.read_text("skill/test.skl")?,
            "#PVF_File\n[name]\n`玩家`\t1.25\t{type:5,value:100}\n"
        );
        assert_eq!(archive.read_text("skill/name.str")?, "name>玩家");
        assert!(archive.read_tokens("skill/name.str").is_err());
        drop(archive);

        let mut damaged = bytes;
        damaged.pop();
        std::fs::write(&archive_file, damaged)?;
        assert!(Archive::open(&archive_file).is_err());
        std::fs::remove_file(archive_file)?;
        Ok(())
    }

    #[test]
    fn nkpi_rejects_incorrect_zlib_boundaries_and_checksum() -> Result<()> {
        assert!(inflate(&encode(b"")?, 0)?.is_empty());
        let large = vec![5; 192 * 1024];
        assert_eq!(inflate(&encode(&large)?, large.len() as u32)?, large);
        let compressed = encode(b"NKPI")?;
        assert_eq!(inflate(&compressed, 4)?, b"NKPI");
        assert!(inflate(&compressed, 3).is_err());
        assert!(inflate(&compressed, 5).is_err());
        assert!(inflate(&compressed[..compressed.len() - 1], 4).is_err());
        let mut trailing = compressed.clone();
        trailing.push(0);
        assert!(inflate(&trailing, 4).is_err());
        let mut checksum = compressed;
        *checksum.last_mut().context("缺少 zlib 校验值")? ^= 1;
        assert!(inflate(&checksum, 4).is_err());
        Ok(())
    }

    pub(super) fn small_archive() -> Result<Vec<u8>> {
        let mut ansi = Vec::new();
        let mut place = |name: &str| -> u32 {
            let reference = (2 * ansi.len()) as u32;
            ansi.extend(name.as_bytes());
            ansi.push(0);
            reference
        };
        let skill_dir = place("skill");
        let list_dir = place("list");
        let skill = place("test.skl");
        let list = place("test.lst");
        let text = place("name.str");
        let tag = place("[name]");
        let wide = utf16("玩家\0");
        let mut names = vec![0; 8];
        for ((plain, mask), key) in [ansi.as_slice(), wide.as_slice()]
            .into_iter()
            .zip([0xe7adf7ea, 0xb8dea7ac])
            .zip([*b"stAs", *b"stWs"])
        {
            let mut compressed = encode(plain)?;
            let size = compressed.len() as u32;
            crypt(&mut compressed, key, STRING_MAGIC);
            names.extend((size ^ mask).to_le_bytes());
            names.extend((size ^ plain.len() as u32).to_le_bytes());
            names.extend(compressed);
        }

        let mut scripts = Vec::new();
        for (kind, word) in [
            (3u8, tag),
            (8, 1),
            (2, 1.25f32.to_bits()),
            (5, 100),
            (0, 41),
            (6, skill),
        ] {
            scripts.push(kind);
            scripts.extend(word.to_le_bytes());
        }
        let texts = utf16("\u{feff}name>玩家");
        let mut groups = Vec::new();
        let mut body = Vec::new();
        for plain in [&scripts, &texts] {
            let mut compressed = encode(plain)?;
            crypt(&mut compressed, BODY_KEY, ARCHIVE_MAGIC);
            body.extend(compressed);
            groups.extend((body.len() as u32).to_le_bytes());
            groups.extend((plain.len() as u32).to_le_bytes());
        }
        crypt(&mut groups, GROUP_KEY, ARCHIVE_MAGIC);

        let mut header = [0u8; HEADER_SIZE];
        for (offset, word) in [
            (0, NKPI),
            (24, 3),
            (32, body.len() as u32),
            (36, 2),
            (44, names.len() as u32),
        ] {
            header[offset..offset + 4].copy_from_slice(&word.to_le_bytes());
        }
        crypt(&mut header, HEADER_KEY, ARCHIVE_MAGIC);
        let mut archive = header.to_vec();
        for record in [
            [skill, skill_dir, 0, 0, 20, 1],
            [list, list_dir, 0, 20, 10, 1],
            [text, skill_dir, 1, 0, texts.len() as u32, 3],
        ] {
            for word in record {
                archive.extend(word.to_le_bytes());
            }
        }
        archive.extend(names);
        archive.extend(groups);
        archive.extend(body);
        Ok(archive)
    }

    fn encode(bytes: &[u8]) -> Result<Vec<u8>> {
        let mut encoder = ZlibEncoder::new(Vec::new(), Compression::fast());
        encoder.write_all(bytes)?;
        Ok(encoder.finish()?)
    }

    fn utf16(text: &str) -> Vec<u8> {
        text.encode_utf16().flat_map(u16::to_le_bytes).collect()
    }
}
