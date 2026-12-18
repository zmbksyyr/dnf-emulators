use super::{ARCHIVE_MAGIC, Archive, BODY_KEY, Entry, TOKEN_SIZE, Token, crypt, inflate};
use anyhow::{Context, Result};
use std::{collections::VecDeque, sync::Arc, thread};

const MIB: usize = 1024 * 1024;
const MAX_RECENT: usize = 4;
const WINDOW_BYTES: usize = 8 * MIB;
const MAX_WINDOW_GROUPS: usize = 128;
const TOKEN_BYTES_PER_WORKER: usize = 8 * MIB;
type Plain = Arc<Vec<u8>>;
type Member<'a> = (std::borrow::Cow<'a, str>, Entry);
type Prepared = (Plain, Vec<Vec<Token>>);

#[derive(Default)]
pub(super) struct Recent(VecDeque<(usize, Plain)>);

impl Recent {
    fn get(&mut self, id: usize) -> Option<Plain> {
        let pos = self.0.iter().position(|(i, _)| *i == id)?;
        let pair = self.0.remove(pos)?;
        let plain = pair.1.clone();
        self.0.push_front(pair);
        Some(plain)
    }

    fn insert(&mut self, id: usize, plain: &Plain) {
        if plain.capacity() > MIB || self.0.iter().any(|(i, _)| *i == id) {
            return;
        }
        self.0.push_front((id, plain.clone()));
        while self.0.len() > MAX_RECENT
            || self.0.iter().map(|(_, p)| p.capacity()).sum::<usize>() > MIB
        {
            self.0.pop_back();
        }
    }
}

enum Input {
    Cached(Plain),
    Packed(Vec<u8>, u32),
}

impl Input {
    fn unpack(self) -> Result<Plain> {
        match self {
            Self::Cached(plain) => Ok(plain),
            Self::Packed(mut bytes, size) => {
                crypt(&mut bytes, BODY_KEY, ARCHIVE_MAGIC);
                Ok(Arc::new(inflate(&bytes, size)?))
            }
        }
    }
}

impl Archive {
    fn group_start(&self, id: usize) -> u32 {
        id.checked_sub(1).map_or(0, |i| self.groups[i].end)
    }

    fn group_input(&mut self, id: usize) -> Result<Input> {
        if let Some(plain) = self.recent.get(id) {
            self.stats.group_hits += 1;
            return Ok(Input::Cached(plain));
        }
        let start = self.body_start + u64::from(self.group_start(id));
        let end = self.body_start + u64::from(self.groups[id].end);
        self.stats.inflates += 1;
        Ok(Input::Packed(
            self.read_at(start, end)?,
            self.groups[id].expanded,
        ))
    }

    pub(super) fn load_group(&mut self, id: usize) -> Result<Plain> {
        let plain = self.group_input(id)?.unpack()?;
        self.recent.insert(id, &plain);
        Ok(plain)
    }

    pub(super) fn visit_groups(
        &mut self,
        members: &[Member],
        mut visit: impl FnMut(&mut Self, &str, Vec<Token>) -> Result<()>,
    ) -> Result<()> {
        let mut groups = members.chunk_by(|a, b| a.1.group == b.1.group).peekable();
        let parallel =
            members.len() >= 128 && thread::available_parallelism().is_ok_and(|n| n.get() > 1);
        let mut window = Vec::new();
        while let Some(first) = groups.next() {
            window.clear();
            window.push(first);
            let mut bytes = self.group_bytes(first);
            while parallel
                && window.len() < MAX_WINDOW_GROUPS
                && let Some(&next) = groups.peek()
            {
                bytes = bytes.saturating_add(self.group_bytes(next));
                if bytes > WINDOW_BYTES {
                    break;
                }
                window.push(groups.next().unwrap());
            }
            if window.len() == 1 {
                let (path, entry) = &first[0];
                let plain = self
                    .load_group(entry.group)
                    .with_context(|| path.to_string())?;
                for (path, entry) in first {
                    self.record_script(*entry);
                    let tokens = self.tokens(path, *entry, &plain)?;
                    visit(self, path, tokens).with_context(|| path.to_string())?;
                }
                continue;
            }

            // Only the owner reads the file and calls visitors. Work on two contiguous
            // slices so an error or nested read cannot change publication order.
            self.stats.parallel_groups += window.len();
            let mut jobs: Vec<_> = window
                .iter()
                .map(|group| self.group_input(group[0].1.group))
                .collect();
            let mid = jobs.len() / 2;
            let tail = jobs.split_off(mid);
            let archive = &*self;
            let (left, right) = window.split_at(mid);
            let (a, b) = thread::scope(|scope| -> Result<_> {
                let other = thread::Builder::new()
                    .spawn_scoped(scope, move || archive.prepare_groups(right, tail))?;
                let main = archive.prepare_groups(left, jobs);
                let extra = other
                    .join()
                    .map_err(|_| anyhow::anyhow!("PVF 预读线程异常退出"))?;
                Ok((main, extra))
            })?;
            for (&group, result) in window.iter().zip(a.into_iter().chain(b)) {
                let (path, entry) = &group[0];
                let (plain, ready) = result.with_context(|| path.to_string())?;
                self.recent.insert(entry.group, &plain);
                let mut ready = ready.into_iter();
                for (path, entry) in group {
                    self.record_script(*entry);
                    let tokens = match ready.next() {
                        Some(tokens) => tokens,
                        None => self.tokens(path, *entry, &plain)?,
                    };
                    visit(self, path, tokens).with_context(|| path.to_string())?;
                }
            }
        }
        Ok(())
    }

