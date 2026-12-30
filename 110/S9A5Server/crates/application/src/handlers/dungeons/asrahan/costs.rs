//! 普通攻坚招募阶段的单成员费用查询。
use crate::{App, ClientSession, diagnostics, session::Session};
use anyhow::{Context, Result};
use game::{dungeons::asrahan::available_ticket, inventory::AssetRepository, parties::Member};
use resources::dungeons::advanced::asrahan::{CHANNEL, Entrance};
use wire::{
    Packet,
    asrahan::{cost_ack, cost_info, cost_request},
};

pub use game::dungeons::asrahan::Recruitment;

pub(crate) struct CostSource {
    entrance: Entrance,
    current: Box<dyn Fn(Member) -> Option<Recruitment> + Send + Sync>,
}

impl App {
    /// 由团业务提供本版入口和实时普通招募名册。每次查询重新取值，不在连接中保存团状态。
    pub fn set_asrahan_recruitment(
        &mut self,
        entrance: Entrance,
        current: impl Fn(Member) -> Option<Recruitment> + Send + Sync + 'static,
    ) {
        self.asrahan_recruitment = Some(CostSource {
            entrance,
            current: Box::new(current),
        });
    }

    pub(crate) fn asrahan_cost_request(
        &self,
        s: &Session,
        body: &[u8],
        now: u64,
    ) -> Result<Vec<Packet>> {
        diagnostics::route("asrahan_cost");
        let Some(source) = &self.asrahan_recruitment else {
            diagnostics::reject("validate", "asrahan_recruitment_unavailable");
            return Ok(vec![]);
        };
        let Some(member) = waiting_member(s, &source.entrance) else {
            diagnostics::reject("validate", "wrong_scene");
            return Ok(vec![]);
        };
        diagnostics::parsed(cost_request(body))?;
        let team = (source.current)(member);
        if !team.is_some_and(|t| t.require_member(&source.entrance, member).is_ok()) {
            diagnostics::reject("validate", "asrahan_recruitment_mismatch");
            return Ok(vec![]);
        }
        Ok(cost_packets(self, &source.entrance, member.character, now)?.into())
    }
}

fn waiting_member(s: &Session, entrance: &Entrance) -> Option<Member> {
    let character = s.selected?;
    (s.channel == CHANNEL
        && s.in_town_region(entrance.waiting.0, entrance.waiting.1)
        && s.solo.is_none()
        && s.role
            .as_ref()
            .is_some_and(|r| r.id == character && r.pending_tutorial.is_none()))
    .then_some(Member {
        account: s.account?,
        character,
        binding: s.binding,
    })
}

/// 输入来自服务器当前招募状态。不会创建团、开始、补票或消费。
pub fn query_cost(
    app: &App,
    client: &ClientSession,
    entrance: &Entrance,
    team: &Recruitment,
    body: &[u8],
    now: u64,
) -> Result<[Packet; 2]> {
    diagnostics::route("asrahan_cost");
    diagnostics::parsed(cost_request(body))?;
    let s = &client.session;
    app.check_account(s)?;
    let member = waiting_member(s, entrance).context("费用查询须由本团候战区的当前角色发起")?;
    team.require_member(entrance, member)?;
    cost_packets(app, entrance, member.character, now)
}

