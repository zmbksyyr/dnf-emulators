use crate::support::{Channel, Server};
use std::fs;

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
    server.stop();
    assert!(!server.root.join(format!("stop-{stamp}")).exists());
    assert!(server.root.join("test.sqlite").is_file());
    let log = fs::read_to_string(server.root.join(format!("{stamp}.jsonl"))).unwrap();
    let requests: Vec<serde_json::Value> = log
        .lines()
        .map(|line| serde_json::from_str(line).unwrap())
        .collect();
    assert_eq!(requests[0]["event"], "request");
    assert_eq!(requests[1]["command"], 5);
    assert_eq!(
        requests[1]["state"].as_str().unwrap().split('/').next(),
        Some("Selection")
    );
    server.launch();
    assert_ne!(server.receipt()["instance"], ready["instance"]);
    assert_eq!(server.get("/roles")[0]["name"], "Cloud");
    server.stop();
}
