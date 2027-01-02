use super::*;
use crate::items::{SYSTEM_MAIL_SINGLE_GIFTS, UseRecipe, UseScene};
mod gift_boxes;

impl ItemCatalog {
    // 任务只需要模板、页签和堆叠规则。登记奖励不会隐式授予开箱或使用能力。
    pub fn load_quests(&mut self, archive: &mut Archive) -> Result<(crate::quests::Catalog, Self)> {
        let (epic, mut rewards, guides) = crate::quests::item_templates(archive)?;
        let mut names = None;
        self.prepare_guided_items(archive, guides, &mut names)?;
        self.prepare_reward_items(archive, epic, &mut names, true)?;
        // 支线奖励先独立解析，等实际路线与 NPC 校验完成后再登记。
        rewards.retain(|id| !self.0.contains_key(id));
        let mut extra = Self::default();
        extra.prepare_reward_items(archive, rewards, &mut names, true)?;
        let quests = crate::quests::Catalog::load_with_rewards(archive, self, &extra)?;
        Ok((quests, extra))
    }

    pub fn register_quest_rewards(&mut self, quests: &crate::quests::Catalog, mut extra: Self) -> Result<()> {
        for (_, quest) in quests.definitions().filter(|(_, quest)| !quest.epic) {
            for item in quest.fixed_rewards() {
                if let Some(definition) = extra.0.remove(&item.template) {
                    let period = definition.epic_period_days;
                    let registered = self.0.entry(item.template).or_insert(definition);
                    ensure!(registered.epic_period_days == period,
                        "任务奖励 {} 与已有物品的有效期冲突", item.template);
                }
            }
        }
        Ok(())
    }

    /// 仅登记已确认的系统单件选择礼盒。每次原生装配重新核对脚本，不依赖装备缓存。
    pub fn register_system_mail_gifts(&mut self, archive: &mut Archive) -> Result<()> {
        for id in SYSTEM_MAIL_SINGLE_GIFTS {
            if let Some(item) = self.0.get_mut(&id) {
                item.system_mail_single_gift = false;
            }
        }
        let entries = archive.shared_list("list/stackable.lst")?;
        let mut confirmed = BTreeSet::new();
        for id in SYSTEM_MAIL_SINGLE_GIFTS {
            let Some(path) = entries.get(&(id as i32)) else { continue };
            let path = resource_path("stackable", path);
            if archive.contains(&path)? && single_mail_gift_definition(&archive.read_tokens(&path)?) {
                confirmed.insert(id);
            }
        }
        let mut parsed = Self::default();
        parsed.prepare_reward_items(archive, confirmed, &mut None, false)?;
        for (id, mut definition) in parsed.0 {
            if !definition.system_mail_single_gift_shape(1) { continue; }
            // 新登记的礼盒只提供静态入包定义，不产生商店买卖入口。
            definition.buy_price = None;
            definition.sell_price = None;
            let item = self.0.entry(id).or_insert(definition);
            if item.template == id && item.system_mail_single_gift_shape(1) {
                item.system_mail_single_gift = true;
            }
        }
        Ok(())
    }

    pub(crate) fn prepare_reward_items(
        &mut self,
        archive: &mut Archive,
        ids: BTreeSet<u32>,
        names: &mut Option<HashMap<String, String>>,
        quest_reward: bool,
    ) -> Result<()> {
        self.prepare_quest_items(archive, ids, names, quest_reward, false)
    }

    pub(crate) fn prepare_guided_items(
        &mut self, archive: &mut Archive, ids: BTreeSet<u32>, names: &mut Option<HashMap<String, String>>,
    ) -> Result<()> {
        self.prepare_quest_items(archive, ids, names, true, true)
    }

    fn prepare_quest_items(
        &mut self, archive: &mut Archive, ids: BTreeSet<u32>, names: &mut Option<HashMap<String, String>>,
        quest_reward: bool, guided: bool,
    ) -> Result<()> {
        if ids.iter().all(|id| self.0.contains_key(id)) {
            return Ok(());
        }
        let entries = archive.shared_list("list/stackable.lst")?;
        let names = names.get_or_insert_with(|| {
            archive.read_text("string/stackable.chn.str").unwrap_or_default().lines()
                .filter_map(|line| line.split_once('>'))
                .map(|(key, name)| (key.to_owned(), name.to_owned())).collect()
        });
        let names = &*names;
        for id in ids {
            if self.0.contains_key(&id) { continue; }
            let Some(path) = entries.get(&(id as i32)) else { continue };
            let path = resource_path("stackable", path);
            if !archive.contains(&path)? { continue; }
            let tokens = archive.read_tokens(&path)?;
            let label = |key: &str| names.get(key).map(String::as_str);
            let recipe = guided.then(|| guided_element_recipe(id, &tokens)).flatten();
            if guided && recipe.is_none() { continue; }
            if let Some(item) = stackable_definition_with_recipe(id, &tokens, label, None, false, true, None, quest_reward, recipe, false) {
                self.0.insert(id, item);
            }
        }
        Ok(())
    }

    /// 只补登记原生收集箱宝珠，缺少堆叠声明时沿用标准库存解析。
    pub fn prepare_collection_box_items(
        &mut self,
        archive: &mut Archive,
        boxes: &crate::collection_box::Catalog,
    ) -> Result<usize> {
        let mapped: BTreeSet<_> = self.0.values()
            .filter_map(|item| item.client_material.or(item.client_equipment.map(|gear| gear.template)))
            .collect();
        let missing: BTreeSet<_> = boxes.indexes().iter()
            .filter_map(|&index| boxes.slots(index))
            .flatten()
            .filter_map(|slot| slot.template())
            .filter(|&id| {
                !self.0.contains_key(&id) && !mapped.contains(&id)
                    && boxes.item_rule(id).is_some_and(|rule| {
                        matches!(rule.kind, crate::collection_box::ItemKind::Bead { .. })
                    })
            })
            .collect();
        if missing.is_empty() {
            return Ok(0);
        }
        // 复用已有奖励道具的库存定义解析。这里不解析、授予附魔或其他使用能力。
        let mut parsed = Self::default();
        parsed.prepare_reward_items(archive, missing, &mut None, false)?;
        let mut added = 0;
        for &index in boxes.indexes() {
            for (position, slot) in boxes.slots(index).unwrap_or_default().iter().enumerate() {
                let Some(id) = slot.template() else { continue };
                if boxes.storage_definition(index, u16::try_from(position)?, &parsed).is_some()
                    && let Some(mut item) = parsed.0.remove(&id)
                {
                    // 补齐库存模板不会为原本未登记的物品增加商店价格。
                    item.buy_price = None;
                    item.sell_price = None;
                    self.0.insert(id, item);
                    added += 1;
                }
            }
        }
        Ok(added)
    }

