use anyhow::Result;
use application::diagnostics::SessionLog;
use serde::Serialize;
use std::{
    fs::{File, OpenOptions},
    io::Write,
    path::Path,
    sync::Mutex,
};

#[derive(Serialize)]
struct Record {
    unix_time: u64,
    connection: u64,
    #[serde(flatten)]
    session: SessionLog,
}

pub(crate) struct Log(Mutex<File>);

impl Log {
    pub fn open(directory: &Path, stamp: &str) -> Result<Self> {
        let file = OpenOptions::new()
            .append(true)
            .create_new(true)
            .open(directory.join(format!("{stamp}.jsonl")))?;
        Ok(Self(Mutex::new(file)))
    }

    pub fn write(&self, unix_time: u64, connection: u64, session: SessionLog) -> Result<()> {
        let mut bytes = serde_json::to_vec(&Record {
            unix_time,
            connection,
            session,
        })?;
        bytes.push(b'\n');
        self.0.lock().unwrap().write_all(&bytes)?;
        Ok(())
    }
}
