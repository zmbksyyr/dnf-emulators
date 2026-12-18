use application::diagnostics::Logging;
use std::{
    fs::{self, File, OpenOptions},
    io::{self, Read, Seek, SeekFrom, Write},
    path::{Path, PathBuf},
    time::UNIX_EPOCH,
};

const DAY: u64 = 86400;
pub(super) struct Writer {
    path: PathBuf,
    file: Option<File>,
    day: u64,
    size: u64,
    limit: u64,
    total: u64,
    keep: u64,
    archived: u64,
    archives: Vec<(u64, PathBuf, u64)>,
}

fn numeric(s: &str) -> bool {
    !s.is_empty() && s.bytes().all(|b| b.is_ascii_digit())
}

fn owned(path: &Path) -> bool {
    let Some(stem) = path
        .file_name()
        .and_then(|s| s.to_str())
        .and_then(|s| s.strip_suffix(".jsonl"))
    else {
        return false;
    };
    let mut parts = stem.split('.');
    let Some((time, pid)) = parts.next().and_then(|s| s.split_once('-')) else {
        return false;
    };
    if !numeric(time) || !numeric(pid) {
        return false;
    }
    match (parts.next(), parts.next(), parts.next(), parts.next()) {
        (Some("events"), Some(at), Some(n), None) => numeric(at) && numeric(n),
        // 旧实例保留的入口只在有本模块的正常停服尾记录时参加清理。
        (None, None, None, None) => {
            let Ok(mut f) = File::open(path) else {
                return false;
            };
            let mut tail = [0; 512];
            let _ = f.seek(SeekFrom::End(-512));
            let Ok(n) = f.read(&mut tail) else {
                return false;
            };
            let Some(line) = tail[..n].rsplit(|&b| b == b'\n').find(|v| !v.is_empty()) else {
                return false;
            };
            serde_json::from_slice::<serde_json::Value>(line)
                .is_ok_and(|v| v["event"] == "shutdown_complete" && v["instance"] == stem)
        }
        _ => false,
    }
}

impl Writer {
    pub fn new(dir: &Path, stamp: &str, c: Logging) -> Self {
        Self {
            path: dir.join(format!("{stamp}.jsonl")),
            file: None,
            day: 0,
            size: 0,
            limit: u64::from(c.max_file_mb) << 20,
            total: u64::from(c.max_total_mb) << 20,
            keep: DAY * u64::from(c.retention_days),
            archived: 0,
            archives: vec![],
        }
    }

    fn scan(&mut self) -> io::Result<()> {
        let mut archives = vec![];
        for entry in fs::read_dir(self.path.parent().unwrap())? {
            let e = entry?;
            let path = e.path();
            if path == self.path || !e.file_type()?.is_file() || !owned(&path) {
                continue;
            }
            let meta = e.metadata()?;
            archives.push((
                meta.modified()?
                    .duration_since(UNIX_EPOCH)
                    .unwrap_or_default()
                    .as_secs(),
                path,
                meta.len(),
            ));
        }
        archives.sort_unstable_by(|a, b| b.cmp(a));
        self.archived = archives.iter().map(|e| e.2).sum();
        self.archives = archives;
        Ok(())
    }

    fn append(&mut self, at: u64, bytes: &[u8]) -> io::Result<()> {
        let len = bytes.len() as u64;
        if len > self.limit {
            return Err(io::Error::other("record_too_large"));
        }
        if self.file.is_none() {
            let f = OpenOptions::new()
                .append(true)
                .create(true)
                .open(&self.path)?;
            let meta = f.metadata()?;
            self.size = meta.len();
            self.day = meta
                .modified()?
                .duration_since(UNIX_EPOCH)
                .unwrap_or_default()
                .as_secs()
                / DAY;
            self.scan()?;
            self.file = Some(f);
        }
        if self.size != 0 && (self.day != at / DAY || self.size + len > self.limit) {
            self.file.take();
            let mut n = 0;
            let archive = loop {
                let path = self.path.with_extension(format!("events.{at}.{n}.jsonl"));
                if !path.try_exists()? {
                    break path;
                }
                n += 1;
            };
            fs::rename(&self.path, archive)?;
            self.file = Some(File::create_new(&self.path)?);
            self.size = 0;
            self.scan()?;
        }
        while let Some((time, path, size)) = self.archives.last() {
            if at.saturating_sub(*time) <= self.keep
                && self.archived + self.size + len <= self.total
            {
                break;
            }
            match fs::remove_file(path) {
                Err(e) if e.kind() != io::ErrorKind::NotFound => return Err(e),
                _ => {}
            }
            self.archived -= size;
            self.archives.pop();
        }
        self.file.as_mut().unwrap().write_all(bytes)?;
        self.size += len;
        self.day = at / DAY;
        Ok(())
    }

    pub fn write(&mut self, at: u64, bytes: &[u8]) -> io::Result<()> {
        let result = self.append(at, bytes);
        if result.is_err() {
            self.file.take();
        }
        result
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn rotation_respects_ownership_limits_and_utc_day() {
        let dir = std::env::temp_dir().join(format!(
            "rotation-{}-{}",
            std::process::id(),
            crate::runtime::now()
        ));
        fs::create_dir(&dir).unwrap();
        let mut w = Writer::new(&dir, "12-34", Logging::default());
        w.limit = 5;
        w.total = 10;
        let at = crate::runtime::now();
        for name in [
            "ready.json",
            "stop-12-34",
            "other.jsonl",
            "12-35.jsonl",
            "12-34.events.abc.1.jsonl",
        ] {
            fs::write(dir.join(name), b"keep").unwrap();
        }
        w.write(at, b"12345").unwrap();
        w.write(at, b"22").unwrap();
        assert_eq!(w.archived, 5);
        w.write(at + DAY, b"3456").unwrap();
        assert_eq!(w.archived, 2);
        w.write(at + 10 * DAY, b"67").unwrap();
        assert_eq!(w.archived, 0);
        assert_eq!(fs::read_dir(&dir).unwrap().count(), 6);
        assert!(w.write(at, b"123456").is_err());
        drop(w);
        fs::remove_dir_all(dir).unwrap();
    }
}