    pub(super) fn merge_stackables(
        &mut self,
        archive: &mut Archive,
        configured: &BTreeSet<u32>,
        jobs: &Jobs,
        fame: &FameTables,
    ) -> Result<()> {
        let dimensional = dimensional::registrations(archive)?;
        let stackables = archive.shared_list("list/stackable.lst")?;
        let mut entries = HashMap::<String, Vec<u32>>::with_capacity(stackables.len());
        for (&id, path) in stackables.iter() {
            let Ok(id) = u32::try_from(id) else { continue };
            if id > 1 && !configured.contains(&id) && !self.0.contains_key(&id) {
                entries.entry(resource_path("stackable", path)).or_default().push(id);
            }
        }
        let names = archive
            .read_text("string/stackable.chn.str")
            .unwrap_or_default();
        let names: HashMap<_, _> = names
            .lines()
            .filter_map(|line| line.split_once('>'))
            .collect();
        let mut beads = Vec::new();
        let mut cards = BTreeMap::new();
        archive.visit_paths(entries.keys(), |_, path, script| {
            let tokens = script.as_slice();
            let ids = &entries[path];
            let mut ticket = false;
            let mut quest = false;
            let mut golden_weapon = false;
            let mut recovery = false;
            let mut clear_boost = false;
            let mut level_up = false;
            let mut legacy_acquisition = false;
            let mut enchant_table = false;
            let mut device = None;
            let mut protection = false;
            let mut bead = false;
            let mut reinforcement = None;
            let mut amplification = None;
            let mut forging = None;
            // Classify once, before running the stricter parsers for matching scripts.
            for (i, token) in tokens.iter().enumerate() {
                let Some(tag) = token.text.as_deref() else { continue };
                match (token.kind, tag) {
                    (3, "[exp bonus rate]") => clear_boost = true,
                    (3, "[stackable type]") => {
                        let fields = &tokens[i + 1..];
                        quest |= text(fields.first(), 6) == Some("[quest]");
                        golden_weapon |= text(fields.first(), 6) == Some("[gold kaleido]");
                        recovery = recovery_candidate(path, fields);
                        legacy_acquisition |= matches!(fields, [kind, mode, rest @ ..]
                            if text(Some(kind), 6) == Some("[upgradable legacy]")
                                && integer(Some(mode)) == Some(1)
                                && rest.first().is_none_or(|next| next.kind == 3));
                    }
                    (3, "[equipment reinforcement ticket]") => reinforcement = Some(tag),
                    (3, "[equipment amplify reinforcement ticket]") => amplification = Some(tag),
                    (3, "[equipment separate reinforcement ticket]") => forging = Some(tag),
                    (3, "[enchant table]") => enchant_table = true,
                    (6, "[upgrade cargo]") => ticket = true,
                    (6, "[level up ticket]") => level_up = true,
                    (6, "[amplify protect equipment]") => protection = true,
                    (6, "[enchant waste]") => bead = true,
                    (6, "[add equipment socket]") if device.is_none() => device = Some(sockets::Kind::Equipment),
                    (6, "[add avatar socket]") if device.is_none() => device = Some(sockets::Kind::Avatar),
                    (6, "[avatar emblem]") if device.is_none() => device = Some(sockets::Kind::Emblem),
                    _ => (),
                }
            }
            let fixed = |tag, max| fixed_enhancement_ticket(tokens, jobs, tag, max);
            let reinforcement = reinforcement.and_then(|tag| fixed(tag, 13));
            let amplification = amplification.and_then(|tag| fixed(tag, 13));
            let forging = forging.and_then(|tag| fixed(tag, 8));
            let protection = protection.then(|| dimensional::protection(tokens, jobs)).flatten();
            let bead = bead.then(|| enchant::bead(tokens, jobs)).flatten();
            let socket_material = device.and_then(|kind| sockets::material(tokens, jobs, kind));
            if enchant_table && let Some(slots) = enchant::card_slots(tokens) {
                cards.insert(path.to_owned(), (slots, enchant::base_fame(tokens, fame.get("enchant"))));
            }
            let enhancement = reinforcement.is_some() || amplification.is_some() || forging.is_some();
            if !ticket && !enhancement && protection.is_none() && bead.is_none() && socket_material.is_none()
                && !quest && !golden_weapon && !legacy_acquisition && !path.starts_with("stackable/material/")
                && !recovery && !clear_boost && !level_up
                && !ids.iter().any(|&id| dimensional.contains_key(&id) || crate::items::shared_material_slot(id).is_some())
            {
                return Ok(());
            }
            for &id in ids {
                let book = dimensional.get(&id).and_then(|entry| dimensional::book(tokens, jobs, *entry));
                if let Some(mut item) = stackable_definition(
                    id,
                    tokens,
                    |key| names.get(key).copied(),
                    ticket.then_some(jobs),
                    enhancement,
                    book.is_some()
                        || bead.is_some()
                        || socket_material.is_some()
                        || legacy_acquisition,
                    recovery.then_some(path),
                    false,
                ) {
                    item.reinforcement_ticket = reinforcement.clone().map(Box::new);
                    item.amplification_ticket = amplification.clone().map(Box::new);
                    item.forging_ticket = forging.clone().map(Box::new);
                    item.dimensional_book = book.map(Box::new);
                    item.socket_material = socket_material.clone().map(Box::new);
                    if matches!(item.bag_page, Some(BagPage::Emblems)) {
                        item.fame = sockets::emblem_fame(tokens, fame);
                    }
                    if protection.is_some() {
                        item.buy_price = None;
                        item.amplification_protection = protection.clone().map(Box::new);
                    }
                    if crate::items::shared_material_slot(id).is_some() {
                        item.bag_page = Some(BagPage::Materials);
                    }
                    if let Some(bead) = &bead {
                        item.buy_price = None;
                        beads.push((item, bead.clone()));
                    } else {
                        self.0.insert(id, item);
                    }
                }
            }
            Ok(())
        })?;
        let needed = beads.iter().filter_map(|(_, bead)| {
            stackables.get(&(bead.card as i32)).map(|path| resource_path("stackable", path))
        }).filter(|path| !entries.contains_key(path)).collect::<BTreeSet<_>>().into_iter().collect::<Vec<_>>();
        archive.visit_tokens(&needed, |path, tokens| {
            if let Some(slots) = enchant::card_slots(tokens) {
                cards.insert(path.to_owned(), (slots, enchant::base_fame(tokens, fame.get("enchant"))));
            }
            Ok(())
        })?;
        self.1 = stackables.iter().filter_map(|(&id, path)| {
            let (_, value) = cards.get(&resource_path("stackable", path))?;
            (*value != 0).then_some((u32::try_from(id).ok()?, *value))
        }).collect();
        for (mut item, mut bead) in beads {
            if let Some((slots, _)) = stackables.get(&(bead.card as i32)).and_then(|path| cards.get(&resource_path("stackable", path))) {
                bead.slots = slots.clone();
                item.enchant_bead = Some(Box::new(bead));
                self.0.insert(item.template, item);
            }
        }
        Ok(())
    }

    pub(crate) fn prepare_drop_materials(
        &mut self,
        archive: &mut Archive,
        paths: &BTreeMap<u32, String>,
    ) -> Result<()> {
        self.prepare_drop_materials_with_names(archive, paths, &mut None)
    }

    pub(crate) fn prepare_drop_materials_with_names(
        &mut self,
        archive: &mut Archive,
        paths: &BTreeMap<u32, String>,
        source: &mut Option<String>,
    ) -> Result<()> {
        if paths.keys().all(|id| self.0.contains_key(id)) {
            return Ok(());
        }
        // Borrow the decoded text only for this batch. A failed read can be retried.
        if source.is_none() {
            *source = archive.read_text("string/stackable.chn.str").ok();
        }
        let names: HashMap<_, _> = source.as_deref().unwrap_or_default()
            .lines()
            .filter_map(|line| line.split_once('>'))
            .collect();
        for (&id, path) in paths {
            if !self.0.contains_key(&id) {
                let tokens = archive.read_tokens(path)?;
                if let Some(item) = stackable_definition(id, &tokens, |key| names.get(key).copied(), None, false, false, None, false) {
                    self.0.insert(id, item);
                }
            }
        }
        Ok(())
    }
}

fn single_mail_gift_definition(tokens: &[Token]) -> bool {
    let field = |key: &str| {
        let mut rows = sections(tokens).filter(|(tag, _)| tag.eq_ignore_ascii_case(key));
        let (_, values) = rows.next()?;
        rows.next().is_none().then_some(values)
    };
    let scalar = |key| match field(key)? {
        [value] => integer(Some(value)),
        _ => None,
    };
    matches!(field("[stackable type]"), Some([kind, mode])
        if text(Some(kind), 6) == Some("[booster selection]") && integer(Some(mode)) == Some(0))
        && matches!(field("[attach type]"), Some([mode]) if text(Some(mode), 6) == Some("[trade]"))
        && scalar("[stack limit]") == Some(1)
        && scalar("[rarity]") == Some(4)
        && scalar("[grade]") == Some(1)
        && scalar("[minimum level]") == Some(1)
        && !sections(tokens).any(|(tag, _)| matches!(tag.to_ascii_lowercase().as_str(),
            "[expiration date]" | "[usable period]" | "[daily delete item]" | "[weekly delete item]"
            | "[monthly delete]" | "[fatiguetime monthly delete]" | "[able expire by em]"
            | "[stack in account inventory]" | "[stack in account common item inventory]"
        ))
}

