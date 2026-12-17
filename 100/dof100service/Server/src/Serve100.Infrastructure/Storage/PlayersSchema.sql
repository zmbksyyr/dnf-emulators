-- players.sqlite3 schema v2. Structure only, derived from the empty reference catalog.
PRAGMA user_version=2;

CREATE TABLE account(
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL UNIQUE,
    salt BLOB NOT NULL,
    verifier BLOB NOT NULL
);

CREATE TABLE character(
    id INTEGER PRIMARY KEY,
    account_id INTEGER NOT NULL REFERENCES account(id),
    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 67),
    name TEXT NOT NULL,
    name_key TEXT NOT NULL UNIQUE,
    wire_name BLOB NOT NULL CHECK(length(wire_name) BETWEEN 1 AND 30),
    job INTEGER NOT NULL CHECK(job BETWEEN 0 AND 255),
    creation_id TEXT NOT NULL,
    creation_body BLOB,
    last_town_entry_utc TEXT,
    last_channel INTEGER,
    UNIQUE(account_id, creation_id),
    UNIQUE(account_id, slot)
);

CREATE TABLE native_character_order(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    display_order INTEGER NOT NULL CHECK(display_order BETWEEN 0 AND 67),
    fixed_slot INTEGER NOT NULL CHECK(fixed_slot BETWEEN 0 AND 5)
);

CREATE TABLE native_progress(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    level INTEGER NOT NULL CHECK(level BETWEEN 1 AND 255),
    experience INTEGER NOT NULL CHECK(experience >= 0),
    updated_utc TEXT NOT NULL
);

CREATE TABLE native_position(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    town_id INTEGER NOT NULL,
    area_id INTEGER NOT NULL CHECK(area_id BETWEEN 0 AND 255),
    x INTEGER NOT NULL,
    y INTEGER NOT NULL,
    direction INTEGER NOT NULL,
    updated_utc TEXT NOT NULL
);

CREATE TABLE native_previous_town(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    town_id INTEGER NOT NULL,
    area_id INTEGER NOT NULL CHECK(area_id BETWEEN 0 AND 255),
    x INTEGER NOT NULL,
    y INTEGER NOT NULL
);

CREATE TABLE native_advancement(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    branch INTEGER NOT NULL CHECK(branch BETWEEN 0 AND 15),
    awakening INTEGER NOT NULL CHECK(awakening BETWEEN 0 AND 3),
    change_count INTEGER NOT NULL CHECK(change_count BETWEEN 0 AND 255)
);

CREATE TABLE native_skills(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    state_json TEXT NOT NULL
);

CREATE TABLE native_quests(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    state_json TEXT NOT NULL
);

CREATE TABLE native_account_quest(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 29999),
    character_id INTEGER NOT NULL,
    completed_utc INTEGER NOT NULL,
    PRIMARY KEY(account_id, quest_id)
);

CREATE TABLE native_story_book(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 29999),
    item_id INTEGER NOT NULL CHECK(item_id > 0),
    opened_utc INTEGER NOT NULL,
    completed_utc INTEGER,
    completed_character INTEGER,
    PRIMARY KEY(account_id, quest_id)
);

CREATE TABLE native_play_policy(
    id INTEGER PRIMARY KEY CHECK(id = 1),
    equipment_drop_percent INTEGER NOT NULL CHECK(equipment_drop_percent BETWEEN 0 AND 10000),
    world_drop_percent INTEGER NOT NULL CHECK(world_drop_percent BETWEEN 0 AND 10000),
    fatigue_multiplier INTEGER NOT NULL CHECK(fatigue_multiplier BETWEEN 0 AND 10),
    wisdom_epic_drop_percent INTEGER NOT NULL DEFAULT 100 CHECK(wisdom_epic_drop_percent BETWEEN 0 AND 10000),
    wisdom_mythic_drop_percent INTEGER NOT NULL DEFAULT 100 CHECK(wisdom_mythic_drop_percent BETWEEN 0 AND 10000),
    free_entry_materials INTEGER NOT NULL DEFAULT 0 CHECK(free_entry_materials IN (0, 1)),
    ignore_entry_limits INTEGER NOT NULL DEFAULT 0 CHECK(ignore_entry_limits IN (0, 1))
);

CREATE TABLE native_inventory(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    gold INTEGER NOT NULL CHECK(gold BETWEEN 0 AND 4294967295),
    revision INTEGER NOT NULL,
    updated_utc TEXT NOT NULL
);

CREATE TABLE native_storage(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    capacity INTEGER NOT NULL CHECK(capacity BETWEEN 8 AND 264 AND (capacity - 8) % 16 = 0)
);

CREATE TABLE native_item(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    list INTEGER NOT NULL CHECK(list BETWEEN 0 AND 255),
    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 32767),
    template INTEGER NOT NULL CHECK(template BETWEEN 1 AND 4294967295),
    data INTEGER NOT NULL CHECK(data BETWEEN 0 AND 4294967295),
    durability INTEGER NOT NULL CHECK(durability BETWEEN 0 AND 65535),
    PRIMARY KEY(character_id, list, slot)
);

CREATE TABLE native_item_growth(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    list INTEGER NOT NULL CHECK(list BETWEEN 0 AND 255),
    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 32767),
    template INTEGER NOT NULL CHECK(template BETWEEN 1 AND 4294967295),
    upgrade INTEGER NOT NULL CHECK(upgrade BETWEEN 0 AND 255),
    amplify_type INTEGER NOT NULL CHECK(amplify_type BETWEEN 0 AND 255),
    amplify_value INTEGER NOT NULL CHECK(amplify_value BETWEEN 0 AND 65535),
    enchant INTEGER NOT NULL CHECK(enchant BETWEEN 0 AND 4294967295),
    enchant_level INTEGER NOT NULL CHECK(enchant_level BETWEEN 0 AND 255),
    forge INTEGER NOT NULL DEFAULT 0 CHECK(forge BETWEEN 0 AND 255),
    sockets BLOB CHECK(sockets IS NULL OR length(sockets) = 30),
    cargo_locked INTEGER NOT NULL DEFAULT 0 CHECK(cargo_locked IN (0, 1)),
    seal_state INTEGER NOT NULL DEFAULT 0 CHECK(seal_state BETWEEN 0 AND 255),
    custom_ability_grades INTEGER NOT NULL DEFAULT 0 CHECK(custom_ability_grades BETWEEN 0 AND 1099511627775),
    magic_seal BLOB CHECK(magic_seal IS NULL OR length(magic_seal) = 16),
    clear_avatar INTEGER NOT NULL DEFAULT 0 CHECK(clear_avatar BETWEEN 0 AND 4294967295),
    equipment_sockets BLOB CHECK(equipment_sockets IS NULL OR length(equipment_sockets) = 8),
    guild_medal_gems BLOB CHECK(guild_medal_gems IS NULL OR length(guild_medal_gems) = 8),
    avatar_color INTEGER NOT NULL DEFAULT 0 CHECK(avatar_color BETWEEN 0 AND 4294967295),
    change_ability INTEGER NOT NULL DEFAULT 0 CHECK(change_ability BETWEEN 0 AND 4294967295),
    pending_change_ability INTEGER NOT NULL DEFAULT 0 CHECK(pending_change_ability BETWEEN 0 AND 4294967295),
    amalgamation INTEGER NOT NULL DEFAULT 0 CHECK(amalgamation BETWEEN 0 AND 4294967295),
    random_title_enchant INTEGER NOT NULL DEFAULT 0 CHECK(random_title_enchant BETWEEN 0 AND 4294967295),
    chronicle_enchant BLOB CHECK(chronicle_enchant IS NULL OR length(chronicle_enchant) = 17),
    reinforcement_failures INTEGER NOT NULL DEFAULT 0 CHECK(reinforcement_failures BETWEEN 0 AND 65535),
    PRIMARY KEY(character_id, list, slot)
);

CREATE TABLE native_item_protection(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    list INTEGER NOT NULL,
    slot INTEGER NOT NULL,
    template INTEGER NOT NULL,
    instance TEXT NOT NULL,
    state INTEGER NOT NULL CHECK(state BETWEEN 0 AND 2),
    unlock_at INTEGER NOT NULL CHECK(unlock_at >= 0),
    sort_lock INTEGER NOT NULL CHECK(sort_lock IN (0, 1)),
    PRIMARY KEY(character_id, list, slot)
);

