use crate::support::{Channel, Server};
use serde_json::{Value, json};
use std::{fs, path::Path};

fn events(path: &Path) -> Vec<Value> {
    fs::read_to_string(path)
        .unwrap()
        .lines()
        .map(|line| serde_json::from_str(line).unwrap())
        .collect()
}

fn stop_and_read(server: &mut Server) -> Vec<Value> {
    let ready = server.receipt();
    let stamp = ready["instance"].as_str().unwrap();
    server.stop();
    events(&server.root.join(format!("{stamp}.jsonl")))
}

#[test]
fn ready_stop_restart_preserves_roster() {
    let mut server = Server::start();
    let ready = server.receipt();
    for (key, port) in [
        ("directory", server.directory),
        ("gm", server.gm),
        ("ordinary", server.ordinary),
        ("island", server.island),
    ] {
        assert_eq!(ready[key], port);
    }
    let mut session = Channel::open(server.ordinary);
    session.login();
    session.create("Cloud");
    let stamp = ready["instance"].as_str().unwrap();
    let rows = stop_and_read(&mut server);
    assert!(!server.root.join(format!("stop-{stamp}")).exists());
    assert!(server.root.join("test.sqlite").is_file());
    let mut total = 0;
    let mut stages = Vec::new();
    for row in rows.iter().filter(|r| r["event"] == "startup_stage") {
        let stage = row["stage"].as_str().unwrap();
        assert!(!stages.contains(&stage));
        stages.push(stage);
        let elapsed = row["elapsed_ms"].as_u64().unwrap();
        let current = row["total_ms"].as_u64().unwrap();
        assert!(current >= total && current >= elapsed);
        total = current;
    }
    for stage in ["configuration", "careers", "dungeons", "database", "listen"] {
        assert!(stages.contains(&stage));
    }
    let complete = rows
        .iter()
        .find(|r| r["event"] == "startup_complete")
        .unwrap();
    assert_eq!(complete["stage"], "ready");
    assert!(complete["total_ms"].as_u64().unwrap() >= total);
    assert!(rows.iter().any(|r| r["event"] == "shutdown_complete"));
    let request = |cmd: u16| {
        rows.iter()
            .find(|r| r["event"] == "request" && r["command"] == cmd)
            .unwrap()
    };
    assert_eq!(request(1)["operation"], "login");
    let created = request(5);
    assert_eq!(created["operation"], "character_create");
    assert_eq!(created["commits"], 1);
    assert_eq!(created["sent_replies"], 2);
    assert_eq!(created["handler_returned"], true);
    assert_eq!(
        created["state"].as_str().unwrap().split('/').next(),
        Some("Selection")
    );
    server.launch();
    assert_ne!(server.receipt()["instance"], ready["instance"]);
    assert_eq!(server.get("/roles")[0]["name"], "Cloud");
    server.stop();
}

#[test]
fn unhandled_packet_limits_and_silent_routes() {
    let mut server = Server::start();
    let mut session = Channel::open(server.ordinary);
    session.login();
    session.create("Sky");
    session.request(4, &[0, 0]);
    session.request(666, &[]);
    session.request(217, &[]);
    let body: Vec<u8> = (0..244).collect();
    session.send_frame(1, 60000, 6, &body[..242]);
    session.send_frame(1, 60000, 7, &body[..242]);
    session.send_frame(0, 60000, 8, &body[..243]);
    session.send_frame(1, 60001, 9, &body);
    // 同一连接的后续应答证明前面的静默命令已完成，选角与入城包数量由模板决定。
    session.send_frame(1, 1554, 10, &[]);
    loop {
        let (id, reply) = session.receive_frame();
        if id == 1554 {
            assert_eq!(reply, [1, 0, 0]);
            break;
        }
    }
    let rows = stop_and_read(&mut server);
    for op in ["character_select", "town_enter"] {
        assert!(
            rows.iter()
                .any(|r| r["event"] == "request" && r["operation"] == op)
        );
    }
    let packets: Vec<_> = rows
        .iter()
        .filter(|r| r["event"] == "unhandled_packet")
        .collect();
    assert_eq!(packets.len(), 3);
    for (packet, kind, seq, len) in [(packets[0], 1, 6, 255), (packets[1], 0, 8, 256)] {
        assert_eq!(packet["type"], kind);
        assert_eq!(packet["command"], 60000);
        assert_eq!(packet["sequence"], seq);
        assert_eq!(packet["length"], len);
        assert_eq!(packet["body_length"], len - 13);
        let sample: Vec<u8> = packet["body"]
            .as_str()
            .unwrap()
            .split_whitespace()
            .map(|b| u8::from_str_radix(b, 16).unwrap())
            .collect();
        assert_eq!(sample, &body[..len - 13]);
    }
    assert_eq!(packets[2]["length"], 257);
    assert_eq!(packets[2]["body_omitted"], "size_limit");
    assert!(packets[2].get("body").is_none());
    assert!(rows.iter().any(|r| r["event"] == "repeated_event"
        && r["command"] == 60000
        && r["type"] == 1
        && r["count"] == 1));
    assert!(
        rows.iter()
            .any(|r| r["event"] == "request_summary" && r["silent"] == 1)
    );
}

