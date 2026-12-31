use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::Repository;
use wire::{Packet, a, settings};

mod collection_box;

impl App {
    fn mark_synopsis_read(&self, s: &mut Session, synopsis: u32) -> Result<Vec<Packet>> {
        self.check_account(s)?;
        ensure!(s.account.is_some(), "梗概阅读需要已选角色");
        let character = s.selected.context("还未选角")?;
        ensure!(
            s.role.as_ref().is_some_and(|role| role.id == character),
            "梗概角色绑定不符"
        );
        ensure!(
            self.resources.synopses.contains_key(&synopsis),
            "梗概未登记"
        );
        let saved = self.db.get(character)?;
        let (role, notification) = if saved.read_synopses.contains(&synopsis) {
            let notification = settings::read_synopses(&saved.read_synopses)?;
            (saved, notification)
        } else {
            self.db.change(character, |saved| {
                saved.read_synopses.insert(synopsis);
                Ok((
                    saved.clone(),
                    settings::read_synopses(&saved.read_synopses)?,
                ))
            })?
        };
        s.refresh_role(role);
        Ok(vec![a(settings::SYNOPSIS_READ, [1]), notification])
    }

    pub(crate) fn settings_request(
        &self,
        s: &mut Session,
        op: u16,
        b: &[u8],
    ) -> Result<Option<Vec<Packet>>> {
        if op == wire::CmdPacketType::SAVE_GAME_OPTION_2 as u16 {
            crate::diagnostics::route("account_hotkeys");
            self.check_account(s)?;
            if s.account.is_none() {
                crate::diagnostics::reject("validate", "hotkeys_without_account");
                return Ok(Some(vec![]));
            }
            let hotkeys = crate::diagnostics::parsed(settings::parse_hotkeys(b))?;
            self.db.save_hotkey_options(hotkeys)?;
            return Ok(Some(vec![]));
        }
        if op == wire::CmdPacketType::STORY_DIGEST_UPDATE as u16 {
            crate::diagnostics::route("story_digest");
            let Some(character) = s.selected.filter(|id| {
                s.account.is_some()
                    && s.role.as_ref().is_some_and(|role| role.id == *id)
            }) else {
                crate::diagnostics::reject("validate", "story_digest_wrong_scene");
                return Ok(Some(vec![]));
            };
            crate::diagnostics::parsed(settings::parse_story_digest_update(b))?;
            let current = self.db.get(character)?;
            if current.story_digest_level != Some(current.level) {
                let updated = self.db.change(character, |saved| {
                    saved.story_digest_level = Some(saved.level);
                    Ok(saved.clone())
                })?;
                s.refresh_role(updated);
            }
            return Ok(Some(vec![]));
        }
        if op == settings::SYNOPSIS_READ {
            crate::diagnostics::route("synopsis_read");
            let synopsis = crate::diagnostics::parsed(settings::parse_synopsis_read(b))?;
            return self.mark_synopsis_read(s, synopsis).map(Some);
        }
        if op == settings::OFFER_SKILL_GUIDE_CHANGE {
            crate::diagnostics::route("offer_skill_guide");
            let (skill, _) = crate::diagnostics::parsed(settings::parse_offer_skill_guide(b))?;
            ensure!(s.account.is_some() && s.channel == 11 && s.scene == Scene::Town,
                "技能推荐引导需要已选角色的普通城镇状态");
            let id = s.selected.context("还未选角")?;
            ensure!(s.role.as_ref().is_some_and(|role| role.id == id), "技能推荐引导角色绑定不符");
            let catalog = &self.resources.catalog;
            let mut saved = self.db.get(id)?;
            if saved.record_offer_skill_guide(catalog, skill)? {
                saved = self.db.change(id, |current| {
                    current.record_offer_skill_guide(catalog, skill)?;
                    settings::offer_skill_guides(&current.offer_skill_guides)?;
                    Ok(current.clone())
                })?;
            }
            s.refresh_role(saved);
            s.recheck_switch_skill(catalog);
            return Ok(Some(vec![]));
        }
        if op == 197 && s.account.is_some() {
            self.db
                .save_account_options(crate::diagnostics::parsed(settings::parse_account(b))?)?;
            return Ok(Some(vec![]));
        }
        if op == 368 && s.account.is_some() {
            let (slot, account, content) =
                crate::diagnostics::parsed(settings::parse_quick_chat(b))?;
            let character = if account {
                None
            } else {
                Some(s.selected.context("还未选角")?)
            };
            self.db.save_quick_chat(character, slot, content)?;
            return Ok(Some(vec![]));
        }
        if op == 1417
            && s.account.is_some()
            && let Some(role) = &s.role
            && s.selected == Some(role.id)
        {
            let scene = crate::diagnostics::parsed(settings::parse_cinematic_skip(b))?;
            if !role.skipped_cinematics.contains(&scene) {
                let updated = self.db.change(role.id, |saved| {
                    saved.skipped_cinematics.insert(scene);
                    Ok(saved.clone())
                })?;
                s.refresh_role(updated);
            }
            return Ok(Some(vec![]));
        }
        if op == wire::CmdPacketType::DUNGEON_AND_LIFE_TUTORIAL as u16 {
            crate::diagnostics::route("dungeon_life_opening");
            let Some(id) = s.selected.filter(|&id| {
                s.account.is_some()
                    && s.scene == Scene::Town
                    && s.solo.is_none()
                    && s.role.as_ref().is_some_and(|role| role.id == id)
            }) else {
                crate::diagnostics::reject("validate", "wrong_scene");
                return Ok(Some(vec![]));
            };
            crate::diagnostics::parsed(settings::parse_dungeon_life_opening(b))?;
            let role = self.db.get(id)?;
            let updated = if role.dungeon_life_opening_seen {
                role
            } else {
                self.db.change(id, |saved| {
                    saved.dungeon_life_opening_seen = true;
                    Ok(saved.clone())
                })?
            };
            s.refresh_role(updated);
            return Ok(Some(vec![
                wire::a(op, [1]),
                settings::dungeon_life_opening(),
            ]));
        }
        if op == 439
            && s.account.is_some()
            && let Some(character) = s.selected
        {
            self.db.save_character_options(
                character,
                crate::diagnostics::parsed(settings::parse_character(b))?,
            )?;
            return Ok(Some(vec![]));
        }
        Ok(None)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::tests::login;
    use std::collections::{BTreeMap, BTreeSet};

    #[test]
    fn synopsis_read_persists_once_and_reopens_for_only_the_selected_role() -> Result<()> {
        let path =
            std::env::temp_dir().join(format!("s9a5-synopsis-{}.sqlite", std::process::id()));
        let mut app = App::fixture(&path, None)?;
        app.resources.synopses = BTreeMap::from([(37, 700), (1084, 701)]);
        let report = |app: &App, s: &mut Session, id: u32| {
            let mut body = [0; 17];
            body[13..].copy_from_slice(&id.to_le_bytes());
            app.dispatch(s, settings::SYNOPSIS_READ, &body, 1)
        };
        let (mut s, initial) = login(&app, 11, 1);
        let who = s.selected.unwrap();
        let before = serde_json::to_value(app.db.get(who)?)?;
        assert!(before.get("read_synopses").is_none());
        assert!(!initial.iter().any(|packet| packet.id == 2318));

        let db = rusqlite::Connection::open(&path)?;
        db.execute_batch(
            "CREATE TRIGGER fail_synopsis BEFORE UPDATE ON characters
             BEGIN SELECT RAISE(ABORT, 'test'); END;",
        )?;
        assert!(report(&app, &mut s, 1084).is_err());
        assert_eq!(serde_json::to_value(app.db.get(who)?)?, before);
        assert!(s.role.as_ref().unwrap().read_synopses.is_empty());
        db.execute_batch("DROP TRIGGER fail_synopsis;")?;
        drop(db);

        for id in [1084, 37] {
            s.scene = if id == 1084 { Scene::SoloSelection } else { Scene::Town };
            let reply = report(&app, &mut s, id)?;
            assert_eq!(reply[0], a(settings::SYNOPSIS_READ, [1]));
            assert_eq!(
                reply[1],
                settings::read_synopses(&app.db.get(who)?.read_synopses)?
            );
        }
        let both = BTreeSet::from([37, 1084]);
        assert_eq!(app.db.get(who)?.read_synopses, both);
        let snapshot = settings::read_synopses(&both)?;
        let (reply, writes) = store::observe_writes(|| report(&app, &mut s, 37));
        assert_eq!(
            reply?,
            vec![a(settings::SYNOPSIS_READ, [1]), snapshot.clone()]
        );
        assert_eq!(writes.commits, 0);
        let mut expected = before;
        expected["read_synopses"] = serde_json::json!([37, 1084]);
        assert_eq!(serde_json::to_value(app.db.get(who)?)?, expected);
        let mut unselected = Session::new(11, 33102);
        assert!(report(&app, &mut unselected, 37).is_err());
        app.dispatch(&mut unselected, 1, b"\x05\0\0\x0010001", 1)?;
        assert!(report(&app, &mut unselected, 37).is_err());
        let mut wrong = s.clone();
        wrong.scene = Scene::Solo;
        assert_eq!(report(&app, &mut wrong, 37)?, vec![a(settings::SYNOPSIS_READ, [1]), snapshot.clone()]);
        wrong.selected = Some(who + 1);
        assert!(report(&app, &mut wrong, 37).is_err());
        assert!(report(&app, &mut s, 0).is_err());
        assert!(
            app.dispatch(&mut s, settings::SYNOPSIS_READ, &[0; 16], 1)
                .is_err()
        );
        let (invalid, writes) = store::observe_writes(|| report(&app, &mut s, 38));
        assert!(invalid.is_err());
        assert_eq!(writes.commits, 0);
        assert_eq!(serde_json::to_value(app.db.get(who)?)?, expected);
        drop(app);

        let app = App::fixture(&path, None)?;
        let (other, town) = login(&app, 11, 2);
        assert!(
            app.db
                .get(other.selected.unwrap())?
                .read_synopses
                .is_empty()
        );
        assert!(!town.iter().any(|packet| packet.id == 2318));
        let (_, town) = login(&app, 11, 1);
        assert!(town.contains(&snapshot));
        assert_eq!(town.iter().filter(|packet| packet.id == 2318).count(), 1);
        drop(app);
        std::fs::remove_file(path)?;
        Ok(())
    }

    #[test]
    fn synopsis_read_ignores_legacy_templates_and_rechecks_same_connection_reselection() -> Result<()>
    {
        let mut app = App::fixture(std::path::Path::new(":memory:"), None)?;
        app.resources.synopses = BTreeMap::from([(37, 700), (1084, 701)]);
        let legacy = settings::read_synopses(&BTreeSet::from([999]))?;
        for template in &mut app.wire.characters {
            template.select.extend([legacy.clone(), legacy.clone()]);
            template.town.extend([legacy.clone(), legacy.clone()]);
        }
        let mut client = crate::ClientSession::new(11, 33102);
        let send = |client: &mut crate::ClientSession, op, seq, body: &[u8]| {
            client.dispatch(&app, op, seq, body, 1)
        };
        let read = |client: &mut crate::ClientSession, id: u32, seq| {
            let mut body = [0; 17];
            body[13..].copy_from_slice(&id.to_le_bytes());
            send(client, settings::SYNOPSIS_READ, seq, &body)
        };
        let is_synopsis = |p: &Packet| p.kind == 0 && p.id == 2318;
        send(&mut client, 1, 1, b"\x05\0\0\x0010001")?;
        send(&mut client, 8, 2, &[])?;

        let selected = send(&mut client, 4, 3, &1u16.to_le_bytes())?;
        let first = client.session.selected.unwrap();
        assert!(!selected.iter().any(is_synopsis));
        let (outside, writes) = store::observe_writes(|| read(&mut client, 37, 4));
        let one = settings::read_synopses(&BTreeSet::from([37]))?;
        assert_eq!(outside?, vec![a(settings::SYNOPSIS_READ, [1]), one.clone()]);
        assert_eq!(writes.commits, 1);
        assert_eq!(app.db.get(first)?.read_synopses, BTreeSet::from([37]));
        assert!(send(&mut client, 666, 5, &[])?.contains(&one));
        read(&mut client, 37, 4)?;
        read(&mut client, 1084, 6)?;
        let both = settings::read_synopses(&BTreeSet::from([37, 1084]))?;
        let (repeat, writes) = store::observe_writes(|| read(&mut client, 37, 4));
        assert_eq!(repeat?, vec![a(settings::SYNOPSIS_READ, [1]), both.clone()]);
        assert_eq!(writes.commits, 0);

        send(&mut client, 7, 7, &[])?;
        assert!(
            !send(&mut client, 4, 8, &2u16.to_le_bytes())?
                .iter()
                .any(is_synopsis)
        );
        let second = client.session.selected.unwrap();
        assert_ne!(second, first);
        assert!(!send(&mut client, 666, 9, &[])?.iter().any(is_synopsis));
        let one = settings::read_synopses(&BTreeSet::from([37]))?;
        assert_eq!(
            read(&mut client, 37, 4)?,
            vec![a(settings::SYNOPSIS_READ, [1]), one]
        );
        assert_eq!(app.db.get(first)?.read_synopses, BTreeSet::from([37, 1084]));
        assert_eq!(app.db.get(second)?.read_synopses, BTreeSet::from([37]));

        send(&mut client, 7, 10, &[])?;
        assert!(
            !send(&mut client, 4, 11, &1u16.to_le_bytes())?
                .iter()
                .any(is_synopsis)
        );
        let entered = send(&mut client, 666, 12, &[])?;
        assert_eq!(entered.first(), Some(&a(666, [1, 0, 0, 0, 0])));
        let synopses: Vec<_> = entered.iter().filter(|p| is_synopsis(p)).collect();
        assert_eq!(synopses, vec![&both]);
        let synopsis_at = entered.iter().position(is_synopsis).unwrap();
        let location_at = entered.iter().position(|p| p.kind == 0 && p.id == 23).unwrap();
        assert!(synopsis_at < location_at);
        assert!(!send(&mut client, 666, 12, &[])?.iter().any(is_synopsis));
        Ok(())
    }
}
