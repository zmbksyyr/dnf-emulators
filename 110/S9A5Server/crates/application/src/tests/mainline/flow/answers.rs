use super::*;
use resources::quests::quest_progress_id;

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，验证问答第二项的交付、重登和后继接取"]
fn v50_second_answers_unlock_only_the_claimed_branch() -> Result<()> {
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    })?;
    let cat = &app.resources.quests.native_quests;
    for (slot, stage, parent, branches) in [
        (1, 1, 3868, &[3870, 3871, 3873][..]),
        (2, 3, 12884, &[12912, 12885][..]),
    ] {
        let question = cat.get(parent).context("缺少问答任务")?;
        assert_eq!(usize::from(question.question_choices), branches.len());
        let expected = branches[1];
        let role = app.db.role_at_slot(slot)?;
        let history = sweep::prior(cat, parent, role.job, role.grow);
        *app.wire.characters[usize::from(slot)]
            .town
            .iter_mut()
            .find(|p| p.id == 342)
            .context("缺少任务历史")? =
            quests::completed(&history.into_iter().map(u32::from).collect::<Vec<_>>())?;
        let role = app.db.change(role.id, |role| {
            role.level = question.level.0.max(cat.get(expected).unwrap().level.0);
            role.stage = stage;
            role.experience = None;
            role.skills.clear();
            Ok(role.clone())
        })?;
        let (mut s, _) = login(&app, 11, slot);
        assert_eq!(s.selected, Some(role.id));
        let progress = |id| app.db.progress(role.id, quest_progress_id(id));
        if parent == 3868 {
            assert_eq!((role.job, role.grow, role.stage), (16, 1, 1));
            assert!(
                !cat.get(3869)
                    .unwrap()
                    .matches_character(role.job, role.grow, role.stage)
            );
            let before = progress(3869)?;
            assert!(command(&app, &mut s, 31, 3869, &[]).is_err());
            assert_eq!(progress(3869)?, before);
        }
        command(&app, &mut s, 31, parent, &[])?;
        let state = app.character_quests(&role)?;
        let visit = |npc| -> Result<Location> {
            let npc = question.npc(npc, &state.completed);
            let (town, area) = app
                .resources
                .town_shops
                .quest_npc_regions(npc, role.level, &state.completed, &state.active)
                .next()
                .with_context(|| format!("Q{parent} 缺少 NPC {npc}"))?;
            Ok(Location::new(town, area, 1, 1))
        };
        let Objective::Meet(npc) = question.objective else {
            anyhow::bail!("Q{parent} 缺少问答会面目标");
        };
        s.loc = visit(npc)?;
        let pending = progress(parent)?;
        assert!(pending.accepted && !pending.claimed && pending.completed == 0);
        let invalid = [0, 0, 0, 0, question.question_choices];
        assert!(command(&app, &mut s, 33, parent, &invalid).is_err());
        assert_eq!(progress(parent)?, pending);
        let answer = [0, 0, 0, 0, 1];
        command(&app, &mut s, 33, parent, &answer)?;
        let chosen = progress(parent)?;
        assert_eq!(chosen.completed, 2);
        assert!(!chosen.claimed);
        assert!(command(&app, &mut s, 33, parent, &[0; 5]).is_err());
        assert_eq!(progress(parent)?, chosen);
        command(&app, &mut s, 33, parent, &answer)?;
        assert_eq!(progress(parent)?, chosen);
        let before = progress(expected)?;
        assert!(command(&app, &mut s, 31, expected, &[]).is_err());
        assert_eq!(progress(expected)?, before);

        if let Some(npc) = question.complete_npc {
            s.loc = visit(npc)?;
        }
        let claim = [255, 255, 1, 0, 255, 255];
        command(&app, &mut s, 34, parent, &claim)?;
        let saved = progress(parent)?;
        assert!(saved.claimed && saved.completed == 2);
        let assets = app.db.assets(role.id)?;
        let grown = app.db.get(role.id)?;
        let (mut resumed, town) = login(&app, 11, slot);
        let state = app.character_quests(&grown)?;
        let available = app.available_quests(&grown, &state, Some(&assets))?;
        assert!(town.contains(&quests::available(grown.level, &available)?));
        assert_eq!(
            available
                .into_iter()
                .filter(|id| branches.contains(id))
                .collect::<Vec<_>>(),
            [expected]
        );
        resumed.loc = visit(npc)?;
        assert!(command(&app, &mut resumed, 33, parent, &[0; 5]).is_err());
        assert_eq!(progress(parent)?, saved);
        resumed.loc = s.loc;
        command(&app, &mut resumed, 34, parent, &claim)?;
        assert_eq!(progress(parent)?, saved);
        assert_eq!(app.db.assets(role.id)?, assets);
        assert_eq!(app.db.get(role.id)?.experience, grown.experience);
        for &wrong in branches.iter().filter(|&&id| id != expected) {
            let before = progress(wrong)?;
            assert!(command(&app, &mut resumed, 31, wrong, &[]).is_err());
            assert_eq!(progress(wrong)?, before);
        }
        command(&app, &mut resumed, 31, expected, &[])?;
        assert!(progress(expected)?.accepted);
        eprintln!("Q{parent} 第二项重登后接取 Q{expected}");
    }
    Ok(())
}