CREATE TABLE native_item_origin(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    list INTEGER NOT NULL,
    slot INTEGER NOT NULL,
    template INTEGER NOT NULL,
    instance TEXT NOT NULL UNIQUE,
    source_box INTEGER NOT NULL,
    no_disjoint INTEGER NOT NULL CHECK(no_disjoint IN (0, 1)),
    no_cargo INTEGER NOT NULL CHECK(no_cargo IN (0, 1)),
    origin_kind INTEGER NOT NULL DEFAULT 0 CHECK(origin_kind IN (0, 1, 2)),
    exchange_count INTEGER NOT NULL DEFAULT 0 CHECK(exchange_count BETWEEN 0 AND 4),
    PRIMARY KEY(character_id, list, slot)
);

CREATE TABLE native_item_daily(
    scope INTEGER NOT NULL CHECK(scope BETWEEN 0 AND 2),
    holder INTEGER NOT NULL,
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    list INTEGER NOT NULL,
    slot INTEGER NOT NULL,
    template INTEGER NOT NULL CHECK(template > 0),
    data INTEGER NOT NULL CHECK(data > 0),
    expires_at INTEGER NOT NULL CHECK(expires_at > 0),
    PRIMARY KEY(scope, holder, list, slot)
);

CREATE TABLE native_account_vault(
    account_id INTEGER PRIMARY KEY REFERENCES account(id) ON DELETE CASCADE,
    capacity INTEGER NOT NULL CHECK(capacity BETWEEN 1 AND 240),
    money INTEGER NOT NULL CHECK(money BETWEEN 0 AND 4294967295),
    revision INTEGER NOT NULL,
    updated_utc TEXT NOT NULL
);

CREATE TABLE native_account_vault_item(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 239),
    template INTEGER NOT NULL CHECK(template BETWEEN 1 AND 4294967295),
    data INTEGER NOT NULL CHECK(data BETWEEN 0 AND 4294967295),
    durability INTEGER NOT NULL CHECK(durability BETWEEN 0 AND 65535),
    upgrade INTEGER NOT NULL DEFAULT 0 CHECK(upgrade BETWEEN 0 AND 255),
    amplify_type INTEGER NOT NULL DEFAULT 0 CHECK(amplify_type BETWEEN 0 AND 255),
    amplify_value INTEGER NOT NULL DEFAULT 0 CHECK(amplify_value BETWEEN 0 AND 65535),
    enchant INTEGER NOT NULL DEFAULT 0 CHECK(enchant BETWEEN 0 AND 4294967295),
    enchant_level INTEGER NOT NULL DEFAULT 0 CHECK(enchant_level BETWEEN 0 AND 255),
    forge INTEGER NOT NULL DEFAULT 0 CHECK(forge BETWEEN 0 AND 255),
    cargo_locked INTEGER NOT NULL DEFAULT 0 CHECK(cargo_locked IN (0, 1)),
    seal_state INTEGER NOT NULL DEFAULT 0 CHECK(seal_state BETWEEN 0 AND 255),
    instance_state TEXT NOT NULL DEFAULT '',
    PRIMARY KEY(account_id, slot)
);

CREATE TABLE native_account_common_item(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 49),
    template INTEGER NOT NULL CHECK(template > 0),
    amount INTEGER NOT NULL CHECK(amount BETWEEN 1 AND 1000000),
    PRIMARY KEY(account_id, slot)
);

CREATE TABLE native_crystal_warehouse(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    slot INTEGER NOT NULL CHECK(slot BETWEEN 363 AND 368),
    amount INTEGER NOT NULL CHECK(amount BETWEEN 1 AND 2147483647),
    PRIMARY KEY(account_id, slot)
);

CREATE TABLE native_soul_warehouse(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    slot INTEGER NOT NULL CHECK(slot BETWEEN 369 AND 374),
    amount INTEGER NOT NULL CHECK(amount BETWEEN 1 AND 2147483647),
    PRIMARY KEY(account_id, slot)
);

CREATE TABLE native_mail(
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    request_id TEXT NOT NULL,
    sender BLOB NOT NULL CHECK(length(sender) BETWEEN 1 AND 29),
    body BLOB NOT NULL CHECK(length(body) BETWEEN 1 AND 511),
    gold INTEGER NOT NULL CHECK(gold BETWEEN 0 AND 4294967295),
    template INTEGER NOT NULL CHECK(template BETWEEN 0 AND 4294967295),
    data INTEGER NOT NULL CHECK(data BETWEEN 0 AND 4294967295),
    durability INTEGER NOT NULL CHECK(durability BETWEEN 0 AND 65535),
    created_utc TEXT NOT NULL,
    expires_utc TEXT NOT NULL,
    read_utc TEXT,
    claimed_utc TEXT,
    deleted_utc TEXT,
    instance_state TEXT NOT NULL DEFAULT '',
    saved_utc TEXT,
    upgrade INTEGER NOT NULL DEFAULT 0 CHECK(upgrade BETWEEN 0 AND 255),
    amplify_type INTEGER NOT NULL DEFAULT 0 CHECK(amplify_type BETWEEN 0 AND 255),
    amplify_value INTEGER NOT NULL DEFAULT 0 CHECK(amplify_value BETWEEN 0 AND 65535),
    enchant INTEGER NOT NULL DEFAULT 0 CHECK(enchant BETWEEN 0 AND 4294967295),
    enchant_level INTEGER NOT NULL DEFAULT 0 CHECK(enchant_level BETWEEN 0 AND 255),
    forge INTEGER NOT NULL DEFAULT 0 CHECK(forge BETWEEN 0 AND 255),
    cargo_locked INTEGER NOT NULL DEFAULT 0 CHECK(cargo_locked IN (0, 1)),
    seal_state INTEGER NOT NULL DEFAULT 0 CHECK(seal_state BETWEEN 0 AND 255),
    daily_fingerprint BLOB CHECK(daily_fingerprint IS NULL OR length(daily_fingerprint) = 32),
    UNIQUE(account_id, request_id),
    CHECK((template = 0) = (data = 0))
);

CREATE TABLE native_cash_wallet(
    account_id INTEGER PRIMARY KEY REFERENCES account(id) ON DELETE CASCADE,
    cash INTEGER NOT NULL CHECK(cash BETWEEN 0 AND 2147483647)
);

CREATE TABLE native_cash_points(
    account_id INTEGER PRIMARY KEY REFERENCES account(id) ON DELETE CASCADE,
    points INTEGER NOT NULL DEFAULT 0 CHECK(points BETWEEN 0 AND 2147483647),
    event_points INTEGER NOT NULL DEFAULT 0 CHECK(event_points BETWEEN 0 AND 2147483647)
);

CREATE TABLE native_cash_credit(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    request_id TEXT NOT NULL,
    amount INTEGER NOT NULL CHECK(amount BETWEEN 1 AND 4294967295),
    PRIMARY KEY(account_id, request_id)
);

CREATE TABLE native_cash_avatar_period(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    list INTEGER NOT NULL CHECK(list IN (1, 3)),
    slot INTEGER NOT NULL,
    template INTEGER NOT NULL CHECK(template BETWEEN 1 AND 4294967294),
    data INTEGER NOT NULL CHECK(data BETWEEN 1 AND 4294967294),
    expires_at INTEGER NOT NULL CHECK(expires_at BETWEEN 1 AND 2147483647),
    PRIMARY KEY(character_id, list, slot)
);

CREATE TABLE native_cash_skin_owned(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL CHECK(character_id >= 0),
    skin INTEGER NOT NULL CHECK(skin BETWEEN 1 AND 4294967294),
    expires_at INTEGER NOT NULL CHECK(expires_at BETWEEN 0 AND 4294967295),
    PRIMARY KEY(account_id, character_id, skin)
);

CREATE TABLE native_skin_dynamic_template(
    template INTEGER PRIMARY KEY CHECK(template BETWEEN 1 AND 4294967294)
);

