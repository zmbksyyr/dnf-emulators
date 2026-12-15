use anyhow::{Context, Result, ensure};
use application::{
    App,
    diagnostics::{Level, observe},
};
use serde_json::json;
use std::{
    collections::BTreeMap,
    io::{BufRead, BufReader, Read, Write},
};

pub(crate) fn handle(
    io: &mut (impl Read + Write),
    app: &App,
    port: u16,
    log: &crate::diagnostics::Log,
    id: u64,
    #[cfg(debug_assertions)] lab: Option<&crate::diagnostics::lab::Lab>,
) -> Result<()> {
    let mut operation = "unknown";
    let mut target = None;
    let mut write = false;
    let (handled, facts) = observe(|| {
        let mut input = BufReader::new(&mut *io);
        let mut budget = 8192;
        let mut lines = vec![];
        loop {
            let mut line = String::new();
            let count = input.by_ref().take(budget).read_line(&mut line)?;
            ensure!(
                count > 0 && (count as u64) < budget,
                "HTTP headers too large"
            );
            budget -= count as u64;
            if line == "\r\n" {
                break;
            }
            lines.push(line.trim().to_string())
        }
        let mut req = lines.first().context("empty request")?.split_whitespace();
        let method = req.next().context("method")?;
        let path = req.next().context("path")?;
        write = method == "POST";
        let mut parts = path.split('/').skip(1);
        operation = match parts.next() {
            Some("") => "index",
            Some("roles") => "roles",
            Some("settings") => "settings",
            Some("shop") => "shop",
            Some("assets") => "assets",
            Some("manage") => "manage",
            Some("progress") => "progress",
            Some("item-definitions") => "item_definitions",
            Some("milestones") => "milestones",
            Some("debug") => "debug",
            _ => "unknown",
        };
        target = parts.next().and_then(|v| v.parse::<u16>().ok());
        let headers: BTreeMap<_, _> = lines[1..]
            .iter()
            .filter_map(|v| v.split_once(':'))
            .map(|(k, v)| (k.to_ascii_lowercase(), v.trim()))
            .collect();
        let length: usize = headers
            .get("content-length")
            .copied()
            .unwrap_or("0")
            .parse()?;
        ensure!(length <= 4096, "HTTP body too large");
        let mut b = vec![0; length];
        input.read_exact(&mut b)?;
        #[cfg(debug_assertions)]
        if path == "/debug/experiment" {
            ensure!(
                method == "POST"
                    && !headers.contains_key("origin")
                    && headers.get("content-type") == Some(&"application/json"),
                "local JSON only"
            );
            let lab = lab.context("experiments disabled")?;
            let data = lab.manage(headers.get("x-lab-key").copied().unwrap_or(""), &b, app)?;
            return Ok(("application/json", serde_json::to_vec(&data)?));
        }
        super::route(
            app,
            method,
            path,
            headers
                .get("content-type")
                .copied()
                .unwrap_or("")
                .split(';')
                .next()
                .unwrap_or(""),
            headers.get("origin").copied(),
            port,
            &b,
        )
    });
    let target = facts.target.or(target);
    let (level, outcome) = if facts.failed() {
        (Level::Error, "failed")
    } else if handled.is_err() || facts.reason.is_some() {
        (Level::Warn, "rejected")
    } else if write {
        (Level::Info, "handled")
    } else {
        (Level::Debug, "handled")
    };
    log.emit(level, "management_request", move || {
        json!({"connection":id,"operation":operation,
        "target":target,"outcome":outcome,"write":write,"reason":facts.reason,
        "commits":facts.commits,"rollbacks":facts.rollbacks,"database":facts.database})
    });
    let (status, mime, b) = match handled {
        Ok((mime, b)) => ("200 OK", mime, b),
        Err(e) => (
            "400 Bad Request",
            "text/plain; charset=utf-8",
            e.to_string().into_bytes(),
        ),
    };
    write!(
        io,
        "HTTP/1.1 {status}\r\nContent-Type: {mime}\r\nContent-Length: {}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n",
        b.len()
    )?;
    io.write_all(&b)?;
    Ok(())
}
