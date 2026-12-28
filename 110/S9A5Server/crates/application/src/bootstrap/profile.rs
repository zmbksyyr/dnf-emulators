use crate::diagnostics::Startup;
use std::time::Instant;

pub(crate) struct Timings<'a> {
    report: Option<&'a mut dyn FnMut(Startup)>,
    count: Option<usize>,
    skipped: usize,
    stats: Option<resources::pvf::ReadStats>,
    cache: Option<&'static str>,
    start: Instant,
    last: Option<Instant>,
}

fn trace_requested(value: Option<&str>) -> bool {
    value == Some("1")
}

impl<'a> Timings<'a> {
    pub fn begin(&mut self, stage: &'static str) {
        if let Some(f) = &mut self.report {
            f(Startup::Begin(stage));
        }
    }

    pub fn skipped(&mut self, n: usize) {
        self.skipped += n;
    }
    pub fn details(&self) -> bool {
        self.last.is_some() && self.report.is_none()
    }
    pub fn count(&mut self, n: usize) {
        self.count = Some(n);
    }
    pub fn cache_result(&mut self, stage: &str, status: &'static str) {
        if self.report.is_none() && status == "hit" {
            let flag = match stage {
                "index" => "index_hit",
                "careers" => "catalog_hit",
                _ => "cache_hit",
            };
            eprintln!("resource {flag} 1000");
        }
        self.cache(status);
    }
    pub fn cache(&mut self, status: &'static str) {
        self.cache = Some(status);
    }

    pub fn new(report: Option<&'a mut dyn FnMut(Startup)>, verbose: bool) -> Self {
        let trace = verbose || trace_requested(std::env::var("DNF_RESOURCE_TRACE").ok().as_deref());
        if report.is_none() {
            eprintln!("progress start 正在准备资源");
        }
        let start = Instant::now();
        Self {
            report,
            count: None,
            skipped: 0,
            stats: None,
            cache: None,
            start,
            last: trace.then_some(start),
        }
    }

    pub fn resources(&mut self, stage: &str, archive: Option<&mut resources::pvf::Archive>) {
        if self.last.is_some()
            && let Some(archive) = archive
        {
            let stats = archive.take_stats();
            if self.report.is_some() {
                self.stats = Some(stats);
            } else {
                eprintln!("pvf {stage} {:?}", stats);
            }
        }
        self.mark(stage);
    }

    pub fn mark(&mut self, stage: &str) {
        if let Some(f) = &mut self.report {
            f(Startup::Complete {
                count: self.count.take(),
                skipped: std::mem::take(&mut self.skipped),
                stats: self.stats.take(),
                cache: self.cache.take(),
                schema: (stage == "database").then_some(store::Store::SCHEMA_VERSION),
            });
            return;
        }
        let message = match stage {
            "index" => "归档索引已就绪",
            "careers" => "职业与技能已就绪",
            "equipment" => "装备与物品已就绪",
            "quests_shops" => "任务与商店已就绪",
            "dungeons" => "普通副本已就绪",
            "validation" => "资源校验完成",
            "database" => "数据库初始化完成",
            _ if self.last.is_none() => return,
            "pvf_open" => "资源输入已就绪",
            "cache" => "已检查资源缓存配置",
            "workshop" => "装备工坊规则已就绪",
            "tutorial" => "已处理教程配置",
            "archive_release" => "已释放临时资源",
            "milestones" => "任务进度定义已就绪",
            _ => stage,
        };
        if let Some(last) = &mut self.last {
            let now = Instant::now();
            eprintln!(
                "resource {} {}",
                stage,
                now.duration_since(*last).as_micros()
            );
            *last = now;
            eprintln!(
                "progress {stage} {message}，累计 {:.3} 秒",
                now.duration_since(self.start).as_secs_f64()
            );
        } else {
            eprintln!("progress {stage} {message}");
        }
    }
}

