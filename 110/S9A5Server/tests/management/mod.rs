use crate::support::{Channel, Server, connect};
use std::io::{Read, Write};

#[test]
fn management_pages_and_json_share_transactions_and_reject_stale_edits() {
    let mut server = Server::start();
    assert_eq!(server.get("/roles"), serde_json::json!([]));
    assert!(server.http("/", None, 200).contains("暂无角色"));
    let mut session = Channel::open(server.ordinary);
    session.login();
    for name in ["Dawn", "Dusk", "Day", "Moon", "Sky"] {
        session.create(name);
    }
    assert_eq!(server.http("/", None, 200).matches("<form ").count(), 5);
    let form = "application/x-www-form-urlencoded";
    let json = "application/json";
    let edit = "id=5&stage=0&sp=122&tp=7";
    assert!(
        server
            .http("/settings", Some((form, edit)), 200)
            .contains("已保存角色设置")
    );
    assert_eq!(server.get("/roles")[4]["sp"], 122);
    server.http(
        "/roles",
        Some((json, r#"{"id":5,"stage":0,"sp":500,"tp":6}"#)),
        200,
    );
    assert_eq!(server.get("/roles")[4]["sp"], 500);
    let post = |body: &str| server.http("/manage/2", Some((form, body)), 200);
    server.http(
        "/progress/2/1",
        Some((json, r#"{"action":"record","completed":3}"#)),
        200,
    );
    let revision = server.get("/assets/2")["revision"].as_i64().unwrap();
    assert!(post(&format!("action=claim&milestone=1&revision={revision}")).contains("奖励已领取"));
    let revision = server.get("/assets/2")["revision"].as_i64().unwrap();
    let buy = format!("action=buy&template=3&quantity=2&revision={revision}");
    assert!(post(&buy).contains("金币 84"));
    assert!(post(&buy).contains("资产已更新"));
    let saved = server.get("/assets/2");
    assert_eq!(saved["gold"], 84);
    assert!(
        saved["items"]
            .as_array()
            .unwrap()
            .iter()
            .any(|item| item["template"] == 3 && item["quantity"] == 4)
    );
    let request = serde_json::json!({"revision":saved["revision"],"operation":{"action":"buy","template":3,"quantity":100}});
    server.http("/shop/2", Some((json, &request.to_string())), 400);
    assert_eq!(server.get("/assets/2"), saved);
    let grant = serde_json::json!({"revision":saved["revision"],"operation":{"action":"grant","template":3,"quantity":1}});
    server.http("/assets/2", Some((json, &grant.to_string())), 200);
    let latest = server.get("/assets/2");
    assert_eq!(latest["revision"], saved["revision"].as_i64().unwrap() + 1);
    server.http("/assets/2", Some((json, &grant.to_string())), 400);
    assert_eq!(server.get("/assets/2"), latest);
    server.stop();
}

#[test]
fn management_rejects_foreign_origin() {
    let mut server = Server::start();
    let mut socket = connect(server.gm);
    write!(socket,"POST /roles HTTP/1.1\r\nOrigin: http://localhost:1\r\nContent-Type: application/json\r\nContent-Length: 2\r\n\r\n{{}}").unwrap();
    let mut response = String::new();
    socket.read_to_string(&mut response).unwrap();
    assert!(response.starts_with("HTTP/1.1 400") && response.contains("无效页面来源"));
    server.stop();
}
