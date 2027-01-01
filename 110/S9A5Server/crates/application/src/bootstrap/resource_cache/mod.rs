//! Local, disposable caches of the native PVF. Absence or damage falls back to parsing.
use crate::Config;
use anyhow::{Context, Result, ensure};
use flate2::{Compression, bufread::ZlibDecoder, write::ZlibEncoder};
use resources::{Catalog, items::ItemCatalog, pvf::Archive};
use std::{
    fs::{self, File},
    io::{BufReader, BufWriter, Read, Seek, Write},
    path::{Path, PathBuf},
};

const MAGIC: &[u8; 4] = b"S9C4";
const MAX_FILE: u64 = 512 * 1024 * 1024;
const MAX_DECODED: u64 = 1024 * 1024 * 1024;
const BUFFER: usize = 128 * 1024;

#[derive(Default)]
pub(super) struct Cache {
    index: Entry,
    base: Entry,
    gear: Entry,
}

#[derive(Default)]
struct Entry {
    path: Option<PathBuf>,
    writer: Option<File>,
    compressed: bool,
    rebuild: bool,
    result: Option<&'static str>,
}

impl Cache {
    pub fn directory(c: &Config) -> Option<PathBuf> {
        let dir = PathBuf::from(std::env::var_os("DNF_RESOURCE_CACHE")?);
        if !dir.is_absolute() || c.pvf.is_none() || c.catalog.is_some() || c.debug_mixed {
            return None;
        }
        if fs::create_dir_all(&dir).is_err() {
            return None;
        }
        Some(dir)
    }

    pub fn open(dir: Option<PathBuf>, digest: Option<blake3::Hash>) -> Self {
        let Some(dir) = dir else {
            return Self::default();
        };
        let Some(fingerprint) = digest else {
            return Self::default();
        };
        let rebuild = std::env::var("DNF_RESOURCE_REBUILD").as_deref() == Ok("1");
        let entry = |module: &str, compressed| Entry {
            path: Some(dir.join(format!("v4-{fingerprint}-{module}.bin"))),
            writer: None,
            compressed,
            rebuild,
            result: None,
        };
        // Bump a module for changes to its parser or representation. Bump the
        // shared version for changes to the NKPI decoder, not for unrelated builds.
        Self {
            index: entry("paths1", false),
            base: entry("careers4", true),
            gear: entry("items18", true),
        }
    }

    pub fn status(&self, stage: &str) -> &'static str {
        let entry = match stage {
            "index" => &self.index,
            "careers" => &self.base,
            _ => &self.gear,
        };
        entry.result.unwrap_or("disabled")
    }

    pub fn prepare_index(&mut self, archive: &mut Archive) {
        if let Some(keys) = self.index.load(|input| archive.read_index(input))
            && archive.install_index(keys).is_ok()
        {
            return;
        }
        if self.index.result == Some("hit") {
            self.index.result = Some("rejected");
        }
        archive.prepare_index();
        self.index.publish(|out| archive.write_index(out));
    }

    pub fn catalog(&mut self) -> Option<Catalog> {
        let catalog = self.base.load(|input| {
            let catalog: Catalog = rmp_serde::from_read(input)?;
            catalog.validate()?;
            Ok(catalog)
        })?;
        Some(catalog)
    }

    pub fn restore(&mut self, archive: &mut Archive) -> Option<ItemCatalog> {
        let items = self
            .gear
            .load(|input| ItemCatalog::read_snapshot(archive, input))?;
        Some(items)
    }

    pub fn publish_catalog(&mut self, c: &Catalog) {
        self.base
            .publish(|mut out| Ok(rmp_serde::encode::write_named(&mut out, c)?));
    }

    pub fn publish(&mut self, items: &ItemCatalog) {
        self.gear.publish(|out| items.write_snapshot(out));
    }
}

// Bind the payload to its file name, which includes the PVF identity and module.
// Verify before decoding so corrupt data cannot be mistaken for container lengths.
fn checksum(file: &mut File, path: &Path, length: u64) -> Result<blake3::Hash> {
    file.rewind()?;
    let mut digest = blake3::Hasher::new();
    digest.update(path.file_name().context("cache name")?.as_encoded_bytes());
    let mut body = file.take(length);
    digest.update_reader(&mut body)?;
    ensure!(body.limit() == 0, "truncated cache");
    Ok(digest.finalize())
}