#[test]
fn rejections_and_replays_are_not_unhandled() {
    let mut server = Server::start_with_logging(Some(json!({"level":"debug"})));
    let mut session = Channel::open(server.ordinary);
    session.login();
    let mut body = Channel::creation_body("Violet");
    body[0] = 255;
    session.request(5, &body);
    assert_eq!(session.receive(5)[0], 0);
    body[0] = 16;
    session.create("Violet");
    session.send_frame(1, 5, 3, &body);
    assert_eq!(session.receive(5)[0], 0);
    session.receive(2);
    session.request(5, &body);
    assert_eq!(session.receive(5)[0], 0);
    session.request(5, &[]);
    assert_eq!(session.receive(5)[0], 0);
    assert_eq!(server.get("/roles").as_array().unwrap().len(), 1);

    let rows = stop_and_read(&mut server);
    assert!(!rows.iter().any(|r| r["event"] == "unhandled_packet"));
    assert!(!serde_json::to_string(&rows).unwrap().contains("Violet"));
    assert!(rows.iter().all(|r| r.get("body").is_none()));
    let rejected = rows.iter().find(|r| r["reason"] == "unknown_job").unwrap();
    assert_eq!(rejected["event"], "request_rejected");
    assert_eq!(rejected["job"], 255);
    assert_eq!(rejected["grow"], 1);
    let replay = rows
        .iter()
        .find(|r| r["event"] == "request_replayed")
        .unwrap();
    assert_eq!(replay["commits"], 0);
    assert_eq!(replay["sequence"], 3);
    let duplicate = rows.iter().find(|r| r["reason"] == "name_taken").unwrap();
    assert_eq!(duplicate["rollbacks"], 1);
    assert!(
        rows.iter()
            .any(|r| r["event"] == "invalid_packet" && r["command"] == 5)
    );
}

#[test]
fn failed_resource_load_records_stage_without_ready() {
    let mut server = Server::start();
    server.stop();
    let path = server.root.join("server.json");
    let mut config: Value = serde_json::from_slice(&fs::read(&path).unwrap()).unwrap();
    config["pvf"] = json!({"path":"missing.pvf"});
    fs::write(path, serde_json::to_vec(&config).unwrap()).unwrap();
    assert!(!server.command("serve").status().unwrap().success());
    assert!(!server.root.join("ready.json").exists());
    let failures: Vec<_> = fs::read_dir(&server.root)
        .unwrap()
        .map(|entry| entry.unwrap().path())
        .filter(|p| p.extension().is_some_and(|e| e == "jsonl"))
        .flat_map(|p| events(&p))
        .filter(|r| r["event"] == "startup_failed")
        .collect();
    assert_eq!(failures.len(), 1);
    assert_eq!(failures[0]["stage"], "pvf_open");
    assert!(failures[0]["elapsed_ms"].is_number());
    assert!(failures[0]["total_ms"].is_number());
}