#[test]
fn system_mail_single_gift_requires_exact_permanent_native_selection_box() {
    let tag = |key: &str| Token { kind: 3, value: 0, text: Some(key.into()) };
    let word = |key: &str| Token { kind: 6, value: 0, text: Some(key.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let valid = vec![
        tag("[stackable type]"), word("[booster selection]"), int(0),
        tag("[stack limit]"), int(1), tag("[rarity]"), int(4),
        tag("[grade]"), int(1), tag("[minimum level]"), int(1),
        tag("[attach type]"), word("[trade]"),
    ];
    assert!(single_mail_gift_definition(&valid));
    for extra in [
        vec![tag("[stack limit]"), int(1)],
        vec![tag("[Stack Limit]"), int(1)],
        vec![tag("[attach type]"), word("[free]")],
        vec![tag("[Attach TYPE]"), word("[trade]")],
        vec![tag("[usable period]"), int(1)],
        vec![tag("[Usable Period]"), int(0)],
        vec![tag("[weekly delete item]"), int(6)],
        vec![tag("[Weekly Delete Item]"), int(0)],
    ] {
        let mut invalid = valid.clone();
        invalid.extend(extra);
        assert!(!single_mail_gift_definition(&invalid));
    }
    let mut item = stackable_definition(
        SYSTEM_MAIL_SINGLE_GIFTS[0], &valid, |_| None, None, false, true, None, false,
    ).unwrap();
    assert!(!item.system_mail_stack(1));
    assert!(item.system_mail_single_gift_shape(1));
    item.system_mail_single_gift = true;
    assert!(item.system_mail_stack(1));
    assert!(!item.system_mail_stack(0));
    assert!(!item.system_mail_stack(2));
    assert!(!item.transferable_stack());
    assert!(item.use_recipe.is_none());
    assert!(ItemCatalog::parse(br#"[{"template":10326646,"name":"Gift","max_stack":1,
        "client_material":10326646,"bag_page":"consumables","system_mail_single_gift":true}]"#).is_err());
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原生资源"]
fn native_system_mail_single_gift_registration_rechecks_existing_definitions() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut catalog = ItemCatalog::default();
    for _ in 0..2 {
        catalog.register_system_mail_gifts(&mut archive)?;
        for id in SYSTEM_MAIL_SINGLE_GIFTS {
            let item = catalog.get(id)?;
            assert!(item.system_mail_single_gift_shape(1) && item.system_mail_stack(1));
            assert!(!item.system_mail_stack(2) && !item.mailable_equipment() && !item.transferable_stack());
            assert!(item.buy_price.is_none() && item.sell_price.is_none());
        }
    }
    let id = SYSTEM_MAIL_SINGLE_GIFTS[0];
    catalog.0.get_mut(&id).unwrap().bag_page = Some(BagPage::Materials);
    catalog.register_system_mail_gifts(&mut archive)?;
    assert!(!catalog.get(id)?.system_mail_single_gift);
    assert!(!catalog.get(id)?.system_mail_stack(1));
    catalog.0.get_mut(&id).unwrap().bag_page = Some(BagPage::Consumables);
    catalog.register_system_mail_gifts(&mut archive)?;
    assert!(catalog.get(id)?.system_mail_stack(1));
    Ok(())
}

fn fixed_enhancement_ticket(
    tokens: &[Token], jobs: &Jobs, effect: &str, maximum: u8,
) -> Option<FixedEnhancementTicket> {
    let mut fields = HashMap::new();
    for (tag, values) in sections(tokens) {
        match tag {
            "[minimum level]" | "[maximum level]" | "[check usable itemlevel]"
            | "[usable job]" | "[action usable place]" => {
                if fields.insert(tag, values).is_some() { return None; }
            }
            tag if tag == effect => {
                if fields.insert(tag, values).is_some() { return None; }
            }
            "[name]" | "[name2]" | "[explain]" | "[explain detail]" | "[flavor text]"
            | "[grade]" | "[rarity]" | "[attach type]" | "[price]" | "[value]" | "[icon]"
            | "[stackable type]" | "[move wav]" | "[stack limit]" | "[weight]" | "[field image]"
            | "[/usable job]" | "[/action usable place]" | "[item category]" | "[/item category]"
            | "[icon marks]" | "[/icon marks]" | "[hide booster info]"
            | "[need material]" | "[/need material]" | "[usable period]" => (),
            _ => return None,
        }
    }
    let [level, chance, mode, sentinel] = *fields.get(effect)? else {
        return None;
    };
    let level = u8::try_from(integer(Some(level))?).ok()?;
    let success_chance = u8::try_from(integer(Some(chance))?).ok()?;
    if !(1..=maximum).contains(&level) || !(1..=100).contains(&success_chance)
        || text(Some(mode), 6) != Some("fixed") || integer(Some(sentinel)) != Some(-1)
    {
        return None;
    }
    let mut allowed = Vec::new();
    for token in fields.get("[usable job]").copied().unwrap_or_default() {
        let label = text(Some(token), 6)?.to_ascii_lowercase();
        if label == "[all]" { allowed.clear(); break; }
        allowed.push(*jobs.labels.get(&label)?);
    }
    if let Some(places) = fields.get("[action usable place]")
        && !places.iter().any(|place| matches!(text(Some(place), 6), Some("[village]" | "[all]")))
    {
        return None;
    }
    let minimum = match fields.get("[minimum level]") {
        None => 0,
        Some([min]) => u8::try_from(integer(Some(min))?).ok()?,
        _ => return None,
    };
    let role_maximum = match fields.get("[maximum level]") {
        None => None,
        Some([max]) => {
            let max = u8::try_from(integer(Some(max))?).ok()?;
            if max < minimum { return None; }
            Some(max)
        }
        _ => return None,
    };
    let equipment_levels = match fields.get("[check usable itemlevel]") {
        None => None,
        Some([min, max]) => {
            let min = u8::try_from(integer(Some(min))?).ok()?;
            let max = u8::try_from(integer(Some(max))?).ok()?;
            if min > max { return None; }
            Some([min, max])
        }
        _ => return None,
    };
    Some(FixedEnhancementTicket { target_level: level, success_chance, role_maximum, equipment_levels, jobs: allowed })
}

fn recovery_candidate(path: &str, fields: &[Token]) -> bool {
    let [kind, mode, rest @ ..] = fields else { return false };
    if rest.first().is_some_and(|next| next.kind != 3) {
        return false;
    }
    if text(Some(kind), 6) == Some("[expert town potion]") {
        return path == "stackable/cash/chn_490711260.stk" && integer(Some(mode)) == Some(0);
    }
    if text(Some(kind), 6) != Some("[waste]") { return false; }
    match integer(Some(mode)) {
        Some(4) => true,
        Some(5) => matches!(path, "stackable/food_strawberry.stk" | "stackable/plant_lamihwaleaf.stk"),
        _ => false,
    }
}

// 该城镇药剂的客户端使用效果已有对应消费回执。保留原生限制，不识别其他同标签动作。
fn town_potion_recipe(id: u32, tokens: &[Token]) -> Option<UseRecipe> {
    if id != 490711260 { return None; }
    let mut fields = HashMap::new();
    for (tag, values) in sections(tokens) {
        match tag {
            "[name]" | "[name2]" | "[explain]" | "[explain detail]" | "[flavor text]"
            | "[grade]" | "[rarity]" | "[icon]" | "[icon marks]" | "[/icon marks]"
            | "[field image]" | "[move wav]" | "[use wav]" | "[weight]" => continue,
            "[stackable type]" | "[usable job]" | "[/usable job]" | "[attach type]"
            | "[minimum level]" | "[maximum level]" | "[stack limit]" | "[cool time]"
            | "[cooltime group]" | "[cooltime maintenance]" | "[action usable place]"
            | "[/action usable place]" | "[cerashop detail info template]" => {
                if fields.insert(tag, values).is_some() { return None; }
            }
            _ => return None,
        }
    }
    let field = |key| fields.get(key).copied().unwrap_or_default();
    let number = |key| match field(key) { [value] => integer(Some(value)), _ => None };
    if !matches!(field("[stackable type]"), [kind, mode]
        if text(Some(kind), 6) == Some("[expert town potion]") && integer(Some(mode)) == Some(0))
        || !matches!(field("[usable job]"), [job] if text(Some(job), 6) == Some("[all]"))
        || fields.get("[/usable job]").is_none_or(|values| !values.is_empty())
        || !matches!(field("[attach type]"), [kind] if text(Some(kind), 6) == Some("[account]"))
        || !matches!(field("[cooltime maintenance]"), [a, b, c]
            if [a, b, c].iter().all(|v| integer(Some(v)) == Some(1)))
        || !matches!(field("[action usable place]"), [town, room, assault]
            if text(Some(town), 6) == Some("[village]") && text(Some(room), 6) == Some("[seria room]")
                && text(Some(assault), 6) == Some("[dont use assult]"))
        || fields.get("[/action usable place]").is_none_or(|values| !values.is_empty())
        || number("[cooltime group]")? != 490711260
        || number("[cerashop detail info template]")? != 3
    { return None; }
    let minimum = u8::try_from(number("[minimum level]")?).ok()?;
    let maximum_level = match fields.get("[maximum level]") {
        None => None,
        Some(_) => Some(u8::try_from(number("[maximum level]")?).ok()?),
    };
    if minimum == 0 || maximum_level.is_some_and(|max| max < minimum) { return None; }
    if fields.contains_key("[stack limit]") && number("[stack limit]")? <= 0 { return None; }
    // 此已知药水的原生脚本未列冷却时长，沿用已核对的一秒行为。明确声明的整数秒以原生值为准。
    let millis = if fields.contains_key("[cool time]") { u32::try_from(number("[cool time]")?).ok()? } else { 1000 };
    if millis == 0 || millis % 1000 != 0 { return None; }
    Some(UseRecipe {
        maximum_level, clear_boost: None, reward: None,
        cooldown_group: 490711260, cooldown_seconds: millis / 1000, scene: UseScene::Town,
    })
}

// 标准药剂保留原有表现和交易字段。其他目录仅接受已识别的普通恢复品字段。
fn plain_recovery(path: &str, tokens: &[Token]) -> bool {
    let standard = path.starts_with("stackable/ptn_hp") || path.starts_with("stackable/ptn_mp");
    let mut seen = HashSet::new();
    for (tag, values) in sections(tokens) {
        match tag {
            "[name]" | "[name2]" | "[explain]" | "[explain detail]" | "[flavor text]"
            | "[grade]" | "[rarity]" | "[icon]" | "[icon marks]" | "[/icon marks]"
            | "[field image]" | "[move wav]" | "[use wav]" | "[weight]" | "[item group name]"
            | "[item category]" | "[/item category]" | "[/usable job]" => continue,
            "[stackable type]" | "[usable job]" | "[cool time]" | "[cooltime group]"
            | "[hp recovery]" | "[mp recovery]" | "[minimum level]" | "[maximum level]"
            | "[attach type]" | "[price]" | "[value]" => (),
            "[stack limit]" if matches!(values, [v] if integer(Some(v)).is_some_and(|n| n > 0)) => (),
            "[usable period]" if matches!(values, [v] if integer(Some(v)) == Some(0)) => (),
            "[stack limit]" | "[usable period]" | "[exp bonus rate]" | "[stat change duration]"
            | "[etc action]" | "[check usable itemlevel]" | "[usable growtype]" | "[useable growtype]"
            | "[disable special channel]" | "[equipment reinforcement ticket]"
            | "[equipment amplify reinforcement ticket]" | "[equipment separate reinforcement ticket]" => return false,
            _ if standard => continue,
            _ => return false,
        }
        if !seen.insert(tag) { return false; }
    }
    true
}

fn recovery_recipe(fields: &HashMap<&str, &[Token]>) -> Option<UseRecipe> {
    let [job] = *fields.get("[usable job]")? else {
        return None;
    };
    let [group] = *fields.get("[cooltime group]")? else {
        return None;
    };
    let [delay] = *fields.get("[cool time]")? else {
        return None;
    };
    let cooldown_group = u32::try_from(integer(Some(group))?).ok()?;
    let millis = u32::try_from(integer(Some(delay))?).ok()?;
    let effect = match cooldown_group {
        0 if !fields.contains_key("[mp recovery]") => "[hp recovery]",
        1 if !fields.contains_key("[hp recovery]") => "[mp recovery]",
        _ => return None,
    };
    let [operation, amount, cadence, target] = *fields.get(effect)? else {
        return None;
    };
    if text(Some(job), 6)? != "[all]"
        || text(Some(operation), 6)? != "+"
        || integer(Some(amount))? <= 0
        || integer(Some(cadence))? != 1000
        || text(Some(target), 6)? != "myself"
        || millis == 0
        || millis % 1000 != 0
        || fields.contains_key("[action usable place]")
        || fields.contains_key("[action type]")
        || fields.contains_key("[total usable count]")
    {
        return None;
    }
    let minimum = match fields.get("[minimum level]").copied() {
        None => 0,
        Some([level]) => u8::try_from(integer(Some(level))?).ok()?,
        _ => return None,
    };
    let maximum_level = match fields.get("[maximum level]").copied() {
        None => None,
        Some([level]) => Some(u8::try_from(integer(Some(level))?).ok()?),
        _ => return None,
    };
    if maximum_level.is_some_and(|max| max == 0 || max < minimum) { return None; }
    Some(UseRecipe {
        clear_boost: None,
        maximum_level,
        reward: None,
        cooldown_group,
        cooldown_seconds: millis / 1000,
        scene: UseScene::Either,
    })
}

// Only the single native elemental action used by the consumable guide is understood.
fn guided_element_recipe(id: u32, tokens: &[Token]) -> Option<UseRecipe> {
    let mut fields = HashMap::new();
    for (tag, values) in sections(tokens) {
        match tag {
            "[name]" | "[explain]" | "[flavor text]" | "[grade]" | "[rarity]"
            | "[weight]" | "[icon]" | "[field image]" | "[move wav]" | "[item group name]"
            | "[price]" | "[value]" | "[usable job]" | "[/usable job]" | "[attach type]"
            | "[minimum level]" | "[stack limit]" | "[stackable type]" | "[cool time]"
            | "[cooltime group]" | "[element attack posion]" => (),
            _ => return None,
        }
        if fields.insert(tag, values).is_some() { return None; }
    }
    let field = |tag| fields.get(tag).copied().unwrap_or_default();
    let [kind, mode] = field("[stackable type]") else { return None };
    let mode = integer(Some(mode))?;
    if text(Some(kind), 6)? != "[waste]" || !matches!(mode, 1 | 4 | 5)
        || !matches!(field("[usable job]"), [job] if text(Some(job), 6) == Some("[all]"))
        || !fields.contains_key("[/usable job]") || !field("[/usable job]").is_empty()
        || !matches!(field("[attach type]"), [attach] if matches!(text(Some(attach), 6), Some("[free]" | "[trade]" | "[trade delete]")))
    {
        return None;
    }
    let scalar = |tag| match field(tag) {
        [value] => u32::try_from(integer(Some(value))?).ok(),
        _ => None,
    };
    if fields.contains_key("[minimum level]") && !scalar("[minimum level]").is_some_and(|v| v <= 255)
        || fields.contains_key("[stack limit]") && !scalar("[stack limit]").is_some_and(|v| v > 0) {
        return None;
    }
    let [element, initial, duration, target, range, tail] = field("[element attack posion]") else {
        return None;
    };
    if !matches!(text(Some(element), 6), Some("fire" | "water" | "dark" | "light"))
        || integer(Some(initial)) != Some(0) || integer(Some(tail)) != Some(0)
        || !integer(Some(duration)).is_some_and(|v| v > 0)
        || !matches!((text(Some(target), 6), integer(Some(range))), (Some("myself"), Some(0)) | (Some("party"), Some(1..)))
    {
        return None;
    }
    let millis = scalar("[cool time]")?;
    if millis == 0 || millis % 1000 != 0 { return None; }
    let cooldown_group = if fields.contains_key("[cooltime group]") {
        scalar("[cooltime group]")?
    } else {
        // Non-grouped resources keep their own cooldown, disjoint from native nonnegative group IDs.
        0u32.wrapping_sub(id)
    };
    Some(UseRecipe {
        maximum_level: None, clear_boost: None, reward: None,
        cooldown_group, cooldown_seconds: millis / 1000,
        scene: if mode == 5 { UseScene::GuidedCombat } else { UseScene::Guided },
    })
}

fn experience_potion(fields: &HashMap<&str, &[Token]>) -> Option<UseRecipe> {
    let [amount] = *fields.get("[exp bonus rate]")? else { return None };
    let [duration, target] = *fields.get("[stat change duration]")? else { return None };
    let [job] = *fields.get("[usable job]")? else { return None };
    let [cooldown] = *fields.get("[cool time]")? else { return None };
    let [group] = *fields.get("[cooltime group]")? else { return None };
    if text(Some(target), 6)? != "myself" || text(Some(job), 6)? != "[all]"
        || fields.contains_key("[action type]") || fields.contains_key("[action usable place]")
        || fields.contains_key("[total usable count]") {
        return None;
    }
    let seconds = |value: &Token| {
        let ms = u32::try_from(integer(Some(value))?).ok()?;
        (ms > 0 && ms % 1000 == 0).then_some(ms / 1000)
    };
    let maximum_level = match fields.get("[maximum level]").copied() {
        None => None,
        Some([level]) => Some(u8::try_from(integer(Some(level))?).ok()?),
        _ => return None,
    };
    Some(UseRecipe {
        clear_boost: Some(crate::items::ClearBoost {
            basis_points: crate::dungeons::basis_points(amount, 10000).filter(|v| *v > 0)?,
            seconds: seconds(duration)?,
        }),
        maximum_level,
        reward: None,
        cooldown_group: u32::try_from(integer(Some(group))?).ok()?,
        cooldown_seconds: seconds(cooldown)?,
        scene: UseScene::Combat,
    })
}

#[test]
fn confirmed_town_potion_uses_native_limits_and_seconds_without_rewards() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let mut tokens = vec![
        tag("[stackable type]"), word("[expert town potion]"), int(0),
        tag("[usable job]"), word("[all]"), tag("[/usable job]"),
        tag("[attach type]"), word("[account]"), tag("[minimum level]"), int(1),
        tag("[cooltime group]"), int(490711260), tag("[cooltime maintenance]"), int(1), int(1), int(1),
        tag("[action usable place]"), word("[village]"), word("[seria room]"),
        word("[dont use assult]"), tag("[/action usable place]"),
        tag("[cerashop detail info template]"), int(3),
    ];
    let read = |id, data: &[Token]| stackable_definition(id, data, |_| None, None, false, false,
        Some("stackable/cash/chn_490711260.stk"), false);
    let item = read(490711260, &tokens).unwrap();
    let recipe = item.use_recipe.unwrap();
    assert!(matches!(recipe.scene, UseScene::Town));
    assert_eq!((recipe.cooldown_group, recipe.cooldown_seconds), (490711260, 1));
    assert!(recipe.reward.is_none() && recipe.clear_boost.is_none());
    assert!(item.buy_price.is_none() && item.sell_price.is_none() && !item.free_transfer);
    assert!(read(490711262, &tokens).is_none());
    let normal = tokens.clone();
    tokens.extend([tag("[cool time]"), int(2000)]);
    assert_eq!(read(490711260, &tokens).unwrap().use_recipe.unwrap().cooldown_seconds, 2);
    *tokens.last_mut().unwrap() = int(1500);
    assert!(read(490711260, &tokens).is_none());
    tokens = normal.clone();
    tokens.extend([tag("[action type]"), word("[add fatigue]"), int(30)]);
    assert!(read(490711260, &tokens).is_none());
    tokens = normal;
    tokens.extend([tag("[cooltime group]"), int(490711260)]);
    assert!(read(490711260, &tokens).is_none());
}

// 必须检查原始分段。只取 HashMap 中的最后一行会把冲突的绑定标记覆盖掉。
fn free_transfer(tokens: &[Token]) -> bool {
    let (mut free, mut ordinary, mut limit) = (false, false, false);
    for (tag, values) in sections(tokens) {
        match (tag, values) {
            ("[attach type]", [value]) if !free && text(Some(value), 6) == Some("[free]") => {
                free = true;
            }
            ("[stackable type]", [kind, mode]) if !ordinary => {
                ordinary = matches!(
                    (text(Some(kind), 6), integer(Some(mode))),
                    (Some("[material]" | "[etc]"), Some(0))
                        | (Some("[waste]"), Some(0 | 4 | 5))
                );
                if !ordinary {
                    return false;
                }
            }
            ("[stack limit]", [count]) if !limit && integer(Some(count)).is_some_and(|n| n > 1) => {
                limit = true;
            }
            ("[usable period]", [value]) if integer(Some(value)) == Some(0) => (),
            ("[action type]", [action])
                if text(Some(action), 6) == Some("[amplify protect equipment]") => (),
            ("[name]" | "[name2]" | "[explain]" | "[explain detail]" | "[flavor text]"
                | "[grade]" | "[rarity]" | "[price]" | "[value]" | "[weight]"
                | "[icon]" | "[field image]" | "[move wav]" | "[item group name]"
                | "[icon marks]" | "[/icon marks]" | "[item category]" | "[/item category]"
                | "[usable job]" | "[/usable job]" | "[minimum level]" | "[maximum level]"
                | "[cool time]" | "[cooltime group]" | "[hp recovery]" | "[mp recovery]"
                | "[/action type]" | "[action usable place]" | "[/action usable place]"
                | "[check usable itemlevel]", _) => (),
            // 含交易次数、期限、封装、交易渠道或尚未解释的限制时，不授予自由转移。
            _ => return false,
        }
    }
    free && ordinary
}

/// 已证的永久黄金武器调整箱没有其他材料、随机区间、期限或特殊使用条件。
fn permanent_golden_weapon_box(tokens: &[Token]) -> bool {
    let mut fields = HashMap::new();
    for (tag, values) in sections(tokens) {
        if !matches!(tag, "[name]" | "[explain]" | "[flavor text]" | "[grade]" | "[rarity]"
            | "[attach type]" | "[minimum level]" | "[icon]" | "[move wav]" | "[stack limit]"
            | "[stackable type]" | "[usable job]" | "[/usable job]"
            | "[usable equip type]" | "[/usable equip type]"
            | "[impossible contents]" | "[/impossible contents]")
            || fields.insert(tag, values).is_some()
        {
            return false;
        }
    }
    let field = |key| fields.get(key).copied().unwrap_or_default();
    let one = |key, value| matches!(field(key), [token] if text(Some(token), 6) == Some(value));
    let closed = |key| fields.get(key).is_some_and(|row| row.is_empty());
    matches!(field("[stackable type]"), [kind, mode]
        if text(Some(kind), 6) == Some("[gold kaleido]") && integer(Some(mode)) == Some(0))
        && one("[usable equip type]", "[weapon]") && closed("[/usable equip type]")
        && one("[usable job]", "[all]") && closed("[/usable job]")
        && one("[attach type]", "[trade]")
        && one("[impossible contents]", "gift") && closed("[/impossible contents]")
        && matches!(field("[minimum level]"), [value] if integer(Some(value)).is_some_and(|level| (1..=255).contains(&level)))
}

fn stackable_definition<'a>(
    id: u32,
    tokens: &[Token],
    label: impl FnOnce(&str) -> Option<&'a str>,
    warehouse_jobs: Option<&Jobs>,
    enhancement_ticket: bool,
    equipment_consumable: bool,
    recovery_path: Option<&str>,
    quest_reward: bool,
) -> Option<ItemDefinition> {
    stackable_definition_with_recipe(id, tokens, label, warehouse_jobs, enhancement_ticket,
        equipment_consumable, recovery_path, quest_reward, None, false)
}