fn cost_packets(app: &App, entrance: &Entrance, who: u16, now: u64) -> Result<[Packet; 2]> {
    let assets = app.db.assets(who)?;
    let enough = available_ticket(entrance, &assets, who, now)?.is_some();
    Ok([
        cost_info(who, u8::from(enough), u16::from(enough))?,
        cost_ack(),
    ])
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{Config, tests::login};
    use game::inventory::{Item, Position};
    use resources::{dungeons::DungeonLoader, pvf::Archive};
    use serde_json::{Value, json};

    #[test]
    #[ignore = "需要本版原生资源，合成已授权的候战区会话"]
    fn v50_asrahan_costs_follow_current_usable_inventory_and_single_member() -> Result<()> {
        let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
        let mut loader = DungeonLoader::new(&mut archive, None, None);
        let room = loader.asrahan_room(100003657)?;
        let entry = room.entrance();
        let mut app = App::fixture_from_config(&Config {
            database: ":memory:".into(),
            ..Config::default()
        })?;
        let mut client = ClientSession::new(11, 33102);
        client.session = login(&app, 11, 1).0;
        let s = &mut client.session;
        let id = s.selected.unwrap();
        let member = Member {
            account: app.db.account_id(),
            character: id,
            binding: s.binding,
        };
        let team = Recruitment {
            raid: 53,
            active: true,
            channel: 93,
            world: 363,
            members: vec![member],
        };
        let ask = |c: &ClientSession, t: &Recruitment, b: &[u8], now| {
            query_cost(&app, c, entry, t, b, now)
        };
        assert!(ask(&client, &team, &[0], 10).is_err());
        client.session.channel = 93;
        client.session.loc.town = entry.waiting.0;
        client.session.loc.area = entry.waiting.1;
        let team_before = team.clone();
        let empty = app.assets(id)?;
        let check = |kind: u8, now: u64, count: u8| -> Result<()> {
            let [info, ack] = ask(&client, &team, &[kind], now)?;
            let [lo, hi] = id.to_le_bytes();
            assert_eq!(info, wire::n(585, [1, 0, 0, 0, lo, hi, count, count, 0]));
            assert_eq!(ack, wire::a(650, [1]));
            Ok(())
        };
        check(0, 10, 0)?;
        check(1, 10, 0)?;
        for invalid in [&[][..], &[2], &[0, 0]] {
            assert!(ask(&client, &team, invalid, 10).is_err());
        }
        let mut bad = team.clone();
        bad.members[0].binding += 1;
        assert!(ask(&client, &bad, &[0], 10).is_err());
        bad.members = vec![member, member];
        assert!(ask(&client, &bad, &[0], 10).is_err());
        bad = team.clone();
        bad.active = false;
        assert!(ask(&client, &bad, &[0], 10).is_err());
        bad = team.clone();
        bad.world += 1;
        assert!(ask(&client, &bad, &[0], 10).is_err());
        assert_eq!(app.assets(id)?, empty);

        let expires = json!({"asrahan_acquired_at":10,"asrahan_expires_at":50});
        let set = |template: u32,
                   slot: u16,
                   quantity: u32,
                   metadata: Value,
                   trade_lock_until,
                   sort_locked| {
            app.db
                .edit_assets(id, app.db.asset_revision(id)?, |assets, _| {
                    assets
                        .items
                        .retain(|i| !matches!(i.template, 10356501 | 10356502));
                    assets.items.push(Item {
                        id: assets.next_item_id,
                        origin_character: id,
                        template,
                        quantity,
                        position: Position::bag(slot)?,
                        metadata,
                        durability: None,
                        trade_lock_until,
                        sort_locked,
                    });
                    assets.next_item_id += 1;
                    Ok(())
                })
        };
        let packaged = set(10356502, 73, 1, expires.clone(), None, false)?;
        check(0, 11, 0)?;
        assert_eq!(app.assets(id)?, packaged);
        for (slot, metadata, lock, sorted) in [
            (152, Value::Null, None, false),
            // 未过期的任务物品也不能当门票，过期任务物品会在库存加载时过滤。
            (152, json!({"quest_expires_at":i64::MAX}), None, false),
            (
                152,
                json!({"asrahan_acquired_at":50,"asrahan_expires_at":10}),
                None,
                false,
            ),
            (152, expires.clone(), Some(0), false),
            (152, expires.clone(), Some(15), false),
            (152, expires.clone(), None, true),
            (65, expires.clone(), None, false),
        ] {
            let before = set(10356501, slot, 1, metadata, lock, sorted)?;
            check(1, 12, 0)?;
            assert_eq!(app.assets(id)?, before);
        }
        let multiple = set(10356501, 152, 2, expires.clone(), None, false)?;
        assert!(ask(&client, &team, &[0], 12).is_err());
        assert_eq!(app.assets(id)?, multiple);
        let active = set(10356501, 152, 1, expires, None, false)?;
        for (kind, now, n) in [(0, 9, 0), (0, 10, 1), (1, 10, 1), (1, 49, 1), (0, 50, 0)] {
            check(kind, now, n)?
        }
        assert_eq!(app.assets(id)?, active);

        // 即使仍持有可用门票及原团授权，雾之幕候战区也不能查询普通雾神费用。
        let expected = ask(&client, &team, &[1], 49)?;
        client.session.channel = 92;
        client.session.loc = wire::town::Location::new(185, 2, 0, 0);
        assert!(ask(&client, &team, &[1], 49).is_err());
        assert_eq!(app.assets(id)?, active);
        client.session.channel = 93;
        client.session.loc.town = entry.waiting.0;
        client.session.loc.area = entry.waiting.1;
        assert_eq!(ask(&client, &team, &[1], 49)?, expected);
        assert_eq!(app.assets(id)?, active);
        assert_eq!(team, team_before);
        check_dispatch(&mut app, client, entry, team, expected)?;
        assert_eq!(app.assets(id)?, active);
        Ok(())
    }

    fn check_dispatch(
        app: &mut App,
        mut client: ClientSession,
        entry: &Entrance,
        team: Recruitment,
        expected: [Packet; 2],
    ) -> Result<()> {
        use std::sync::{Arc, Mutex};
        use wire::asrahan::COST_QUERY;

        // 同一请求序号只读当前名册与门票，不能把过期前的结果重放给新绑定。
        let id = team.members[0].character;
        let ask = |app: &App, client: &mut ClientSession, body: &[u8], now| {
            let (result, writes) =
                store::observe_writes(|| client.dispatch(app, COST_QUERY, 17, body, now));
            assert_eq!((writes.commits, writes.rollbacks, writes.failures), (0, 0, 0));
            result
        };
        assert!(ask(app, &mut client, &[0], 49)?.is_empty());
        let current = Arc::new(Mutex::new(Some(team.clone())));
        let source = Arc::clone(&current);
        app.set_asrahan_recruitment(entry.clone(), move |_| source.lock().unwrap().clone());
        for kind in [0, 1, 0] {
            assert_eq!(ask(app, &mut client, &[kind], 49)?, expected);
        }
        assert!(ask(app, &mut client, &[2], 49).is_err());
        assert_eq!(
            ask(app, &mut client, &[0], 50)?,
            [cost_info(id, 0, 0)?, cost_ack()]
        );
        current.lock().unwrap().as_mut().unwrap().active = false;
        assert!(ask(app, &mut client, &[0], 50)?.is_empty());
        *current.lock().unwrap() = None;
        assert!(ask(app, &mut client, &[1], 50)?.is_empty());
        *current.lock().unwrap() = Some(team);
        client.session.loc.area = entry.return_to.1;
        assert!(ask(app, &mut client, &[0], 50)?.is_empty());
        client.session = login(app, 11, 1).0;
        client.session.channel = CHANNEL;
        client.session.loc.town = entry.waiting.0;
        client.session.loc.area = entry.waiting.1;
        assert_eq!(client.session.selected, Some(id));
        assert!(ask(app, &mut client, &[1], 50)?.is_empty());
        Ok(())
    }
}
