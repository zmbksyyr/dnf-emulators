use anyhow::{Result, ensure};
use serde::Deserialize;

#[derive(Clone, Copy, Debug, Deserialize, PartialEq, PartialOrd, Eq, Ord)]
#[serde(rename_all = "lowercase")]
pub enum Level {
    Error,
    Warn,
    Info,
    Debug,
    Trace,
}

#[derive(Clone, Copy, Debug, Deserialize)]
#[serde(default, deny_unknown_fields)]
pub struct Logging {
    pub level: Level,
    pub unhandled_packet_max_bytes: usize,
    pub slow_request_ms: u64,
    pub max_file_mb: u32,
    pub retention_days: u32,
    pub max_total_mb: u32,
}

impl Default for Logging {
    fn default() -> Self {
        Self {
            level: Level::Info,
            unhandled_packet_max_bytes: 256,
            slow_request_ms: 100,
            max_file_mb: 64,
            retention_days: 7,
            max_total_mb: 1024,
        }
    }
}

impl Logging {
    pub(crate) fn validate(&self) -> Result<()> {
        ensure!(
            self.max_file_mb > 0 && self.max_file_mb <= self.max_total_mb,
            "日志容量配置无效"
        );
        ensure!(
            (1..=3650).contains(&self.retention_days),
            "日志保留天数无效"
        );
        ensure!(
            self.unhandled_packet_max_bytes <= 1 << 20 && self.slow_request_ms > 0,
            "日志诊断阈值无效"
        );
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn defaults_and_partial_configuration() {
        let c: Logging =
            serde_json::from_str(r#"{"level":"debug","unhandled_packet_max_bytes":0}"#).unwrap();
        assert_eq!(c.level, Level::Debug);
        assert_eq!(c.max_file_mb, 64);
        assert!(c.validate().is_ok());
        assert!(
            Logging {
                max_file_mb: 2048,
                ..c
            }
            .validate()
            .is_err()
        );
        assert!(
            Logging {
                retention_days: 0,
                ..c
            }
            .validate()
            .is_err()
        );
    }
}
