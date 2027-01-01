use crate::{App, ClientSession, session::Scene};
use anyhow::{Context, Result, ensure};
use game::inventory::{Container, Item, TradeLockState};
use wire::{disassembly::NpcDisassembly, inventory};

impl App {
    /// 只读核对 NPC、当前场景和实际选择的装备。返回原始实物供离线材料核对，不能提交分解。
    pub fn npc_disassembly_inputs(&self, client: &ClientSession, request: &NpcDisassembly, now: u64) -> Result<Vec<Item>> {
        let session = &client.session;
        self.check_account(session)?;
        let character = session.selected.context("缺少分解角色")?;
        ensure!(session.account.is_some()
            && session.role.as_ref().is_some_and(|role| role.id == character), "分解角色不符");
        let entry = self.town_entry(character)?;
        let services = &self.resources.town_shops;
        match session.scene {
            Scene::Town => {
                let location = session.town_region().context("缺少分解 NPC 区域")?;
                ensure!(services.offers_town_disassembly(location, entry.role.level,
                    &entry.quests.completed, &entry.quests.active, request.npc), "当前区域没有对应的分解 NPC");
            }
            Scene::Solo => {
                let run = session.solo.as_ref().context("缺少分解所在战局")?;
                ensure!(services.offers_clear_disassembly(request.npc) && run.loaded && run.cleared.is_some() && !run.dead,
                    "尚未进入已清场的分解 NPC 场景");
                ensure!(self.db.solo_run(character, run.dungeon_id())?.as_ref() == Some(run),
                    "分解所在战局已变化");
            }
            _ => anyhow::bail!("当前场景不支持分解 NPC"),
        }
        request.slots().iter().map(|&slot| {
            let position = inventory::position(0, slot)?;
            let item = entry.assets.items.iter().find(|item| item.position == position)
                .context("分解装备槽为空")?;
            let definition = self.resources.items.get(item.template)?;
            ensure!(position.container == Container::Bag && item.quantity == 1
                && (definition.ordinary_shop_equipment() || definition.is_fusion_stone())
                && !item.sort_locked && item.trade_lock(now) == TradeLockState::Unlocked,
                "当前实物不满足分解前置核对条件");
            Ok(item.clone())
        }).collect()
    }
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
fn v50_disassembly_inputs_require_town_npc_or_committed_clear_without_changes() -> Result<()> {
    use game::{dungeons::Run, inventory::{AssetRepository, BAG_EQUIPMENT_PAGE, Position}};
    use resources::{dungeons::SoloDungeon, pvf::Archive, shops};
    use serde_json::{Value, json};
    let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
    let (session, _) = crate::tests::login(&app, 11, 1);
    let mut client = ClientSession::new(11, 33102);
    client.session = session;
    let who = client.session.selected.unwrap();
    let now = 100;
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    app.resources.town_shops = shops::Catalog::load(&mut archive)?;
    let entry = app.town_entry(who)?;
    let services = &app.resources.town_shops;
    let (npc, region) = [317, 319, 320, 612, 100001415].into_iter().find_map(|npc| {
        services.quest_npc_regions(npc, entry.role.level, &entry.quests.completed, &entry.quests.active)
            .find(|&region| services.offers_town_disassembly(region, entry.role.level,
                &entry.quests.completed, &entry.quests.active, npc))
            .map(|region| (npc, region))
    }).context("缺少可用分解 NPC 区域")?;
    client.session.loc = wire::town::Location::new(region.0, region.1, 0, 0);

    let definition = app.resources.items.definitions().find(|item| item.ordinary_shop_equipment()
        && !item.has_growth_options()).context("缺少普通测试装备")?;
    let prior = app.db.assets(who)?;
    let mut before = app.db.edit_assets(who, prior.revision, |assets, _| assets.grant(definition, 1, Value::Null))?;
    let item = before.items.iter().find(|item| item.position.container == Container::Bag
        && !prior.items.iter().any(|old| old.identity() == item.identity())).context("缺少实际分解装备")?.clone();
    let slot = inventory::client_bag_slot(&item).context("缺少装备客户端槽")?;
    let request = |npc: u32| -> Result<NpcDisassembly> {
        let mut body = vec![0, 255, 255];
        body.extend(npc.to_le_bytes());
        body.push(1);
        body.extend(slot.to_le_bytes());
        NpcDisassembly::parse(&body)
    };
    let ordinary = request(npc)?;
    let clear = request(1000)?;
    assert_eq!(app.npc_disassembly_inputs(&client, &ordinary, now)?, vec![item.clone()]);
    assert!(app.npc_disassembly_inputs(&client, &clear, now).is_err());
    let locked = app.db.edit_assets(who, before.revision, |assets, _| {
        assets.items.iter_mut().find(|candidate| candidate.identity() == item.identity()).unwrap().sort_locked = true;
        Ok(())
    })?;
    assert!(app.npc_disassembly_inputs(&client, &ordinary, now).is_err());
    assert_eq!(app.db.assets(who)?, locked);
    before = app.db.edit_assets(who, locked.revision, |assets, _| {
        assets.items.iter_mut().find(|candidate| candidate.identity() == item.identity()).unwrap().sort_locked = false;
        Ok(())
    })?;
    let bound = app.db.edit_assets(who, before.revision, |assets, _| {
        assets.items.iter_mut().find(|candidate| candidate.identity() == item.identity()).unwrap().metadata = json!({"bound": true});
        Ok(())
    })?;
    // 这里只读出真实来源，绑定状态仍由后续分解业务合同独立决定。
    let preview = app.npc_disassembly_inputs(&client, &ordinary, now)?;
    assert_eq!(preview[0].identity(), item.identity());
    assert!(preview[0].bound());
    assert_eq!(app.db.assets(who)?, bound);
    before = app.db.edit_assets(who, bound.revision, |assets, _| {
        assets.items.iter_mut().find(|candidate| candidate.identity() == item.identity()).unwrap().metadata = item.metadata.clone();
        Ok(())
    })?;
    let protected = app.db.edit_assets(who, before.revision, |assets, _| {
        assets.items.iter_mut().find(|candidate| candidate.identity() == item.identity()).unwrap().trade_lock_until = Some(0);
        Ok(())
    })?;
    assert!(app.npc_disassembly_inputs(&client, &ordinary, now).is_err());
    assert_eq!(app.db.assets(who)?, protected);
    before = app.db.edit_assets(who, protected.revision, |assets, _| {
        assets.items.iter_mut().find(|candidate| candidate.identity() == item.identity()).unwrap().trade_lock_until = None;
        let free = (0..BAG_EQUIPMENT_PAGE)
            .filter(|&slot| assets.items.iter().all(|entry| entry.position != Position::bag(slot).unwrap()))
            .count() as u32;
        if free > 0 {
            assets.grant(definition, free, Value::Null)?;
        }
        Ok(())
    })?;
    assert!((0..BAG_EQUIPMENT_PAGE).all(|slot| before.items.iter().any(|entry| entry.position == Position::bag(slot).unwrap())));
    assert_eq!(app.npc_disassembly_inputs(&client, &ordinary, now)?, vec![item.clone()]);
    assert_eq!(app.db.assets(who)?, before);
    let location = client.session.loc;
    client.session.loc = wire::town::Location::new(u32::MAX, 0, 0, 0);
    assert!(app.npc_disassembly_inputs(&client, &ordinary, now).is_err());
    client.session.loc = location;
    client.session.channel = 91;
    assert_eq!(app.npc_disassembly_inputs(&client, &ordinary, now)?, vec![item.clone()]);
    client.session.channel = 11;

    let dungeon: SoloDungeon = serde_json::from_value(json!({
        "id":12, "town":40, "area":7, "maze":4, "rooms":[{"cell":[0,0],"map":57911}]
    }))?;
    let mut fighting = Run::new(7, now, &dungeon);
    fighting.loaded = true;
    client.session.scene = Scene::Solo;
    client.session.solo = Some(fighting.clone());
    app.db.checkpoint_solo(who, None, Some(&fighting))?;
    assert!(app.npc_disassembly_inputs(&client, &clear, now).is_err());
    let mut killed = fighting.clone();
    killed.cleared = Some(now + 1);
    client.session.solo = Some(killed.clone());
    assert!(app.npc_disassembly_inputs(&client, &clear, now + 2).is_err());
    app.db.checkpoint_solo(who, Some(&fighting), Some(&killed))?;
    assert_eq!(app.npc_disassembly_inputs(&client, &clear, now + 2)?, vec![item.clone()]);
    let mut settled = killed.clone();
    settled.settled = true;
    client.session.solo = Some(settled.clone());
    assert!(app.npc_disassembly_inputs(&client, &clear, now + 2).is_err());
    app.db.checkpoint_solo(who, Some(&killed), Some(&settled))?;
    assert_eq!(app.npc_disassembly_inputs(&client, &clear, now + 2)?, vec![item]);
    assert!(app.npc_disassembly_inputs(&client, &ordinary, now + 2).is_err());
    client.session.solo.as_mut().unwrap().loaded = false;
    assert!(app.npc_disassembly_inputs(&client, &clear, now + 2).is_err());
    assert_eq!(app.db.solo_run(who, dungeon.id)?, Some(settled));
    assert_eq!(app.db.assets(who)?, before);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对已证实物的完整产出未确认时无成交"]
fn v50_disassembly_observed_inputs_have_no_complete_receipt() -> Result<()> {
    use game::inventory::AssetRepository;
    use resources::{items::{DisassemblyInput, preview_disassembly_materials}, pvf::Archive};
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?);
    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path: path.clone() }),
        ..Default::default()
    })?;
    let (session, _) = crate::tests::login(&app, 11, 1);
    let mut client = ClientSession::new(11, 33102);
    client.session = session;
    let character = client.session.selected.context("缺少角色")?;
    let entry = app.town_entry(character)?;
    let services = &app.resources.town_shops;
    let (npc, region) = [317, 319, 320, 612, 100001415].into_iter().find_map(|npc| {
        services.quest_npc_regions(npc, entry.role.level, &entry.quests.completed, &entry.quests.active)
            .find(|&region| services.offers_town_disassembly(region, entry.role.level,
                &entry.quests.completed, &entry.quests.active, npc))
            .map(|region| (npc, region))
    }).context("缺少原生分解 NPC 区域")?;
    client.session.loc = wire::town::Location::new(region.0, region.1, 0, 0);
    // 两件单件史诗与当前背包可无损承载的融合石。带三条词条的首饰另按资源核对。
    let templates = [100120915, 100110984, 100051262];
    assert!(app.resources.items.get(templates[2])?.is_fusion_stone());
    let saved = app.db.edit_assets(character, entry.assets.revision, |assets, _| {
        for template in templates {
            assets.grant(app.resources.items.get(template)?, 1, serde_json::Value::Null)?;
        }
        Ok(())
    })?;
    let items = templates.into_iter().map(|template| saved.items.iter()
        .find(|item| item.template == template && item.position.container == Container::Bag)
        .cloned().context("缺少实际分解装备")).collect::<Result<Vec<_>>>()?;
    let mut archive = Archive::open(&path)?;
    assert!(preview_disassembly_materials(&mut archive, &[DisassemblyInput {
        template: 100301798,
        amalgam_reinforce: None,
    }]).is_err());
    for (index, group) in [&items[..1], &items[1..2], &items[2..], &items[..]].into_iter().enumerate() {
        let mut body = vec![0, 255, 255];
        body.extend(npc.to_le_bytes());
        body.push(u8::try_from(group.len())?);
        for item in group {
            body.extend(inventory::client_bag_slot(item).context("缺少分解客户端槽")?.to_le_bytes());
        }
        let request = NpcDisassembly::parse(&body)?;
        assert_eq!(app.npc_disassembly_inputs(&client, &request, 100)?.as_slice(), group);
        let seq = 7 + u16::try_from(index)? * 2;
        for seq in [seq, seq, seq + 1] {
            if let Ok(reply) = client.dispatch(&app, wire::disassembly::DISJOINT_ITEM, seq, &body, 100) {
                assert!(reply.iter().all(|packet| packet.kind != 1 || packet.id != wire::disassembly::DISJOINT_ITEM
                    || packet.body.first() != Some(&1)));
            }
            assert_eq!(app.db.assets(character)?, saved);
        }
    }
    Ok(())
}