CREATE TABLE native_skin_pet_instance(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    handle INTEGER NOT NULL,
    template INTEGER NOT NULL,
    PRIMARY KEY(character_id, handle)
);

CREATE TABLE native_skin_weapon_owned(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    weapon INTEGER NOT NULL CHECK(weapon BETWEEN 1 AND 4294967294),
    added_order INTEGER NOT NULL CHECK(added_order > 0),
    PRIMARY KEY(character_id, weapon)
);

CREATE TABLE native_skin_weapon_card(
    character_id INTEGER NOT NULL,
    weapon INTEGER NOT NULL,
    card_json TEXT NOT NULL,
    expires_at INTEGER NOT NULL CHECK(expires_at >= 0),
    PRIMARY KEY(character_id, weapon),
    FOREIGN KEY(character_id, weapon) REFERENCES native_skin_weapon_owned(character_id, weapon) ON DELETE CASCADE
);

CREATE TABLE native_premium(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    type INTEGER NOT NULL CHECK(type BETWEEN 1 AND 255),
    until_utc INTEGER NOT NULL CHECK(until_utc >= 0),
    PRIMARY KEY(account_id, type)
);

CREATE TABLE native_premium_rental_day(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    day TEXT NOT NULL,
    character_id INTEGER NOT NULL,
    claimed_utc TEXT NOT NULL,
    PRIMARY KEY(account_id, day)
);

CREATE TABLE native_black_diamond(
    account_id INTEGER PRIMARY KEY REFERENCES account(id) ON DELETE CASCADE,
    until_utc INTEGER NOT NULL CHECK(until_utc >= 0)
);

CREATE TABLE native_black_diamond_fatigue(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    day TEXT NOT NULL,
    used INTEGER NOT NULL CHECK(used BETWEEN 0 AND 1000),
    PRIMARY KEY(character_id, day)
);

CREATE TABLE native_market_listing(
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    venue INTEGER NOT NULL CHECK(venue IN (0, 1)),
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    slot INTEGER NOT NULL,
    template INTEGER NOT NULL,
    item TEXT NOT NULL,
    stackable INTEGER NOT NULL CHECK(stackable IN (0, 1)),
    quantity INTEGER NOT NULL CHECK(quantity >= 0),
    unit_price INTEGER NOT NULL CHECK(unit_price > 0),
    trade_channel INTEGER NOT NULL CHECK(trade_channel IN (0, 1)),
    expires INTEGER NOT NULL
);

CREATE TABLE native_adventure_account(
    account_id INTEGER PRIMARY KEY REFERENCES account(id) ON DELETE CASCADE,
    name TEXT NOT NULL DEFAULT '本地冒险团',
    created INTEGER NOT NULL DEFAULT (CAST(strftime('%Y%m%d','now','+8 hours') AS INTEGER)),
    experience INTEGER NOT NULL DEFAULT 0 CHECK(typeof(experience) = 'integer' AND experience >= 0)
);

CREATE TABLE native_adventure_high(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    experience INTEGER NOT NULL CHECK(typeof(experience) = 'integer' AND experience >= 0)
);

CREATE TABLE native_adventure_growth_capsule(
    account_id INTEGER PRIMARY KEY REFERENCES account(id) ON DELETE CASCADE,
    experience INTEGER NOT NULL CHECK(typeof(experience) = 'integer' AND experience >= 0)
);

CREATE TABLE native_adventure_challenge(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    challenge_id INTEGER NOT NULL CHECK(challenge_id BETWEEN 1 AND 32767),
    progress INTEGER NOT NULL DEFAULT 0 CHECK(progress >= 0),
    completed INTEGER NOT NULL DEFAULT 0 CHECK(completed IN (0, 1)),
    completed_order INTEGER NOT NULL DEFAULT 0 CHECK(completed_order >= 0),
    completed_utc TEXT,
    reward_delivered INTEGER NOT NULL DEFAULT 0 CHECK(reward_delivered IN (0, 1)),
    PRIMARY KEY(account_id, challenge_id)
);

CREATE TABLE native_creature(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    handle INTEGER NOT NULL CHECK(handle BETWEEN 1 AND 4294967294),
    template INTEGER NOT NULL CHECK(template BETWEEN 1 AND 4294967294),
    satiety INTEGER NOT NULL CHECK(satiety BETWEEN 0 AND 255),
    level INTEGER NOT NULL CHECK(level BETWEEN 1 AND 255),
    experience INTEGER NOT NULL CHECK(experience BETWEEN 0 AND 4294967295),
    wire_name BLOB NOT NULL CHECK(length(wire_name) <= 30),
    PRIMARY KEY(character_id, handle)
);

CREATE TABLE native_creature_clear(
    run_id TEXT PRIMARY KEY REFERENCES native_dungeon_clear(run_id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    handle INTEGER NOT NULL,
    template INTEGER NOT NULL
);

CREATE TABLE native_talisman_instance(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    list INTEGER NOT NULL,
    slot INTEGER NOT NULL,
    template INTEGER NOT NULL,
    instance TEXT NOT NULL UNIQUE,
    sockets BLOB NOT NULL CHECK(length(sockets) = 8),
    PRIMARY KEY(character_id, list, slot)
);

CREATE TABLE native_weiyang_compass(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 99),
    template INTEGER NOT NULL CHECK(template BETWEEN 1 AND 4294967295),
    special BLOB NOT NULL CHECK(length(special) = 16),
    origin TEXT NOT NULL,
    created_utc TEXT NOT NULL,
    PRIMARY KEY(character_id, slot)
);

CREATE TABLE native_weiyang_instance(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    list INTEGER NOT NULL CHECK(list IN (47, 48)),
    slot INTEGER NOT NULL CHECK((list = 47 AND slot BETWEEN 0 AND 208) OR (list = 48 AND slot BETWEEN 0 AND 99)),
    template INTEGER NOT NULL CHECK(template BETWEEN 1 AND 4294967294),
    core BLOB NOT NULL CHECK(length(core) = 153),
    identity TEXT NOT NULL,
    origin TEXT NOT NULL,
    locked INTEGER NOT NULL CHECK(locked IN (0, 1)),
    expires INTEGER NOT NULL CHECK(expires >= 0),
    trade_consumed INTEGER NOT NULL DEFAULT 0 CHECK(trade_consumed IN (0, 1)),
    PRIMARY KEY(character_id, list, slot),
    UNIQUE(identity)
);

CREATE TABLE native_weiyang_mail_instance(
    mail_id INTEGER PRIMARY KEY REFERENCES native_mail(id) ON DELETE CASCADE,
    core BLOB NOT NULL CHECK(length(core) = 153),
    identity TEXT NOT NULL,
    origin TEXT NOT NULL,
    expires INTEGER NOT NULL,
    fingerprint BLOB NOT NULL CHECK(length(fingerprint) = 32),
    pending INTEGER NOT NULL DEFAULT 1 CHECK(pending IN (0, 1)),
    trade_consumed INTEGER NOT NULL DEFAULT 0 CHECK(trade_consumed IN (0, 1))
);

CREATE TABLE native_npc_favor(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    npc_id INTEGER NOT NULL CHECK(npc_id > 0),
    points INTEGER NOT NULL DEFAULT 0 CHECK(points >= 0),
    gifts_today INTEGER NOT NULL DEFAULT 0 CHECK(gifts_today BETWEEN 0 AND 255),
    gift_day TEXT NOT NULL DEFAULT '',
    colors BLOB CHECK(colors IS NULL OR length(colors) = 4),
    PRIMARY KEY(character_id, npc_id)
);

CREATE TABLE native_dungeon_run(
    id TEXT PRIMARY KEY,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    dungeon_id INTEGER NOT NULL,
    state_json TEXT NOT NULL,
    started_utc TEXT NOT NULL,
    abandoned_utc TEXT,
    returned_utc TEXT
);