fn stackable_definition_with_recipe<'a>(
    id: u32, tokens: &[Token], label: impl FnOnce(&str) -> Option<&'a str>, warehouse_jobs: Option<&Jobs>,
    enhancement_ticket: bool, equipment_consumable: bool, recovery_path: Option<&str>, quest_reward: bool,
    guided_recipe: Option<UseRecipe>, gift_box: bool,
) -> Option<ItemDefinition> {
    let fields: HashMap<_, _> = sections(tokens).collect();
    let field = |key| fields.get(key).copied().unwrap_or_default();
    let ticket = warehouse_jobs.is_some();
    let story_food = match id {
        1000 => ("[hp recovery]", 60),
        1004 => ("[mp recovery]", 70),
        _ => ("", 0),
    };
    let story_food = recovery_path.is_some()
        && integer(field("[stackable type]").get(1)) == Some(5)
        && matches!(field(story_food.0), [operation, amount, cadence, target]
        if text(Some(operation), 6) == Some("+") && integer(Some(amount)) == Some(story_food.1)
            && integer(Some(cadence)) == Some(1000) && text(Some(target), 6) == Some("myself"));
    let type_fields = field("[stackable type]");
    let golden_weapon_quality_box = text(type_fields.first(), 6) == Some("[gold kaleido]")
        && permanent_golden_weapon_box(tokens);
    // 仅登记可以确定的单级区间。其他动作仍走原有奖励物品分类。
    let level_up_ticket_maximum = (|| {
        if !matches!(type_fields, [kind, mode] if text(Some(kind), 6) == Some("[etc]") && integer(Some(mode)) == Some(1))
            || !matches!(field("[action type]"), [action] if text(Some(action), 6) == Some("[level up ticket]"))
            || !fields.contains_key("[/action type]")
            || sections(tokens).any(|(tag, values)| matches!(tag,
                "[stackable type]" | "[action type]" | "[minimum level]" | "[maximum level]" | "[levelup range]"
            ) && values != field(tag))
        {
            return None;
        }
        let scalar = |key| match field(key) {
            [value] => u8::try_from(integer(Some(value))?).ok(),
            _ => None,
        };
        let maximum = scalar("[maximum level]")?;
        if scalar("[levelup range]")? != 1 || maximum < scalar("[minimum level]")?.max(1) {
            return None;
        }
        std::num::NonZeroU8::new(maximum)
    })();
    let mut use_recipe = guided_recipe.map(Box::new);
    let page = match (
        ticket,
        text(type_fields.first(), 6)?,
        integer(type_fields.get(1))?,
    ) {
        (true, "[etc]", 0) => BagPage::Consumables,
        (false, "[gold kaleido]", 0) if golden_weapon_quality_box => BagPage::Consumables,
        (false, "[etc]", 1) if level_up_ticket_maximum.is_some() => BagPage::Consumables,
        (false, "[etc]", 0 | 1) if equipment_consumable => BagPage::Consumables,
        (false, "[enchant waste]", 0) if equipment_consumable => BagPage::Consumables,
        (false, "[waste]", 1 | 4 | 5) if use_recipe.is_some() => BagPage::Consumables,
        (false, "[waste]", 0) if fields.contains_key("[exp bonus rate]") => {
            use_recipe = Some(Box::new(experience_potion(&fields)?));
            BagPage::Consumables
        }
        (false, "[waste]", 0 | 1) if equipment_consumable => BagPage::Consumables,
        (false, "[unlimited waste]" | "[booster selection]" | "[town and dungeon]" | "[legacy]", 0)
            if equipment_consumable => BagPage::Consumables,
        (false, "[booster]", 0) if gift_box => BagPage::Consumables,
        (false, "[waste]", 4) if type_fields.len() == 2
            && recovery_path.is_some_and(|path| plain_recovery(path, tokens)) => {
            use_recipe = Some(Box::new(recovery_recipe(&fields)?));
            BagPage::Consumables
        }
        (false, "[waste]", 5) if story_food => {
            use_recipe = recovery_recipe(&fields).map(Box::new);
            BagPage::Consumables
        }
        (false, "[expert town potion]", 0) if recovery_path.is_some() => {
            use_recipe = Some(Box::new(town_potion_recipe(id, tokens)?));
            BagPage::Consumables
        }
        (false, "[upgradable legacy]", 1) if equipment_consumable => BagPage::Consumables,
        (false, "[avatar emblem]", 0) if equipment_consumable => BagPage::Emblems,
        (false, "[etc]", 1) if enhancement_ticket => BagPage::Consumables,
        (false, "[material]", 0 | 1) => BagPage::Materials,
        (false, "[material]", 2) if crate::items::shared_material_slot(id).is_some() => BagPage::Materials,
        (false, "[quest]", 0) => BagPage::Quest,
        _ => return None,
    };
    let quest = matches!(page, BagPage::Quest);
    // 仅任务发放的单件故事书支持相对有效期，开箱、消耗和其他定时规则保持原状。
    if quest_reward && fields.contains_key("[usable period]")
        && sections(tokens).any(|(tag, values)| tag == "[usable period]" && values != field(tag))
    {
        return None;
    }
    let epic_period_days = match field("[usable period]") {
        [] if !quest_reward || !fields.contains_key("[usable period]") => None,
        [days] if integer(Some(days)) == Some(0) => None,
        [days] if quest_reward && matches!(page, BagPage::Consumables)
            && matches!(field("[stack limit]"), [limit] if integer(Some(limit)) == Some(1))
            && text(field("[action type]").first(), 6) == Some("[story book]") =>
        {
            Some(std::num::NonZeroU16::new(u16::try_from(integer(Some(days))?).ok()?)?)
        }
        _ => return None,
    };
    if [
        "[expiration date]",
        "[stack in account inventory]",
        "[stack in account common item inventory]",
    ]
    .into_iter()
    .any(|tag| !field(tag).is_empty())
        || [
            "[daily delete item]",
            "[weekly delete item]",
            "[monthly delete]",
            "[fatiguetime monthly delete]",
        ]
        .into_iter()
        .any(|tag| !field(tag).is_empty() && integer(field(tag).first()) != Some(0))
    {
        return None;
    }
    let minimum_level =
        u8::try_from(integer(field("[minimum level]").first()).unwrap_or(0)).ok()?;
    let warehouse_ticket = if let Some(jobs) = warehouse_jobs {
        let [action, target @ ..] = field("[action type]") else {
            return None;
        };
        if text(Some(action), 6)? != "[upgrade cargo]" || !fields.contains_key("[/action type]") {
            return None;
        }
        let target_capacity = match target {
            [] => None,
            [token] => {
                let capacity = u16::try_from(integer(Some(token))?).ok()?;
                if capacity <= INITIAL_WAREHOUSE_CAPACITY
                    || !WarehouseTicket::valid_capacity(capacity)
                {
                    return None;
                }
                Some(capacity)
            }
            _ => return None,
        };
        let places = field("[action usable place]");
        if places.iter().any(|token| {
            !matches!(
                text(Some(token), 6),
                Some("[village]" | "[seria room]" | "[dont use assult]")
            )
        }) || (!places.is_empty()
            && !places
                .iter()
                .any(|token| text(Some(token), 6) == Some("[village]")))
        {
            return None;
        }
        let maximum_level =
            u8::try_from(integer(field("[maximum level]").first()).unwrap_or(255)).ok()?;
        if maximum_level < minimum_level {
            return None;
        }
        let allowed_jobs = field("[usable job]");
        let jobs = if allowed_jobs.is_empty()
            || allowed_jobs
                .iter()
                .any(|token| text(Some(token), 6) == Some("[all]"))
        {
            None
        } else {
            Some(
                allowed_jobs
                    .iter()
                    .map(|token| {
                        jobs.labels
                            .get(&text(Some(token), 6)?.to_ascii_lowercase())
                            .copied()
                    })
                    .collect::<Option<Vec<_>>>()?,
            )
        };
        Some(WarehouseTicket {
            target_capacity,
            maximum_level,
            jobs,
        })
    } else {
        None
    };
    let max_stack =
        u32::try_from(integer(field("[stack limit]").first()).unwrap_or(9_999_999)).ok()?;
    if !(1..=i32::MAX as u32).contains(&max_stack) {
        return None;
    }
    let name = field("[name]")
        .first()
        .and_then(|token| token.text.as_deref())
        .and_then(|name| {
            if name.starts_with('<') {
                label(name.strip_prefix("<13::")?.strip_suffix('>')?)
                    .map(|value| value.trim())
                    .filter(|value| !value.is_empty())
            } else {
                Some(name)
            }
        })
        .unwrap_or("")
        .trim();
    let personal_blocked = fields
        .iter()
        .any(|(tag, values)| blocks_warehouse(tag, values, false));
    let price = integer(field("[price]").first()).filter(|&price| price > 0);
    let sale_value = match integer(field("[value]").first()) {
        None | Some(-1) => price,
        Some(value) if value > 0 => Some(value),
        _ => None,
    };
    let ordinary_gold = !ticket && !enhancement_ticket && !equipment_consumable && !quest && !story_food
        && !golden_weapon_quality_box
        && level_up_ticket_maximum.is_none() && !fields.contains_key("[exp bonus rate]")
        && !fields.keys().any(|tag| special_shop_cost(tag));
    Some(ItemDefinition {
        template: id,
        name: if name.is_empty() {
            format!("材料 {id}")
        } else {
            name.to_owned()
        },
        max_stack,
        epic_period_days,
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
        minimum_level,
        level_up_ticket_maximum,
        consumable: use_recipe.is_some(),
        use_recipe,
        buy_price: price.filter(|_| ordinary_gold).map(i64::from),
        sell_price: sale_value
            .map(|value| i64::from(value / 5))
            .filter(|&value| value > 0 && !ticket && !quest && level_up_ticket_maximum.is_none()),
        equipment_sale: None,
        client_material: Some(id),
        bag_page: Some(page),
        bind_on_equip: false,
        personal_warehouse_blocked: quest || personal_blocked,
        free_transfer: max_stack > 1 && !quest && !ticket
            && matches!(field("[attach type]"), [value] if text(Some(value), 6) == Some("[free]"))
            && free_transfer(tokens),
        mail_equipment: false,
        system_mail_single_gift: false,
        account_warehouse_allowed: !quest
            && warehouse_attach_allowed(field("[attach type]"))
            && !fields
                .iter()
                .any(|(tag, values)| blocks_warehouse(tag, values, true)),
        discard_blocked: fields
            .iter()
            .any(|(tag, values)| blocks_discard(tag, values)),
        warehouse_ticket: warehouse_ticket.map(Box::new),
        golden_weapon_quality_box,
        client_equipment: None,
        custom_options: None,
        rune_color: None,
        guardian_gem: false,
        charm: false,
        avatar_requires_source: false,
        repair: None,
        jade: None,
        wear_job: None,
        wear_grow: None,
        pvf_wear: None,
    })
}