impl Entry {
    fn read<T>(&self, decode: &mut impl FnMut(&mut dyn Read) -> Result<T>) -> Result<T> {
        let path = self.path.as_ref().context("no cache path")?;
        let mut file = File::open(path)?;
        let size = file.metadata()?.len();
        ensure!((37..=MAX_FILE).contains(&size), "invalid cache size");
        let hash = checksum(&mut file, path, size - 32)?;
        let mut saved = [0; 32];
        file.read_exact(&mut saved)?;
        ensure!(hash.as_bytes() == &saved, "cache checksum");
        file.rewind()?;
        let mut magic = [0; 4];
        file.read_exact(&mut magic)?;
        ensure!(&magic == MAGIC, "cache format");
        let payload = size - 36;
        let mut reader = BufReader::with_capacity(BUFFER, file.take(payload));
        let mut end = [0];
        if self.compressed {
            let stream = ZlibDecoder::new(reader).take(MAX_DECODED + 1);
            let mut plain = BufReader::with_capacity(BUFFER, stream);
            let result = decode(&mut plain)?;
            ensure!(
                plain.read(&mut end)? == 0
                    && plain.get_ref().limit() > 0
                    && plain.get_ref().get_ref().total_in() == payload,
                "cache boundary"
            );
            Ok(result)
        } else {
            let result = decode(&mut reader)?;
            ensure!(reader.read(&mut end)? == 0, "cache boundary");
            Ok(result)
        }
    }

    fn load<T>(&mut self, mut decode: impl FnMut(&mut dyn Read) -> Result<T>) -> Option<T> {
        let path = self.path.as_ref()?;
        if !self.rebuild
            && let Ok(data) = self.read(&mut decode)
        {
            self.result = Some("hit");
            return Some(data);
        }
        self.result = Some("unavailable");
        let lock = File::options()
            .write(true)
            .create(true)
            .truncate(false)
            .open(path.with_extension("lock"))
            .ok()?;
        lock.lock().ok()?;
        self.result = Some(if self.rebuild { "rebuild" } else { "miss" });
        if !self.rebuild && path.exists() {
            match self.read(&mut decode) {
                Ok(data) => {
                    self.result = Some("hit");
                    return Some(data);
                }
                Err(_) => self.result = Some("rejected"),
            }
        }
        self.writer = Some(lock);
        None
    }

    fn publish(&mut self, encode: impl FnOnce(&mut dyn Write) -> Result<()>) {
        let (Some(path), Some(_lock)) = (&self.path, self.writer.take()) else {
            return;
        };
        let pending = path.with_extension(format!("{}.pending", std::process::id()));
        let result = (|| -> Result<()> {
            let mut file = File::options()
                .create(true)
                .truncate(true)
                .read(true)
                .write(true)
                .open(&pending)?;
            file.write_all(MAGIC)?;
            if self.compressed {
                let mut encoder = ZlibEncoder::new(&mut file, Compression::fast());
                {
                    let mut out = BufWriter::with_capacity(BUFFER, &mut encoder);
                    encode(&mut out)?;
                    out.flush()?;
                }
                encoder.finish()?;
            } else {
                let mut out = BufWriter::with_capacity(BUFFER, &mut file);
                encode(&mut out)?;
                out.flush()?;
            }
            let size = file.stream_position()?;
            ensure!((5..=MAX_FILE - 32).contains(&size), "invalid cache size");
            let hash = checksum(&mut file, path, size)?;
            file.write_all(hash.as_bytes())?;
            file.sync_all()?;
            drop(file);
            fs::rename(&pending, path)?;
            Ok(())
        })();
        if result.is_err() {
            self.result = Some("publish_failed");
            let _ = fs::remove_file(&pending);
        }
    }
}