CREATE TABLE native_dungeon_clear(
    run_id TEXT PRIMARY KEY REFERENCES native_dungeon_run(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    dungeon_id INTEGER NOT NULL,
    difficulty INTEGER NOT NULL,
    experience INTEGER NOT NULL,
    cleared_utc TEXT NOT NULL
);

CREATE TABLE native_dungeon_fatigue(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    day TEXT NOT NULL,
    used INTEGER NOT NULL CHECK(used BETWEEN 0 AND 156),
    PRIMARY KEY(character_id, day)
);

CREATE TABLE native_fatigue_recovery(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    request_key TEXT NOT NULL,
    fingerprint BLOB NOT NULL CHECK(length(fingerprint) = 32),
    template INTEGER NOT NULL,
    day TEXT NOT NULL,
    amount INTEGER NOT NULL CHECK(amount BETWEEN 1 AND 156),
    used_before INTEGER NOT NULL,
    used_after INTEGER NOT NULL,
    committed_ms INTEGER NOT NULL,
    cooldown_until INTEGER NOT NULL,
    PRIMARY KEY(character_id, request_key)
);

CREATE TABLE native_dungeon_daily_reward_v2(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    group_id INTEGER NOT NULL,
    day TEXT NOT NULL,
    count INTEGER NOT NULL CHECK(count >= 0),
    PRIMARY KEY(character_id, group_id, day)
);

CREATE TABLE native_dungeon_special_claim(
    run_id TEXT PRIMARY KEY REFERENCES native_dungeon_run(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    dungeon_id INTEGER NOT NULL,
    group_id INTEGER NOT NULL,
    day TEXT NOT NULL,
    claimed_utc TEXT NOT NULL
);

CREATE TABLE native_dungeon_special_entry(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    group_id INTEGER NOT NULL,
    day TEXT NOT NULL,
    week TEXT NOT NULL,
    count INTEGER NOT NULL CHECK(count >= 0),
    PRIMARY KEY(character_id, group_id, day)
);

CREATE TABLE native_dungeon_special_binding(
    owner INTEGER NOT NULL,
    group_id INTEGER NOT NULL,
    week TEXT NOT NULL,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    PRIMARY KEY(owner, group_id, week, character_id)
);

CREATE TABLE native_dungeon_disaster_entry(
    owner INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    group_id INTEGER NOT NULL,
    week TEXT NOT NULL,
    count INTEGER NOT NULL CHECK(count >= 0),
    PRIMARY KEY(owner, group_id, week)
);

CREATE TABLE native_dungeon_legacy_count(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    group_id INTEGER NOT NULL,
    kind TEXT NOT NULL CHECK(kind IN ('entry', 'clear', 'week')),
    period TEXT NOT NULL,
    count INTEGER NOT NULL CHECK(count >= 0),
    PRIMARY KEY(character_id, group_id, kind, period)
);

CREATE TABLE native_dungeon_ruby_week(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    week TEXT NOT NULL,
    cleared_floor INTEGER NOT NULL CHECK(cleared_floor BETWEEN 0 AND 60),
    next_dungeon_id INTEGER NOT NULL,
    next_is_hidden INTEGER NOT NULL CHECK(next_is_hidden IN (0, 1)),
    hidden_pending_floor INTEGER NOT NULL CHECK(hidden_pending_floor BETWEEN 0 AND 60),
    last_hidden_clear_floor INTEGER NOT NULL,
    boxes_csv TEXT NOT NULL,
    claimed_count INTEGER NOT NULL CHECK(claimed_count BETWEEN 0 AND 5),
    compound_done_csv TEXT NOT NULL,
    hidden_stage INTEGER NOT NULL DEFAULT 0 CHECK(hidden_stage BETWEEN 0 AND 5),
    hidden_rate_bonus INTEGER NOT NULL DEFAULT 0 CHECK(hidden_rate_bonus BETWEEN 0 AND 100000),
    claimed_boxes_csv TEXT NOT NULL DEFAULT '',
    updated_utc TEXT NOT NULL,
    PRIMARY KEY(character_id, week)
);

CREATE TABLE native_dungeon_spirit_mail(
    request TEXT PRIMARY KEY,
    owner INTEGER NOT NULL,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    draft_json TEXT NOT NULL,
    expires_utc TEXT NOT NULL,
    delivered INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE native_dungeon_spirit_reward(
    owner INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    day TEXT NOT NULL,
    rank INTEGER NOT NULL CHECK(rank BETWEEN 1 AND 4),
    run_id TEXT NOT NULL UNIQUE,
    PRIMARY KEY(owner, day, rank)
);

CREATE TABLE native_channel3_mail(
    request TEXT PRIMARY KEY,
    owner INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    draft_json TEXT NOT NULL,
    expires_utc TEXT NOT NULL,
    delivered INTEGER NOT NULL DEFAULT 0 CHECK(delivered IN (0, 1, 2))
);

CREATE TABLE native_quest_item_passive_claim(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    run_id TEXT NOT NULL REFERENCES native_dungeon_run(id) ON DELETE CASCADE,
    quest INTEGER NOT NULL,
    room INTEGER NOT NULL DEFAULT -1,
    map INTEGER NOT NULL,
    template INTEGER NOT NULL,
    source_row INTEGER NOT NULL,
    request_key TEXT NOT NULL,
    PRIMARY KEY(character_id, run_id, quest, room, map, source_row),
    UNIQUE(character_id, request_key)
);

CREATE TABLE native_night_revelation_entry(
    id TEXT PRIMARY KEY,
    owner INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    day TEXT NOT NULL,
    week TEXT NOT NULL,
    entered_utc TEXT NOT NULL
);

CREATE TABLE native_night_revelation_reward(
    run_id TEXT PRIMARY KEY,
    owner INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    week TEXT NOT NULL,
    claimed_utc TEXT NOT NULL
);

CREATE TABLE native_week_dungeon_entry(
    id TEXT PRIMARY KEY,
    owner INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    dungeon_id INTEGER NOT NULL,
    week TEXT NOT NULL,
    entered_utc TEXT NOT NULL
);

CREATE TABLE native_valley_entry(
    id TEXT PRIMARY KEY,
    owner INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    group_id INTEGER NOT NULL,
    day TEXT NOT NULL,
    entered_utc TEXT NOT NULL
);

CREATE TABLE native_valley_progress(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    group_id INTEGER NOT NULL,
    floor INTEGER NOT NULL,
    updated_utc TEXT NOT NULL,
    PRIMARY KEY(character_id, group_id)
);

CREATE TABLE native_valley_reward(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    group_id INTEGER NOT NULL,
    day TEXT NOT NULL,
    run_id TEXT NOT NULL,
    claimed_utc TEXT NOT NULL,
    PRIMARY KEY(character_id, group_id, day)
);

CREATE TABLE native_raid2_run(
    local_key INTEGER PRIMARY KEY AUTOINCREMENT,
    id TEXT NOT NULL UNIQUE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    kind INTEGER NOT NULL CHECK(kind IN (2, 3, 6)),
    mode INTEGER NOT NULL CHECK(mode BETWEEN 0 AND 3),
    state_json TEXT NOT NULL,
    closed INTEGER NOT NULL CHECK(closed IN (0, 1)),
    started_utc TEXT,
    cleared_utc TEXT,
    updated_utc TEXT NOT NULL
);

CREATE TABLE native_raid2_phase_reward(
    raid_id TEXT NOT NULL REFERENCES native_raid2_run(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    phase INTEGER NOT NULL CHECK(phase BETWEEN 0 AND 255),
    cleared_utc TEXT NOT NULL,
    PRIMARY KEY(raid_id, phase)
);

CREATE TABLE native_raid3_run(
    local_key INTEGER PRIMARY KEY AUTOINCREMENT,
    id TEXT NOT NULL UNIQUE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    kind INTEGER NOT NULL CHECK(kind IN (7)),
    mode INTEGER NOT NULL CHECK(mode BETWEEN 0 AND 3),
    state_json TEXT NOT NULL,
    closed INTEGER NOT NULL CHECK(closed IN (0, 1)),
    started_utc TEXT,
    cleared_utc TEXT,
    updated_utc TEXT NOT NULL
);

CREATE TABLE native_raid3_phase_reward(
    raid_id TEXT NOT NULL REFERENCES native_raid3_run(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    phase INTEGER NOT NULL CHECK(phase BETWEEN 0 AND 255),
    cleared_utc TEXT NOT NULL,
    PRIMARY KEY(raid_id, phase)
);

CREATE TABLE native_wiring_raid_clear(
    battle_id TEXT PRIMARY KEY,
    raid_id TEXT NOT NULL,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    kind INTEGER NOT NULL CHECK(kind IN (2, 3, 6)),
    mode INTEGER NOT NULL CHECK(mode BETWEEN 0 AND 3),
    phase INTEGER NOT NULL CHECK(phase BETWEEN 0 AND 255),
    dungeon_id INTEGER NOT NULL,
    difficulty INTEGER NOT NULL CHECK(difficulty BETWEEN 0 AND 255),
    terminal INTEGER NOT NULL CHECK(terminal IN (0, 1)),
    cleared_utc TEXT NOT NULL
);

CREATE TABLE native_black1_run(
    id TEXT PRIMARY KEY,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    mode INTEGER NOT NULL,
    state_json TEXT NOT NULL,
    closed INTEGER NOT NULL,
    updated_utc TEXT NOT NULL
);

CREATE TABLE native_black1_entry(
    run_id TEXT PRIMARY KEY REFERENCES native_black1_run(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    account_id INTEGER NOT NULL,
    mode INTEGER NOT NULL,
    day_key TEXT NOT NULL,
    week_key TEXT NOT NULL,
    entered_utc TEXT NOT NULL
);

CREATE TABLE native_black1_reward(
    run_id TEXT PRIMARY KEY REFERENCES native_black1_run(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    week_key TEXT NOT NULL,
    claimed_utc TEXT NOT NULL
);

CREATE TABLE native_oculus_run(
    id TEXT PRIMARY KEY,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    mode INTEGER NOT NULL,
    state_json TEXT NOT NULL,
    closed INTEGER NOT NULL,
    updated_utc TEXT NOT NULL
);

CREATE TABLE native_oculus_entry(
    run_id TEXT PRIMARY KEY REFERENCES native_oculus_run(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    account_id INTEGER NOT NULL,
    mode INTEGER NOT NULL,
    day_key TEXT NOT NULL,
    week_key TEXT NOT NULL,
    entered_utc TEXT NOT NULL
);

CREATE TABLE native_oculus_reward(
    run_id TEXT PRIMARY KEY REFERENCES native_oculus_run(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    mode INTEGER NOT NULL,
    day_key TEXT NOT NULL,
    week_key TEXT NOT NULL,
    claimed_utc TEXT NOT NULL
);

CREATE TABLE native_exile_run(
    id TEXT PRIMARY KEY,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    mode INTEGER NOT NULL,
    state_json TEXT NOT NULL,
    closed INTEGER NOT NULL,
    updated_utc TEXT NOT NULL
);

CREATE TABLE native_exile_entry(
    run_id TEXT PRIMARY KEY REFERENCES native_exile_run(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    account_id INTEGER NOT NULL,
    mode INTEGER NOT NULL,
    day_key TEXT NOT NULL,
    week_key TEXT NOT NULL,
    entered_utc TEXT NOT NULL
);

CREATE TABLE native_exile_reward(
    run_id TEXT PRIMARY KEY REFERENCES native_exile_run(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    week_key TEXT NOT NULL,
    claimed_utc TEXT NOT NULL
);

CREATE TABLE native_evildomwar_run(
    id TEXT PRIMARY KEY,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    mode INTEGER NOT NULL,
    state_json TEXT NOT NULL,
    closed INTEGER NOT NULL,
    updated_utc TEXT NOT NULL
);

CREATE TABLE native_evildomwar_entry(
    run_id TEXT PRIMARY KEY REFERENCES native_evildomwar_run(id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    account_id INTEGER NOT NULL,
    mode INTEGER NOT NULL,
    day_key TEXT NOT NULL,
    week_key TEXT NOT NULL,
    entered_utc TEXT NOT NULL
);

CREATE TABLE native_account_receipt(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    domain TEXT NOT NULL,
    request_key TEXT NOT NULL,
    character_id INTEGER NOT NULL DEFAULT 0,
    opcode INTEGER NOT NULL DEFAULT 0,
    commodity INTEGER,
    cost INTEGER NOT NULL DEFAULT 0,
    fingerprint BLOB,
    reply BLOB NOT NULL,
    summary TEXT NOT NULL DEFAULT '',
    extra_json TEXT NOT NULL DEFAULT '',
    committed_utc TEXT NOT NULL DEFAULT '',
    PRIMARY KEY(account_id, domain, request_key)
);

CREATE TABLE native_character_receipt(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    domain TEXT NOT NULL,
    request_key TEXT NOT NULL,
    opcode INTEGER NOT NULL DEFAULT 0,
    fingerprint BLOB,
    reply BLOB NOT NULL,
    summary TEXT NOT NULL DEFAULT '',
    ref_id TEXT NOT NULL DEFAULT '',
    result_json TEXT NOT NULL DEFAULT '',
    committed_utc TEXT NOT NULL DEFAULT '',
    PRIMARY KEY(character_id, domain, request_key)
);

CREATE TABLE native_account_doc(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    domain TEXT NOT NULL,
    payload TEXT NOT NULL,
    updated_utc TEXT NOT NULL DEFAULT '',
    PRIMARY KEY(account_id, domain)
);

CREATE TABLE native_character_doc(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    domain TEXT NOT NULL,
    payload TEXT NOT NULL,
    updated_utc TEXT NOT NULL DEFAULT '',
    PRIMARY KEY(character_id, domain)
);

CREATE TABLE native_wedding_couple(
    couple_id INTEGER PRIMARY KEY AUTOINCREMENT,
    first_char_id INTEGER NOT NULL,
    second_char_id INTEGER NOT NULL,
    virtual_partner_name TEXT,
    virtual_partner_wire_name BLOB,
    virtual_partner_job INTEGER NOT NULL DEFAULT 0,
    virtual_partner_growth INTEGER NOT NULL DEFAULT 0,
    virtual_partner_level INTEGER NOT NULL DEFAULT 100,
    state INTEGER NOT NULL CHECK(state BETWEEN 1 AND 4),
    ring_level INTEGER NOT NULL DEFAULT -1 CHECK(ring_level BETWEEN -1 AND 5),
    ceremony_type INTEGER NOT NULL DEFAULT 0,
    ceremony_hall_area INTEGER NOT NULL DEFAULT 0,
    ceremony_at INTEGER NOT NULL DEFAULT 0,
    ceremony_channel INTEGER NOT NULL DEFAULT 0,
    ceremony_payer INTEGER NOT NULL DEFAULT 0,
    ceremony_gold INTEGER NOT NULL DEFAULT 0,
    booked_day INTEGER NOT NULL DEFAULT 0,
    invitations_left INTEGER NOT NULL DEFAULT 0,
    married_at INTEGER NOT NULL DEFAULT 0,
    created_at INTEGER NOT NULL DEFAULT 0,
    ceremony_gifts_sent INTEGER NOT NULL DEFAULT 0,
    ceremony_ends_at INTEGER NOT NULL DEFAULT 0,
    ceremony_viewers INTEGER NOT NULL DEFAULT 0,
    invited_guests TEXT NOT NULL DEFAULT '[]'
);

CREATE TABLE native_wedding_member(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    love_points INTEGER NOT NULL DEFAULT 0 CHECK(love_points >= 0),
    love_day INTEGER NOT NULL DEFAULT 0,
    capsule_gage INTEGER NOT NULL DEFAULT 0 CHECK(capsule_gage >= 0),
    capsule_owned INTEGER NOT NULL DEFAULT 0 CHECK(capsule_owned >= 0),
    capsule_taken INTEGER NOT NULL DEFAULT 0 CHECK(capsule_taken >= 0),
    unread_give_flag INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE native_wedding_healing(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    until_unix INTEGER NOT NULL
);

CREATE TABLE native_wedding_room_item(
    couple_id INTEGER NOT NULL REFERENCES native_wedding_couple(couple_id) ON DELETE CASCADE,
    position INTEGER NOT NULL CHECK(position BETWEEN 0 AND 65535),
    item_id INTEGER NOT NULL CHECK(item_id > 0),
    PRIMARY KEY(couple_id, position)
);

CREATE TABLE native_wedding_room_storage(
    couple_id INTEGER NOT NULL REFERENCES native_wedding_couple(couple_id) ON DELETE CASCADE,
    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 39),
    item_id INTEGER NOT NULL CHECK(item_id > 0),
    count INTEGER NOT NULL CHECK(count > 0),
    PRIMARY KEY(couple_id, slot)
);

CREATE TABLE native_wedding_room_tree(
    couple_id INTEGER PRIMARY KEY REFERENCES native_wedding_couple(couple_id) ON DELETE CASCADE,
    tree_index INTEGER NOT NULL,
    expires_at INTEGER NOT NULL,
    growth INTEGER NOT NULL,
    water_day INTEGER NOT NULL,
    waterings INTEGER NOT NULL
);

CREATE TABLE native_wedding_guest_comment(
    comment_id INTEGER PRIMARY KEY AUTOINCREMENT,
    couple_id INTEGER NOT NULL REFERENCES native_wedding_couple(couple_id) ON DELETE CASCADE,
    author_char_id INTEGER NOT NULL,
    author_wire_name BLOB NOT NULL,
    created_at INTEGER NOT NULL,
    comment_text BLOB NOT NULL
);

CREATE TABLE native_wedding_ceremony_gift(
    couple_id INTEGER NOT NULL REFERENCES native_wedding_couple(couple_id) ON DELETE CASCADE,
    giver_char_id INTEGER NOT NULL,
    gold INTEGER NOT NULL,
    rewarded INTEGER NOT NULL DEFAULT 0,
    comment_bytes BLOB NOT NULL DEFAULT X'',
    refund_json TEXT NOT NULL DEFAULT '',
    PRIMARY KEY(couple_id, giver_char_id)
);

CREATE TABLE native_event_center_config(
    id INTEGER PRIMARY KEY CHECK(id=1),
    document TEXT NOT NULL,
    version INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE native_pcroom_rental_day(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    day TEXT NOT NULL,
    character_id INTEGER NOT NULL,
    claimed_utc TEXT NOT NULL,
    PRIMARY KEY(account_id, day)
);

CREATE TABLE native_guild(
    guild_id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL UNIQUE,
    name_key TEXT NOT NULL UNIQUE,
    name_bytes BLOB NOT NULL CHECK(length(name_bytes) BETWEEN 1 AND 30),
    notice_bytes BLOB NOT NULL DEFAULT X'',
    promotion_bytes BLOB NOT NULL DEFAULT X'',
    homepage_bytes BLOB NOT NULL DEFAULT X'',
    emblem INTEGER NOT NULL DEFAULT 0 CHECK(emblem BETWEEN 0 AND 4294967295),
    aura_frame INTEGER NOT NULL DEFAULT 0 CHECK(aura_frame BETWEEN 0 AND 4294967295),
    aura_symbol INTEGER NOT NULL DEFAULT 0 CHECK(aura_symbol BETWEEN 0 AND 4294967295),
    recommend_channel INTEGER NOT NULL DEFAULT 0 CHECK(recommend_channel BETWEEN 0 AND 255),
    web_promotion INTEGER NOT NULL DEFAULT 0 CHECK(web_promotion IN (0,1)),
    dispositions INTEGER NOT NULL DEFAULT 0 CHECK(dispositions BETWEEN 0 AND 4294967295),
    join_policy INTEGER NOT NULL DEFAULT 1 CHECK(join_policy BETWEEN 0 AND 2),
    guild_points INTEGER NOT NULL DEFAULT 0 CHECK(guild_points BETWEEN 0 AND 2147483647),
    storage_capacity INTEGER NOT NULL DEFAULT 56 CHECK(storage_capacity BETWEEN 8 AND 256),
    created_at_unix INTEGER NOT NULL
);

CREATE TABLE native_guild_rank(
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    rank INTEGER NOT NULL CHECK(rank BETWEEN 0 AND 5),
    mask INTEGER NOT NULL CHECK(mask BETWEEN 0 AND 4294967295),
    name_bytes BLOB NOT NULL DEFAULT X'',
    PRIMARY KEY(guild_id, rank)
);

CREATE TABLE native_guild_member(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    rank INTEGER NOT NULL CHECK(rank BETWEEN 1 AND 5),
    memo_bytes BLOB NOT NULL DEFAULT X'',
    contribution INTEGER NOT NULL DEFAULT 0,
    weekly_contribution INTEGER NOT NULL DEFAULT 0,
    weekly_key TEXT NOT NULL DEFAULT '',
    monthly_contribution INTEGER NOT NULL DEFAULT 0,
    monthly_key TEXT NOT NULL DEFAULT '',
    is_representative INTEGER NOT NULL DEFAULT 0 CHECK(is_representative IN (0,1)),
    joined_at_unix INTEGER NOT NULL,
    last_seen_unix INTEGER NOT NULL
);

CREATE TABLE native_guild_application(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    message_bytes BLOB NOT NULL DEFAULT X'',
    applied_at_unix INTEGER NOT NULL
);

CREATE TABLE native_guild_visit(
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    day_key TEXT NOT NULL,
    visited_at_unix INTEGER NOT NULL,
    PRIMARY KEY(guild_id, character_id, day_key)
);

CREATE TABLE native_guild_content(
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    content_id INTEGER NOT NULL,
    purchased_at_unix INTEGER NOT NULL,
    expire_at_unix INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY(guild_id, content_id)
);

CREATE TABLE native_guild_hall(
    guild_id INTEGER PRIMARY KEY REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    experience INTEGER NOT NULL DEFAULT 0 CHECK(experience >= 0),
    today_experience INTEGER NOT NULL DEFAULT 0 CHECK(today_experience >= 0),
    today_day_key TEXT NOT NULL DEFAULT '',
    public_funds INTEGER NOT NULL DEFAULT 0 CHECK(public_funds BETWEEN 0 AND 4294967295),
    guild_crystal INTEGER NOT NULL DEFAULT 0 CHECK(guild_crystal BETWEEN 0 AND 4294967295)
);

CREATE TABLE native_guild_npc(
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    npc_id INTEGER NOT NULL,
    level INTEGER NOT NULL DEFAULT 1 CHECK(level BETWEEN 1 AND 255),
    upgrade_end_unix INTEGER NOT NULL DEFAULT 0,
    contract_end_unix INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY(guild_id, npc_id)
);

CREATE TABLE native_guild_benefit(
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    benefit_id INTEGER NOT NULL,
    character_id INTEGER NOT NULL DEFAULT 0,
    value INTEGER NOT NULL DEFAULT 0,
    end_unix INTEGER NOT NULL DEFAULT 0,
    claimed INTEGER NOT NULL DEFAULT 0 CHECK(claimed IN (0,1)),
    PRIMARY KEY(guild_id, benefit_id, character_id)
);

CREATE TABLE native_guild_trainer(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    benefit_id INTEGER NOT NULL,
    active INTEGER NOT NULL DEFAULT 0 CHECK(active IN (0,1)),
    PRIMARY KEY(character_id, benefit_id)
);

CREATE TABLE native_guild_storage_item(
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    cell INTEGER NOT NULL CHECK(cell BETWEEN 0 AND 255),
    template INTEGER NOT NULL CHECK(template BETWEEN 1 AND 4294967295),
    data INTEGER NOT NULL CHECK(data BETWEEN 0 AND 4294967295),
    durability INTEGER NOT NULL CHECK(durability BETWEEN 0 AND 65535),
    upgrade INTEGER NOT NULL DEFAULT 0,
    amplify_type INTEGER NOT NULL DEFAULT 0,
    amplify_value INTEGER NOT NULL DEFAULT 0,
    enchant INTEGER NOT NULL DEFAULT 0,
    enchant_level INTEGER NOT NULL DEFAULT 0,
    forge INTEGER NOT NULL DEFAULT 0,
    sockets BLOB,
    cargo_locked INTEGER NOT NULL DEFAULT 0,
    seal_state INTEGER NOT NULL DEFAULT 0,
    custom_ability_grades INTEGER NOT NULL DEFAULT 0,
    magic_seal BLOB,
    clear_avatar INTEGER NOT NULL DEFAULT 0,
    equipment_sockets INTEGER NOT NULL DEFAULT 0,
    guild_medal_gems INTEGER NOT NULL DEFAULT 0,
    avatar_color INTEGER NOT NULL DEFAULT 0,
    change_ability INTEGER NOT NULL DEFAULT 0,
    pending_change_ability INTEGER NOT NULL DEFAULT 0,
    amalgamation INTEGER NOT NULL DEFAULT 0,
    daily_delete_at INTEGER NOT NULL DEFAULT 0,
    instance_state TEXT NOT NULL DEFAULT '',
    PRIMARY KEY(guild_id, cell)
);

CREATE TABLE native_guild_storage_log(
    log_id INTEGER PRIMARY KEY AUTOINCREMENT,
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    at_unix INTEGER NOT NULL,
    action INTEGER NOT NULL CHECK(action IN (1,2)),
    actor_name_bytes BLOB NOT NULL,
    item_id INTEGER NOT NULL,
    count INTEGER NOT NULL
);

CREATE TABLE native_guild_chat_log(
    log_id INTEGER PRIMARY KEY AUTOINCREMENT,
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    sender_name_bytes BLOB NOT NULL,
    text_bytes BLOB NOT NULL,
    at_unix INTEGER NOT NULL
);

CREATE TABLE native_guild_event_log(
    log_id INTEGER PRIMARY KEY AUTOINCREMENT,
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    at_unix INTEGER NOT NULL,
    type INTEGER NOT NULL,
    actor_name_bytes BLOB NOT NULL,
    value INTEGER NOT NULL,
    extra INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE native_guild_dungeon(
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    dungeon_id INTEGER NOT NULL,
    gauge INTEGER NOT NULL DEFAULT 0,
    updated_at_unix INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY(guild_id, dungeon_id)
);

CREATE TABLE native_guild_contrib_detail(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    guild_id INTEGER NOT NULL REFERENCES native_guild(guild_id) ON DELETE CASCADE,
    category INTEGER NOT NULL CHECK(category BETWEEN 0 AND 10),
    week_key TEXT NOT NULL DEFAULT '',
    weekly_val INTEGER NOT NULL DEFAULT 0,
    month_key TEXT NOT NULL DEFAULT '',
    monthly_val INTEGER NOT NULL DEFAULT 0,
    total_val INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY(character_id, category)
);

CREATE TABLE native_guild_weekly_settlement(
    character_id INTEGER NOT NULL REFERENCES character(id) ON DELETE CASCADE,
    week_key TEXT NOT NULL,
    contribution INTEGER NOT NULL DEFAULT 0,
    coins_granted INTEGER NOT NULL DEFAULT 0,
    settled_at_unix INTEGER NOT NULL,
    PRIMARY KEY(character_id, week_key)
);

CREATE TABLE native_guild_leave(
    character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
    left_at_unix INTEGER NOT NULL
);

CREATE TABLE native_auction_favorite(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    template INTEGER NOT NULL CHECK(template BETWEEN 1 AND 4294967295),
    position INTEGER NOT NULL CHECK(position BETWEEN 0 AND 9),
    PRIMARY KEY(account_id, template),
    UNIQUE(account_id, position)
);

CREATE TABLE native_epic_piece(
    account_id INTEGER NOT NULL REFERENCES account(id) ON DELETE CASCADE,
    template INTEGER NOT NULL CHECK(template BETWEEN 1 AND 4294967295),
    amount INTEGER NOT NULL CHECK(amount BETWEEN 1 AND 2147483647),
    PRIMARY KEY(account_id, template)
);

CREATE UNIQUE INDEX idx_native_weiyang_mail_pending_identity
    ON native_weiyang_mail_instance(identity) WHERE pending = 1;

CREATE INDEX native_dungeon_run_live_character
    ON native_dungeon_run(character_id) WHERE returned_utc IS NULL AND abandoned_utc IS NULL;

CREATE INDEX native_dungeon_run_compact_pending
    ON native_dungeon_run(character_id) WHERE (returned_utc IS NOT NULL OR abandoned_utc IS NOT NULL) AND length(state_json) > 1024;

CREATE INDEX native_dungeon_clear_character_difficulty
    ON native_dungeon_clear(character_id, dungeon_id, difficulty);

CREATE INDEX native_dungeon_clear_character_cleared
    ON native_dungeon_clear(character_id, cleared_utc);

CREATE INDEX native_account_receipt_cash_limits
    ON native_account_receipt(account_id, commodity) WHERE domain='cash' AND commodity IS NOT NULL;

CREATE INDEX ix_native_fatigue_recovery_daily
    ON native_fatigue_recovery(character_id, day, template);

CREATE INDEX ix_native_item_daily_due
    ON native_item_daily(account_id, expires_at);

CREATE INDEX ix_native_skin_weapon_card_due
    ON native_skin_weapon_card(character_id, expires_at) WHERE expires_at > 0;

CREATE INDEX native_mail_character
    ON native_mail(character_id, id);

CREATE INDEX native_market_search
    ON native_market_listing(venue, template, id) WHERE quantity > 0;

CREATE INDEX native_market_owner
    ON native_market_listing(account_id, venue, character_id, id) WHERE quantity > 0;

CREATE INDEX native_channel3_mail_owner
    ON native_channel3_mail(character_id, delivered);

CREATE INDEX native_night_revelation_entry_char
    ON native_night_revelation_entry(character_id, day);

CREATE INDEX native_night_revelation_entry_owner
    ON native_night_revelation_entry(owner, week);

CREATE INDEX native_night_revelation_reward_owner
    ON native_night_revelation_reward(owner, week);

CREATE INDEX native_week_dungeon_entry_owner
    ON native_week_dungeon_entry(owner, dungeon_id, week);

CREATE INDEX native_valley_entry_char
    ON native_valley_entry(character_id, group_id, day);

CREATE UNIQUE INDEX native_black1_active
    ON native_black1_run(character_id) WHERE closed = 0;

CREATE INDEX native_black1_entry_owner
    ON native_black1_entry(character_id, week_key, day_key);

CREATE UNIQUE INDEX native_evildomwar_active
    ON native_evildomwar_run(character_id) WHERE closed = 0;

CREATE INDEX native_evildomwar_entry_owner
    ON native_evildomwar_entry(character_id, week_key, day_key);

CREATE UNIQUE INDEX native_exile_active
    ON native_exile_run(character_id) WHERE closed = 0;

CREATE INDEX native_exile_entry_owner
    ON native_exile_entry(character_id, week_key, day_key);

CREATE UNIQUE INDEX native_oculus_active
    ON native_oculus_run(character_id) WHERE closed = 0;

CREATE INDEX native_oculus_entry_owner
    ON native_oculus_entry(character_id, week_key, day_key);

CREATE INDEX native_oculus_reward_owner
    ON native_oculus_reward(character_id, week_key, day_key);

CREATE UNIQUE INDEX native_raid2_active
    ON native_raid2_run(character_id) WHERE closed = 0;

CREATE INDEX native_raid2_history
    ON native_raid2_run(character_id, kind, started_utc, cleared_utc);

CREATE INDEX native_raid2_phase_owner
    ON native_raid2_phase_reward(character_id, cleared_utc);

CREATE UNIQUE INDEX native_raid3_active
    ON native_raid3_run(character_id) WHERE closed = 0;

CREATE INDEX native_raid3_history
    ON native_raid3_run(character_id, kind, started_utc, cleared_utc);

CREATE INDEX native_raid3_phase_owner
    ON native_raid3_phase_reward(character_id, cleared_utc);

CREATE INDEX native_wiring_raid_clear_owner
    ON native_wiring_raid_clear(character_id, kind, mode, dungeon_id, difficulty);

CREATE UNIQUE INDEX native_wiring_raid_terminal
    ON native_wiring_raid_clear(raid_id) WHERE terminal = 1;

CREATE INDEX idx_native_wedding_couple_first
    ON native_wedding_couple(first_char_id);

CREATE INDEX idx_native_wedding_couple_second
    ON native_wedding_couple(second_char_id);

CREATE INDEX idx_native_wedding_comment_couple
    ON native_wedding_guest_comment(couple_id, comment_id);

CREATE INDEX native_guild_member_by_guild
    ON native_guild_member(guild_id, rank, joined_at_unix);

CREATE INDEX native_guild_app_by_guild
    ON native_guild_application(guild_id, applied_at_unix);

CREATE INDEX native_guild_storage_log_idx
    ON native_guild_storage_log(guild_id, log_id DESC);

CREATE INDEX native_guild_chat_log_idx
    ON native_guild_chat_log(guild_id, log_id DESC);

CREATE INDEX native_guild_event_log_idx
    ON native_guild_event_log(guild_id, log_id DESC);

CREATE TRIGGER native_weiyang_mail_claimed AFTER UPDATE OF claimed_utc ON native_mail
WHEN OLD.claimed_utc IS NULL AND NEW.claimed_utc IS NOT NULL
BEGIN
    UPDATE native_weiyang_mail_instance SET pending=0 WHERE mail_id=NEW.id;
END;

CREATE TRIGGER native_adventure_progress_insert AFTER INSERT ON native_progress
BEGIN
    INSERT INTO native_adventure_account(account_id) SELECT account_id FROM character WHERE id=NEW.character_id
        AND NOT EXISTS(SELECT 1 FROM native_adventure_account WHERE account_id=character.account_id);
    UPDATE native_adventure_account SET experience=experience+
        MAX(0,NEW.experience/10*3+NEW.experience%10*3/10-COALESCE((SELECT experience/10*3+experience%10*3/10 FROM native_adventure_high WHERE character_id=NEW.character_id),0))
        WHERE account_id=(SELECT account_id FROM character WHERE id=NEW.character_id);
    INSERT INTO native_adventure_high VALUES(NEW.character_id,NEW.experience)
        ON CONFLICT(character_id) DO UPDATE SET experience=MAX(experience,excluded.experience);
END;

CREATE TRIGGER native_adventure_progress_update AFTER UPDATE OF experience ON native_progress
BEGIN
    INSERT INTO native_adventure_account(account_id) SELECT account_id FROM character WHERE id=NEW.character_id
        AND NOT EXISTS(SELECT 1 FROM native_adventure_account WHERE account_id=character.account_id);
    UPDATE native_adventure_account SET experience=experience+
        MAX(0,NEW.experience/10*3+NEW.experience%10*3/10-COALESCE((SELECT experience/10*3+experience%10*3/10 FROM native_adventure_high WHERE character_id=NEW.character_id),0))
        WHERE account_id=(SELECT account_id FROM character WHERE id=NEW.character_id);
    INSERT INTO native_adventure_high VALUES(NEW.character_id,NEW.experience)
        ON CONFLICT(character_id) DO UPDATE SET experience=MAX(experience,excluded.experience);
END;

CREATE TRIGGER native_cash_skin_owner_insert
BEFORE INSERT ON native_cash_skin_owned
WHEN NEW.character_id<>0 AND NOT EXISTS(SELECT 1 FROM character WHERE id=NEW.character_id AND account_id=NEW.account_id)
BEGIN SELECT RAISE(ABORT,'cash_skin_character_owner_mismatch'); END;

CREATE TRIGGER native_cash_skin_owner_update
BEFORE UPDATE ON native_cash_skin_owned
WHEN NEW.character_id<>0 AND NOT EXISTS(SELECT 1 FROM character WHERE id=NEW.character_id AND account_id=NEW.account_id)
BEGIN SELECT RAISE(ABORT,'cash_skin_character_owner_mismatch'); END;

CREATE TRIGGER native_cash_skin_character_cleanup
AFTER DELETE ON character
BEGIN DELETE FROM native_cash_skin_owned WHERE account_id=OLD.account_id AND character_id=OLD.id; END;

CREATE TRIGGER native_skin_dynamic_insert BEFORE INSERT ON native_item
WHEN NEW.data<>1 AND EXISTS(SELECT 1 FROM native_skin_dynamic_template WHERE template=NEW.template)
BEGIN SELECT RAISE(ABORT,'skin_dynamic_ticket_cannot_stack'); END;

CREATE TRIGGER native_skin_dynamic_update BEFORE UPDATE ON native_item
WHEN NEW.data<>1 AND EXISTS(SELECT 1 FROM native_skin_dynamic_template WHERE template=NEW.template)
BEGIN SELECT RAISE(ABORT,'skin_dynamic_ticket_cannot_stack'); END;

CREATE TRIGGER native_skin_vault_insert BEFORE INSERT ON native_account_vault_item
WHEN NEW.data<>1 AND EXISTS(SELECT 1 FROM native_skin_dynamic_template WHERE template=NEW.template)
BEGIN SELECT RAISE(ABORT,'skin_dynamic_ticket_cannot_stack'); END;

CREATE TRIGGER native_skin_vault_update BEFORE UPDATE ON native_account_vault_item
WHEN NEW.data<>1 AND EXISTS(SELECT 1 FROM native_skin_dynamic_template WHERE template=NEW.template)
BEGIN SELECT RAISE(ABORT,'skin_dynamic_ticket_cannot_stack'); END;

CREATE TRIGGER native_skin_mail_identity_insert BEFORE INSERT ON native_mail
WHEN EXISTS(SELECT 1 FROM native_skin_dynamic_template WHERE template=NEW.template)
  AND (NEW.data<>1 OR NEW.durability<>0 OR NEW.enchant NOT BETWEEN 1 AND 4294967294
    OR NEW.upgrade<>0 OR NEW.amplify_type<>0 OR NEW.amplify_value<>0 OR NEW.enchant_level<>0 OR NEW.forge<>0)
BEGIN SELECT RAISE(ABORT,'skin_dynamic_mail_identity_required'); END;

CREATE TRIGGER native_skin_mail_identity_update BEFORE UPDATE OF template,data,durability,
    upgrade,amplify_type,amplify_value,enchant,enchant_level,forge,claimed_utc ON native_mail
WHEN EXISTS(SELECT 1 FROM native_skin_dynamic_template WHERE template=NEW.template)
  AND (NEW.data<>1 OR NEW.durability<>0 OR NEW.enchant NOT BETWEEN 1 AND 4294967294
    OR NEW.upgrade<>0 OR NEW.amplify_type<>0 OR NEW.amplify_value<>0 OR NEW.enchant_level<>0 OR NEW.forge<>0)
BEGIN SELECT RAISE(ABORT,'skin_dynamic_mail_identity_required'); END;

CREATE TRIGGER native_skin_pet_deadline_removed AFTER DELETE ON native_item
WHEN EXISTS(SELECT 1 FROM native_skin_pet_instance
    WHERE character_id=OLD.character_id AND handle=OLD.data AND template=OLD.template)
  AND NOT EXISTS(SELECT 1 FROM native_item_daily WHERE scope=0 AND holder=OLD.character_id
    AND template=OLD.template AND data=OLD.data)
BEGIN
    DELETE FROM native_creature WHERE character_id=OLD.character_id AND handle=OLD.data AND template=OLD.template;
    DELETE FROM native_skin_pet_instance WHERE character_id=OLD.character_id AND handle=OLD.data AND template=OLD.template;
END;

CREATE TRIGGER native_adventure_capsule_insert AFTER INSERT ON native_progress
WHEN NEW.level=100 AND NEW.experience>5317313722
BEGIN
    INSERT INTO native_adventure_growth_capsule(account_id,experience)
SELECT account_id, MIN(1169149500, NEW.experience-5317313722) FROM character WHERE id=NEW.character_id
ON CONFLICT(account_id) DO UPDATE SET experience=MIN(1169149500,experience+excluded.experience)
WHERE experience < 1169149500;
END;

CREATE TRIGGER native_adventure_capsule_update AFTER UPDATE OF experience ON native_progress
WHEN NEW.level=100 AND NEW.experience>MAX(OLD.experience,5317313722)
BEGIN
    INSERT INTO native_adventure_growth_capsule(account_id,experience)
SELECT account_id, MIN(1169149500, NEW.experience-MAX(OLD.experience,5317313722)) FROM character WHERE id=NEW.character_id
ON CONFLICT(account_id) DO UPDATE SET experience=MIN(1169149500,experience+excluded.experience)
WHERE experience < 1169149500;
END;
