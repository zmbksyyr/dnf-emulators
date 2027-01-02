use super::*;

impl ItemCatalog {
    pub(super) fn merge_runes(
        &mut self,
        archive: &mut Archive,
        jobs: &Arc<Jobs>,
        configured: &BTreeSet<u32>,
    ) -> Result<()> {
        let mut entries: BTreeMap<String, Vec<u32>> = BTreeMap::new();
        for (&id, path) in archive.shared_list("list/stackable.lst")?.iter() {
            let Ok(id) = u32::try_from(id) else {
                continue;
            };
            let path = resource_path("stackable", path);
            if path.starts_with("stackable/rune/")
                && !configured.contains(&id)
                && !self.0.contains_key(&id)
            {
                entries.entry(path).or_default().push(id);
            }
        }
        archive.visit_paths(entries.keys(), |_, path, tokens| {
            for &id in &entries[path] {
                if let Some(rune) = rune_definition(id, &tokens, jobs) {
                    self.0.insert(id, rune);
                }
            }
            Ok(())
        })
    }

    pub(super) fn merge_guardian_gems(
        &mut self,
        archive: &mut Archive,
        configured: &BTreeSet<u32>,
    ) -> Result<()> {
        let paths = archive.members_in("stackable/flaggem", ".stk")?;
        archive.visit_tokens(&paths, |path, tokens| {
            if let Some(id) = member_id(path, ".stk")
                && !configured.contains(&id)
                && !self.0.contains_key(&id)
                && let Some(gem) = guardian_gem(id, tokens)
            {
                self.0.insert(id, gem);
            }
            Ok(())
        })
    }

}

fn gem_fields(tokens: &[Token]) -> Option<HashMap<String, &[Token]>> {
    let mut fields = HashMap::new();
    for (tag, values) in sections(tokens) {
        let tag = tag.to_ascii_lowercase();
        let unique = match tag.as_str() {
            "[expiration date]" => return None,
            "[usable period]" | "[daily delete item]" | "[weekly delete item]"
            | "[monthly delete]" | "[fatiguetime monthly delete]" => {
                if !permanent_period(Some(values)) {
                    return None;
                }
                true
            }
            "[stack limit]" | "[usable job]" | "[usable first growtype]"
            | "[minimum level]" | "[stackable type]" | "[rune option]" => true,
            _ => false,
        };
        if fields.insert(tag, values).is_some() && unique {
            return None;
        }
    }
    Some(fields)
}

fn guardian_gem(id: u32, tokens: &[Token]) -> Option<ItemDefinition> {
    let fields = gem_fields(tokens)?;
    let field = |key| fields.get(key).copied().unwrap_or_default();
    if text(field("[stackable type]").first(), 6)? != "[flag gem]"
        || integer(field("[stackable type]").get(1))? != 0
    {
        return None;
    }
    let [limit] = field("[stack limit]") else { return None };
    let max_stack = u32::try_from(integer(Some(limit))?).ok()?;
    if max_stack == 0 {
        return None;
    }
    Some(ItemDefinition {
        template: id,
        name: format!("守护珠 {id}"),
        max_stack,
        epic_period_days: None,
        equipment_slot: None,
        fame: 0,
        enhancement_fame_rarity: None,
        enhancement_grade: None,
        reinforcement_discount: None,
        kill_experience_bp: 0,
        amplification_discount: None,
        reinforcement_blocked: false,
        forging_blocked: false,
        reinforcement_ticket: None,
        amplification_ticket: None,
        forging_ticket: None,
        dimensional_book: None,
        amplification_protection: None,
        enchant_bead: None,
        enchant_blocked: false,
        inheritance_rarity: None,
        socket_colors: Vec::new(),
        avatar_drill_required: false,
        socket_material: None,
        dimensional_blocked: false,
        dimensional_role_levels: None,
        minimum_level: u8::try_from(integer(field("[minimum level]").first())?).ok()?,
        consumable: false,
        use_recipe: None,
        buy_price: None,
        sell_price: None,
        equipment_sale: None,
        client_material: Some(id),
        bag_page: None,
        personal_warehouse_blocked: false,
        account_warehouse_allowed: false,
        free_transfer: false,
        mail_equipment: false,
        system_mail_single_gift: false,
        discard_blocked: true,
        warehouse_ticket: None,
        golden_weapon_quality_box: false,
        level_up_ticket_maximum: None,
        client_equipment: None,
        custom_options: None,
        rune_color: None,
        guardian_gem: true,
        bind_on_equip: false,
        charm: false,
        avatar_requires_source: false,
        repair: None,
        jade: None,
        wear_job: None,
        wear_grow: None,
        pvf_wear: None,
    })
}