#[test]
fn guide_element_recipe_requires_single_supported_action() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let source = |mode| vec![
        tag("[stackable type]"), word("[waste]"), int(mode),
        tag("[usable job]"), word("[all]"), tag("[/usable job]"),
        tag("[attach type]"), word("[trade delete]"), tag("[minimum level]"), int(3),
        tag("[stack limit]"), int(1000), tag("[cool time]"), int(10000),
        tag("[element attack posion]"), word("fire"), int(0), int(60000), word("party"), int(1000), int(0),
    ];
    let recipe = guided_element_recipe(900, &source(5)).unwrap();
    assert!(matches!(recipe.scene, UseScene::GuidedCombat));
    assert_eq!((recipe.cooldown_group, recipe.cooldown_seconds), (0u32.wrapping_sub(900), 10));
    for mode in [1, 4] {
        let mut tokens = source(mode);
        tokens.extend([tag("[cooltime group]"), int(10)]);
        let recipe = guided_element_recipe(900, &tokens).unwrap();
        assert!(matches!(recipe.scene, UseScene::Guided));
        assert_eq!(recipe.cooldown_group, 10);
        let item = stackable_definition_with_recipe(900, &tokens, |_| None, None, false, true, None, true, Some(recipe), false).unwrap();
        assert!(item.use_recipe.as_ref().unwrap().scene.guided());
    }
    assert!(guided_element_recipe(900, &source(0)).is_none());
    for extra in [
        vec![tag("[usable period]"), int(1)], vec![tag("[need material]"), int(42), int(1)],
        vec![tag("[hp recovery]"), word("+"), int(10)], vec![tag("[cool time]"), int(10000)],
        vec![tag("[action usable place]"), word("[village]")],
    ] {
        let mut tokens = source(5);
        tokens.extend(extra);
        assert!(guided_element_recipe(900, &tokens).is_none());
    }
    assert!(stackable_definition(900, &source(5), |_| None, None, false, true, None, true).is_none());
}

