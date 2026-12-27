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

fn guardian_gem(id: u32, tokens: &[Token]) -> Option<ItemDefinition> {
    let fields: HashMap<_, _> = sections(tokens).collect();
    let field = |key| fields.get(key).copied().unwrap_or_default();
    if text(field("[stackable type]").first(), 6)? != "[flag gem]"
        || integer(field("[stackable type]").get(1))? != 0
        || [
            "[expiration date]",
            "[usable period]",
            "[daily delete item]",
        ]
        .into_iter()
        .any(|tag| !field(tag).is_empty())
    {
        return None;
    }
    let max_stack = u32::try_from(integer(field("[stack limit]").first())?).ok()?;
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
        discard_blocked: true,
        warehouse_ticket: None,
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
    let fields: HashMap<_, _> = sections(tokens)
        .map(|(tag, values)| (tag.to_ascii_lowercase(), values))
        .collect();
    let field = |tag| fields.get(tag).copied().unwrap_or_default();
    if text(field("[stackable type]").first(), 6)? != "[rune]"
        || integer(field("[stackable type]").get(1))? != 0
        || [
            "[expiration date]",
            "[usable period]",
            "[daily delete item]",
        ]
        .into_iter()
        .any(|tag| !field(tag).is_empty())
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
    let allowed_jobs = field("[usable job]")
        .iter()
        .map(|token| {
            jobs.labels
                .get(&text(Some(token), 6)?.to_ascii_lowercase())
                .copied()
        })
        .collect::<Option<Vec<_>>>()?;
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
        max_stack: 1,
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
        discard_blocked: true,
        warehouse_ticket: None,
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
        })),
    })
}