fn rune_definition(id: u32, tokens: &[Token], jobs: &Arc<Jobs>) -> Option<ItemDefinition> {
    let fields = gem_fields(tokens)?;
    let field = |tag| fields.get(tag).copied().unwrap_or_default();
    if text(field("[stackable type]").first(), 6)? != "[rune]"
        || integer(field("[stackable type]").get(1))? != 0
    {
        return None;
    }
    let color = match text(field("[rune option]").first(), 6)?
        .to_ascii_lowercase()
        .as_str()
    {
        "terracotta" => 1,
        "circlemage" => 2,
        "guardians" => 3,
        "antiquitylibrary" => 4,
        "secondpact" => 5,
        _ => return None,
    };
    let max_stack = match fields.get("[stack limit]").copied() {
        None => 1,
        Some([value]) => u32::try_from(integer(Some(value))?).ok().filter(|&n| n > 0)?,
        _ => return None,
    };
    let declared_jobs = field("[usable job]");
    let mut allowed_jobs = Vec::new();
    for token in declared_jobs {
        let job = text(Some(token), 6)?.to_ascii_lowercase();
        if job == "[all]" {
            if declared_jobs.len() != 1 {
                return None;
            }
        } else {
            allowed_jobs.push(*jobs.labels.get(&job)?);
        }
    }
    let grows = field("[usable first growtype]")
        .iter()
        .map(|token| u8::try_from(integer(Some(token))?).ok())
        .collect::<Option<Vec<_>>>()?;
    let name = field("[name]")
        .first()
        .and_then(|v| v.text.as_deref())
        .filter(|name| !name.is_empty() && !name.starts_with('<'))
        .map_or_else(|| format!("符文 {id}"), str::to_owned);
    Some(ItemDefinition {
        template: id,
        name,
        max_stack,
        epic_period_days: None,
        equipment_slot: None,
        fame: 0,
        enhancement_fame_rarity: None,
        enhancement_grade: None,
        reinforcement_discount: None,
        kill_experience_bp: 0,
        amplification_discount: None,
        reinforcement_blocked: false,
        forging_blocked: false,
        reinforcement_ticket: None,
        amplification_ticket: None,
        forging_ticket: None,
        dimensional_book: None,
        amplification_protection: None,
        enchant_bead: None,
        enchant_blocked: false,
        inheritance_rarity: None,
        socket_colors: Vec::new(),
        avatar_drill_required: false,
        socket_material: None,
        dimensional_blocked: false,
        dimensional_role_levels: None,
        minimum_level: u8::try_from(integer(field("[minimum level]").first())?).ok()?,
        consumable: false,
        use_recipe: None,
        buy_price: None,
        sell_price: None,
        equipment_sale: None,
        client_material: Some(id),
        bag_page: None,
        personal_warehouse_blocked: false,
        account_warehouse_allowed: false,
        free_transfer: false,
        mail_equipment: false,
        system_mail_single_gift: false,
        discard_blocked: true,
        warehouse_ticket: None,
        golden_weapon_quality_box: false,
        level_up_ticket_maximum: None,
        client_equipment: None,
        custom_options: None,
        rune_color: Some(color),
        guardian_gem: false,
        bind_on_equip: false,
        charm: false,
        avatar_requires_source: false,
        repair: None,
        jade: None,
        wear_job: None,
        wear_grow: None,
        pvf_wear: Some(Arc::new(WearRequirements {
            jobs: jobs.clone(),
            allowed_jobs: (!allowed_jobs.is_empty()).then_some(allowed_jobs),
            grows,
            skills: vec![],
            weapon_subtype: None,
            maximum_level: None,
            ordinary: false,
            pet_level: 0,
            fusion_part: None,
            magic_seal: false,
            unique_avatar_set: None,
        })),
    })
}