#[cfg(debug_assertions)]
pub fn light(c: &crate::Config) -> anyhow::Result<bool> {
    match std::env::var("DNF_RESOURCE_PROFILE").as_deref() {
        Ok("packet" | "equipment" | "scenario") => {}
        Ok("full") | Err(_) => return Ok(false),
        _ => anyhow::bail!("Unknown resource profile"),
    }
    anyhow::ensure!(c.secondary.is_none(), "双账号实例需要 full 资源配置");
    anyhow::ensure!(
        c.database == c.run_directory.join("fixture.sqlite3") && c.database.is_file(),
        "Light profile requires an existing isolated fixture"
    );
    // Read-only inspection happens before opening the migration path.
    let blocked = store::Store::has_pending_tutorial_or_solo(
        &c.database,
        crate::handlers::accounts::LOCAL_ACCOUNT,
    )?;
    anyhow::ensure!(!blocked, "Pending tutorial or solo run requires full");
    use std::io::Write;
    let _ = writeln!(std::io::stderr(), "resource tutorial_disabled 1000");
    Ok(true)
}

#[cfg(test)]
mod tests {
    use super::trace_requested;
    use crate::{Config, PvfConfig, SoloConfig};

    #[test]
    fn resource_mode_distinguishes_native_mixed_and_fixture() {
        let mut cfg = Config::default();
        assert_eq!(cfg.resource_mode(true, false).unwrap(), "debug");
        assert!(cfg.resource_mode(false, false).is_err());
        cfg.debug_mixed = true;
        assert!(cfg.resource_mode(true, false).is_err());
        cfg.debug_mixed = false;
        cfg.pvf = Some(PvfConfig {
            path: "data/Script.pvf".into(),
        });
        for debug in [true, false] {
            assert_eq!(cfg.resource_mode(debug, false).unwrap(), "pvf");
        }
        cfg.items = Some("items.json".into());
        for debug in [true, false] {
            assert!(cfg.resource_mode(debug, false).is_err());
        }
        cfg.debug_mixed = true;
        assert_eq!(cfg.resource_mode(true, false).unwrap(), "mixed");
        assert!(cfg.resource_mode(false, false).is_err());
        cfg.catalog = Some("catalog.json".into());
        assert!(cfg.resource_mode(true, false).is_err());
        cfg.catalog = None;
        cfg.debug_mixed = false;
        cfg.items = None;
        cfg.solo_dungeon = Some(SoloConfig::Routes(Vec::new()));
        assert!(cfg.resource_mode(true, false).is_err());
        assert!(cfg.resource_mode(false, false).is_err());
    }

    #[test]
    fn resource_mode_rejects_conflicts_before_opening_the_archive() {
        let config = Config {
            pvf: Some(PvfConfig {
                path: "absent.pvf".into(),
            }),
            milestones: Some("invalid.json".into()),
            database: ":memory:".into(),
            ..Config::default()
        };
        let error = crate::App::from_config(&config).err().unwrap();
        assert!(error.to_string().contains("debug_mixed"));
    }

    #[test]
    fn resource_mode_mixed_items_never_replace_native_definitions() {
        use resources::items::ItemCatalog;
        let mut items = ItemCatalog::parse(
            br#"[{"template":71,"name":"native","max_stack":9,"client_material":900}]"#,
        )
        .unwrap();
        for extra in [
            r#"[{"template":71,"name":"duplicate","max_stack":1}]"#,
            r#"[{"template":72,"name":"new","max_stack":9},{"template":73,"name":"collision","max_stack":8,"client_material":900}]"#,
        ] {
            assert!(items.append_debug_items(extra.as_bytes()).is_err());
            assert_eq!(items.definitions().count(), 1);
            assert_eq!(items.get(71).unwrap().name, "native");
        }
        items
            .append_debug_items(br#"[{"template":72,"name":"extra","max_stack":1}]"#)
            .unwrap();
        assert_eq!(items.get(72).unwrap().name, "extra");
    }

    #[test]
    fn trace_requires_explicit_one() {
        assert!(trace_requested(Some("1")));
        assert!(!trace_requested(None));
        assert!(!trace_requested(Some("")));
        assert!(!trace_requested(Some("0")));
        assert!(!trace_requested(Some("true")));
    }
}