#[cfg(test)]
mod equivalence;

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn unique_avatar_cache_ignores_existing_items13_snapshot() -> Result<()> {
        let dir = std::env::temp_dir().join(format!("s9-items13-{}", std::process::id()));
        fs::create_dir(&dir)?;
        let digest = blake3::hash(b"unique-avatar-items");
        let open = || {
            let mut cache = Cache::open(Some(dir.clone()), Some(digest));
            cache.gear.rebuild = false;
            cache
        };
        let read = |input: &mut dyn Read| -> Result<Vec<u8>> {
            let mut bytes = Vec::new();
            input.read_to_end(&mut bytes)?;
            Ok(bytes)
        };
        let mut old = open();
        old.gear.path = Some(dir.join(format!("v4-{digest}-items13.bin")));
        assert!(old.gear.load(read).is_none());
        old.publish(&ItemCatalog::parse(br#"[{"template":901,"name":"Ore","max_stack":10,
            "bag_page":"materials","client_material":901}]"#)?);
        let previous = old.gear.load(read).unwrap();

        let mut cold = open();
        let current_path = dir.join(format!("v4-{digest}-items18.bin"));
        assert_eq!(cold.gear.path.as_deref(), Some(current_path.as_path()));
        assert!(old.gear.path.as_ref().unwrap().is_file());
        assert!(cold.gear.load(read).is_none());
        assert_eq!(cold.status("equipment"), "miss");
        let items = ItemCatalog::parse(br#"[{"template":902,"name":"Avatar","max_stack":1,
            "equipment_slot":0,"client_equipment":{"template":902,"avatar_ability":0}}]"#)?;
        cold.publish(&items);
        let mut expected = Vec::new();
        items.write_snapshot(&mut expected)?;
        assert_ne!(previous, expected);
        let mut hot = open();
        assert_eq!(hot.gear.load(read), Some(expected));
        assert_eq!(hot.status("equipment"), "hit");
        assert_eq!(old.gear.load(read), Some(previous));
        for entry in [old.gear, hot.gear] {
            let path = entry.path.unwrap();
            fs::remove_file(path.with_extension("lock"))?;
            fs::remove_file(path)?;
        }
        fs::remove_dir(dir)?;
        Ok(())
    }

    #[test]
    fn transferable_stack_rebuilds_the_old_item_cache() -> Result<()> {
        let dir = std::env::temp_dir().join(format!("s9-items-{}", std::process::id()));
        fs::create_dir(&dir)?;
        let digest = blake3::hash(b"stackable");
        let open = || {
            let mut cache = Cache::open(Some(dir.clone()), Some(digest));
            cache.gear.rebuild = false;
            cache
        };
        let read = |input: &mut dyn Read| -> Result<Vec<u8>> {
            let mut bytes = Vec::new();
            input.read_to_end(&mut bytes)?;
            Ok(bytes)
        };
        let mut old = open();
        old.gear.path = Some(dir.join(format!("v4-{digest}-items12.bin")));
        assert!(old.gear.load(read).is_none());
        old.publish(&ItemCatalog::parse(br#"[{"template":901,"name":"Ore","max_stack":10,
            "bag_page":"materials","client_material":901}]"#)?);
        let previous = old.gear.load(read).unwrap();
        let mut cold = open();
        assert!(cold.gear.load(read).is_none());
        assert_eq!(cold.status("equipment"), "miss");
        let items = ItemCatalog::parse(br#"[{"template":901,"name":"Ore","max_stack":10,
            "bag_page":"materials","client_material":901,"free_transfer":true}]"#)?;
        cold.publish(&items);
        let mut expected = Vec::new();
        items.write_snapshot(&mut expected)?;
        assert_ne!(previous, expected);
        let mut hot = open();
        assert_eq!(hot.gear.load(read), Some(expected));
        assert_eq!(hot.status("equipment"), "hit");
        for entry in [old.gear, hot.gear] {
            let path = entry.path.unwrap();
            fs::remove_file(path.with_extension("lock"))?;
            fs::remove_file(path)?;
        }
        fs::remove_dir(dir)?;
        Ok(())
    }

    #[test]
    fn partial_or_corrupt_never_consumed() -> Result<()> {
        let dir = std::env::temp_dir().join(format!("s9-cache-{}", std::process::id()));
        fs::create_dir(&dir)?;
        for compressed in [true, false] {
            let path = dir.join(format!("test-{compressed}.bin"));
            let mut entry = Entry {
                path: Some(path.clone()),
                compressed,
                ..Entry::default()
            };
            let decode = |reader: &mut dyn Read| -> Result<[u8; 4]> {
                let mut b = [0; 4];
                reader.read_exact(&mut b)?;
                ensure!(&b == b"test", "rejected payload");
                Ok(b)
            };
            assert!(entry.load(decode).is_none());
            entry.publish(|out| Ok(out.write_all(b"test")?));
            assert_eq!(entry.load(decode), Some(*b"test"));
            let mut bytes = fs::read(&path)?;
            for n in [0, 4, bytes.len() - 1] {
                fs::write(&path, &bytes[..n])?;
                assert!(entry.read(&mut decode.clone()).is_err());
            }
            bytes[4] ^= 1;
            fs::write(&path, bytes)?;
            assert!(entry.load(decode).is_none());
            entry.publish(|out| Ok(out.write_all(b"oops")?));
            assert!(entry.load(decode).is_none());
            entry.publish(|out| Ok(out.write_all(b"test")?));
            assert_eq!(entry.load(decode), Some(*b"test"));
            entry.rebuild = true;
            assert!(entry.load(decode).is_none());
            entry.publish(|_| anyhow::bail!("failed rebuild"));
            entry.rebuild = false;
            assert_eq!(entry.load(decode), Some(*b"test"));
            fs::remove_file(path.with_extension("lock"))?;
            fs::remove_file(path)?;
        }
        fs::remove_dir(dir)?;
        Ok(())
    }
}
