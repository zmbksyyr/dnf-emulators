use crate::pvf::{Archive, Token};
use anyhow::Result;
use std::cell::Cell;
use std::collections::{HashMap, VecDeque};
use std::sync::Arc;

const MAP_CACHE_BYTES: usize = 8 * 1024 * 1024;

// 只共享解码后的脚本。归属、等级、动作和掉落仍按当前迷宫解释。
type Scripts = HashMap<Arc<str>, Arc<Vec<Token>>>;

struct Entry {
    tokens: Arc<Vec<Token>>,
    bytes: usize,
    reused: Cell<bool>,
}

#[derive(Default)]
pub(super) struct MapCache {
    entries: HashMap<Arc<str>, Entry>,
    order: VecDeque<Arc<str>>,
    bytes: usize,
}

/// 房间可以反复引用同一动作与过场。只复用脚本，逐次核对地图、演员与奖励。
pub(super) struct SceneScripts<'a> {
    pub archive: &'a mut Archive,
    pub cache: &'a mut MapCache,
}

impl SceneScripts<'_> {
    pub(super) fn read(&mut self, path: &str) -> Result<Arc<Vec<Token>>> {
        if let Some((_, tokens)) = self.cache.get(path) {
            return Ok(tokens);
        }
        let tokens = Arc::new(self.archive.read_tokens(path)?);
        self.cache
            .remember(path.into(), tokens.clone(), MAP_CACHE_BYTES);
        Ok(tokens)
    }
}

impl MapCache {
    fn get(&self, path: &str) -> Option<(&Arc<str>, Arc<Vec<Token>>)> {
        let (key, entry) = self.entries.get_key_value(path)?;
        entry.reused.set(true);
        Some((key, entry.tokens.clone()))
    }

    pub(super) fn load<'a>(
        &mut self,
        archive: &mut Archive,
        paths: impl Iterator<Item = &'a String>,
    ) -> Result<Scripts> {
        // 当前迷宫独立持有脚本引用，即使整个迷宫超过预算也能读完。
        let mut scripts = Scripts::with_capacity(paths.size_hint().0);
        let mut missing = Vec::new();
        for path in paths {
            if let Some((path, tokens)) = self.get(path) {
                scripts.insert(path.clone(), tokens);
            } else {
                missing.push(path);
            }
        }
        if !missing.is_empty() {
            archive.visit_paths(missing, |_, path, tokens| {
                let path: Arc<str> = path.into();
                let tokens = Arc::new(tokens);
                self.remember(path.clone(), tokens.clone(), MAP_CACHE_BYTES);
                scripts.insert(path, tokens);
                Ok(())
            })?;
        }
        Ok(scripts)
    }

    fn remember(&mut self, path: Arc<str>, tokens: Arc<Vec<Token>>, budget: usize) {
        let text_bytes: usize = tokens
            .iter()
            .filter_map(|t| t.text.as_ref())
            .map(|s| s.len())
            .sum();
        let bytes = path.len() + tokens.capacity() * size_of::<Token>() + text_bytes;
        if bytes > budget {
            return;
        }
        while self.bytes + bytes > budget {
            self.evict_one();
        }
        self.bytes += bytes;
        self.order.push_back(path.clone());
        self.entries.insert(
            path,
            Entry {
                tokens,
                bytes,
                reused: Cell::new(false),
            },
        );
    }

    // 二次机会淘汰。命中仅更新标记，无需在每次访问时重排队列。
    pub(super) fn evict_one(&mut self) {
        while let Some(oldest) = self.order.pop_front() {
            let entry = &self.entries[&oldest];
            if entry.reused.take() {
                self.order.push_back(oldest);
            } else {
                self.bytes -= entry.bytes;
                self.entries.remove(&oldest);
                break;
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn map_cache_keeps_reused_scripts_and_skips_oversize() {
        let mut cache = MapCache::default();
        let script = Arc::new(vec![Token {
            kind: 0,
            value: 3,
            text: None,
        }]);
        let bytes = 1 + script.capacity() * size_of::<Token>();
        let budget = 2 * bytes;
        cache.remember("a".into(), script.clone(), budget);
        cache.remember("b".into(), script.clone(), budget);
        assert!(Arc::ptr_eq(&cache.get("a").unwrap().1, &script));
        cache.remember("c".into(), script.clone(), budget);
        assert_eq!(cache.bytes, budget);
        assert!(cache.entries.contains_key("a"));
        assert!(!cache.entries.contains_key("b"));
        cache.remember("oversize".into(), script.clone(), bytes);
        assert_eq!(cache.bytes, budget);
        assert!(cache.entries.contains_key("c"));
        assert!(!cache.entries.contains_key("oversize"));
        assert_eq!(cache.order.len(), 2);
    }
}