#[test]
fn golden_weapon_box_registers_only_permanent_weapon_subtype() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let tokens = vec![
        tag("[stackable type]"), word("[gold kaleido]"), int(0),
        tag("[usable equip type]"), word("[weapon]"), tag("[/usable equip type]"),
        tag("[usable job]"), word("[all]"), tag("[/usable job]"),
        tag("[attach type]"), word("[trade]"), tag("[minimum level]"), int(1),
        tag("[impossible contents]"), word("gift"), tag("[/impossible contents]"),
    ];
    let read = |tokens: &[Token]| stackable_definition(51, tokens, |_| None, None, false, false, None, false);
    let item = read(&tokens).unwrap();
    assert!(item.golden_weapon_quality_box && matches!(item.bag_page, Some(BagPage::Consumables)));
    assert!(!item.consumable && item.buy_price.is_none() && item.sell_price.is_none());
    let restored: ItemDefinition = serde_json::from_slice(&serde_json::to_vec(&item).unwrap()).unwrap();
    assert!(restored.golden_weapon_quality_box);
    for additional in ["[usable period]", "[expiration date]", "[need material]", "[variable need material]", "[action type]", "[cool time]", "[weekly delete item]"] {
        let mut changed = tokens.clone();
        changed.extend([tag(additional), int(1)]);
        assert!(read(&changed).is_none(), "{additional}");
    }
    for changed in ["[support]", "[magic stone]"] {
        let mut other = tokens.clone();
        other[4] = word(changed);
        assert!(read(&other).is_none());
    }
}