    fn group_bytes(&self, group: &[Member]) -> usize {
        let id = group[0].1.group;
        (self.groups[id].end - self.group_start(id)) as usize + self.groups[id].expanded as usize
    }

    fn prepare_groups(
        &self,
        groups: &[&[Member]],
        jobs: Vec<Result<Input>>,
    ) -> Vec<Result<Prepared>> {
        let mut budget = TOKEN_BYTES_PER_WORKER;
        let mut symbols = super::Symbols::new();
        jobs.into_iter()
            .zip(groups)
            .map(|(job, &group)| {
                let plain = job?.unpack()?;
                let mut ready = Vec::new();
                for (path, entry) in group {
                    let bytes = entry.size / TOKEN_SIZE * size_of::<Token>();
                    if bytes > budget {
                        break;
                    }
                    // Let the caller report a failed decode at its original position.
                    let Ok(tokens) = self.decode_tokens(path, *entry, &plain, &mut symbols) else {
                        break;
                    };
                    let strings: usize = tokens
                        .iter()
                        .filter_map(|t| t.text.as_ref())
                        .map(|s| s.len() + 2 * size_of::<usize>())
                        .sum();
                    let cost =
                        tokens.capacity() * size_of::<Token>() + strings + size_of::<Vec<Token>>();
                    let Some(left) = budget.checked_sub(cost) else {
                        break;
                    };
                    budget = left;
                    ready.push(tokens);
                }
                Ok((plain, ready))
            })
            .collect()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn recent_groups_bound_bytes_and_evict_least_recent() {
        let mut recent = Recent::default();
        let small = Arc::new(vec![0u8; 64]);
        for id in 0..4 {
            recent.insert(id, &small);
        }
        assert!(recent.get(0).is_some());
        recent.insert(4, &small);
        assert!(recent.get(1).is_none());
        recent.insert(5, &Arc::new(vec![0; MIB + 1]));
        assert!(recent.get(5).is_none() && recent.get(0).is_some());
        recent.insert(6, &Arc::new(vec![0; MIB]));
        assert_eq!(recent.0.len(), 1);
        assert!(recent.get(6).is_some());
    }

    #[test]
    fn batch_preserves_order_and_stops_at_first_error() -> Result<()> {
        let path = std::env::temp_dir().join(format!("s9a5-groups-{}.pvf", std::process::id()));
        std::fs::write(&path, super::super::tests::small_archive()?)?;
        let mut archive = Archive::open(&path)?;
        let (_, script) = archive.find("skill/test.skl")?;
        let (_, text) = archive.find("skill/name.str")?;
        let mut members = vec![("script".into(), script); 127];
        members.push(("text".into(), text));
        let mut count = 0;
        let result = archive.visit_groups(&members, |archive, path, tokens| {
            assert_eq!((path, tokens.len()), ("script", 4));
            if count == 0 {
                assert_eq!(archive.read_text("skill/name.str")?, "name>玩家");
            }
            count += 1;
            Ok(())
        });
        assert!(result.unwrap_err().to_string().contains("text"));
        assert_eq!(count, 127);
        assert_eq!(archive.stats.repeated_scripts, 126);
        assert_eq!(archive.read_tokens("skill/test.skl")?.len(), 4);
        drop(archive);
        std::fs::remove_file(path)?;
        Ok(())
    }
}