#[test]
fn permanent_runes_and_guardian_gems_reject_expiration_rules() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let jobs = Arc::new(Jobs::default());
    let gem = [tag("[stackable type]"), word("[flag gem]"), int(0)];
    let rune = [
        tag("[stackable type]"), word("[rune]"), int(0),
        tag("[rune option]"), word("Terracotta"),
    ];
    let common = [tag("[minimum level]"), int(1), tag("[stack limit]"), int(1)];
    let check = |extra: &[Token], expected| {
        let script = |base: &[Token]| [base, common.as_slice(), extra].concat();
        assert_eq!(guardian_gem(90001, &script(&gem)).is_some(), expected, "{extra:?}");
        assert_eq!(rune_definition(91002, &script(&rune), &jobs).is_some(), expected, "{extra:?}");
    };
    check(&[], true);
    check(&[tag("[expiration date]"), int(0)], false);
    for field in ["[usable period]", "[daily delete item]", "[weekly delete item]",
        "[monthly delete]", "[fatiguetime monthly delete]"] {
        check(&[tag(field), int(0)], true);
        check(&[tag(field), int(1)], false);
        check(&[tag(field), word("0")], false);
        check(&[tag(field), int(1), tag(field), int(0)], false);
    }
}

#[test]
fn rune_stack_limit_and_jobs_preserve_branch_level_and_color() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let jobs = Arc::new(Jobs {
        labels: HashMap::from([("[archer]".into(), 16)]),
        ..Default::default()
    });
    let parse = |extra: &[Token]| {
        let mut tokens = vec![
            tag("[stackable type]"), word("[rune]"), int(0),
            tag("[rune option]"), word("Guardians"),
            tag("[minimum level]"), int(95),
            tag("[usable first growtype]"), int(3),
        ];
        tokens.extend_from_slice(extra);
        rune_definition(810001, &tokens, &jobs)
    };
    let limited = parse(&[tag("[usable job]"), word("[Archer]")]).unwrap();
    assert_eq!(limited.max_stack, 1);
    assert!(limited.can_wear(95, 16, 3, |_| false));
    assert!(!limited.can_wear(95, 1, 3, |_| false));
    let all = parse(&[
        tag("[stack limit]"), int(20), tag("[usable job]"), word("[ALL]"),
    ]).unwrap();
    assert_eq!((all.max_stack, all.rune_color), (20, Some(3)));
    assert!(all.can_wear(95, 1, 3, |_| false));
    assert!(!all.can_wear(94, 1, 3, |_| false));
    assert!(!all.can_wear(95, 1, 2, |_| false));

    for invalid in [
        vec![tag("[stack limit]")],
        vec![tag("[stack limit]"), int(0)],
        vec![tag("[stack limit]"), int(-1)],
        vec![tag("[stack limit]"), word("2")],
        vec![tag("[stack limit]"), int(2), int(3)],
        vec![tag("[stack limit]"), int(2), tag("[Stack Limit]"), int(3)],
        vec![tag("[usable job]"), word("[unknown]")],
        vec![tag("[usable job]"), word("[all]"), word("[archer]")],
        vec![tag("[usable job]"), word("[archer]"), tag("[Usable Job]"), word("[all]")],
        vec![tag("[usable first growtype]"), int(1)],
    ] {
        assert!(parse(&invalid).is_none(), "{invalid:?}");
    }
}