#[test]
fn single_level_tickets_keep_script_limits_without_granting_use() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let ticket = |minimum, maximum, steps| vec![
        tag("[stackable type]"), word("[etc]"), int(1),
        tag("[action type]"), word("[level up ticket]"), tag("[/action type]"),
        tag("[minimum level]"), int(minimum), tag("[maximum level]"), int(maximum),
        tag("[levelup range]"), int(steps), tag("[price]"), int(100),
    ];
    let read = |tokens: &[Token]| stackable_definition(62, tokens, |_| None, None, false, false, None, false);
    for (low, high) in [(0, 99), (1, 109), (12, 46)] {
        let item = read(&ticket(low, high, 1)).unwrap();
        assert_eq!(i32::from(item.minimum_level), low);
        assert_eq!(i32::from(item.level_up_ticket_maximum.unwrap().get()), high);
        assert!(matches!(item.bag_page, Some(BagPage::Consumables)));
        assert!(!item.consumable && item.use_recipe.is_none());
        assert!(item.buy_price.is_none() && item.sell_price.is_none());
        let saved = serde_json::to_vec(&item).unwrap();
        let restored: ItemDefinition = serde_json::from_slice(&saved).unwrap();
        assert_eq!(restored.level_up_ticket_maximum, item.level_up_ticket_maximum);
    }
    for tokens in [ticket(2, 1, 1), ticket(0, 0, 1), ticket(1, 256, 1), ticket(1, 99, 2)] {
        assert!(read(&tokens).is_none());
    }
    let mut tokens = ticket(1, 50, 1);
    assert!(read(&tokens[..10]).is_none());
    tokens.extend([tag("[maximum level]"), int(51)]);
    assert!(read(&tokens).is_none());
    let reward = stackable_definition(62, &tokens, |_| None, None, false, true, None, true).unwrap();
    assert!(reward.level_up_ticket_maximum.is_none());
    let mut other = ticket(1, 50, 1);
    other[4] = word("[unrelated]");
    assert!(read(&other).is_none());
    let mut open = ticket(1, 50, 1);
    open.remove(5);
    assert!(read(&open).is_none());
}

