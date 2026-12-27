use super::*;
use application::{App, Config, SecondaryAccount, management::ProgressAction};
use std::fs;

fn accounts() -> Result<(App, App)> {
    let dir = std::env::temp_dir().join(format!("town-presence-{}", std::process::id()));
    fs::create_dir_all(&dir)?;
    let catalog = dir.join("catalog.json");
    let milestones = dir.join("milestones.json");
    let mut data: serde_json::Value =
        serde_json::from_slice(include_bytes!("../../../resources/catalog.json"))?;
    // 离线普通街道没有剧情阶段。用招募区的任务准入检验已提交的任务集合。
    data["island_entrance"] = serde_json::json!({
        "recruit": {"town":178, "area":1, "x":568, "y":311},
        "camp": {"town":178, "area":2, "x":644, "y":163},
        "gate":330, "minimum":1,
        "quests":[{"completed":[], "active":[35020,35021], "closed":[]}]
    });
    fs::write(&catalog, serde_json::to_vec(&data)?)?;
    fs::write(&milestones, br#"[
        {"id":33,"name":"Practice","target":1,"track_practice":true,"client_quest":35020,"gold":1},
        {"id":34,"name":"Repeat","target":1,"track_practice":true,"client_quest":35021,"gold":1}
    ]"#)?;
    let config = Config {
        database: ":memory:".into(),
        catalog: Some(catalog.clone()),
        milestones: Some(milestones.clone()),
        directory: 33101,
        ordinary: 33102,
        island: 33104,
        gm: 33103,
        secondary: Some(SecondaryAccount {
            account_id: 10002, directory: 33201, ordinary: 33202, island: 33204,
        }),
        ..Config::default()
    };
    let result = App::local_accounts(&config, &mut |_| {});
    fs::remove_file(catalog)?;
    fs::remove_file(milestones)?;
    fs::remove_dir(dir)?;
    let (primary, secondary) = result?;
    Ok((primary, secondary.unwrap()))
}

struct Player<'a> {
    connections: &'a Connections,
    app: &'a App,
    session: ClientSession,
    id: u64,
    seq: u16,
    visible: Option<(u64, TownPresence)>,
}

impl<'a> Player<'a> {
    fn login(
        connections: &'a Connections, app: &'a App, id: u64, channel: u8, port: u16, account: u16,
    ) -> Result<Self> {
        let mut session = ClientSession::new(channel, port);
        let mut body = 5u32.to_le_bytes().to_vec();
        body.extend(account.to_string().as_bytes());
        session.dispatch(app, 1, 1, &body, 1)?;
        assert_eq!(session.account_id(), Some(AccountId(account)));
        // 无套接字，认证通过后直接使用宿主接管入口。
        connections.take_over(session.account_id(), id)?;
        Ok(Self { connections, app, session, id, seq: 1, visible: None })
    }

    fn send(&mut self, op: u16, body: &[u8]) -> Result<()> {
        self.seq += 1;
        self.connections.in_order(self.id, &mut self.session, |s| -> Result<()> {
            s.dispatch(self.app, op, self.seq, body, u64::from(self.seq))?;
            if let Some(account) = s.account_id() {
                self.connections.publish_town(self.id, account, s.town_presence(self.app));
            }
            Ok(())
        })?
    }

    fn enter(&mut self) -> Result<()> {
        self.send(4, &[0, 0])?;
        assert_eq!(self.session.town_presence(self.app), None);
        self.send(666, &[])
    }

    fn sees(&mut self, peer: Option<&Player<'_>>) {
        let expected = peer.map(|p| (p.id, p.session.town_presence(p.app).unwrap()));
        let changed = self.visible != expected;
        assert_eq!(self.connections.refresh_town(self.id, &mut self.visible), changed);
        assert_eq!(self.visible, expected);
    }
}

#[test]
fn town_presence_follows_committed_sessions_across_channels_and_quests() -> Result<()> {
    let (primary, secondary) = accounts()?;
    let connections = Connections::default();
    let mut a = Player::login(&connections, &primary, 1, 11, 33102, 10001)?;
    let mut b = Player::login(&connections, &secondary, 2, 11, 33202, 10002)?;
    for (player, name) in [(&mut a, b"Cloud"), (&mut b, b"Flame")] {
        let mut body = vec![16, 5, 0, 0, 0];
        body.extend(name);
        body.extend([0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0]);
        player.send(wire::character::CREATE, &body)?;
        player.enter()?;
        player.send(36, &[38, 0, 0, 0, 0, 0, 0, 0, 110, 2, 196, 0, 0])?;
    }
    a.sees(Some(&b));
    b.sees(Some(&a));
    a.send(35, &[51, 2, 193, 0, 3])?;
    b.sees(Some(&a));
    assert_eq!(b.visible.unwrap().1.location.x, 563);
    assert!(a.send(36, &[0]).is_err());
    b.sees(Some(&a));
    a.send(7, &[])?;
    a.sees(None);
    b.sees(None);
    a.enter()?;
    a.sees(Some(&b));
    b.sees(Some(&a));

    let mut first = Player::login(&connections, &primary, 3, 91, 33104, 10001)?;
    b.sees(None);
    a.sees(None);
    assert!(a.send(35, &[0; 5]).is_err());
    first.enter()?;
    assert_eq!(first.session.town_presence(&primary), None);
    let [lo, hi] = 35020u16.to_le_bytes();
    let accept = [31, 0, lo, hi];
    first.send(31, &accept)?;
    let actor = first.session.town_presence(&primary).unwrap();
    assert_eq!(actor.channel, 91);
    b.sees(None);
    let mut second = Player::login(&connections, &secondary, 4, 91, 33204, 10002)?;
    second.enter()?;
    first.sees(None);
    second.send(31, &accept)?;
    first.sees(Some(&second));
    second.sees(Some(&first));
    connections.disconnect(a.id);
    connections.disconnect(b.id);
    let claim = [34, 0, lo, hi, 0, 0, 0, 0, 0, 0];
    assert!(first.send(34, &claim).is_err());
    first.sees(Some(&second));
    second.sees(Some(&first));
    first.send(32, &[32, 0, lo, hi])?;
    first.sees(None);
    second.sees(None);
    first.send(31, &accept)?;
    first.sees(Some(&second));
    second.sees(Some(&first));
    let id = actor.character;
    primary.update_progress(id, 33, ProgressAction::Record { completed: 1 })?;
    first.send(34, &claim)?;
    first.sees(None);
    second.sees(None);

    // 会话外已交付。再次核对招募资格时，不能按旧的进行中列表显示。
    let [lo, hi] = 35021u16.to_le_bytes();
    first.send(31, &[31, 0, lo, hi])?;
    first.sees(Some(&second));
    second.sees(Some(&first));
    primary.update_progress(id, 34, ProgressAction::Record { completed: 1 })?;
    let revision = primary.assets(id)?.revision;
    primary.update_progress(id, 34, ProgressAction::Claim { revision })?;
    // C15 同样会重读准入，但请求体无效，候选状态不可见。
    assert!(first.send(15, &[]).is_err());
    assert_eq!(first.session.town_presence(&primary), Some(actor));
    first.sees(Some(&second));
    second.sees(Some(&first));
    first.send(666, &[])?;
    assert_eq!(first.session.town_presence(&primary), None);
    first.sees(None);
    second.sees(None);
    Ok(())
}