#[test]
fn quest_story_book_period_requires_a_single_nonstacking_book() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |name: &str| Token { kind: 6, value: 0, text: Some(name.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let parse = |quest, action, limit, days| {
        let tokens = [
            tag("[stackable type]"), word("[waste]"), int(0),
            tag("[stack limit]"), int(limit), tag("[action type]"), word(action),
            tag("[usable period]"), int(days),
        ];
        stackable_definition(61, &tokens, |_| None, None, false, true, None, quest)
    };
    for days in [7, 14] {
        let book = parse(true, "[story book]", 1, days).unwrap();
        assert_eq!(i32::from(book.epic_period_days.unwrap().get()), days);
        assert!(parse(false, "[story book]", 1, days).is_none());
        assert!(parse(true, "[story book]", 2, days).is_none());
        assert!(parse(true, "[selection]", 1, days).is_none());
    }
    assert!(parse(true, "[story book]", 1, 0).unwrap().epic_period_days.is_none());
    assert!(parse(true, "[story book]", 1, 65_536).is_none());
    let mut tokens = vec![
        tag("[stackable type]"), word("[waste]"), int(0),
        tag("[stack limit]"), int(1), tag("[action type]"), word("[story book]"),
        tag("[usable period]"),
    ];
    let read = |tokens: &[Token]| stackable_definition(61, tokens, |_| None, None, false, true, None, true);
    assert!(read(&tokens).is_none());
    tokens.extend([int(7), tag("[usable period]"), int(7)]);
    assert_eq!(read(&tokens).unwrap().epic_period_days.unwrap().get(), 7);
    *tokens.last_mut().unwrap() = int(0);
    assert!(read(&tokens).is_none());
}

#[test]
fn recovery_items_use_script_effects_and_keep_story_food_separate() {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let text = |word: &str| Token { kind: 6, value: 0, text: Some(word.into()) };
    let int = |value| Token { kind: 0, value, text: None };
    let script = |mode, group, effect: &str, amount| vec![
        tag("[stackable type]"), text("[waste]"), int(mode),
        tag("[usable job]"), text("[all]"), tag("[/usable job]"),
        tag("[cooltime group]"), int(group), tag("[cool time]"), int(7000),
        tag(effect), text("+"), int(amount), int(1000), text("myself"),
        tag("[price]"), int(80), tag("[move wav]"), text("move"),
    ];
    let parse = |path: &str, id, tokens: &[Token]| {
        let source = recovery_candidate(path, &tokens[1..]).then_some(path);
        stackable_definition(id, tokens, |_| None, None, false, false, source, false)
    };
    let alias = "contents/items/medicine.stk";
    let standard = "stackable/ptn_hp01.stk";
    for (group, effect, path) in [(0, "[hp recovery]", standard), (1, "[mp recovery]", "stackable/ptn_mp01.stk")] {
        let mut potion = script(4, group, effect, 75);
        let original = parse(path, 900, &potion).unwrap();
        assert_eq!(original.use_recipe.unwrap().maximum_level, None);
        potion.extend([tag("[minimum level]"), int(12), tag("[maximum level]"), int(45)]);
        let item = parse(alias, 900, &potion).unwrap();
        assert!(matches!(item.bag_page, Some(BagPage::Consumables)));
        assert_eq!((item.minimum_level, item.buy_price), (12, Some(80)));
        let recipe = item.use_recipe.unwrap();
        assert_eq!((recipe.cooldown_group, recipe.cooldown_seconds, recipe.maximum_level), (group as u32, 7, Some(45)));
        assert!(matches!(recipe.scene, UseScene::Either) && recipe.reward.is_none() && recipe.clear_boost.is_none());
        for reward in [false, true] {
            assert!(stackable_definition(900, &potion, |_| None, None, false, reward, None, reward).is_none());
        }
    }

    let hp = script(4, 0, "[hp recovery]", 75);
    for extra in [
        vec![tag("[mp recovery]"), text("+"), int(20), int(1000), text("myself")],
        vec![tag("[cool time]"), int(7000)],
        vec![tag("[usable job]"), text("[all]")],
        vec![tag("[minimum level]"), int(-1)],
        vec![tag("[minimum level]"), text("12")],
        vec![tag("[maximum level]"), int(0)],
        vec![tag("[maximum level]"), int(256)],
        vec![tag("[minimum level]"), int(12), tag("[maximum level]"), int(11)],
        vec![tag("[action usable place]"), text("[village]")],
        vec![tag("[action type]"), text("[story book]")],
        vec![tag("[usable growtype]"), int(1)],
        vec![tag("[total usable count]"), int(3)],
        vec![tag("[usable period]"), int(7)],
        vec![tag("[exp bonus rate]"), int(10)],
        vec![tag("[stat change duration]"), int(1000), text("myself")],
    ] {
        let mut invalid = hp.clone();
        invalid.extend(extra);
        for path in [alias, standard] {
            assert!(parse(path, 900, &invalid).is_none());
        }
    }
    for (field, replacement) in [
        (text("[all]"), text("[fighter]")), (text("myself"), text("party")),
        (int(0), int(1)), (int(7000), int(1500)), (int(75), int(0)),
    ] {
        let mut invalid = hp.clone();
        *invalid.iter_mut().find(|v| **v == field).unwrap() = replacement;
        assert!(parse(alias, 900, &invalid).is_none());
    }
    let mut restricted = hp;
    restricted.push(tag("[dungeon and life]"));
    assert!(parse(alias, 900, &restricted).is_none());
    let original = parse(standard, 900, &restricted).unwrap();
    assert!(original.buy_price.is_none() && original.personal_warehouse_blocked && !original.account_warehouse_allowed);

    for (id, path, group, effect, amount) in [
        (1000, "stackable/food_strawberry.stk", 0, "[hp recovery]", 60),
        (1004, "stackable/plant_lamihwaleaf.stk", 1, "[mp recovery]", 70),
    ] {
        let food = script(5, group, effect, amount);
        let item = parse(path, id, &food).unwrap();
        assert!(item.use_recipe.is_some() && item.buy_price.is_none());
        assert!(parse(alias, id, &food).is_none());
        assert!(parse(path, 900, &food).is_none());
        assert!(parse(path, id, &script(5, group, effect, amount + 1)).is_none());
    }
}

#[test]
fn transferable_stack_requires_explicit_free_unrestricted_sections() -> Result<()> {
    let tag = |name: &str| Token { kind: 3, value: 0, text: Some(name.into()) };
    let word = |value: &str| Token { kind: 6, value: 0, text: Some(value.into()) };
    let number = |value| Token { kind: 0, value, text: None };
    let parse = |tokens: &[Token]| {
        stackable_definition(900, tokens, |_| None, None, false, true, None, false)
    };
    let material = [tag("[stackable type]"), word("[material]"), number(0)];
    let mut free = vec![tag("[attach type]"), word("[free]")];
    free.extend(material.clone());
    free.extend([tag("[action type]"), word("[amplify protect equipment]"), tag("[/action type]")]);
    let item = parse(&free).unwrap();
    assert!(item.transferable_stack() && item.account_warehouse_allowed);
    assert!(item.max_stack > 1);
    let restored: ItemDefinition = rmp_serde::from_slice(&rmp_serde::to_vec_named(&item)?)?;
    assert!(restored.transferable_stack());
    let mut tool = vec![tag("[attach type]"), word("[free]")];
    tool.extend([tag("[stackable type]"), word("[etc]"), number(0)]);
    tool.extend([tag("[stack limit]"), number(1000)]);
    assert!(parse(&tool).unwrap().transferable_stack());
    let default = parse(&material).unwrap();
    assert!(default.account_warehouse_allowed && !default.transferable_stack());
    for attach in ["[account]", "[trade]", "[unknown]"] {
        let mut other = free.clone();
        other[1] = word(attach);
        let item = parse(&other).unwrap();
        assert_eq!(item.account_warehouse_allowed, attach == "[account]");
        assert!(!item.transferable_stack());
    }
    for mut prefix in [
        vec![tag("[attach type]"), word("[trade]")],
        vec![tag("[attach type]"), word("[free]")],
        vec![tag("[stackable type]"), word("[quest]"), number(0)],
        vec![tag("[stack limit]"), number(1)],
        vec![tag("[trade limit]"), number(0)],
        vec![tag("[trade limit max]"), number(3)],
        vec![tag("[usable period]"), number(30)],
        vec![tag("[expiration date]"), word("2030-01-01")],
        vec![tag("[impossible contents]"), word("[trade]")],
        vec![tag("[purchase limit]")],
        vec![tag("[auction only]")],
        vec![tag("[unknown restriction]")],
    ] {
        prefix.extend(free.clone());
        assert!(!parse(&prefix).is_some_and(|item| item.transferable_stack()));
    }
    let mut mixed = ItemCatalog::default();
    let explicit = serde_json::to_vec(&[item])?;
    assert!(mixed.append_debug_items(&explicit).is_err());
    Ok(())
}
