#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include "native_abi.h"
#include "skill_object.h"
#include "native_adapter.h"
#include "skill_registry.h"
#include "registrar_hook.h"
#include "call_hook.h"
#include <cassert>
#include <cstring>
#include <limits>
#include <functional>
#include <algorithm>

using namespace fi115::abi;
namespace {
int mock_costs = 0, mock_states = 0, mock_rules = 0;
bool mock_gate_enabled = true;
std::int32_t mock_rule_result = 0;
std::array<std::byte, 5640> mock_definition{};
std::uintptr_t mock_context = reinterpret_cast<std::uintptr_t>(mock_definition.data());
std::uintptr_t mock_actor = 0, mock_current = 0;
std::int32_t mock_column_value = -10;
std::uint32_t expected_column = 3;
int stun_column_value = 0, expected_stun_ms = 250, stun_applies = 0;
bool target_invulnerable = false;
bool wind_test_mode = false;
bool visual_test_mode = false, visual_enabled = true;
std::array<std::byte, 728> visual_bytes{};
std::uint32_t visual_id = 42;
int visual_moves = 0, visual_stops = 0;
std::int32_t visual_position[3]{};
std::function<void()> visual_move_callback;
int wind_strikes = 0, wind_releases = 0, wind_copies = 0;
std::function<void()> wind_strike_callback;
std::vector<unsigned> wind_markers;
std::map<std::uintptr_t, std::unique_ptr<std::array<std::byte, 1040>>> wind_attacks;
SharedObject* __fastcall attack_shared(SharedObject* out) {
    auto bytes = std::make_unique<std::array<std::byte, 1040>>();
    const auto pointer = reinterpret_cast<std::uintptr_t>(bytes->data());
    wind_attacks.emplace(pointer, std::move(bytes));
    *out = {pointer, pointer};
    return out;
}
std::uintptr_t __fastcall attack_copy(std::uintptr_t out, std::uintptr_t source) {
    assert(wind_attacks.count(out) && source == mock_current);
    std::memcpy(reinterpret_cast<void*>(out), reinterpret_cast<void*>(source), 1040);
    ++wind_copies;
    return out;
}
std::uintptr_t expected_stun_owner = 0;
std::function<void()> stun_callback, invulnerable_callback;
bool static_span_mode = false;
bool battle_test_mode = false;
int mock_level_value = 1;
int battle_level_reads = 0;
std::function<void()> battle_level_callback;
std::array<std::byte, 240> sibling_definition{};
int sibling_level = 0;
std::map<int, std::map<unsigned, int>> battle_columns;
struct StaticTestNode { std::uintptr_t left, parent, right; std::uint8_t color, nil; std::uint16_t padding; int key; };
struct BattleDefinition {
    std::array<std::byte, 7000> bytes{};
    std::vector<StaticTestNode> nodes;
    void build(const std::map<unsigned, int>& values) {
        nodes.resize(values.size() + 1);
        const auto head = reinterpret_cast<std::uintptr_t>(nodes.data());
        for (auto& node : nodes) node.left = node.parent = node.right = head;
        nodes[0].nil = 1;
        if (nodes.size() > 1) nodes[0].parent = reinterpret_cast<std::uintptr_t>(&nodes[1]);
        std::size_t i = 1;
        for (const auto& value : values) {
            nodes[i].key = static_cast<int>(value.first);
            if (i + 1 < nodes.size()) nodes[i].right = reinterpret_cast<std::uintptr_t>(&nodes[i + 1]);
            ++i;
        }
        std::memcpy(bytes.data() + 3904, &head, sizeof(head));
    }
};
std::map<int, BattleDefinition> battle_definitions;
std::uint32_t selected_motion = 0;
int mock_selections = 0, mock_damage_sets = 0, mock_clears = 0, mock_hit_resets = 0;
float mock_damage = 0;
float mock_native_total = 50000;
int damage_reads = 0;
std::int32_t expected_damage_index = -1;
float __fastcall damage_value(std::uintptr_t def, DamageSelector* selector) {
    assert(def == mock_context && selector->name.length == 0 && selector->name.capacity == 7);
    assert(selector->name.storage.small[0] == 0 && selector->index == expected_damage_index);
    assert(selector->level == -1 && selector->option44 == 1 && selector->option48 == 1);
    assert(selector->damage_type == 2 && selector->enabled == 1 && selector->hits == 1);
    assert(!selector->names_begin && !selector->names_end && !selector->names_capacity && !selector->context);
    selector->damage_type = 0;
    ++damage_reads;
    return mock_native_total * selector->factor - 100.0f;
}
std::array<std::uintptr_t, primary_vtable_entries + 1> original_table{};
std::array<std::uint32_t, 4> object_control{};
std::uintptr_t object_actor = 0;
bool eligible_enabled = true, bad_constructor_id = false;
bool destroy_during_registration = false;
int mock_exits = 0;
int mock_allocations = 0, mock_destructions = 0, mock_registrations = 0;
SkillObject* native_destruction_target = nullptr;
const Callbacks* registry_callbacks = nullptr;
std::uintptr_t registered_address = 0;
int expected_phase = 2;
bool start_during_registration = false;
std::int32_t mock_state = 141, mock_vp = 0;
bool mock_has_vp = false, missing_definition = false, resolver_throws = false;
int vp_reads = 0, registry_faults = 0;
int native_hits = 0, observed_hits = 0;
bool hit_observer_throws = false, exit_during_hit = false;
void __fastcall native_hit(std::uintptr_t object, std::uintptr_t target, std::uintptr_t info,
                           std::uint8_t flag, std::uint8_t extra) {
    assert(target && info == 0x123456 && flag == 7 && extra == 9);
    ++native_hits;
    if (exit_during_hit) {
        using Exit = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uint32_t, std::uint32_t);
        reinterpret_cast<Exit>(registry_callbacks->exit)(object, 141, 0);
    }
}
void observe_hit(std::uintptr_t actor, const fi115::Program& program, fi115::Form form,
                 std::uintptr_t target, std::uintptr_t info, void* context) {
    assert(actor == object_actor && target != actor && program.id == 286 && form == fi115::Form::Base);
    assert(info == 0x123456 && context == &observed_hits && native_hits > observed_hits);
    ++observed_hits;
    if (hit_observer_throws) throw 1;
}
int registrar_calls = 0, registrar_after = 0, registrar_errors = 0;
bool registrar_throws = false;
std::uintptr_t __fastcall test_registrar(std::uintptr_t actor) { assert(actor == 0x123); ++registrar_calls; return 0x123456789ABC; }
void after_registrar(std::uintptr_t actor, void* ctx) {
    assert(actor == 0x123 && ctx == &registrar_calls && registrar_calls == registrar_after + 1);
    ++registrar_after;
    if (registrar_throws) throw 1;
}
void registrar_fault(std::uintptr_t actor, void* ctx) { assert(actor == 0x123 && ctx == &registrar_calls); ++registrar_errors; }
std::array<std::byte, 1120> mock_motion{};
std::array<std::int32_t, 4> motion_control{};
int mock_motion_gets = 0, mock_motion_releases = 0, mock_motion_checks = 0;
bool missing_motion = false, wrong_motion_return = false, unreadable_motion = false;
int mock_facing = 1, mock_effects = 0, mock_stands = 0;
std::uint32_t expected_stand_flag = 1, clock_tick = 0;
std::array<std::byte, 640> movement_component{};
bool missing_component = false, adapter_effect = false;
float last_velocity = 0;
int velocity_sets = 0;
float axis_velocity[3]{};
bool input_keys[6]{};
std::array<std::uintptr_t, 11> input_table{};
std::array<std::byte, 64> input_controller{};
std::array<std::byte, 28> input_history{};
std::uintptr_t expected_input_actor = 0;
void __fastcall set_facing(std::uintptr_t actor, unsigned value);
std::uintptr_t __fastcall sibling(std::uintptr_t, std::uint32_t id) {
    assert(id == 314); return reinterpret_cast<std::uintptr_t>(sibling_definition.data());
}
std::int32_t __fastcall sibling_learned(std::uintptr_t def, std::uint32_t mode) {
    assert(def == reinterpret_cast<std::uintptr_t>(sibling_definition.data()) && mode == 1); return sibling_level;
}
std::uintptr_t __fastcall get_input(std::uintptr_t actor) {
    assert(actor == expected_input_actor);
    return reinterpret_cast<std::uintptr_t>(input_controller.data());
}
std::uint8_t __fastcall key_state(std::uintptr_t controller, int command, std::uint8_t transition) {
    assert(controller == reinterpret_cast<std::uintptr_t>(input_controller.data()) && command >= 0 && command < 6 && !transition);
    return input_keys[command] ? 1 : 0;
}
std::function<void()> velocity_callback, position_callback, motion_callback, clock_callback;
struct TargetFixture {
    std::uintptr_t vtable = 1;
    std::array<std::byte, 340> padding{};
    std::uint32_t type = 0x111;
    std::int32_t x = 0, y = 0, z = 0;
    std::int64_t hp = 100;
    bool enemy = true;
};
static_assert(offsetof(TargetFixture, type) == 348);
std::uintptr_t mock_scene = 0;
std::function<void()> enemy_callback;
struct GrabStatusFixture {
    std::array<std::byte, 1712> bytes{};
    std::array<std::uint32_t, 4> control{};
    std::uintptr_t actor = 0;
    std::uint64_t key = 0;
    bool attached = false;
};
GrabStatusFixture grabbed_status, grabbed_guard;
std::array<GrabStatusFixture, 4> attraction_status;
std::array<GrabStatusFixture, 4> hold_status;
std::array<std::uintptr_t, 171> hold_table{};
bool hold_allowed = true, hold_wrong_identity = false;
int hold_creates = 0, hold_configures = 0;
std::uintptr_t expected_hold_owner = 0;
std::function<void()> hold_eligible_callback;
std::array<std::uintptr_t, 171> attraction_table{};
int attraction_creates = 0, attraction_dx = 0, attraction_dy = 0, attraction_interval = 0;
float attraction_speed_x = 0, attraction_speed_y = 0;
std::array<std::uintptr_t, 171> grabbed_status_table{};
bool grab_allowed = true, grab_reject_attach = false;
int grabbed_strikes = 0;
std::function<void()> grab_remove_callback;
GrabStatusFixture& grab_fixture(std::uintptr_t object) {
    if (object == reinterpret_cast<std::uintptr_t>(grabbed_status.bytes.data())) return grabbed_status;
    for (auto& status : attraction_status)
        if (object == reinterpret_cast<std::uintptr_t>(status.bytes.data())) return status;
    for (auto& status : hold_status)
        if (object == reinterpret_cast<std::uintptr_t>(status.bytes.data())) return status;
    assert(object == reinterpret_cast<std::uintptr_t>(grabbed_guard.bytes.data()));
    return grabbed_guard;
}
void __fastcall grab_identity() {}
void __fastcall grab_damage() {}
void __fastcall attraction_identity() {}
ActiveStatusInfo* __fastcall active_status_init(ActiveStatusInfo* info) {
    *info = {}; info->vtable = 0xABCDEF; info->native40[0] = std::byte{0x5A}; return info;
}
std::uint8_t __fastcall invulnerable(std::uintptr_t target) {
    assert(target);
    auto pending = std::move(invulnerable_callback); invulnerable_callback = {};
    if (pending) pending();
    return target_invulnerable;
}
void __fastcall active_status_apply(std::uintptr_t target, ActiveStatusInfo* info) {
    assert(target && info && info->vtable == 0xABCDEF && info->native40[0] == std::byte{0x5A});
    assert(info->type == 3 && info->chance == 100 && info->level == 1 && info->source == expected_stun_owner);
    assert(info->duration == expected_stun_ms);
    ++stun_applies;
    auto pending = std::move(stun_callback); stun_callback = {};
    if (pending) pending();
}
void __fastcall unused();
void __fastcall hold_identity() { assert(false); } // Address identity only; never invoked.
SharedObject* __fastcall hold_construct(SharedObject* out, const std::uint32_t* kind) {
    assert(*kind == 143);
    for (auto& status : hold_status) {
        if (status.control[2]) continue;
        status = {};
        const auto table = reinterpret_cast<std::uintptr_t>(hold_table.data());
        std::memcpy(status.bytes.data(), &table, sizeof(table));
        hold_table[0] = reinterpret_cast<std::uintptr_t>(hold_wrong_identity ? &unused : &hold_identity);
        status.control[2] = 1;
        *out = {reinterpret_cast<std::uintptr_t>(status.bytes.data()), reinterpret_cast<std::uintptr_t>(status.control.data())};
        ++hold_creates;
        return out;
    }
    assert(false); return nullptr;
}
std::uint8_t __fastcall hold_eligible(std::uintptr_t skill, std::uintptr_t target, std::uint32_t id) {
    assert(skill && target && id == reinterpret_cast<SkillPrefix*>(skill)->id);
    expected_hold_owner = reinterpret_cast<SkillPrefix*>(skill)->owner_alias - 48;
    auto pending = std::move(hold_eligible_callback); hold_eligible_callback = {};
    if (pending) pending();
    return hold_allowed;
}
std::uint32_t __fastcall actor_native_id(std::uintptr_t actor) {
    if (visual_test_mode && actor == reinterpret_cast<std::uintptr_t>(visual_bytes.data())) return visual_id;
    assert(actor == expected_hold_owner); return 0xFEDC1234;
}
void __fastcall hold_origin(std::uintptr_t object, const std::uint32_t* origin) {
    grab_fixture(object);
    assert(origin[0] == 1 && origin[1] == 0xFEDC1234 && origin[2] == 286 && origin[3] == 0);
}
void __fastcall hold_configure(std::uintptr_t object, std::uint8_t a, std::uint8_t b, std::uint8_t c,
    int d, int e, int f, std::uint32_t g) {
    grab_fixture(object);
    assert(a == 1 && b == 0 && c == 1 && d == 0 && e == 300 && f == 4 && g == 0);
    ++hold_configures;
}
SharedObject* __fastcall attraction_construct(SharedObject* out, const std::uint32_t* kind) {
    assert(*kind == 80);
    for (auto& status : attraction_status) {
        if (status.control[2]) continue;
        status = {};
        const auto table = reinterpret_cast<std::uintptr_t>(attraction_table.data());
        std::memcpy(status.bytes.data(), &table, sizeof(table));
        status.control[2] = 1;
        *out = {reinterpret_cast<std::uintptr_t>(status.bytes.data()), reinterpret_cast<std::uintptr_t>(status.control.data())};
        ++attraction_creates;
        return out;
    }
    assert(false); return nullptr;
}
void __fastcall attraction_configure(std::uintptr_t object, std::uintptr_t actor, std::uint8_t relative,
    int dx, int dy, float speed_x, float speed_y, std::uint8_t enabled, int interval) {
    grab_fixture(object);
    assert(actor == expected_input_actor && relative == 1 && enabled == 1);
    attraction_dx = dx; attraction_dy = dy; attraction_speed_x = speed_x; attraction_speed_y = speed_y;
    attraction_interval = interval;
}
void __fastcall attraction_end_at_goal(std::uintptr_t object, std::uint8_t enabled) {
    grab_fixture(object); assert(enabled == 1);
}
SharedObject* __fastcall grab_construct(SharedObject* out, const std::uint32_t* kind) {
    assert(*kind == 188 || *kind == 421);
    auto& f = *kind == 188 ? grabbed_status : grabbed_guard;
    assert(!f.attached && !f.control[2]);
    f = {};
    const auto table = reinterpret_cast<std::uintptr_t>(grabbed_status_table.data());
    std::memcpy(f.bytes.data(), &table, sizeof(table));
    f.control[2] = 1;
    *out = {reinterpret_cast<std::uintptr_t>(f.bytes.data()), reinterpret_cast<std::uintptr_t>(f.control.data())};
    return out;
}
void __fastcall grab_rates(std::uintptr_t p, int a, int b) {
    assert(&grab_fixture(p) == &grabbed_status && a == 150 && b == 150);
}
void __fastcall grab_flags(std::uintptr_t p, std::uint8_t a, std::uint8_t b, std::uint8_t c) {
    assert(&grab_fixture(p) == &grabbed_status && a == 1 && b == 1 && c == 1);
}
void __fastcall grab_enabled(std::uintptr_t p, std::uint8_t enabled) { assert(&grab_fixture(p) == &grabbed_status && enabled == 1); }
void __fastcall grabbed_guard_rates(std::uintptr_t p, int a, int b, int c) {
    assert(&grab_fixture(p) == &grabbed_guard && !a && !b && !c);
}
void __fastcall grabbed_guard_flag(std::uintptr_t p, std::uint8_t enabled) { assert(&grab_fixture(p) == &grabbed_guard && enabled == 1); }
void __fastcall grabbed_duration(std::uintptr_t p, int duration) { grab_fixture(p); assert(duration == 3000); }
std::uint8_t __fastcall grab_present(std::uintptr_t actor, std::uint64_t key, std::uintptr_t source, int stacks) {
    assert(!source && stacks == -1);
    for (const auto& status : hold_status)
        if (status.attached && status.actor == actor && status.key == key) return 1;
    for (const auto& status : attraction_status)
        if (status.attached && status.actor == actor && status.key == key) return 1;
    return (grabbed_status.attached && grabbed_status.actor == actor && grabbed_status.key == key) ||
        (grabbed_guard.attached && grabbed_guard.actor == actor && grabbed_guard.key == key);
}
void __fastcall grab_attach(std::uintptr_t actor, std::uintptr_t object, std::uintptr_t source, std::uint8_t flag,
    std::uintptr_t* empty, std::uint64_t key, int stacks, std::uintptr_t zero, int last) {
    auto& f = grab_fixture(object);
    assert(actor && source && !flag && empty && !*empty && stacks == -1 && !zero && !last);
    if (grab_reject_attach) return;
    f.attached = true; f.actor = actor; f.key = key;
    f.bytes[292] = std::byte{1};
    std::memcpy(f.bytes.data() + 320, &key, sizeof(key));
}
std::uintptr_t __fastcall grab_manager(std::uintptr_t actor) { return actor; }
void __fastcall grab_remove(std::uintptr_t manager, std::uintptr_t object) {
    auto& f = grab_fixture(object); assert(manager == f.actor && f.attached);
    f.attached = false; f.bytes[292] = std::byte{0};
    auto pending = std::move(grab_remove_callback); grab_remove_callback = {};
    if (pending) pending();
}
std::uint8_t __fastcall can_grab(std::uintptr_t target, std::uintptr_t actor, std::uint8_t ordinary) {
    assert(target && actor == mock_actor && ordinary == 1); return grab_allowed;
}
void __fastcall set_object_axis(std::uintptr_t target, unsigned axis, int value) {
    assert(axis < 3);
    if (visual_test_mode && target == reinterpret_cast<std::uintptr_t>(visual_bytes.data())) {
        ++visual_moves; visual_position[axis] = value;
        auto pending = std::move(visual_move_callback); visual_move_callback = {};
        if (pending) pending();
        return;
    }
    auto& f = *reinterpret_cast<TargetFixture*>(target);
    if (axis == 0) f.x = value;
    else if (axis == 1) f.y = value;
    else f.z = value;
}
std::uintptr_t __fastcall grab_strike(std::uintptr_t actor, std::uintptr_t target, std::uintptr_t attack,
    int id, int category, std::uint8_t check, std::uint8_t flag, int mask, std::uint8_t extra) {
    if (wind_test_mode) {
        assert(actor == mock_actor && target && wind_attacks.count(attack) && attack != mock_current && id == 302);
        assert(category == -1 && check == 1 && !flag && mask == 30582 && !extra);
        ++wind_strikes;
        wind_markers.push_back(static_cast<unsigned>(*reinterpret_cast<std::byte*>(attack)));
        auto callback = std::move(wind_strike_callback); wind_strike_callback = {};
        if (callback) callback();
        return 0;
    }
    assert(actor == mock_actor && target && attack == mock_current && id == 286 && category == -1);
    assert(check == 1 && !flag && mask == 30582 && !extra);
    ++grabbed_strikes; return 0;
}
struct WeakControl { std::uintptr_t vtable; LONG strong = 1, weak = 1; std::uintptr_t stub = 0; };
static_assert(sizeof(WeakControl) == 24);
WeakControl visual_control;
WeakObject* __fastcall weak_capture(WeakObject* out, std::uintptr_t source) {
    assert(source == reinterpret_cast<std::uintptr_t>(visual_bytes.data()) + 48);
    ++visual_control.weak;
    *out = {0, reinterpret_cast<std::uintptr_t>(&visual_control), source};
    return out;
}
std::uint8_t __fastcall visual_is_enabled(std::uintptr_t object) {
    assert(object == reinterpret_cast<std::uintptr_t>(visual_bytes.data())); return visual_enabled;
}
void __fastcall visual_enable(std::uintptr_t object, std::uint8_t enabled) {
    assert(object == reinterpret_cast<std::uintptr_t>(visual_bytes.data()) && !enabled);
    ++visual_stops; visual_enabled = false;
}
int weak_destroyed = 0;
void __fastcall weak_destroy(std::uintptr_t control) {
    assert(reinterpret_cast<WeakControl*>(control)->weak == 0);
    ++weak_destroyed;
}
void __fastcall weak_dispose(std::uintptr_t, char) { assert(false); }
WeakObject* __fastcall weak_copy(WeakObject* out, const WeakObject* source) {
    *out = *source;
    auto& control = *reinterpret_cast<WeakControl*>(source->control);
    InterlockedIncrement(&control.weak);
    if (!control.strong) out->alias = 0;
    return out;
}
std::uintptr_t __fastcall get_scene(std::uintptr_t actor) { assert(actor == mock_actor); return mock_scene; }
std::uint8_t __fastcall is_enemy(std::uintptr_t actor, std::uintptr_t target) {
    assert(actor == mock_actor);
    auto pending = std::move(enemy_callback); enemy_callback = {};
    if (pending) pending();
    return reinterpret_cast<TargetFixture*>(target)->enemy;
}
std::int64_t __fastcall health(std::uintptr_t target) { return reinterpret_cast<TargetFixture*>(target)->hp; }
std::int32_t __fastcall object_x(std::uintptr_t target) { return reinterpret_cast<TargetFixture*>(target)->x; }
std::int32_t __fastcall object_y(std::uintptr_t target) { return reinterpret_cast<TargetFixture*>(target)->y; }
std::int32_t __fastcall object_z(std::uintptr_t target) { return reinterpret_cast<TargetFixture*>(target)->z; }
void invoke_once(std::function<void()>& callback) {
    auto pending = std::move(callback);
    callback = {};
    if (pending) pending();
}
std::uint32_t last_axis = 0;
std::uint32_t test_clock() { invoke_once(clock_callback); return clock_tick; }
bool base_form(std::uintptr_t, int, fi115::Form& form) {
    if (resolver_throws) throw 1;
    return fi115::select_form(static_cast<unsigned>(mock_vp), false, form);
}
void registry_report(std::uintptr_t, int, fi115::SkillRegistry::Fault) { ++registry_faults; }
std::int32_t __fastcall current_state(std::uintptr_t) { return mock_state; }
std::uint8_t __fastcall has_vp(std::uintptr_t p) { assert(p == mock_context); return mock_has_vp; }
std::int32_t __fastcall vp_choice(std::uintptr_t p) { assert(p == mock_context); ++vp_reads; return mock_vp; }
std::uintptr_t __fastcall get_component(std::uintptr_t actor) {
    assert(actor == mock_actor);
    return missing_component ? 0 : reinterpret_cast<std::uintptr_t>(movement_component.data());
}
void __fastcall set_velocity(std::uintptr_t component, std::uint32_t axis, float value) {
    assert(component == reinterpret_cast<std::uintptr_t>(movement_component.data()));
    last_velocity = value; last_axis = axis; ++velocity_sets;
    assert(axis < 3); axis_velocity[axis] = value;
    invoke_once(velocity_callback);
}
bool effect_available = true;
void __fastcall unused() {}
void __fastcall hide_object(std::uintptr_t actor, std::uint8_t hidden) {
    *reinterpret_cast<std::uint8_t*>(actor + 861) = hidden;
    *reinterpret_cast<std::uint8_t*>(actor + 25261) = hidden;
}
void __fastcall hide_character(std::uintptr_t actor, std::uint8_t hidden) {
    *reinterpret_cast<std::uint8_t*>(actor + 25261) = hidden;
}
std::uintptr_t __fastcall native_exit(std::uintptr_t, std::uint32_t previous, std::uint32_t next) {
    assert((previous == 141 || previous == 142) && (next == 0 || next == 141)); ++mock_exits; return 123;
}
int mock_cooldowns = 0;
std::uintptr_t __fastcall native_cooldown(std::uintptr_t) { ++mock_cooldowns; return 456; }
std::uint8_t __fastcall gate(std::uintptr_t, std::uint32_t id) { assert(id == 286); return mock_gate_enabled; }
bool mock_controlled = true;
std::uintptr_t __fastcall controlled_actor() { return mock_controlled ? expected_input_actor : 0; }
std::uintptr_t __fastcall context(std::uintptr_t) { return mock_context; }
std::int32_t __fastcall rule(std::uintptr_t ctx, std::uint32_t id, void* null,
                            std::uint8_t zero, std::uint8_t one) {
    assert(ctx == mock_context && id == 286 && !null && !zero && one == 1);
    ++mock_rules; return mock_rule_result;
}
std::uint8_t __fastcall consume(std::uintptr_t, const CastOptions* options) {
    constexpr std::uint8_t expected[] = {30, 1, 0, 0, 1, 1, 1, 0, 255, 255, 255, 255, 0, 0, 1, 0};
    assert(!std::memcmp(options, expected, 16)); ++mock_costs; return 1;
}
void __fastcall change(std::uintptr_t object, std::uint32_t state, IntVector* params,
                       std::uint32_t one, std::uint8_t zero, std::uintptr_t extra) {
    assert(state == 141 && one == 1 && zero == 0 && extra == 0);
    assert(params->end - params->begin == 1 && params->capacity == params->end && *params->begin == expected_phase);
    ++mock_states;
    if (registry_callbacks) {
        using Start = void (__fastcall*)(std::uintptr_t, std::uint32_t, std::uintptr_t, std::uint32_t, std::uint8_t);
        reinterpret_cast<Start>(registry_callbacks->start)(object, state, reinterpret_cast<std::uintptr_t>(params), 1, 0);
    }
}
std::int32_t __fastcall column(std::uintptr_t object, std::uint32_t index) {
    if (wind_test_mode) { assert(index == 4 || index == 9); return index == 4 ? 100 : 0; }
    if (battle_test_mode) return battle_columns.at(reinterpret_cast<SkillPrefix*>(object)->id).at(index);
    if (static_span_mode) { assert(index >= 99 && index <= 101); return index == 100 ? 0 : 94; }
    if (expected_column == 5 && index == 4) return stun_column_value;
    assert(index == expected_column); return mock_column_value;
}
std::int32_t __fastcall learned_level(std::uintptr_t object) {
    if (battle_test_mode) { ++battle_level_reads; invoke_once(battle_level_callback); }
    if (battle_test_mode && reinterpret_cast<SkillPrefix*>(object)->id == 310) return 0;
    return mock_level_value;
}
void __fastcall select_motion(std::uintptr_t, std::uint32_t motion) { selected_motion = motion; invoke_once(motion_callback); }
std::uintptr_t __fastcall get_actor(std::uintptr_t) { return mock_actor; }
std::uintptr_t __fastcall definition(std::uintptr_t object) {
    if (missing_definition) return 0;
    if (battle_test_mode) {
        const auto id = reinterpret_cast<SkillPrefix*>(object)->id;
        if (id == 285 || id == 310) return reinterpret_cast<std::uintptr_t>(battle_definitions.at(id).bytes.data());
    }
    return mock_context;
}
void __fastcall select_attack(std::uintptr_t, std::uint32_t index) { assert(index == 1); ++mock_selections; }
std::uintptr_t __fastcall current_attack(std::uintptr_t) { return mock_current; }
void __fastcall set_damage(std::uintptr_t def, std::uintptr_t attack, float damage) {
    assert(def == mock_context && attack == mock_current);
    mock_damage = damage; ++mock_damage_sets;
}
void __fastcall set_attack(std::uintptr_t actor, std::uintptr_t attack) {
    assert(actor == mock_actor && !attack); ++mock_clears;
}
void __fastcall reset_hits(std::uintptr_t) { ++mock_hit_resets; }
SharedObject* __fastcall get_motion(std::uintptr_t, SharedObject* output) {
    ++mock_motion_gets;
    if (!missing_motion) {
        ++motion_control[2];
        output->object = unreadable_motion ? 1 : reinterpret_cast<std::uintptr_t>(mock_motion.data());
        output->control = reinterpret_cast<std::uintptr_t>(motion_control.data());
    }
    return wrong_motion_return ? nullptr : output;
}
std::uint32_t etc_motion_index = 0;
bool indexed_motion_fixture = false;
float last_motion_multiplier = 1;
int motion_speed_sets = 0;
void __fastcall motion_speed(std::uintptr_t, int xmode, int ymode, int x, int y, float a, float b) {
    assert((xmode == 0 || xmode == 2) && xmode == ymode && x == 1000 && y == 1000 && a == b);
    ++motion_speed_sets;
    last_motion_multiplier = a;
    invoke_once(motion_callback);
}
SharedObject* __fastcall get_etc_motion(std::uintptr_t actor, SharedObject* output, std::uint32_t index) {
    assert(actor == mock_actor);
    etc_motion_index = index;
    auto result = get_motion(0, output);
    if (indexed_motion_fixture && output->object) {
        std::uintptr_t first = 0;
        std::memcpy(&first, reinterpret_cast<void*>(actor + 21912), sizeof(first));
        output->object = reinterpret_cast<const SharedObject*>(first)[index].object;
    }
    invoke_once(motion_callback);
    return result;
}
std::uintptr_t __fastcall get_indexed_attack(std::uintptr_t actor, std::int32_t index) {
    assert(actor == mock_actor && index >= 0);
    std::uintptr_t first = 0;
    std::memcpy(&first, reinterpret_cast<void*>(actor + 3712), sizeof(first));
    return first + static_cast<unsigned>(index) * 1040;
}
std::uint8_t __fastcall motion_ended(std::uintptr_t animation) {
    assert(animation == reinterpret_cast<std::uintptr_t>(mock_motion.data()));
    ++mock_motion_checks;
    return (static_cast<unsigned>(mock_motion[1112]) & 8) != 0;
}
void __fastcall release_shared(SharedObject* value) {
    if (wind_attacks.erase(value->object)) { ++wind_releases; *value = {}; return; }
    for (auto& status : hold_status) {
        if (value->object != reinterpret_cast<std::uintptr_t>(status.bytes.data())) continue;
        assert(value->control == reinterpret_cast<std::uintptr_t>(status.control.data()) && status.control[2] == 1);
        --status.control[2]; *value = {}; return;
    }
    for (auto& status : attraction_status) {
        if (value->object != reinterpret_cast<std::uintptr_t>(status.bytes.data())) continue;
        assert(value->control == reinterpret_cast<std::uintptr_t>(status.control.data()) && status.control[2] == 1);
        --status.control[2]; *value = {}; return;
    }
    if (value->object == reinterpret_cast<std::uintptr_t>(grabbed_status.bytes.data()) ||
        value->object == reinterpret_cast<std::uintptr_t>(grabbed_guard.bytes.data())) {
        auto& f = grab_fixture(value->object);
        assert(value->control == reinterpret_cast<std::uintptr_t>(f.control.data()) && f.control[2] == 1);
        --f.control[2]; *value = {}; return;
    }
    ++mock_motion_releases;
    if (value->control) {
        assert(value->control == reinterpret_cast<std::uintptr_t>(motion_control.data()));
        assert(--motion_control[2] == 1);
    }
}
std::int32_t mock_x = -20;
void __fastcall set_facing(std::uintptr_t actor, unsigned value) {
    assert(actor == expected_input_actor && value <= 1); mock_facing = static_cast<int>(value);
}
std::int32_t __fastcall position_x(std::uintptr_t) { invoke_once(position_callback); return mock_x; }
std::int32_t __fastcall position_y(std::uintptr_t) { return 60; }
std::int32_t __fastcall position_z(std::uintptr_t) { return 5; }
std::int32_t __fastcall direction(std::uintptr_t) { return mock_facing; }
std::vector<std::u16string> visual_paths;
std::function<void()> visual_create_callback;
std::uintptr_t __fastcall create_effect(std::uintptr_t, const char16_t* path, std::uintptr_t actor,
    std::int32_t x, std::int32_t y, std::int32_t z, std::int32_t facing, std::int32_t layer,
    std::uintptr_t attached, std::uint8_t flags) {
    if (visual_test_mode) {
        assert(actor == mock_actor && path && !attached && !flags);
        const std::u16string_view resource(path);
        if (resource.find(u"blackscreen") != resource.npos)
            assert(x == mock_x && y == 59 && z == 5 && facing == mock_facing && layer == 1);
        if (resource.find(u"ATTension/") != resource.npos) {
            assert(layer == (resource.find(u"Bottom") == resource.npos ? 1 : 2));
            assert(y == (resource.find(u"Back") == resource.npos ? 60 : 59));
        }
        visual_paths.emplace_back(path);
        ++visual_id; visual_enabled = true;
        invoke_once(visual_create_callback);
        return reinterpret_cast<std::uintptr_t>(visual_bytes.data());
    }
    if (adapter_effect) {
        assert(std::u16string_view(path) == u"character/priest/effect/FloorBack.ani");
        assert(actor == mock_actor && x == -30 && y == 59 && z == 5 && facing == 0 && layer == 2);
    } else {
        assert(std::u16string_view(path) == u"character/priest/effect/a.ani");
        assert(actor == mock_actor && x == -30 && y == 59 && z == 72 && facing == 0 && layer == 2);
    }
    assert(attached == 0 && flags == 0);
    ++mock_effects;
    return effect_available ? 0x123456789 : 0;
}
void __fastcall return_stand(std::uintptr_t, std::uint32_t flag) { assert(flag == expected_stand_flag); ++mock_stands; }
std::uintptr_t __fastcall allocate(std::uint64_t bytes) {
    assert(bytes == skill_bytes); ++mock_allocations;
    return reinterpret_cast<std::uintptr_t>(HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, static_cast<SIZE_T>(bytes)));
}
std::uintptr_t __fastcall construct(std::uintptr_t allocation, std::uintptr_t actor, std::uint32_t id) {
    assert(actor == object_actor && (id == 286 || (battle_test_mode && (id == 285 || id == 310 || (id >= 400 && id < 433)))));
    auto prefix = reinterpret_cast<SkillPrefix*>(allocation);
    *reinterpret_cast<std::uintptr_t*>(allocation) = reinterpret_cast<std::uintptr_t>(original_table.data() + 1);
    // Simulate a secondary native vtable; cloning must leave it untouched.
    *reinterpret_cast<std::uintptr_t*>(allocation + 24) = 0x12345678;
    prefix->id = bad_constructor_id ? 999 : id;
    prefix->weak_control = reinterpret_cast<std::uintptr_t>(object_control.data());
    prefix->owner_alias = actor + 48;
    return allocation;
}
std::uintptr_t __fastcall destroy(std::uintptr_t object, std::uint8_t flags) {
    assert(flags == 1 && *reinterpret_cast<std::uintptr_t*>(object) == reinterpret_cast<std::uintptr_t>(original_table.data() + 1));
    ++mock_destructions;
    assert(HeapFree(GetProcessHeap(), 0, reinterpret_cast<void*>(object)));
    return 0;
}
std::uintptr_t __fastcall destructor_bridge(std::uintptr_t object, std::uint8_t flags) {
    assert(native_destruction_target && native_destruction_target->address() == object);
    return native_destruction_target->native_destroy(flags);
}
std::uint8_t __fastcall eligible(std::uintptr_t actor, std::uint32_t state, std::uint32_t id) {
    assert(actor == object_actor && ((state == 141 && id == 286) ||
        (battle_test_mode && ((state == 167 && id == 285) || (state == 171 && id == 310) || (state == id && id >= 400 && id < 433))))); return eligible_enabled;
}
void __fastcall register_skill(std::uintptr_t actor, std::uintptr_t object, std::uint32_t state, std::uint32_t id) {
    assert(actor == object_actor && ((state == 141 && id == 286) ||
        (battle_test_mode && ((state == 167 && id == 285) || (state == 171 && id == 310) || (state == id && id >= 400 && id < 433)))));
    auto table = *reinterpret_cast<std::uintptr_t**>(object);
    assert(table != original_table.data() + 1 && table[-1] == original_table[0]);
    assert(table[0] == (registry_callbacks ? registry_callbacks->destroy : reinterpret_cast<std::uintptr_t>(&destructor_bridge)));
    assert(table[0x4b0 / 8] == (registry_callbacks ? registry_callbacks->animation_event : reinterpret_cast<std::uintptr_t>(&unused)));
    assert(table[0x490 / 8] == original_table[1 + 0x490 / 8]);
    assert(table[0x480 / 8] == (registry_callbacks ? registry_callbacks->hit : reinterpret_cast<std::uintptr_t>(&unused)));
    assert(table[0x2e0 / 8] == (registry_callbacks ? registry_callbacks->exit : reinterpret_cast<std::uintptr_t>(&unused)));
    assert(*reinterpret_cast<std::uintptr_t*>(object + 24) == 0x12345678);
    ++mock_registrations;
    registered_address = object;
    if (start_during_registration) {
        assert(registry_callbacks);
        using Start = void (__fastcall*)(std::uintptr_t, std::uint32_t, std::uintptr_t, std::uint32_t, std::uint8_t);
        reinterpret_cast<Start>(registry_callbacks->start)(object, state, 0, 1, 0);
    }
    if (destroy_during_registration) {
        assert(registry_callbacks || native_destruction_target);
        reinterpret_cast<std::uintptr_t (__fastcall*)(std::uintptr_t, std::uint8_t)>(table[0])(object, 1);
    }
}
struct RecordingMemory final : Memory {
    mutable std::uintptr_t address = 0;
    bool read(std::uintptr_t a, void* output, std::size_t size) const override {
        address = a; std::memset(output, 0x90, size); return true;
    }
};
}
namespace {
unsigned hud_loads = 0, hud_draws = 0, hud_widgets = 0;
std::uint32_t hud_control[4] = {0,0,1,1};
unsigned char hud_animation[32]{};
fi115::abi::SharedObject* __fastcall hud_load(fi115::abi::SharedObject* out, const wchar_t* path, unsigned char cache, unsigned char option) {
    assert(std::wstring(path).find(L"FI115Hud/frame") != std::wstring::npos && cache == 1 && option == 0);
    ++hud_loads; out->object = reinterpret_cast<std::uintptr_t>(hud_animation); out->control = reinterpret_cast<std::uintptr_t>(hud_control); return out;
}
void __fastcall hud_tick(std::uintptr_t object) { assert(object == reinterpret_cast<std::uintptr_t>(hud_animation)); }
std::uintptr_t __fastcall hud_draw(std::uintptr_t object, float x, float y, unsigned char facing, unsigned char enabled, float scale, unsigned char update) {
    assert(object == reinterpret_cast<std::uintptr_t>(hud_animation) && facing == 0 && enabled == 1 && scale == -1.0f && update == 1);
    assert((x == 123.5f && y == 444.25f) || (x == 120.5f && y == 441.25f)); ++hud_draws; return 0;
}
float* __fastcall hud_position(std::uintptr_t skill, float* out, unsigned id, unsigned char update) {
    assert(skill == 123 && id == UINT32_MAX && update == 1); out[0] = 123.5f; out[1] = 445.25f; return out;
}
std::uintptr_t __fastcall hud_widget(std::uintptr_t skill, const int* size, const int* position, unsigned anchor) {
    assert(skill == 123 && size[0] == 60 && size[1] == 33 && position[0] == 266 && position[1] == 470 && anchor == 5); ++hud_widgets; return 0;
}
std::uintptr_t __fastcall hud_original(std::uintptr_t value) { return value + 7; }
unsigned icon_added = 0, icon_removed = 0;
int __fastcall icon_append(std::uintptr_t manager, const void* input) {
    assert(manager == 987 || manager == 988);
    const auto bytes = static_cast<const unsigned char*>(input);
    const auto& path = *reinterpret_cast<const WideString*>(input);
    const auto id = *reinterpret_cast<const int*>(bytes + 32);
    assert(id == 297 || id == 300 || id == 305 || id == 309 || id == 311 || id == 312);
    assert(path.capacity >= 8 && path.length > 10);
    assert(std::u16string(reinterpret_cast<const char16_t*>(path.storage.heap), path.length).find(u"FIIconRed_") != std::u16string::npos);
    assert(*reinterpret_cast<const int*>(bytes + 36) == 0 && *reinterpret_cast<const int*>(bytes + 40) == 0);
    return static_cast<int>(++icon_added);
}
void __fastcall icon_remove(std::uintptr_t manager, int handle) {
    assert((manager == 987 || manager == 988) && handle > 0 && handle <= static_cast<int>(icon_added)); ++icon_removed;
}
std::uintptr_t __fastcall no_equipment(std::uintptr_t, unsigned) { return 0; }
void __fastcall hud_release(fi115::abi::SharedObject* value) { *value = {}; }
void test_hud(const ProcessMemory& memory) {
    fi115::BattleRules rules; rules.capacity = 100; rules.idle_ms = 5000; rules.gains[315] = 50;
    fi115::BattleState battle(rules);
    assert(fi115::HudRenderer::frame(battle, 0) == 0);
    assert(battle.hit(315, 100, 100) && fi115::HudRenderer::frame(battle, 100) == 12);
    assert(battle.hit(315, 100, 200) && fi115::HudRenderer::frame(battle, 200) == 28);
    const fi115::Field fields[] = {{"aggr.phase0", "1,0,1,0"}};
    fi115::Program program{315, 0, false, fields, 1}; fi115::Form form;
    assert(battle.start(program, 0, 200, form));
    assert(fi115::HudRenderer::frame(battle, 2700) == 40 && fi115::HudRenderer::frame(battle, 5200) == 51);
    const auto base = reinterpret_cast<std::uintptr_t>(GetModuleHandleW(nullptr));
    const std::uintptr_t values[] = {reinterpret_cast<std::uintptr_t>(&hud_original), reinterpret_cast<std::uintptr_t>(&hud_load),
        reinterpret_cast<std::uintptr_t>(&hud_tick), reinterpret_cast<std::uintptr_t>(&hud_draw), reinterpret_cast<std::uintptr_t>(&hud_position), reinterpret_cast<std::uintptr_t>(&hud_widget),
        reinterpret_cast<std::uintptr_t>(&icon_append), reinterpret_cast<std::uintptr_t>(&icon_remove)};
    fi115::HudGuard guards[8]{};
    for (unsigned i = 0; i < 8; ++i) { guards[i].entry = static_cast<fi115::HudEntry>(i); guards[i].rva = static_cast<std::uint32_t>(values[i] - base); guards[i].size = 16; assert(memory.read(values[i], guards[i].before.data(), 16)); }
    fi115::HudRenderer rejected; guards[0].before[0] ^= 1;
    assert(!rejected.bind(memory, base, guards, 8, reinterpret_cast<std::uintptr_t>(&hud_release))); guards[0].before[0] ^= 1;
    fi115::HudRenderer renderer;
    assert(renderer.bind(memory, base, guards, 8, reinterpret_cast<std::uintptr_t>(&hud_release)));
    const std::array<bool, 6> all{{true,true,true,true,true,true}};
    assert(renderer.icons(987, 123, all) && icon_added == 6);
    for (unsigned i = 0; i < 10000; ++i) assert(renderer.icons(987, 123, all));
    assert(icon_added == 6 && icon_removed == 0);
    auto cooling = all; cooling[2] = false;
    assert(renderer.icons(987, 123, cooling) && icon_removed == 1);
    assert(renderer.icons(987, 123, all) && icon_added == 7);
    assert(renderer.icons(987, 124, all) && icon_added == 13 && icon_removed == 7);
    assert(renderer.icons(987, 0, {}) && icon_removed == 13);
    assert(renderer.icons(988, 123, all) && icon_added == 19);
    assert(renderer.icons(987, 0, {}) && icon_removed == 13);
    assert(renderer.draw(123, 12, false) && renderer.draw(123, 12, false) && hud_loads == 1 && hud_draws == 2 && hud_widgets == 1);
    assert(renderer.draw(123, 40, true) && hud_loads == 3 && hud_draws == 4);
    hud_control[2] = 0; assert(!renderer.draw(123, 12, false)); hud_control[2] = 1;
    assert(!renderer.draw(123, 52, false));
    unsigned char before[8] = {0x48,0x8b,0xce,0xe8,0,0,0,0}, after[8]{};
    assert(!CallHook::encode(0x1001, 0x2000, before, after));
    assert(!CallHook::encode(0x1000, 0x90000000, before, after));
    assert(CallHook::encode(0x1000, 0x2000, before, after) && after[3] == 0xe8);
    auto code = static_cast<unsigned char*>(VirtualAlloc(nullptr, 4096, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE)); assert(code);
    const unsigned char prefix[] = {0x56,0x48,0x83,0xec,0x20,0x48,0x8b,0xf1};
    const unsigned char suffix[] = {0x48,0x83,0xc4,0x20,0x5e,0xc3};
    std::memcpy(code, prefix, 8); std::memcpy(code+8, before, 8); std::memcpy(code+16, suffix, 6);
    DWORD protection = 0; assert(VirtualProtect(code, 4096, PAGE_EXECUTE_READ, &protection));
    CallHook mismatch; unsigned char wrong[8]{}; std::memcpy(wrong, before, 8); wrong[4] = 1;
    assert(mismatch.install(memory, reinterpret_cast<std::uintptr_t>(code+8), wrong, values[0]) == CallHook::Result::Mismatch);
    CallHook hook; assert(hook.install(memory, reinterpret_cast<std::uintptr_t>(code+8), before, values[0]) == CallHook::Result::Ok);
    using Fn = std::uintptr_t (__fastcall*)(std::uintptr_t);
    assert(reinterpret_cast<Fn>(code)(123) == 130 && hook.installed());
    MEMORY_BASIC_INFORMATION info{}; assert(VirtualQuery(code, &info, sizeof(info)) && info.Protect == PAGE_EXECUTE_READ);
    assert(VirtualFree(code, 0, MEM_RELEASE));
}
}
DWORD WINAPI transient_worker(void*) { return 0; }
DWORD WINAPI thread_churn(void* stop) {
    while (WaitForSingleObject(static_cast<HANDLE>(stop), 0) == WAIT_TIMEOUT) {
        const auto worker = CreateThread(nullptr, 0, &transient_worker, nullptr, 0, nullptr);
        if (worker) CloseHandle(worker);
    }
    return 0;
}
void test_call_hook_thread_churn(const ProcessMemory& memory) {
    const auto stop = CreateEventW(nullptr, TRUE, FALSE, nullptr); assert(stop);
    const auto churn = CreateThread(nullptr, 0, &thread_churn, stop, 0, nullptr); assert(churn);
    for (unsigned iteration = 0; iteration < 64; ++iteration) {
        auto code = static_cast<unsigned char*>(VirtualAlloc(nullptr, 4096, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
        assert(code);
        unsigned char before[8] = {0x48,0x8b,0xce,0xe8,0,0,0,0};
        std::memcpy(code, before, 8);
        DWORD previous = 0; assert(VirtualProtect(code, 4096, PAGE_EXECUTE_READ, &previous));
        CallHook hook;
        auto result = hook.install(memory, reinterpret_cast<std::uintptr_t>(code), before,
            reinterpret_cast<std::uintptr_t>(&transient_worker));
        for (unsigned retry = 0; retry < 8 && !hook.installed() &&
                (result == CallHook::Result::Threads || result == CallHook::Result::Busy); ++retry) {
            Sleep(10);
            result = hook.install(memory, reinterpret_cast<std::uintptr_t>(code), before,
                reinterpret_cast<std::uintptr_t>(&transient_worker));
        }
        assert(result == CallHook::Result::Ok && hook.installed());
        assert(VirtualFree(code, 0, MEM_RELEASE));
    }
    assert(SetEvent(stop)); assert(WaitForSingleObject(churn, 10000) == WAIT_OBJECT_0);
    CloseHandle(churn); CloseHandle(stop);
}
int main() {
    ProcessMemory memory;
    test_call_hook_thread_churn(memory);
    test_hud(memory);
    SkillPrefix skill{};
    std::array<std::uint32_t, 4> control{};
    std::array<std::byte, 64> actor{};
    skill.weak_control = reinterpret_cast<std::uintptr_t>(control.data());
    skill.owner_alias = reinterpret_cast<std::uintptr_t>(actor.data()) + 48;
    auto pointer = reinterpret_cast<std::uintptr_t>(&skill);
    std::uintptr_t result = 123;
    assert(!owner(memory, pointer, result) && result == 0);
    control[2] = 1;
    assert(owner(memory, pointer, result) && result == reinterpret_cast<std::uintptr_t>(actor.data()));
    skill.owner_alias = 47;
    assert(!owner(memory, pointer, result));
    assert(!owner(memory, 1, result));
    // Inline MSVC wstring: characters start at +0, length at +16.
    WideString inline_name{};
    inline_name.storage.small[0] = u'h'; inline_name.storage.small[1] = u'i';
    inline_name.length = 2; inline_name.capacity = 7;
    std::u16string_view name;
    assert(event_name(memory, reinterpret_cast<std::uintptr_t>(&inline_name), name) && name == u"hi");
    // Long event: heap at +0; snapshot remains valid if the native source changes.
    char16_t heap_name[] = u"create attack effect";
    WideString long_name{};
    long_name.storage.heap = reinterpret_cast<std::uintptr_t>(heap_name);
    long_name.length = 20; long_name.capacity = 20;
    assert(event_name(memory, reinterpret_cast<std::uintptr_t>(&long_name), name));
    heap_name[0] = u'X'; assert(name == u"create attack effect");
    long_name.length = 21;
    assert(!event_name(memory, reinterpret_cast<std::uintptr_t>(&long_name), name));
    long_name.length = 20; long_name.storage.heap = 1;
    assert(!event_name(memory, reinterpret_cast<std::uintptr_t>(&long_name), name));
    std::uint32_t scratch = 0;
    assert(!memory.read(std::numeric_limits<std::uintptr_t>::max() - 1, &scratch, 4));
    // Cross-page guard: never memcpy through a no-access second page.
    auto pages = static_cast<std::byte*>(VirtualAlloc(nullptr, 8192, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    assert(pages);
    DWORD old = 0;
    assert(VirtualProtect(pages + 4096, 4096, PAGE_NOACCESS, &old));
    assert(!memory.read(reinterpret_cast<std::uintptr_t>(pages + 4094), &scratch, 4));
    assert(VirtualFree(pages, 0, MEM_RELEASE));
    // Bind is atomic: one mismatch leaves every function unbound, including
    // after a previous successful bind. ASLR is applied to each guarded RVA.
    constexpr std::size_t count = static_cast<std::size_t>(Entry::Count);
    std::array<Guard, count> guards{};
    for (std::size_t i = 0; i < count; ++i) {
        guards[i].entry = static_cast<Entry>(i);
        guards[i].rva = static_cast<std::uint32_t>(0x1000 + 32 * i);
        guards[i].before.fill(0x90); guards[i].count = 16;
    }
    RecordingMemory recording;
    Bindings bindings;
    constexpr std::uintptr_t relocated = 0x7FF600000000;
    assert(bindings.bind(recording, relocated, guards.data(), guards.size()));
    assert(bindings.get(Entry::Allocate) == relocated + 0x1000);
    guards.back().before[0] = 0xCC;
    assert(!bindings.bind(recording, relocated, guards.data(), guards.size()) && !bindings.ready());
    for (std::size_t i = 0; i < count; ++i) assert(!bindings.get(static_cast<Entry>(i)));
    // Exercise the native call boundary only against functions in this test
    // executable. Verify register widths, option bytes and vector ownership.
    const auto module = reinterpret_cast<std::uintptr_t>(GetModuleHandleW(nullptr));
    std::array<std::uintptr_t, count> functions{};
    functions.fill(reinterpret_cast<std::uintptr_t>(&unused));
    functions[static_cast<std::size_t>(Entry::HideObject)] = reinterpret_cast<std::uintptr_t>(&hide_object);
    functions[static_cast<std::size_t>(Entry::HideCharacter)] = reinterpret_cast<std::uintptr_t>(&hide_character);
    functions[static_cast<std::size_t>(Entry::Allocate)] = reinterpret_cast<std::uintptr_t>(&allocate);
    functions[static_cast<std::size_t>(Entry::Construct)] = reinterpret_cast<std::uintptr_t>(&construct);
    functions[static_cast<std::size_t>(Entry::Destroy)] = reinterpret_cast<std::uintptr_t>(&destroy);
    functions[static_cast<std::size_t>(Entry::Eligible)] = reinterpret_cast<std::uintptr_t>(&eligible);
    functions[static_cast<std::size_t>(Entry::Register)] = reinterpret_cast<std::uintptr_t>(&register_skill);
    functions[static_cast<std::size_t>(Entry::Context)] = reinterpret_cast<std::uintptr_t>(&context);
    functions[static_cast<std::size_t>(Entry::CanCastRule)] = reinterpret_cast<std::uintptr_t>(&rule);
    functions[static_cast<std::size_t>(Entry::Consume)] = reinterpret_cast<std::uintptr_t>(&consume);
    functions[static_cast<std::size_t>(Entry::ChangeState)] = reinterpret_cast<std::uintptr_t>(&change);
    functions[static_cast<std::size_t>(Entry::RawColumn)] = reinterpret_cast<std::uintptr_t>(&column);
    functions[static_cast<std::size_t>(Entry::ModifiedColumn)] = reinterpret_cast<std::uintptr_t>(&column);
    functions[static_cast<std::size_t>(Entry::Actor)] = reinterpret_cast<std::uintptr_t>(&get_actor);
    functions[static_cast<std::size_t>(Entry::Definition)] = reinterpret_cast<std::uintptr_t>(&definition);
    functions[static_cast<std::size_t>(Entry::SelectAttack)] = reinterpret_cast<std::uintptr_t>(&select_attack);
    functions[static_cast<std::size_t>(Entry::CurrentAttack)] = reinterpret_cast<std::uintptr_t>(&current_attack);
    functions[static_cast<std::size_t>(Entry::SetDamage)] = reinterpret_cast<std::uintptr_t>(&set_damage);
    functions[static_cast<std::size_t>(Entry::SetAttack)] = reinterpret_cast<std::uintptr_t>(&set_attack);
    functions[static_cast<std::size_t>(Entry::ResetHits)] = reinterpret_cast<std::uintptr_t>(&reset_hits);
    functions[static_cast<std::size_t>(Entry::GetMotion)] = reinterpret_cast<std::uintptr_t>(&get_motion);
    functions[static_cast<std::size_t>(Entry::MotionEnded)] = reinterpret_cast<std::uintptr_t>(&motion_ended);
    functions[static_cast<std::size_t>(Entry::ReleaseShared)] = reinterpret_cast<std::uintptr_t>(&release_shared);
    functions[static_cast<std::size_t>(Entry::PositionX)] = reinterpret_cast<std::uintptr_t>(&position_x);
    functions[static_cast<std::size_t>(Entry::PositionY)] = reinterpret_cast<std::uintptr_t>(&position_y);
    functions[static_cast<std::size_t>(Entry::PositionZ)] = reinterpret_cast<std::uintptr_t>(&position_z);
    functions[static_cast<std::size_t>(Entry::Direction)] = reinterpret_cast<std::uintptr_t>(&direction);
    functions[static_cast<std::size_t>(Entry::CreateEffect)] = reinterpret_cast<std::uintptr_t>(&create_effect);
    functions[static_cast<std::size_t>(Entry::ReturnStand)] = reinterpret_cast<std::uintptr_t>(&return_stand);
    functions[static_cast<std::size_t>(Entry::MoveComponent)] = reinterpret_cast<std::uintptr_t>(&get_component);
    functions[static_cast<std::size_t>(Entry::SetVelocity)] = reinterpret_cast<std::uintptr_t>(&set_velocity);
    functions[static_cast<std::size_t>(Entry::CurrentState)] = reinterpret_cast<std::uintptr_t>(&current_state);
    functions[static_cast<std::size_t>(Entry::HasVPOptions)] = reinterpret_cast<std::uintptr_t>(&has_vp);
    functions[static_cast<std::size_t>(Entry::VPChoice)] = reinterpret_cast<std::uintptr_t>(&vp_choice);
    functions[static_cast<std::size_t>(Entry::DamageValue)] = reinterpret_cast<std::uintptr_t>(&damage_value);
    functions[static_cast<std::size_t>(Entry::Level)] = reinterpret_cast<std::uintptr_t>(&learned_level);
    functions[static_cast<std::size_t>(Entry::SetMotion)] = reinterpret_cast<std::uintptr_t>(&select_motion);
    functions[static_cast<std::size_t>(Entry::InputController)] = reinterpret_cast<std::uintptr_t>(&get_input);
    functions[static_cast<std::size_t>(Entry::KeyState)] = reinterpret_cast<std::uintptr_t>(&key_state);
    functions[static_cast<std::size_t>(Entry::ActorEtcMotion)] = reinterpret_cast<std::uintptr_t>(&get_etc_motion);
    functions[static_cast<std::size_t>(Entry::IndexedAttack)] = reinterpret_cast<std::uintptr_t>(&get_indexed_attack);
    functions[static_cast<std::size_t>(Entry::MotionSpeed)] = reinterpret_cast<std::uintptr_t>(&motion_speed);
    functions[static_cast<std::size_t>(Entry::SkillCommand)] = reinterpret_cast<std::uintptr_t>(&gate);
    functions[static_cast<std::size_t>(Entry::ControlledActor)] = reinterpret_cast<std::uintptr_t>(&controlled_actor);
    functions[static_cast<std::size_t>(Entry::Scene)] = reinterpret_cast<std::uintptr_t>(&get_scene);
    functions[static_cast<std::size_t>(Entry::IsEnemy)] = reinterpret_cast<std::uintptr_t>(&is_enemy);
    functions[static_cast<std::size_t>(Entry::Health)] = reinterpret_cast<std::uintptr_t>(&health);
    functions[static_cast<std::size_t>(Entry::ObjectX)] = reinterpret_cast<std::uintptr_t>(&object_x);
    functions[static_cast<std::size_t>(Entry::ObjectY)] = reinterpret_cast<std::uintptr_t>(&object_y);
    functions[static_cast<std::size_t>(Entry::ObjectZ)] = reinterpret_cast<std::uintptr_t>(&object_z);
    functions[static_cast<std::size_t>(Entry::WeakCopy)] = reinterpret_cast<std::uintptr_t>(&weak_copy);
    functions[static_cast<std::size_t>(Entry::WeakDestroy)] = reinterpret_cast<std::uintptr_t>(&weak_destroy);
    functions[static_cast<std::size_t>(Entry::WeakDispose)] = reinterpret_cast<std::uintptr_t>(&weak_dispose);
    functions[static_cast<std::size_t>(Entry::CanGrabBase)] = reinterpret_cast<std::uintptr_t>(&can_grab);
    functions[static_cast<std::size_t>(Entry::CanGrabPlayer)] = reinterpret_cast<std::uintptr_t>(&can_grab);
    functions[static_cast<std::size_t>(Entry::SetObjectAxis)] = reinterpret_cast<std::uintptr_t>(&set_object_axis);
    functions[static_cast<std::size_t>(Entry::GrabConstruct)] = reinterpret_cast<std::uintptr_t>(&grab_construct);
    functions[static_cast<std::size_t>(Entry::GrabIdentity)] = reinterpret_cast<std::uintptr_t>(&grab_identity);
    functions[static_cast<std::size_t>(Entry::GrabRates)] = reinterpret_cast<std::uintptr_t>(&grab_rates);
    functions[static_cast<std::size_t>(Entry::GrabFlags)] = reinterpret_cast<std::uintptr_t>(&grab_flags);
    functions[static_cast<std::size_t>(Entry::GrabEnabled)] = reinterpret_cast<std::uintptr_t>(&grab_enabled);
    functions[static_cast<std::size_t>(Entry::GrabKeep)] = reinterpret_cast<std::uintptr_t>(&grab_enabled);
    functions[static_cast<std::size_t>(Entry::Strike)] = reinterpret_cast<std::uintptr_t>(&grab_strike);
    functions[static_cast<std::size_t>(Entry::AttackShared)] = reinterpret_cast<std::uintptr_t>(&attack_shared);
    functions[static_cast<std::size_t>(Entry::AttackCopy)] = reinterpret_cast<std::uintptr_t>(&attack_copy);
    functions[static_cast<std::size_t>(Entry::WeakCapture)] = reinterpret_cast<std::uintptr_t>(&weak_capture);
    functions[static_cast<std::size_t>(Entry::VisualEnabled)] = reinterpret_cast<std::uintptr_t>(&visual_is_enabled);
    functions[static_cast<std::size_t>(Entry::VisualEnable)] = reinterpret_cast<std::uintptr_t>(&visual_enable);
    functions[static_cast<std::size_t>(Entry::AttractionConstruct)] = reinterpret_cast<std::uintptr_t>(&attraction_construct);
    functions[static_cast<std::size_t>(Entry::HoldConstruct)] = reinterpret_cast<std::uintptr_t>(&hold_construct);
    functions[static_cast<std::size_t>(Entry::HoldIdentity)] = reinterpret_cast<std::uintptr_t>(&hold_identity);
    functions[static_cast<std::size_t>(Entry::HoldOrigin)] = reinterpret_cast<std::uintptr_t>(&hold_origin);
    functions[static_cast<std::size_t>(Entry::HoldConfigure)] = reinterpret_cast<std::uintptr_t>(&hold_configure);
    functions[static_cast<std::size_t>(Entry::HoldEligible)] = reinterpret_cast<std::uintptr_t>(&hold_eligible);
    functions[static_cast<std::size_t>(Entry::ActorNativeId)] = reinterpret_cast<std::uintptr_t>(&actor_native_id);
    functions[static_cast<std::size_t>(Entry::ActiveStatusInit)] = reinterpret_cast<std::uintptr_t>(&active_status_init);
    functions[static_cast<std::size_t>(Entry::ActiveStatusApply)] = reinterpret_cast<std::uintptr_t>(&active_status_apply);
    functions[static_cast<std::size_t>(Entry::Invulnerable)] = reinterpret_cast<std::uintptr_t>(&invulnerable);
    functions[static_cast<std::size_t>(Entry::AttractionIdentity)] = reinterpret_cast<std::uintptr_t>(&attraction_identity);
    functions[static_cast<std::size_t>(Entry::AttractionConfigure)] = reinterpret_cast<std::uintptr_t>(&attraction_configure);
    functions[static_cast<std::size_t>(Entry::AttractionEndAtGoal)] = reinterpret_cast<std::uintptr_t>(&attraction_end_at_goal);
    functions[static_cast<std::size_t>(Entry::SiblingDefinition)] = reinterpret_cast<std::uintptr_t>(&sibling);
    functions[static_cast<std::size_t>(Entry::DefinitionLevel)] = reinterpret_cast<std::uintptr_t>(&sibling_learned);
    functions[static_cast<std::size_t>(Entry::Face)] = reinterpret_cast<std::uintptr_t>(&set_facing);
    functions[static_cast<std::size_t>(Entry::GuardConstruct)] = reinterpret_cast<std::uintptr_t>(&grab_construct);
    functions[static_cast<std::size_t>(Entry::GuardDamage)] = reinterpret_cast<std::uintptr_t>(&grab_damage);
    functions[static_cast<std::size_t>(Entry::GuardRates)] = reinterpret_cast<std::uintptr_t>(&grabbed_guard_rates);
    functions[static_cast<std::size_t>(Entry::GuardInvincible)] = reinterpret_cast<std::uintptr_t>(&grabbed_guard_flag);
    functions[static_cast<std::size_t>(Entry::StatusDuration)] = reinterpret_cast<std::uintptr_t>(&grabbed_duration);
    functions[static_cast<std::size_t>(Entry::StatusPresent)] = reinterpret_cast<std::uintptr_t>(&grab_present);
    functions[static_cast<std::size_t>(Entry::StatusAttach)] = reinterpret_cast<std::uintptr_t>(&grab_attach);
    functions[static_cast<std::size_t>(Entry::StatusManager)] = reinterpret_cast<std::uintptr_t>(&grab_manager);
    functions[static_cast<std::size_t>(Entry::StatusRemove)] = reinterpret_cast<std::uintptr_t>(&grab_remove);
    for (std::size_t i = 0; i < count; ++i) {
        assert(functions[i] >= module && functions[i] - module <= UINT32_MAX);
        guards[i].rva = static_cast<std::uint32_t>(functions[i] - module);
        assert(memory.read(functions[i], guards[i].before.data(), guards[i].count));
    }
    assert(bindings.bind(memory, module, guards.data(), count));
    std::array<std::uintptr_t, 1151> actor_table{};
    actor_table[9200 / 8] = reinterpret_cast<std::uintptr_t>(&gate);
    actor_table[8968 / 8] = reinterpret_cast<std::uintptr_t>(&get_input);
    actor_table[2680 / 8] = reinterpret_cast<std::uintptr_t>(&is_enemy);
    actor_table[720 / 8] = reinterpret_cast<std::uintptr_t>(&set_facing);
    input_table[80 / 8] = reinterpret_cast<std::uintptr_t>(&key_state);
    const auto input_table_pointer = reinterpret_cast<std::uintptr_t>(input_table.data());
    std::memcpy(input_controller.data(), &input_table_pointer, sizeof(input_table_pointer));
    const std::uintptr_t input_span[]{reinterpret_cast<std::uintptr_t>(input_history.data()),
        reinterpret_cast<std::uintptr_t>(input_history.data() + input_history.size()),
        reinterpret_cast<std::uintptr_t>(input_history.data() + input_history.size())};
    std::memcpy(input_controller.data() + 40, input_span, sizeof(input_span));
    auto actor_table_pointer = reinterpret_cast<std::uintptr_t>(actor_table.data());
    skill.id = 286;
    skill.owner_alias = reinterpret_cast<std::uintptr_t>(&actor_table_pointer) + 48;
    const std::uintptr_t sibling_owner[]{skill.weak_control, skill.owner_alias};
    std::memcpy(sibling_definition.data() + 224, sibling_owner, sizeof(sibling_owner));
    Calls calls(memory, bindings, pointer);
    assert(!calls.can_cast(287) && mock_rules == 0);
    mock_gate_enabled = false;
    assert(!calls.can_cast(286) && mock_rules == 0);
    mock_gate_enabled = true; mock_rule_result = -1;
    assert(!calls.can_cast(286) && mock_rules == 1 && mock_costs == 0);
    mock_rule_result = 0;
    assert(calls.can_cast(286) && mock_rules == 2);
    assert(!calls.consume(287) && mock_costs == 0);
    assert(calls.consume(286) && mock_costs == 1);
    assert(calls.change_state(141, 2) && mock_states == 1);
    std::int32_t number = 0;
    assert(calls.column(3, false, number) && number == -10);
    assert(calls.level(number) && number == 1);
    mock_level_value = 0;
    assert(calls.level(number) && number == 0);
    mock_level_value = -1;
    assert(!calls.level(number));
    mock_level_value = 1;
    struct StaticNode { std::uintptr_t left, parent, right; std::uint8_t color, nil; std::uint16_t padding; int key; };
    static_assert(sizeof(StaticNode) == 32);
    std::array<StaticNode, 4> tree{};
    const auto head = reinterpret_cast<std::uintptr_t>(&tree[0]);
    for (auto& node : tree) node.left = node.parent = node.right = head;
    tree[0].nil = 1;
    tree[0].parent = reinterpret_cast<std::uintptr_t>(&tree[2]);
    tree[2].left = reinterpret_cast<std::uintptr_t>(&tree[1]);
    tree[2].right = reinterpret_cast<std::uintptr_t>(&tree[3]);
    for (int i = 1; i < 4; ++i) tree[i].key = 98 + i;
    std::memcpy(mock_definition.data() + 3904, &head, sizeof(head));
    std::vector<std::int32_t> static_values;
    static_span_mode = true;
    assert(calls.static_span(99, 5, static_values) && static_values == std::vector<std::int32_t>({94, 0, 94}));
    assert(calls.static_span(102, 5, static_values) && static_values.empty());
    tree[3].right = reinterpret_cast<std::uintptr_t>(&tree[3]);
    assert(!calls.static_span(99, 5, static_values) && static_values.empty());
    tree[3].right = 1;
    assert(!calls.static_span(99, 5, static_values) && static_values.empty());
    tree[3].right = head;
    missing_definition = true;
    assert(!calls.static_span(99, 5, static_values));
    missing_definition = false;
    assert(!calls.static_span(UINT32_MAX, 5, static_values));
    assert(!calls.static_span(99, 0, static_values));
    static_span_mode = false;
    // Source size/negative-index gates precede mutation. Use a separate
    // effective actor to prove the +176 alternate-owner path is respected.
    std::array<std::uintptr_t, 500> combat_actor{};
    combat_actor[0] = actor_table_pointer;
    std::array<std::byte, 2080> sources{}, current{};
    mock_actor = reinterpret_cast<std::uintptr_t>(combat_actor.data());
    {
        std::array<std::byte, 25300> hidden_actor{};
        std::memcpy(hidden_actor.data(), &actor_table_pointer, 8);
        hidden_actor[348] = std::byte{0x11};
        hidden_actor[25261] = std::byte{1};
        mock_actor = reinterpret_cast<std::uintptr_t>(hidden_actor.data());
        HiddenActor previous;
        assert(calls.hide_actor(previous));
        assert(hidden_actor[861] == std::byte{1} && hidden_actor[25261] == std::byte{1});
        assert(calls.restore_actor(previous));
        assert(hidden_actor[861] == std::byte{0} && hidden_actor[25261] == std::byte{1});
        assert(calls.hide_actor(previous));
        mock_actor = reinterpret_cast<std::uintptr_t>(combat_actor.data());
        assert(calls.restore_actor(previous) && hidden_actor[861] == std::byte{1});
    }
    mock_current = reinterpret_cast<std::uintptr_t>(current.data());
    combat_actor[3712 / 8] = reinterpret_cast<std::uintptr_t>(sources.data());
    combat_actor[3720 / 8] = combat_actor[3712 / 8] + sources.size();
    assert(!calls.attack(-1, 1, -1) && mock_selections == 0);
    assert(!calls.attack(2, 1, -1) && mock_selections == 0);
    assert(!calls.attack(1, std::numeric_limits<float>::quiet_NaN(), -1));
    assert(!calls.attack(1, std::numeric_limits<float>::infinity(), -1));
    assert(!calls.attack(1, -1, -1) && mock_selections == 0);
    assert(!calls.attack(1, 0, -1) && mock_selections == 0);
    assert(!calls.attack(1, 1, -2) && damage_reads == 0);
    // A legacy-only skill must fail before mutation, never use static data
    // as damage. Install a modern model only after proving that rejection.
    assert(!calls.attack(1, 100, -1) && damage_reads == 0);
    std::array<std::byte, 160> damage_definition{};
    const auto model = reinterpret_cast<std::uintptr_t>(damage_definition.data());
    const std::uintptr_t damage_span[] = {model, model + damage_definition.size()};
    std::memcpy(mock_definition.data() + 5496, &model, sizeof(model));
    std::memcpy(mock_definition.data() + 5520, damage_span, sizeof(damage_span));
    mock_native_total = std::numeric_limits<float>::infinity();
    assert(!calls.attack(1, 100, -1) && mock_selections == 0);
    mock_native_total = -1;
    assert(!calls.attack(1, 100, -1) && mock_selections == 0);
    mock_native_total = 50000;
    mock_column_value = -10; // Damage must be independent of parameter columns.
    assert(!calls.attack(1, 1, 1) && mock_selections == 0);
    assert(calls.attack(1, 25.0f, -1) && mock_selections == 1 && mock_damage_sets == 1 && mock_damage == 12400);
    assert(calls.attack(1, 100.0f, -1) && mock_selections == 2 && mock_damage_sets == 2 && mock_damage == 49900);
    ++combat_actor[3720 / 8];
    assert(!calls.attack(1, 1, -1) && mock_selections == 2);
    --combat_actor[3720 / 8];
    assert(calls.clear_attack() && mock_clears == 1);
    assert(calls.reset_hits() && mock_hit_resets == 1);
    // Release the game's added animation reference on success, absence and
    // every post-getter validation failure. Polling must not accumulate refs.
    motion_control[2] = 1;
    bool ended = true;
    assert(calls.animation_ended(ended) && !ended && motion_control[2] == 1);
    mock_motion[1112] = std::byte{8};
    for (int i = 0; i < 100; ++i) assert(calls.animation_ended(ended) && ended && motion_control[2] == 1);
    missing_motion = true;
    assert(!calls.animation_ended(ended) && !ended && motion_control[2] == 1);
    missing_motion = false; wrong_motion_return = true;
    assert(!calls.animation_ended(ended) && !ended && motion_control[2] == 1);
    wrong_motion_return = false; unreadable_motion = true;
    assert(!calls.animation_ended(ended) && !ended && motion_control[2] == 1);
    unreadable_motion = false;
    assert(mock_motion_checks == 101 && mock_motion_gets == mock_motion_releases);
    std::int32_t x = 0, y = 0, z = 0, facing = 0;
    assert(calls.position(x, y, z, facing) && x == -20 && y == 60 && z == 5 && facing == 1);
    mock_facing = 5;
    assert(!calls.position(x, y, z, facing) && x == 0 && y == 0 && z == 0 && facing == 0);
    mock_facing = 1;
    {
        // US collision list is scene+424, distinct from the retired 110 +480.
        const auto saved_velocity_sets = velocity_sets, saved_last_axis = static_cast<int>(last_axis);
        const auto saved_velocity = last_velocity;
        const auto saved_clock = clock_tick, saved_motion = selected_motion;
        std::array<float, 3> saved_axes{};
        std::copy(std::begin(axis_velocity), std::end(axis_velocity), saved_axes.begin());
        struct Node { std::uintptr_t next, previous, reserved, weak_object, control, alias; };
        std::array<Node, 5> nodes{};
        std::array<TargetFixture, 4> targets{};
        std::array<std::uintptr_t, 675> target_table{};
        target_table[3800 / 8] = reinterpret_cast<std::uintptr_t>(&can_grab);
        target_table[424 / 8] = reinterpret_cast<std::uintptr_t>(&set_object_axis);
        target_table[2640 / 8] = reinterpret_cast<std::uintptr_t>(&invulnerable);
        target_table[5392 / 8] = reinterpret_cast<std::uintptr_t>(&active_status_apply);
        std::array<WeakControl, 4> controls{};
        const std::uintptr_t weak_table[]{0, reinterpret_cast<std::uintptr_t>(&weak_destroy), reinterpret_cast<std::uintptr_t>(&weak_dispose)};
        std::array<std::byte, 512> scene{};
        const auto scene_head = reinterpret_cast<std::uintptr_t>(&nodes[0]);
        std::memcpy(scene.data() + 424, &scene_head, sizeof(scene_head));
        mock_scene = reinterpret_cast<std::uintptr_t>(scene.data());
        for (unsigned i = 0; i < nodes.size(); ++i)
            nodes[i].next = reinterpret_cast<std::uintptr_t>(&nodes[(i + 1) % nodes.size()]);
        for (unsigned i = 0; i < targets.size(); ++i) {
            targets[i].vtable = reinterpret_cast<std::uintptr_t>(target_table.data());
            controls[i].vtable = reinterpret_cast<std::uintptr_t>(weak_table);
            nodes[i + 1].control = reinterpret_cast<std::uintptr_t>(&controls[i]);
            nodes[i + 1].alias = reinterpret_cast<std::uintptr_t>(&targets[i]) + 48;
            targets[i].x = 100; targets[i].y = 60;
        }
        targets[1].enemy = false;
        targets[2].hp = 0;
        controls[3].strong = 0;
        std::vector<Target> found;
        assert(calls.enemies(found) && found.size() == 1 && found[0].actor == nodes[1].alias - 48);
        assert(found[0].hp == 100 && found[0].x == 100 && found[0].y == 60 && found[0].z == 0);
        assert(controls[0].strong == 1 && controls[0].weak == 2); // No actor ownership is acquired.
        auto retained = found[0];
        expected_stun_owner = skill.owner_alias - 48;
        assert(!calls.stun(retained, 0) && stun_applies == 0);
        target_invulnerable = true;
        assert(calls.stun(retained, 250) && stun_applies == 0);
        target_invulnerable = false;
        assert(calls.stun(retained, 250) && stun_applies == 1);
        target_table[5392 / 8] = reinterpret_cast<std::uintptr_t>(&unused);
        assert(!calls.stun(retained, 250) && stun_applies == 1);
        target_table[5392 / 8] = reinterpret_cast<std::uintptr_t>(&active_status_apply);
        invulnerable_callback = [&] { controls[0].strong = 0; };
        assert(calls.stun(retained, 250) && stun_applies == 1);
        controls[0].strong = 1;
        found.clear();
        Target refreshed;
        targets[0].x = 121;
        assert(calls.target(retained, refreshed) && refreshed.actor && refreshed.x == 121);
        refreshed = {};
        const auto original_scene = mock_scene;
        mock_scene = 0;
        assert(calls.target(retained, refreshed) && !refreshed.actor);
        mock_scene = original_scene;
        targets[0].hp = 0;
        assert(calls.target(retained, refreshed) && !refreshed.actor);
        targets[0].hp = 100;
        // The same actor address with a different control is not the target.
        nodes[1].control = nodes[2].control;
        assert(calls.target(retained, refreshed) && !refreshed.actor);
        nodes[1].control = reinterpret_cast<std::uintptr_t>(&controls[0]);
        controls[0].strong = 0;
        assert(calls.target(retained, refreshed) && !refreshed.actor);
        controls[0].weak = 1; // Simulate release of the engine's final weak.
        retained = {};
        assert(controls[0].weak == 0 && weak_destroyed == 1);
        controls[0].strong = controls[0].weak = 1;
        targets[0].x = 100;
        targets[0].type = 0x11;
        assert(calls.enemies(found) && found.empty());
        targets[0].type = 0x211;
        assert(calls.enemies(found) && found.size() == 1);
        found.clear();
        targets[0].type = 0x1211;
        assert(calls.enemies(found) && found.size() == 1);
        found.clear();
        targets[0].type = 0x111;
        enemy_callback = [&] { controls[0].strong = 0; };
        assert(calls.enemies(found) && found.empty()); // Reentrant destruction after enemy query.
        controls[0].strong = 1;
        const auto last_next = nodes[4].next;
        nodes[4].next = reinterpret_cast<std::uintptr_t>(&nodes[2]);
        assert(!calls.enemies(found) && found.empty()); // Corrupt non-head cycle cannot publish partial data.
        nodes[4].next = last_next;
        nodes[4].next = 1;
        assert(!calls.enemies(found) && found.empty());
        nodes[4].next = last_next;
        const auto native_enemy = actor_table[2680 / 8];
        actor_table[2680 / 8] = reinterpret_cast<std::uintptr_t>(&unused);
        assert(!calls.enemies(found));
        actor_table[2680 / 8] = native_enemy;

        // US hold143 uses its own eligibility/configuration contract, keeps
        // the native shared reference, and never takes over an existing key.
        assert(calls.enemies(found) && found.size() == 1);
        {
            std::unique_ptr<StatusObject> held, duplicate;
            hold_allowed = false;
            assert(calls.hold(found[0], held) && !held && hold_creates == 0);
            hold_allowed = true;
            assert(calls.hold(found[0], held) && held && held->attached());
            assert(hold_creates == 1 && hold_configures == 1);
            assert(calls.hold(found[0], duplicate) && !duplicate && held->attached() && hold_creates == 1);
            assert(held->remove() && !held->attached());
            held.reset();
            assert(!hold_status[0].control[2]);
            hold_wrong_identity = true;
            assert(!calls.hold(found[0], held) && !held && !hold_status[0].control[2]);
            hold_wrong_identity = false;
            grab_reject_attach = true;
            assert(!calls.hold(found[0], held) && !held && !hold_status[0].control[2]);
            grab_reject_attach = false;
            hold_eligible_callback = [&] { controls[0].strong = 0; };
            const auto before = hold_creates;
            assert(calls.hold(found[0], held) && !held && hold_creates == before);
            controls[0].strong = 1;
            assert(calls.hold(found[0], held) && held);
            // Scene teardown must not call remove on a recycled target.
            mock_scene = 0;
            assert(held->remove()); held.reset();
            mock_scene = original_scene;
            hold_status[0].attached = false; hold_status[0].bytes[292] = std::byte{};
        }
        found.clear();

        fi115::NativeAdapter cannon(calls, &test_clock);
        constexpr fi115::Field fields[] = {{"author.scale_col", "3"}};
        const fi115::Program program{305, 158, false, fields, std::size(fields)};
        const fi115::Phase ready{1, -1, 0, 0}, dash{1, -1, 0, 800};
        {
            auto pool = std::make_shared<fi115::NativeAdapter::HoldPool>();
            fi115::NativeAdapter first(calls, &test_clock), second(calls, &test_clock);
            first.share_holds(pool); second.share_holds(pool);
            const fi115::Program hold304{304, 157, false, nullptr, 0};
            const fi115::Program hold309{309, 162, false, nullptr, 0};
            const auto victim = reinterpret_cast<std::uintptr_t>(&targets[0]);
            mock_column_value = 1000; clock_tick = UINT32_MAX - 20;
            first.begin_cast(); assert(first.phase_motion(hold304, fi115::Form::Base, 0, ready));
            assert(first.hit(victim) && pool->targets.empty());
            assert(first.phase_motion(hold304, fi115::Form::VP1, 0, ready));
            expected_column = 4;
            const auto before = hold_creates;
            assert(first.hit(victim) && pool->targets.size() == 1 && hold_creates == before + 1);
            first.cleanup(); first.begin_cast(); // Cast end does not end the hold.
            clock_tick += 600;
            assert(first.refresh_effects() && pool->targets.size() == 1);
            second.begin_cast(); assert(second.phase_motion(hold309, fi115::Form::VP2, 0, ready));
            expected_column = 5;
            mock_column_value = 200;
            assert(second.hit(victim) && hold_creates == before + 1);
            clock_tick += 399;
            assert(second.refresh_effects() && pool->targets.size() == 1); // Shorter hit cannot shorten.
            mock_column_value = 700;
            assert(second.hit(victim) && hold_creates == before + 1);
            clock_tick += 699;
            assert(first.refresh_effects() && pool->targets.size() == 1);
            ++clock_tick;
            assert(second.refresh_effects() && pool->targets.empty() && !hold_status[0].attached);
            assert(first.phase_motion(hold304, fi115::Form::VP1, 0, ready));
            expected_column = 4;
            assert(first.hit(victim) && pool->targets.size() == 1);
            assert(second.clear_effects() && pool->targets.size() == 1); // Another skill does not own it.
            assert(first.clear_effects() && pool->targets.empty() && !hold_status[0].attached);
            hold_eligible_callback = [&] { first.cleanup(); first.begin_cast(); };
            assert(first.phase_motion(hold304, fi115::Form::VP1, 0, ready));
            assert(first.hit(victim) && pool->targets.empty() && !hold_status[0].attached);
            const fi115::Program hold302{302, 155, false, nullptr, 0};
            first.begin_cast(); assert(first.phase_motion(hold302, fi115::Form::VP2, 0, ready));
            expected_column = 9; mock_column_value = 0;
            assert(first.hit(victim) && pool->targets.empty());
            mock_column_value = 50;
            assert(first.hit(victim) && pool->targets.size() == 1);
            // Expiry removal may synchronously start and hold a new cast.
            grab_remove_callback = [&] {
                first.cleanup(); first.begin_cast();
                assert(first.phase_motion(hold304, fi115::Form::VP1, 0, ready));
                expected_column = 4; mock_column_value = 400;
                assert(first.hit(victim));
            };
            clock_tick += 50;
            assert(first.refresh_effects() && pool->targets.size() == 1 && pool->targets[0]->status->attached());
            assert(first.clear_effects() && pool->targets.empty());
            assert(first.hit(victim) && pool->targets.size() == 1);
            targets[0].hp = 0;
            clock_tick += 400;
            assert(first.refresh_effects() && pool->targets.empty());
            for (const auto& status : hold_status) assert(!status.attached);
            targets[0].hp = 100;
            first.cleanup(); second.cleanup();
            expected_column = 3;
            mock_column_value = -10;
        }
        const auto input_actor_before = expected_input_actor;
        {
            fi115::NativeAdapter stunner(calls, &test_clock);
            const fi115::Program blow{309, 162, false, nullptr, 0};
            expected_column = 5; mock_column_value = 0; stun_column_value = expected_stun_ms = 425;
            stunner.begin_cast(); assert(stunner.phase_motion(blow, fi115::Form::VP2, 0, ready));
            const auto victim = reinterpret_cast<std::uintptr_t>(&targets[0]);
            const auto before = stun_applies;
            stun_callback = [&] { assert(stunner.hit(victim)); };
            assert(stunner.hit(victim) && stun_applies == before + 1);
            assert(stunner.hit(victim) && stun_applies == before + 1);
            stunner.cleanup(); stunner.begin_cast();
            assert(stunner.phase_motion(blow, fi115::Form::VP2, 0, ready));
            assert(stunner.hit(victim) && stun_applies == before + 2);
            stunner.cleanup(); stunner.begin_cast();
            assert(stunner.phase_motion(blow, fi115::Form::VP1, 0, ready));
            assert(stunner.hit(victim) && stun_applies == before + 2);
            stunner.cleanup(); stunner.begin_cast();
            assert(stunner.phase_motion(blow, fi115::Form::VP2, 0, ready));
            invulnerable_callback = [&] { stunner.cleanup(); stunner.begin_cast(); };
            assert(stunner.hit(victim));
            stunner.cleanup();
            expected_column = 3; mock_column_value = -10; stun_column_value = 0;
        }
        expected_input_actor = reinterpret_cast<std::uintptr_t>(&actor_table_pointer);
        mock_column_value = 100;
        std::fill(std::begin(input_keys), std::end(input_keys), false);
        clock_tick = UINT32_MAX - 10;
        cannon.begin_cast();
        assert(cannon.phase_motion(program, fi115::Form::Base, 0, ready));
        const auto before_velocity = velocity_sets;
        assert(cannon.phase_motion(program, fi115::Form::Base, 1, dash));
        assert(velocity_sets == before_velocity); // No forward key: stationary contact cast.
        bool next = true;
        clock_tick += 29;
        assert(cannon.update() && cannon.phase_request(next) && !next);
        ++clock_tick;
        assert(cannon.update() && cannon.phase_request(next) && next); // 30 ms, including tick wrap.
        assert(cannon.phase_request(next) && !next); // Consume request exactly once.
        const auto miss = [&](int dx, int dy, int z) {
            targets[0].x = -20 + dx; targets[0].y = 60 + dy; targets[0].z = z;
            assert(cannon.phase_motion(program, fi115::Form::Base, 1, ready));
            clock_tick += 30;
            assert(cannon.update() && cannon.phase_request(next) && !next);
        };
        miss(234, 0, 0); miss(-101, 0, 0); miss(0, 71, 0); miss(0, 0, 151);
        targets[0].x = -20 + 233; targets[0].y = 60 + 70; targets[0].z = 150;
        assert(cannon.phase_motion(program, fi115::Form::Base, 1, ready));
        clock_tick += 30;
        assert(cannon.update() && cannon.phase_request(next) && next); // Inclusive box edge.
        targets[0].y = 60 + 80;
        assert(cannon.phase_motion(program, fi115::Form::Enhanced, 1, ready));
        clock_tick += 30;
        assert(cannon.update() && cannon.phase_request(next) && next); // Enhanced width is 60 + 20.
        mock_facing = 0; input_keys[2] = true;
        cannon.begin_cast();
        assert(cannon.phase_motion(program, fi115::Form::Base, 0, ready));
        assert(cannon.phase_motion(program, fi115::Form::Base, 1, dash) && last_velocity == -800);
        targets[0].x = -20 - 233; targets[0].y = 60; targets[0].z = 0;
        clock_tick += 30;
        assert(cannon.update() && cannon.phase_request(next) && next);
        cannon.cleanup();
        assert(!last_velocity);
        assert(cannon.phase_request(next) && !next);
        {
            fi115::NativeAdapter chase(calls, &test_clock);
            constexpr fi115::Field chase_fields[] = {{"chase1", "98,240"}, {"vp2_no_chase", "1"}};
            const fi115::Program hollow{303, 156, false, chase_fields, std::size(chase_fields)};
            targets[0].x = 100; targets[0].y = 60; targets[0].z = 0;
            targets[1].enemy = true; targets[1].hp = 1000; targets[1].x = 200;
            chase.begin_cast();
            assert(chase.phase_motion(hollow, fi115::Form::Base, 0, ready));
            assert(chase.phase_motion(hollow, fi115::Form::Base, 1, dash));
            assert(last_velocity == 1635); // Nearest target: (100 + 98 + 20) * 1800 / 240.
            mock_x = 198;
            assert(chase.update() && !last_velocity); // Stop at the fixed destination.
            mock_x = -20;
            chase.begin_cast();
            assert(chase.phase_motion(hollow, fi115::Form::Base, 0, ready));
            assert(chase.phase_motion(hollow, fi115::Form::Base, 1, dash));
            controls[0].strong = 0;
            assert(chase.update() && !last_velocity); // Expiration stops instead of switching targets.
            controls[0].strong = 1;
            chase.begin_cast(); mock_facing = 1;
            assert(chase.phase_motion(hollow, fi115::Form::VP2Enhanced, 0, ready));
            assert(chase.phase_motion(hollow, fi115::Form::VP2Enhanced, 1, dash));
            assert(last_velocity == 800); // VP2 explicitly disables chase.
            constexpr fi115::Field strongest_fields[] = {{"chase1", "-57,50"}, {"chase3", "73,100"}};
            const fi115::Program rage{307, 160, false, strongest_fields, std::size(strongest_fields)};
            chase.cleanup(); chase.begin_cast();
            assert(chase.phase_motion(rage, fi115::Form::Base, 0, ready));
            assert(chase.phase_motion(rage, fi115::Form::Base, 1, dash));
            assert(last_velocity == 5868); // Greater HP wins even when farther away.
            targets[1].x = 250;
            assert(chase.phase_motion(rage, fi115::Form::Base, 3, dash));
            assert(last_velocity == 6174); // Next phase refreshes target coordinates.
            mock_scene = 0;
            assert(chase.update() && !last_velocity); // Changing scene stops both pursuit and its reference.
            mock_scene = original_scene;
            targets[1].enemy = false; mock_x = 500;
            chase.begin_cast();
            assert(chase.phase_motion(hollow, fi115::Form::Enhanced, 0, ready));
            assert(chase.phase_motion(hollow, fi115::Form::Enhanced, 1, dash));
            assert(last_velocity == -3735); // Target side, independent of current facing.
            chase.cleanup(); mock_x = -20;
            const fi115::Program combination{311, 164, false, nullptr, 0};
            targets[1].enemy = true; targets[1].hp = 1000; targets[1].x = 200;
            chase.begin_cast();
            assert(chase.phase_motion(combination, fi115::Form::VP2, 0, ready));
            assert(last_velocity == 1920 && mock_facing == 1); // (200 - 60 + 20) * 12.
            targets[0].hp = 2000; targets[0].x = -200;
            assert(chase.phase_motion(combination, fi115::Form::VP2, 1, ready));
            assert(last_velocity == -1440 && mock_facing == 0); // Retarget every phase and turn.
            mock_x = -140;
            assert(chase.update() && !last_velocity);
            chase.cleanup(); mock_x = -20;
            constexpr fi115::Field myway_fields[] = {{"myway_motion", "566"}};
            const fi115::Program body{294, 148, false, myway_fields, std::size(myway_fields)};
            targets[0].x = 100; targets[0].hp = 100; targets[0].y = 60;
            targets[1].enemy = false;
            sibling_level = 1; mock_facing = 0;
            mock_motion[1112] = std::byte{};
            clock_tick = UINT32_MAX - 10;
            chase.begin_cast();
            assert(chase.phase_motion(body, fi115::Form::Base, 0, ready));
            assert(chase.phase_deferred() && selected_motion == 586 && mock_facing == 1);
            assert(axis_velocity[0] == 480 && !axis_velocity[1]);
            clock_tick += 149;
            assert(chase.update() && chase.phase_deferred() && !chase.restart_phase());
            ++clock_tick;
            assert(chase.update() && !chase.phase_deferred() && chase.restart_phase() && !chase.restart_phase());
            assert(!last_velocity);
            assert(chase.phase_motion(body, fi115::Form::Base, 0, ready));
            assert(selected_motion == 21 && !chase.phase_deferred()); // Punch, without replaying the dash.
            chase.cleanup(); sibling_level = 0;
            chase.begin_cast();
            assert(chase.phase_motion(body, fi115::Form::Base, 0, ready));
            assert(!chase.phase_deferred() && selected_motion == 21); // Unlearned passive uses ordinary punch.
            chase.cleanup(); mock_facing = 1; mock_motion[1112] = std::byte{8};
        }
        {
            grabbed_status_table[0] = reinterpret_cast<std::uintptr_t>(&grab_identity);
            grabbed_status_table[120 / 8] = reinterpret_cast<std::uintptr_t>(&grab_damage);
            fi115::NativeAdapter grabber(calls, &test_clock);
            constexpr fi115::Field grab_fields[] = {{"grab", "1"}};
            const fi115::Program grabbing{286, 141, false, grab_fields, std::size(grab_fields)};
            const auto victim = reinterpret_cast<std::uintptr_t>(&targets[0]);
            grabber.begin_cast(); mock_facing = 1;
            assert(grabber.phase_motion(grabbing, fi115::Form::Base, 0, ready));
            grab_allowed = false;
            assert(grabber.hit(victim) && !grabbed_status.attached);
            int phase_after_grab = 1;
            assert(grabber.phase_end(phase_after_grab) && phase_after_grab == -1); // Miss/ungrabbable ends the cast.
            grab_allowed = true;
            assert(grabber.hit(victim) && grabbed_status.attached && grabbed_guard.attached);
            assert(targets[0].x == 25 && targets[0].y == 60 && targets[0].z == 65);
            assert(grabber.hit(victim)); // Repeated native hits never acquire a second appendage.
            phase_after_grab = 1;
            assert(grabber.phase_end(phase_after_grab) && phase_after_grab == 1);
            mock_x = 0;
            assert(grabber.update() && targets[0].x == 45);
            mock_x = -20;
            assert(grabber.event("grab pos", -30, 5, 90));
            assert(targets[0].x == -50 && targets[0].y == 65 && targets[0].z == 95);
            assert(grabber.event("firstHit", 0, 0, 0) && grabbed_strikes == 1 && grabbed_status.attached);
            assert(grabber.event("secondHit", 0, 0, 0) && grabbed_strikes == 2);
            assert(!grabbed_status.attached && !grabbed_guard.attached && !grabbed_status.control[2] && !grabbed_guard.control[2]);
            assert(grabber.event("secondHit", 0, 0, 0) && grabbed_strikes == 2);
            grabber.cleanup(); grabber.begin_cast();
            assert(grabber.phase_motion(grabbing, fi115::Form::Base, 0, ready));
            clock_tick = UINT32_MAX - 10;
            assert(grabber.hit(victim));
            clock_tick += 2999;
            assert(grabber.update() && grabbed_status.attached);
            ++clock_tick;
            assert(grabber.update() && !grabbed_status.attached && !grabbed_guard.attached);
            grabber.cleanup(); grabber.begin_cast();
            assert(grabber.phase_motion(grabbing, fi115::Form::Base, 0, ready));
            grab_reject_attach = true;
            assert(!grabber.hit(victim) && !grabbed_status.control[2]); // Failed attach releases the constructor reference.
            grab_reject_attach = false;
            assert(grabber.hit(victim));
            enemy_callback = [&] { grabber.cleanup(); grabber.begin_cast(); assert(grabber.move(700, 0)); };
            assert(grabber.update() && last_velocity == 700 && !grabbed_status.attached);
            // Target refresh reentered cleanup. The observed appendage lived
            // through the callback; the new movement belongs to the new cast.
            grabber.cleanup();
            targets[0].x = 100; targets[0].y = 60; targets[0].z = 0;
        }
        {
            attraction_table[0] = reinterpret_cast<std::uintptr_t>(&attraction_identity);
            fi115::NativeAdapter suction(calls, &test_clock);
            constexpr fi115::Field suction_fields[] = {
                {"attract", "320,350,300,200,3000"}, {"author.scale_col", "3"}, {"attract_col", "3"}};
            const fi115::Program tornado{302, 155, false, suction_fields, std::size(suction_fields)};
            mock_column_value = 100;
            targets[0].x = 300; targets[0].y = 410; // Inclusive rectangle edges.
            targets[1].enemy = true; targets[1].hp = 100; targets[1].x = -340; targets[1].y = -290;
            suction.begin_cast();
            assert(suction.phase_motion(tornado, fi115::Form::Base, 0, ready));
            assert(suction.event("start attraction", 50, -20, 0));
            assert(attraction_creates == 2 && attraction_status[0].attached && attraction_status[1].attached);
            assert(attraction_dx == 50 && attraction_dy == -20 && attraction_speed_x == 300 &&
                attraction_speed_y == 200 && attraction_interval == 3000);
            assert(suction.event("createAttraction", 99, 99, 0) && attraction_creates == 2);
            // A second skill must neither duplicate nor own the first one's key.
            fi115::NativeAdapter other(calls, &test_clock);
            other.begin_cast(); assert(other.phase_motion(tornado, fi115::Form::VP1, 0, ready));
            assert(other.event("createAttraction", 0, 0, 0) && attraction_creates == 2);
            other.cleanup(); assert(attraction_status[0].attached && attraction_status[1].attached);
            assert(suction.event("end attraction", 0, 0, 0));
            assert(!attraction_status[0].attached && !attraction_status[1].attached && !attraction_status[0].control[2]);
            // Column disables it, then half scale excludes both former edges.
            suction.cleanup(); suction.begin_cast();
            assert(suction.phase_motion(tornado, fi115::Form::Base, 0, ready));
            mock_column_value = 0;
            assert(suction.event("start attraction", 0, 0, 0) && attraction_creates == 2);
            mock_column_value = 50;
            assert(suction.event("start attraction", 0, 0, 0) && attraction_creates == 2);
            suction.cleanup(); suction.begin_cast();
            targets[0].x = 100; targets[0].y = 60; targets[1].enemy = false;
            assert(suction.phase_motion(tornado, fi115::Form::Base, 0, ready));
            grab_reject_attach = true;
            assert(!suction.event("createAttraction", 0, 0, 0) && !attraction_status[0].control[2]);
            grab_reject_attach = false;
            suction.cleanup(); suction.begin_cast();
            assert(suction.phase_motion(tornado, fi115::Form::Base, 0, ready));
            assert(suction.event("createAttraction", 0, 0, 0));
            enemy_callback = [&] { suction.cleanup(); suction.begin_cast(); assert(suction.move(730, 0)); };
            assert(suction.update() && last_velocity == 730 && !attraction_status[0].attached);
            suction.cleanup();
        }
        {
            wind_test_mode = true; skill.id = 302;
            constexpr fi115::Field wind_fields[] = {{"author.scale_col", "4"}};
            const fi115::Program tornado{302, 155, false, wind_fields, std::size(wind_fields)};
            fi115::NativeAdapter wind(calls, &test_clock);
            int gains = 0;
            wind.supplement_observer([&] { ++gains; return true; });
            mock_facing = 1; mock_x = -20;
            for (auto& target : targets) { target.enemy = false; target.hp = 100; target.x = 100; target.y = 60; target.z = 5; }
            targets[0].enemy = targets[1].enemy = true;
            const auto victim = reinterpret_cast<std::uintptr_t>(&targets[0]);
            auto* current_bytes = reinterpret_cast<std::byte*>(mock_current);
            const auto saved_marker = current_bytes[0];
            clock_tick = UINT32_MAX - 20; wind.begin_cast();
            assert(wind.phase_motion(tornado, fi115::Form::VP2, 0, ready));
            current_bytes[0] = std::byte{11};
            assert(wind.event("set vp attack a", 0, 0, 0));
            assert(wind.event("set vp attack a", 0, 0, 0) && wind_copies == 1);
            assert(wind.hit(victim)); // Direct hit must exclude only this shot.
            assert(wind.event("1stShot", 0, 0, 0));
            assert(wind.event("1stShot", 0, 0, 0));
            clock_tick += 200;
            assert(wind.update() && !wind_strikes); // Until h, only native animation hits.
            assert(wind.event("h", 0, 0, 0));
            current_bytes[0] = std::byte{99}; // Current attack changes after launch.
            assert(wind.update() && wind_strikes == 3 && gains == 3);
            for (const auto marker : wind_markers) assert(marker == 11);
            assert(wind.update() && wind_strikes == 3); // Each target only once.
            // Another shot can hit the same enemy, but every strike rechecks HP.
            current_bytes[0] = std::byte{22};
            assert(wind.event("set vp attack b", 0, 0, 0));
            assert(wind.event("2ndShot", 0, 0, 0) && wind.event("h", 0, 0, 0));
            clock_tick += 200; targets[1].enemy = false;
            wind_strike_callback = [&] { targets[0].hp = 0; assert(wind.supplementing()); assert(wind.hit(victim)); };
            assert(wind.update() && wind_strikes == 4 && gains == 4 && wind_markers.back() == 22);
            assert(!wind.supplementing());
            // New cast during damage retains the old snapshot until dispatch
            // returns and cannot apply its remaining two hits to the new cast.
            wind.cleanup(); wind.begin_cast(); targets[0].hp = 100;
            assert(wind.phase_motion(tornado, fi115::Form::VP2, 0, ready));
            assert(wind.event("set vp attack c", 0, 0, 0));
            assert(wind.event("3rdShot", 0, 0, 0) && wind.event("h", 0, 0, 0));
            clock_tick += 200;
            wind_strike_callback = [&] { wind.cleanup(); wind.begin_cast(); assert(wind.move(700, 0)); };
            assert(wind.update() && wind_strikes == 5 && gains == 4 && last_velocity == 700);
            assert(wind_attacks.empty());
            wind.cleanup(); wind.begin_cast();
            assert(wind.phase_motion(tornado, fi115::Form::VP2, 0, ready));
            assert(wind.event("set vp attack a", 0, 0, 0));
            assert(wind.event("1stShot", 0, 0, 0) && wind.event("h", 0, 0, 0));
            clock_tick += 701;
            assert(wind.update() && wind_strikes == 5 && wind_attacks.empty());
            assert(wind_releases == wind_copies);
            wind.cleanup(); current_bytes[0] = saved_marker;
            skill.id = 286; wind_test_mode = false;
        }
        {
            visual_test_mode = true; visual_enabled = true;
            visual_control.vtable = reinterpret_cast<std::uintptr_t>(weak_table);
            std::array<std::uintptr_t, 54> visual_table{};
            visual_table[320 / 8] = reinterpret_cast<std::uintptr_t>(&visual_enable);
            visual_table[328 / 8] = reinterpret_cast<std::uintptr_t>(&visual_is_enabled);
            visual_table[424 / 8] = reinterpret_cast<std::uintptr_t>(&set_object_axis);
            const auto table = reinterpret_cast<std::uintptr_t>(visual_table.data());
            std::memcpy(visual_bytes.data(), &table, sizeof(table));
            std::shared_ptr<VisualObject> visual;
            assert(calls.effect(u"test.ani", 0, 0, 0, 0, 1, &visual) && visual && visual_control.weak == 2);
            assert(calls.move_visual(*visual, 10, 20, 30) && visual_moves == 3 && visual_position[2] == 30);
            ++visual_id; // The pool reuses this very same address/control for a new effect.
            assert(calls.move_visual(*visual, 40, 50, 60) && calls.end_visual(*visual));
            assert(visual_moves == 3 && !visual_stops);
            --visual_id;
            visual_move_callback = [&] { visual_control.strong = 0; };
            assert(calls.move_visual(*visual, 40, 50, 60) && visual_moves == 4 && visual_position[1] == 20);
            assert(calls.end_visual(*visual) && !visual_stops);
            visual_control.strong = 1;
            const auto scene_before = mock_scene; mock_scene = 0;
            assert(calls.move_visual(*visual, 0, 0, 0) && calls.end_visual(*visual) && !visual_stops);
            mock_scene = scene_before;
            visual_table[320 / 8] = 1;
            assert(!calls.end_visual(*visual));
            visual_table[320 / 8] = reinterpret_cast<std::uintptr_t>(&visual_enable);
            assert(calls.end_visual(*visual) && visual_stops == 1 && !visual_enabled);
            assert(calls.end_visual(*visual) && visual_stops == 1);
            visual.reset(); assert(visual_control.weak == 1);
            // Blackout uses the author's back depth and is bounded to one
            // weak handle. Interrupting/recasting must not leave a black layer.
            fi115::NativeAdapter cinematic(calls, &test_clock, true);
            for (unsigned cast = 0; cast < 100; ++cast) {
                cinematic.begin_cast();
                assert(cinematic.effect("character/priest/effect/animation/atpugnusvoluntatis/fiblackscreen_00.ani", 0, 0));
                assert(visual_control.weak == 2 && visual_enabled);
                cinematic.cleanup();
                assert(visual_control.weak == 1 && !visual_enabled);
            }
            // Battle visuals use the same pool-safe weak references. Deliberately
            // recycle one object for every creation to exercise their ID guard.
            visual_paths.clear();
            fi115::BattleVisuals battle_visuals;
            const auto before_battle_stops = visual_stops;
            assert(battle_visuals.refresh(calls, false, UINT32_MAX - 100));
            assert(visual_paths.empty());
            assert(battle_visuals.refresh(calls, true, UINT32_MAX - 100));
            assert(visual_paths.size() == 6 && visual_control.weak == 7);
            assert(visual_paths[0].find(u"FullChargeFront_08") != std::u16string::npos);
            assert(visual_paths[5].find(u"AuraBBottom_00") != std::u16string::npos);
            assert(battle_visuals.refresh(calls, true, 618)); // 719 ms, tick wrap.
            assert(visual_paths.size() == 6);
            assert(battle_visuals.refresh(calls, true, 619));
            assert(visual_paths.size() == 7 && visual_control.weak == 7);
            assert(battle_visuals.refresh(calls, true, 1099));
            assert(visual_paths.size() == 9);
            assert(battle_visuals.refresh(calls, false, 1100));
            assert(battle_visuals.refresh(calls, false, 2300));
            assert(visual_paths.size() == 9 && visual_control.weak == 1);
            assert(visual_stops == before_battle_stops + 2);
            assert(battle_visuals.refresh(calls, true, 2400));
            assert(visual_paths.size() == 15);
            const auto before_scene_stops = visual_stops;
            mock_scene = 0;
            assert(battle_visuals.refresh(calls, true, 2401) && visual_control.weak == 1);
            assert(visual_stops == before_scene_stops); // No write into torn-down scene.
            mock_scene = scene_before;
            assert(battle_visuals.refresh(calls, true, 2402) && visual_paths.size() == 21);
            assert(battle_visuals.clear(calls) && visual_control.weak == 1);
            // Native creation can synchronously tear down this actor's effects.
            visual_create_callback = [&] { assert(battle_visuals.clear(calls)); };
            assert(battle_visuals.refresh(calls, true, 2500));
            assert(visual_paths.size() == 22 && visual_control.weak == 1);
            visual_create_callback = {};
            visual_paths.clear();
            assert(battle_visuals.refresh(calls, true, 3000, true));
            assert(visual_paths.size() == 7);
            assert(visual_paths.front().find(u"ATTensionSkillUseFront_03.ani") != std::u16string::npos);
            assert(battle_visuals.refresh(calls, true, 3949));
            assert(battle_visuals.refresh(calls, true, 3950));
            assert(std::count_if(visual_paths.begin(), visual_paths.end(), [](const auto& path) {
                return path.find(u"SkillUseFront") != std::u16string::npos;
            }) == 1); // Proc never retriggers a cast-only effect.
            assert(battle_visuals.clear(calls) && visual_control.weak == 1);
            visual_paths.clear();
            fi115::PlantVisuals plant;
            assert(plant.refresh(calls, false, UINT32_MAX - 100));
            assert(visual_paths.size() == 3 && visual_control.weak == 4);
            assert(visual_paths[0].find(u"FIPlantedWeaponFall") != std::u16string::npos);
            assert(plant.refresh(calls, false, 1078)); // 1179ms across wrap.
            assert(visual_paths.size() == 3);
            assert(plant.refresh(calls, false, 1079));
            assert(visual_paths.size() == 6 && visual_control.weak == 4);
            assert(visual_paths[3].find(u"FIPlantedWeapon.ani") != std::u16string::npos);
            assert(plant.refresh(calls, true, 1080));
            assert(visual_paths.size() == 11 && visual_control.weak == 6);
            assert(visual_paths[6].find(u"ChangeBBottom") != std::u16string::npos);
            assert(plant.refresh(calls, true, 5080)); // Exactly 4000ms gap: retain anchor.
            assert(visual_paths.size() == 14);
            assert(plant.refresh(calls, true, 9081)); // >4000ms: new fall.
            assert(visual_paths.size() == 17);
            assert(visual_paths[14].find(u"FIPlantedWeaponFall") != std::u16string::npos);
            mock_scene = 0;
            const auto plant_stops = visual_stops;
            assert(plant.refresh(calls, true, 9082) && visual_control.weak == 1);
            assert(visual_stops == plant_stops);
            mock_scene = scene_before;
            visual_create_callback = [&] { assert(plant.clear(calls)); };
            assert(plant.refresh(calls, true, 9083) && visual_control.weak == 1);
            visual_create_callback = {};
            assert(plant.clear(calls));
            visual_paths.clear();
            assert(plant.refresh(calls, false, 10000));
            mock_x += 300;
            assert(plant.refresh(calls, false, 10001));
            mock_x += 300; // Total distance >400, each frame <=400: stay planted.
            assert(plant.refresh(calls, false, 10002) && visual_paths.size() == 3);
            mock_x += 400;
            assert(plant.refresh(calls, false, 10003) && visual_paths.size() == 3);
            mock_x += 401;
            assert(plant.refresh(calls, false, 10004) && visual_paths.size() == 6);
            assert(plant.clear(calls));
            const auto before_position_clear = visual_paths.size();
            position_callback = [&] { assert(plant.clear(calls)); };
            assert(plant.refresh(calls, false, 10005));
            assert(visual_paths.size() == before_position_clear && visual_control.weak == 1);
            mock_x = -20;
            visual_paths.clear();
            visual_test_mode = false;
        }
        expected_input_actor = input_actor_before;
        mock_facing = 1; mock_column_value = -10; input_keys[2] = false;
        mock_scene = 0;
        assert(calls.enemies(found) && found.empty());
        velocity_sets = saved_velocity_sets; last_axis = static_cast<unsigned>(saved_last_axis);
        last_velocity = saved_velocity; clock_tick = saved_clock; selected_motion = saved_motion;
        std::copy(saved_axes.begin(), saved_axes.end(), std::begin(axis_velocity));
    }
    const auto path = u"character/priest/effect/a.ani";
    assert(calls.effect(path, -30, 59, 72, 0, 2) && mock_effects == 1);
    effect_available = false;
    assert(!calls.effect(path, -30, 59, 72, 0, 2) && mock_effects == 2);
    assert(!calls.effect({}, -30, 59, 72, 0, 2));
    assert(!calls.effect(std::u16string_view(u"x\0y", 3), -30, 59, 72, 0, 2));
    assert(!calls.effect(path, -30, 59, 72, 5, 2));
    assert(!calls.effect(path, -30, 59, 72, 0, 0) && mock_effects == 2);
    assert(calls.return_stand(1) && mock_stands == 1);
    assert(calls.velocity(2, -3800.5f) && last_velocity == -3800.5f && last_axis == 2);
    assert(!calls.velocity(3, 1) && velocity_sets == 1);
    assert(!calls.velocity(0, std::numeric_limits<float>::quiet_NaN()));
    assert(!calls.velocity(0, std::numeric_limits<float>::infinity()) && velocity_sets == 1);
    missing_component = true;
    assert(!calls.velocity(0, 100) && velocity_sets == 1);
    missing_component = false;
    std::int32_t state_value = 99;
    assert(calls.state(state_value) && state_value == 141);
    mock_state = -1;
    assert(!calls.state(state_value));
    mock_state = 141;
    unsigned vp_value = 99;
    assert(calls.vp_option(vp_value) && vp_value == 0 && vp_reads == 0);
    mock_has_vp = true;
    for (mock_vp = 0; mock_vp < 3; ++mock_vp)
        assert(calls.vp_option(vp_value) && vp_value == static_cast<unsigned>(mock_vp));
    assert(!calls.vp_option(vp_value) && vp_value == 0);
    mock_vp = -1;
    assert(!calls.vp_option(vp_value) && vp_value == 0);
    mock_vp = 0;
    missing_definition = true;
    assert(!calls.vp_option(vp_value));
    missing_definition = false;
    {
        fi115::NativeAdapter adapter(calls, &test_clock);
        expected_input_actor = skill.owner_alias - 48;
        constexpr fi115::Field fields[] = {{"phase0", "1,-1,0,0"}, {"phase1", "1,-1,0,0"},
            {"phase2", "1,-1,0,0"}, {"phase3", "1,-1,0,0"}};
        const fi115::Program cannon{305, 158, false, fields, std::size(fields)};
        const fi115::Phase motion{1, -1, 0, 0};
        adapter.begin_cast();
        assert(adapter.phase_motion(cannon, fi115::Form::Base, 1, motion));
        int next = 2;
        assert(adapter.phase_end(next) && next == 3); // A miss never triggers the hit attack.
        assert(adapter.phase_motion(cannon, fi115::Form::Enhanced, 2, motion));
        next = 3;
        assert(adapter.phase_end(next) && next == -1); // A hit never plays the miss recovery.
        const fi115::Program brutal{311, 162, false, fields, std::size(fields)};
        std::fill(std::begin(input_keys), std::end(input_keys), false);
        mock_gate_enabled = false;
        adapter.begin_cast();
        assert(adapter.phase_motion(brutal, fi115::Form::VP2, 0, motion));
        clock_tick = UINT32_MAX - 20;
        assert(adapter.update()); next = 1;
        assert(adapter.phase_end(next) && next == -2);
        clock_tick += 1499; next = 1;
        assert(adapter.phase_end(next) && next == -2);
        ++clock_tick; next = 1;
        assert(adapter.phase_end(next) && next == -1); // Timeout remains correct across tick wrap.
        input_keys[5] = true;
        assert(adapter.update()); next = 1;
        assert(adapter.phase_end(next) && next == 1);
        assert(adapter.phase_motion(brutal, fi115::Form::VP2, 1, motion));
        assert(adapter.update()); next = 2;
        assert(adapter.phase_end(next) && next == -2); // Holding attack cannot queue the next punch.
        mock_gate_enabled = true;
        assert(adapter.update()); next = 2;
        assert(adapter.phase_end(next) && next == 2); // The assigned skill command also continues.
        assert(adapter.phase_motion(brutal, fi115::Form::VP2, 2, motion)); next = 3;
        assert(adapter.phase_end(next) && next == 3);
        mock_gate_enabled = false; mock_controlled = false;
        adapter.begin_cast();
        assert(adapter.phase_motion(brutal, fi115::Form::VP2Enhanced, 0, motion)); next = 1;
        assert(adapter.phase_end(next) && next == 1); // Remote actors never await local key input.
        mock_controlled = mock_gate_enabled = true;
        adapter.cleanup();
        std::fill(std::begin(input_keys), std::end(input_keys), false);
    }
    {
        fi115::NativeAdapter adapter(calls, &test_clock);
        expected_input_actor = skill.owner_alias - 48;
        mock_facing = 1;
        constexpr fi115::Field controls[] = {{"phase0", "1,-1,0,194"}, {"phase1", "1,-1,0,0"},
            {"mash", "3,3,0"}, {"jump_phase", "0"}, {"input0", "110,50"}};
        const fi115::Program program{286, 141, false, controls, std::size(controls)};
        const fi115::Phase value{1, -1, 0, 194};
        mock_column_value = 2;
        std::fill(std::begin(input_keys), std::end(input_keys), false);
        adapter.begin_cast();
        assert(adapter.phase_motion(program, fi115::Form::Base, 0, value));
        assert(axis_velocity[0] == 194); // Fourth phase value is movement.
        assert(adapter.update()); // Release the cast's initial held keys.
        input_keys[3] = input_keys[0] = input_keys[5] = true;
        const auto initial_speed_sets = motion_speed_sets;
        assert(adapter.update() && axis_velocity[0] == 110 && axis_velocity[1] == -50);
        assert(motion_speed_sets == initial_speed_sets + 1 && last_motion_multiplier == 1.02f);
        assert(adapter.update() && motion_speed_sets == initial_speed_sets + 1); // Held attack is one press.
        input_keys[5] = false;
        assert(adapter.update());
        input_keys[5] = true;
        assert(adapter.update() && last_motion_multiplier == 1.04f);
        std::uint32_t interval = 0;
        assert(adapter.hit_interval(100, interval) && interval == 96);
        input_keys[5] = false; assert(adapter.update());
        input_keys[5] = true; assert(adapter.update());
        assert(motion_speed_sets == initial_speed_sets + 2); // Native PVF max is two presses.
        input_keys[4] = true;
        assert(adapter.update());
        bool next = false;
        assert(adapter.phase_request(next) && next);
        assert(adapter.update() && adapter.phase_request(next) && !next); // Held jump cannot skip twice.
        const fi115::Phase second{1, -1, 0, 0};
        assert(adapter.phase_motion(program, fi115::Form::Base, 1, second));
        assert(axis_velocity[0] == 0 && axis_velocity[1] == 0);
        assert(adapter.hit_interval(100, interval) && interval == 100);
        assert(adapter.update() && adapter.phase_request(next) && !next);
        adapter.cleanup();
        std::fill(std::begin(input_keys), std::end(input_keys), false);
        mock_column_value = -10;
    }
    {
        fi115::NativeAdapter adapter(calls, &test_clock);
        mock_facing = 0;
        assert(adapter.move(1500, -3800) && last_velocity == -1500 && last_axis == 0);
        clock_tick += 100;
        assert(adapter.update() && last_velocity == -1120);
        clock_tick += 1000;
        assert(adapter.update() && last_velocity == 0); // Never reverse after crossing zero.
        const auto stopped = velocity_sets;
        assert(adapter.update() && velocity_sets == stopped);
        clock_tick = UINT32_MAX - 49;
        mock_facing = 1;
        assert(adapter.move(-400, 1000));
        clock_tick = 50;
        assert(adapter.update() && last_velocity == -300); // Clock wrap.
        adapter.cleanup();
        assert(last_velocity == 0);
        mock_facing = 0; effect_available = true; adapter_effect = true;
        assert(adapter.effect("character/priest/effect/FloorBack.ani", 10, 500));
        assert(!adapter.effect("x", INT32_MAX, 0)); // Mirrored offset overflows world X.
        assert(!adapter.effect(std::string_view("x\0y", 3), 0, 0));
        adapter_effect = false;
        expected_stand_flag = 0;
        assert(adapter.finish() && mock_stands == 2);
        expected_stand_flag = 1;
    }
    {
        fi115::NativeAdapter adapter(calls, &test_clock);
        mock_facing = 1;
        const auto replace = [&] { adapter.begin_cast(); assert(adapter.move(700, -1000)); };
        assert(adapter.move(100, 1000));
        velocity_callback = replace;
        adapter.cleanup(); // Stop callback starts a new moving cast.
        assert(last_velocity == 700);
        clock_tick += 100;
        assert(adapter.update() && last_velocity == 600);
        velocity_callback = replace;
        const auto before_motion = selected_motion;
        assert(adapter.motion(513) && selected_motion == before_motion);
        assert(last_velocity == 700); // Superseded cleanup cannot select the old motion.
        velocity_callback = replace;
        assert(adapter.move(100, 1000) && last_velocity == 700);
        clock_tick += 100;
        assert(adapter.update() && last_velocity == 600);
        position_callback = replace;
        const auto before_effect = mock_effects;
        assert(adapter.effect("character/priest/effect/FloorBack.ani", 10, 500));
        assert(mock_effects == before_effect && last_velocity == 700);
        clock_callback = replace;
        assert(adapter.move(100, 1000) && last_velocity == 700);
        clock_tick += 100;
        assert(adapter.update() && last_velocity == 600);
        clock_callback = replace;
        assert(adapter.update() && last_velocity == 700);
        clock_tick += 100;
        assert(adapter.update() && last_velocity == 600);
        motion_callback = [&] { adapter.begin_cast(); assert(adapter.move(700, -1000)); };
        assert(adapter.motion(513) && last_velocity == 700);
        clock_tick += 100;
        assert(adapter.update() && last_velocity == 600);
        adapter.cleanup();
    }
    {
        fi115::NativeAdapter adapter(calls, &test_clock);
        bool held = true;
        expected_input_actor = skill.owner_alias - 48;
        assert(calls.key_state(0, held) && !held && !calls.key_state(6, held));
        const fi115::Field fields[] = {{"mode", "weaving"}, {"weaving.forward", "545"},
            {"weaving.back", "546"}, {"weaving.sway", "547"}, {"weaving.speed", "600"}};
        const fi115::Program program{288, 143, false, fields, 5};
        const fi115::Phase value{458, -1, 0, 0};
        mock_facing = 1;
        input_keys[3] = input_keys[0] = true;
        clock_tick = UINT32_MAX - 49;
        assert(adapter.phase_motion(program, fi115::Form::Base, 0, value));
        assert(selected_motion == 565 && axis_velocity[0] == 1343 && axis_velocity[1] == -671.5f);
        clock_tick += 67;
        assert(adapter.update() && axis_velocity[0] == 1045 && axis_velocity[1] == -522.5f);
        clock_tick += 66;
        assert(adapter.update() && axis_velocity[0] == 662 && axis_velocity[1] == -331);
        clock_tick += 68;
        assert(adapter.update() && axis_velocity[0] == 400 && axis_velocity[1] == -200);
        clock_tick += 50;
        assert(adapter.update() && axis_velocity[0] == 0 && axis_velocity[1] == 0);
        input_keys[0] = input_keys[3] = false;
        assert(adapter.phase_motion(program, fi115::Form::Base, 0, value) && selected_motion == 565);
        assert(adapter.phase_motion(program, fi115::Form::Base, 0, value) && selected_motion == 566);
        input_keys[1] = true;
        assert(adapter.phase_motion(program, fi115::Form::Base, 0, value) && selected_motion == 567);
        assert(axis_velocity[1] == 839.375f);
        adapter.cleanup();
        assert(axis_velocity[0] == 0 && axis_velocity[1] == 0);
        input_keys[1] = false; input_keys[2] = true;
        assert(adapter.phase_motion(program, fi115::Form::Base, 0, value) && selected_motion == 566);
        assert(axis_velocity[0] == -1343);
        // A replacement during the X dispatch must suppress the old Y write.
        input_keys[0] = true;
        adapter.cleanup();
        velocity_callback = [&] { adapter.begin_cast(); adapter.abandon(); };
        const auto calls_before = velocity_sets;
        assert(adapter.phase_motion(program, fi115::Form::Base, 0, value));
        assert(velocity_sets == calls_before + 1 && last_axis == 0);
        input_keys[0] = input_keys[2] = false;
        input_keys[3] = true;
        assert(adapter.phase_motion(program, fi115::Form::Base, 0, value));
        input_keys[4] = true;
        assert(adapter.update() && axis_velocity[0] == 0 && axis_velocity[1] == 0);
        input_keys[3] = input_keys[4] = false;
    }
    mock_effects = 2; mock_stands = 1;
    control[2] = 0;
    assert(!calls.consume(286) && mock_costs == 1);
    assert(!calls.attack(1, 1, -1) && mock_selections == 2);
    assert(!calls.clear_attack() && mock_clears == 1);
    const auto prior_gets = mock_motion_gets;
    assert(!calls.animation_ended(ended) && !ended && mock_motion_gets == prior_gets);
    assert(!calls.position(x, y, z, facing));
    assert(!calls.effect(path, -30, 59, 72, 0, 2) && mock_effects == 2);
    assert(!calls.return_stand(1) && mock_stands == 1);
    state_value = 99; vp_value = 99;
    assert(!calls.state(state_value) && state_value == -1);
    assert(!calls.vp_option(vp_value) && vp_value == 0);
    object_actor = reinterpret_cast<std::uintptr_t>(&actor_table_pointer);
    object_control[2] = 1;
    for (auto& entry : original_table) entry = reinterpret_cast<std::uintptr_t>(&unused);
    original_table[1] = reinterpret_cast<std::uintptr_t>(&destroy);
    original_table[1 + 0x2e0 / 8] = reinterpret_cast<std::uintptr_t>(&native_exit);
    original_table[1 + 0x1a8 / 8] = reinterpret_cast<std::uintptr_t>(&native_cooldown);
    original_table[1 + 0x480 / 8] = reinterpret_cast<std::uintptr_t>(&native_hit);
    const auto original_snapshot = original_table;
    const auto table_address = reinterpret_cast<std::uintptr_t>(original_table.data() + 1);
    std::array<std::uint32_t, primary_vtable_entries + 1> table_rvas{};
    for (std::size_t i = 0; i < table_rvas.size(); ++i) table_rvas[i] = static_cast<std::uint32_t>(original_table[i] - module);
    Vtable original;
    assert(original.bind(memory, module, table_address, table_rvas.data(), table_rvas.size()));
    std::array<std::uintptr_t, primary_vtable_entries + 1> table_copy{};
    assert(original.snapshot(memory, table_copy) && table_copy == original_table);
    const auto callback = reinterpret_cast<std::uintptr_t>(&unused);
    const Callbacks callbacks{callback, callback, callback, callback, reinterpret_cast<std::uintptr_t>(&destructor_bridge), callback, callback};
    eligible_enabled = false;
    assert(!SkillObject::prepare(memory, bindings, original, object_actor, 286, 141, callbacks));
    assert(mock_allocations == 0);
    eligible_enabled = true;
    // A later patch to any original slot invalidates the expectation before
    // allocation, including slots this mod never overrides.
    ++original_table[200];
    assert(!SkillObject::prepare(memory, bindings, original, object_actor, 286, 141, callbacks));
    assert(mock_allocations == 0 && !original.snapshot(memory, table_copy));
    for (const auto entry : table_copy) assert(entry == 0);
    --original_table[200];
    assert(!SkillObject::prepare(memory, bindings, original, object_actor, 286, 141, {callback, 0, callback, callback, callbacks.destroy, callback, callback}));
    assert(mock_allocations == 0);
    {
        auto instance = SkillObject::prepare(memory, bindings, original, object_actor, 286, 141, callbacks);
        assert(instance && !instance->registered() && mock_allocations == 1 && mock_registrations == 0);
        assert(instance->register_native(memory, bindings) && mock_registrations == 1);
        assert(!instance->register_native(memory, bindings) && mock_registrations == 1);
        assert(instance->native_exit(141, 0) == 123 && mock_exits == 1);
        assert(original_table == original_snapshot && mock_destructions == 0);
    }
    assert(mock_destructions == 1);
    bad_constructor_id = true;
    assert(!SkillObject::prepare(memory, bindings, original, object_actor, 286, 141, callbacks));
    assert(mock_allocations == 2 && mock_destructions == 2 && mock_registrations == 1);
    bad_constructor_id = false;
    {
        auto instance = SkillObject::prepare(memory, bindings, original, object_actor, 286, 141, callbacks);
        native_destruction_target = instance.get();
        assert(instance->register_native(memory, bindings));
        const auto allocation = instance->address();
        const auto table = *reinterpret_cast<std::uintptr_t**>(allocation);
        // Reproduce 142A8C3E0: native actor teardown invokes vslot0 with flag1.
        using NativeDestroy = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uint8_t);
        reinterpret_cast<NativeDestroy>(table[0])(allocation, 1);
        assert(instance->address() == 0 && !instance->registered());
        assert(mock_destructions == 3 && mock_allocations == 3);
        native_destruction_target = nullptr;
    }
    assert(mock_destructions == 3); // handle destruction must not free twice
    {
        auto instance = SkillObject::prepare(memory, bindings, original, object_actor, 286, 141, callbacks);
        native_destruction_target = instance.get();
        destroy_during_registration = true;
        assert(!instance->register_native(memory, bindings));
        assert(instance->address() == 0 && !instance->registered());
        assert(instance->native_exit(141, 0) == 0 && mock_exits == 1);
        native_destruction_target = nullptr;
    }
    assert(mock_destructions == 4 && mock_registrations == 3);
    {
        fi115::SkillRegistry registry(memory, bindings, original, &test_clock, &base_form, &registry_report,
                                     &observe_hit, &observed_hits);
        assert(registry.activate());
        const auto bridges = registry.callbacks();
        registry_callbacks = &bridges;
        constexpr fi115::Field fields[] = {{"phase0", "1,-1,0,0"},
            {"on.effect", "effect:character/priest/effect/FloorBack.ani@10:500"}};
        const fi115::Program program{286, 141, false, fields, 2};
        destroy_during_registration = true;
        assert(!registry.add(object_actor, program) && registry.size() == 0 && mock_destructions == 5);
        destroy_during_registration = false;
        start_during_registration = true;
        assert(registry.add(object_actor, program) && registry.size() == 1);
        assert(!registry.add(object_actor, program) && mock_allocations == 5 + 1);
        const auto address = registered_address;
        using Hit = void (__fastcall*)(std::uintptr_t, std::uintptr_t, std::uintptr_t, std::uint8_t, std::uint8_t);
        // All arguments and native handling are preserved, including self-hit.
        // Only observations from a live attacking cast reach battle state.
        reinterpret_cast<Hit>(bridges.hit)(address, 0x321, 0x123456, 7, 9);
        assert(native_hits == 1 && observed_hits == 1);
        reinterpret_cast<Hit>(bridges.hit)(address, object_actor, 0x123456, 7, 9);
        assert(native_hits == 2 && observed_hits == 1);
        hit_observer_throws = true;
        const auto before_hit_fault = registry_faults;
        reinterpret_cast<Hit>(bridges.hit)(address, 0x321, 0x123456, 7, 9);
        assert(native_hits == 3 && observed_hits == 2 && registry_faults == before_hit_fault + 1);
        hit_observer_throws = false;
        using Exit = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uint32_t, std::uint32_t);
        using Event = void (__fastcall*)(std::uintptr_t, std::uintptr_t, std::uintptr_t, std::uint32_t, int, int);
        WideString event{};
        std::memcpy(event.storage.small, u"effect", 7 * sizeof(char16_t));
        event.length = 6; event.capacity = 7;
        adapter_effect = true; effect_available = true; mock_facing = 0;
        const auto effects_before = mock_effects;
        reinterpret_cast<Event>(bridges.animation_event)(address, object_actor, reinterpret_cast<std::uintptr_t>(&event), 0, 0, 0);
        assert(mock_effects == effects_before + 1); // Start during Register found its published handle.
        const auto exits_before = mock_exits;
        assert(reinterpret_cast<Exit>(bridges.exit)(address, 141, 0) == 123 && mock_exits == exits_before + 1);
        reinterpret_cast<Hit>(bridges.hit)(address, 0x321, 0x123456, 7, 9);
        assert(native_hits == 4 && observed_hits == 2);
        reinterpret_cast<Event>(bridges.animation_event)(address, object_actor, reinterpret_cast<std::uintptr_t>(&event), 0, 0, 0);
        assert(mock_effects == effects_before + 1); // Inactive skills ignore broadcast events.
        expected_phase = 0;
        using Try = std::uint8_t (__fastcall*)(std::uintptr_t);
        const auto protected_costs = mock_costs, protected_states = mock_states;
        mock_state = 166;
        assert(!reinterpret_cast<Try>(bridges.try_cast)(address));
        assert(mock_costs == protected_costs && mock_states == protected_states);
        mock_state = 141;
        assert(reinterpret_cast<Try>(bridges.try_cast)(address) == 1);
        exit_during_hit = true;
        reinterpret_cast<Hit>(bridges.hit)(address, 0x321, 0x123456, 7, 9);
        assert(native_hits == 5 && observed_hits == 2);
        exit_during_hit = false;
        assert(reinterpret_cast<Try>(bridges.try_cast)(address) == 1);
        reinterpret_cast<Event>(bridges.animation_event)(address, object_actor, reinterpret_cast<std::uintptr_t>(&event), 0, 0, 0);
        assert(mock_effects == effects_before + 2);
        // A superseding actor state invalidates the cast before a broadcast
        // animation event can mutate attacks or create resources.
        mock_state = 0;
        reinterpret_cast<Event>(bridges.animation_event)(address, object_actor, reinterpret_cast<std::uintptr_t>(&event), 0, 0, 0);
        assert(mock_effects == effects_before + 2);
        mock_state = 141;
        expected_stand_flag = 0;
        using Start = void (__fastcall*)(std::uintptr_t, std::uint32_t, std::uintptr_t, std::uint32_t, std::uint8_t);
        const auto fault_before = registry_faults, stands_before = mock_stands;
        std::int32_t bad_phase = 99;
        IntVector bad_params{&bad_phase, &bad_phase + 1, &bad_phase + 1};
        reinterpret_cast<Start>(bridges.start)(address, 141, reinterpret_cast<std::uintptr_t>(&bad_params), 1, 0);
        assert(registry_faults == fault_before + 1 && mock_stands == stands_before + 1);
        resolver_throws = true;
        reinterpret_cast<Start>(bridges.start)(address, 141, 0, 1, 0);
        assert(registry_faults == fault_before + 2 && mock_stands == stands_before + 2);
        resolver_throws = false;
        reinterpret_cast<Start>(bridges.start)(address, 141, 0, 1, 0);
        // A missing native animation recovers in this frame, and the next
        // cast resets its health rather than inheriting a permanent fault.
        missing_motion = true;
        using Proc = void (__fastcall*)(std::uintptr_t);
        reinterpret_cast<Proc>(bridges.proc)(address);
        assert(registry_faults == fault_before + 3 && mock_stands == stands_before + 3);
        missing_motion = false;
        reinterpret_cast<Start>(bridges.start)(address, 141, 0, 1, 0);
        reinterpret_cast<Event>(bridges.animation_event)(address, object_actor, reinterpret_cast<std::uintptr_t>(&event), 0, 0, 0);
        assert(mock_effects == effects_before + 3);
        // Native start precedes the state commit. A synchronous event during
        // motion setup sees stand and must not destroy the new cast.
        const auto before_lifecycle_effects = mock_effects;
        mock_state = 0;
        motion_callback = [&] {
            reinterpret_cast<Event>(bridges.animation_event)(address, object_actor,
                reinterpret_cast<std::uintptr_t>(&event), 0, 0, 0);
        };
        reinterpret_cast<Start>(bridges.start)(address, 141, 0, 1, 0);
        assert(!motion_callback && mock_effects == before_lifecycle_effects);
        mock_state = 141;
        auto live_table = *reinterpret_cast<std::uintptr_t**>(address);
        // Deferred cooldown starts are independent of the running animation.
        using Cooldown = std::uintptr_t (__fastcall*)(std::uintptr_t);
        const auto before_cooldowns = mock_cooldowns;
        assert(reinterpret_cast<Cooldown>(live_table[424 / 8])(address) == 456);
        assert(mock_cooldowns == before_cooldowns + 1);
        reinterpret_cast<Event>(bridges.animation_event)(address, object_actor,
            reinterpret_cast<std::uintptr_t>(&event), 0, 0, 0);
        assert(mock_effects == before_lifecycle_effects + 1);
        // A broadcast concerning another state leaves this skill running.
        assert(live_table[736 / 8] == bridges.exit);
        assert(reinterpret_cast<Exit>(live_table[736 / 8])(address, 142, 141) == 123);
        reinterpret_cast<Event>(bridges.animation_event)(address, object_actor,
            reinterpret_cast<std::uintptr_t>(&event), 0, 0, 0);
        assert(mock_effects == before_lifecycle_effects + 2);
        // The same cast must still process its final ANI frame and return to
        // stand exactly once after cooldown and effect notifications.
        const auto before_lifecycle_stands = mock_stands;
        mock_motion[1112] = std::byte{8};
        reinterpret_cast<Proc>(bridges.proc)(address);
        reinterpret_cast<Proc>(bridges.proc)(address);
        assert(mock_stands == before_lifecycle_stands + 1);
        reinterpret_cast<Event>(bridges.animation_event)(address, object_actor,
            reinterpret_cast<std::uintptr_t>(&event), 0, 0, 0);
        assert(mock_effects == before_lifecycle_effects + 2);
        mock_motion[1112] = std::byte{0};
        reinterpret_cast<Start>(bridges.start)(address, 141, 0, 1, 0);
        // Same-state restart must discard the previous cast as well.
        assert(reinterpret_cast<Exit>(live_table[736 / 8])(address, 141, 141) == 123);
        reinterpret_cast<Event>(bridges.animation_event)(address, object_actor,
            reinterpret_cast<std::uintptr_t>(&event), 0, 0, 0);
        assert(mock_effects == before_lifecycle_effects + 2);
        using Destroy = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uint8_t);
        const auto destroyed_before = mock_destructions;
        reinterpret_cast<Destroy>(bridges.destroy)(address, 1);
        assert(registry.size() == 0 && mock_destructions == destroyed_before + 1);
        reinterpret_cast<Event>(bridges.animation_event)(address, object_actor, reinterpret_cast<std::uintptr_t>(&event), 0, 0, 0);
        assert(mock_effects == before_lifecycle_effects + 2);
        registry_callbacks = nullptr;
        adapter_effect = false;
    }
    {
        // Repeated input traversal must share passive maintenance across all
        // skills, even across tick wrap. Destruction invalidates immediately.
        battle_test_mode = true;
        start_during_registration = false;
        fi115::SkillRegistry registry(memory, bindings, original, &test_clock, &base_form,
                                     nullptr, nullptr, nullptr, false, true);
        assert(registry.activate());
        const auto bridges = registry.callbacks(); registry_callbacks = &bridges;
        std::array<fi115::Program, 33> programs{};
        std::array<std::uintptr_t, 33> addresses{};
        for (unsigned i = 0; i < programs.size(); ++i) {
            programs[i] = {400 + static_cast<int>(i), 400 + static_cast<int>(i), true, nullptr, 0};
            assert(registry.add(object_actor, programs[i])); addresses[i] = registered_address;
        }
        using Try = std::uint8_t (__fastcall*)(std::uintptr_t);
        for (unsigned tick = 0; tick < 1000; ++tick) {
            clock_tick = UINT32_MAX - 8 + tick;
            for (const auto address : addresses) assert(!reinterpret_cast<Try>(bridges.try_cast)(address));
        }
        auto stats = registry.maintenance_stats();
        assert(stats.requests == 33000 && stats.passes == 63);
        using Destroy = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uint8_t);
        reinterpret_cast<Destroy>(bridges.destroy)(addresses.back(), 1);
        assert(!reinterpret_cast<Try>(bridges.try_cast)(addresses[0]));
        assert(registry.maintenance_stats().passes == 64);
        registry_callbacks = nullptr; battle_test_mode = false; clock_tick = 0;
    }
    {
        // Full registry -> native static tables -> shared actor battle ->
        // native hit callback -> enhanced start, using only in-process mocks.
        battle_test_mode = true;
        start_during_registration = false;
        resolver_throws = false;
        mock_level_value = 1;
        mock_vp = 0;
        mock_has_vp = false;
        mock_state = 141;
        clock_tick = 0;
        const int base[] = {100, 0, 120, 150, 100, 1, 100, 1, 5000, 10, 10000, 0, 1, 0, 1};
        for (unsigned i = 0; i < 15; ++i) battle_columns[285][i] = base[i];
        battle_columns[285].insert({{100, 286}, {101, 5000}, {200, 297}, {201, 0}, {300, 286}, {301, 8}});
        battle_columns[310] = {{0, 3000}, {1, 200}};
        battle_columns[286] = {{8, 100}};
        battle_definitions[285].build(battle_columns[285]);
        battle_definitions[310].build(battle_columns[310]);
        fi115::SkillRegistry registry(memory, bindings, original, &test_clock, &base_form, &registry_report,
                                     nullptr, nullptr, true);
        assert(registry.activate());
        const auto bridges = registry.callbacks();
        registry_callbacks = &bridges;
        const fi115::Field fields[] = {{"phase0", "513,-1,0,0"}, {"aggr.phase0", "514,-1,0,0"},
            {"aggr.phase1", "715,-1,0,0"}, {"aggr.on.@phase1", "invalid"}};
        const fi115::Program active{286, 141, false, fields, 4};
        const fi115::Program tension{285, 167, true, nullptr, 0}, charge{310, 171, true, nullptr, 0};
        assert(registry.add(object_actor, active));
        const auto address = registered_address;
        using Try = std::uint8_t (__fastcall*)(std::uintptr_t);
        using Hit = void (__fastcall*)(std::uintptr_t, std::uintptr_t, std::uintptr_t, std::uint8_t, std::uint8_t);
        using Destroy = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uint8_t);
        assert(!reinterpret_cast<Try>(bridges.try_cast)(address)); // Incomplete rules never fall back to old gains.
        assert(registry.add(object_actor, tension));
        const auto passive_address = registered_address;
        assert(registry.add(object_actor, charge));
        const auto charge_address = registered_address;
        std::array<fi115::Program, 33> extra_programs{};
        std::array<std::uintptr_t, 33> extra_addresses{};
        for (unsigned i = 0; i < extra_programs.size(); ++i) {
            const auto id = 400 + static_cast<int>(i);
            extra_programs[i] = {id, id, true, nullptr, 0};
            assert(registry.add(object_actor, extra_programs[i]));
            extra_addresses[i] = registered_address;
        }
        assert(registry.size() == 36);
        const auto costs = mock_costs;
        assert(!reinterpret_cast<Try>(bridges.try_cast)(passive_address) && mock_costs == costs);
        assert(!reinterpret_cast<Try>(bridges.try_cast)(charge_address) && mock_costs == costs);
        const auto before_scan = battle_level_reads;
        for (const auto p : extra_addresses) assert(!reinterpret_cast<Try>(bridges.try_cast)(p));
        assert(!reinterpret_cast<Try>(bridges.try_cast)(passive_address));
        assert(!reinterpret_cast<Try>(bridges.try_cast)(charge_address));
        assert(battle_level_reads == before_scan); // 36 registered skills share the refresh.
        clock_tick += 16;
        battle_level_callback = [&] { assert(!reinterpret_cast<Try>(bridges.try_cast)(passive_address)); };
        assert(!reinterpret_cast<Try>(bridges.try_cast)(passive_address));
        assert(battle_level_reads == before_scan + 2 && !battle_level_callback); // Reentry cannot start another refresh.
        reinterpret_cast<Destroy>(bridges.destroy)(extra_addresses.back(), 1);
        assert(!reinterpret_cast<Try>(bridges.try_cast)(passive_address));
        assert(battle_level_reads == before_scan + 4); // Destruction invalidates within the same tick.
        clock_tick += 16;
        battle_level_callback = [&] {
            reinterpret_cast<Destroy>(bridges.destroy)(extra_addresses[extra_addresses.size() - 2], 1);
        };
        assert(!reinterpret_cast<Try>(bridges.try_cast)(passive_address));
        const auto after_reentrant_destroy = battle_level_reads;
        assert(!reinterpret_cast<Try>(bridges.try_cast)(passive_address));
        assert(battle_level_reads == after_reentrant_destroy + 2); // Invalidated native work was not cached.
        clock_tick = 0;
        fi115::BattleState::Snapshot snapshot;
        assert(registry.battle_snapshot(object_actor, snapshot) && snapshot.value == 0);
        // Native battle is enabled, so start's final validation itself calls
        // current() before the native dispatcher commits the actor state.
        // No synchronous motion callback is needed to reproduce this case.
        using Start = void (__fastcall*)(std::uintptr_t, std::uint32_t, std::uintptr_t, std::uint32_t, std::uint8_t);
        mock_state = 0;
        reinterpret_cast<Start>(bridges.start)(address, 141, 0, 0, 0);
        assert(selected_motion == 533);
        mock_state = 141;
        reinterpret_cast<Hit>(bridges.hit)(address, object_actor, 0x123456, 7, 9);
        assert(registry.battle_snapshot(object_actor, snapshot) && snapshot.value == 0);
        reinterpret_cast<Hit>(bridges.hit)(address, 0x321, 0x123456, 7, 9);
        assert(registry.battle_snapshot(object_actor, snapshot) && snapshot.value == 5000 && !snapshot.full);
        reinterpret_cast<Hit>(bridges.hit)(address, 0x321, 0x123456, 7, 9);
        assert(registry.battle_snapshot(object_actor, snapshot) && snapshot.full && !snapshot.engaged);
        int invalid_phase = 6;
        struct Parameters { int* begin; int* end; int* capacity; } parameters{
            &invalid_phase, &invalid_phase + 1, &invalid_phase + 1};
        clock_tick = 123;
        reinterpret_cast<Start>(bridges.start)(address, 141, reinterpret_cast<std::uintptr_t>(&parameters), 0, 0);
        assert(registry.battle_snapshot(object_actor, snapshot) && snapshot.full && !snapshot.engaged && snapshot.last_cast == 0);
        invalid_phase = 1; // Valid phase, native setup followed by action failure.
        mock_state = 141;
        reinterpret_cast<Start>(bridges.start)(address, 141, reinterpret_cast<std::uintptr_t>(&parameters), 0, 0);
        assert(registry.battle_snapshot(object_actor, snapshot) && snapshot.full && !snapshot.engaged && snapshot.last_cast == 0);
        mock_state = 141;
        assert(reinterpret_cast<Try>(bridges.try_cast)(address) && selected_motion == 534);
        assert(registry.battle_snapshot(object_actor, snapshot) && snapshot.engaged);
        clock_tick = 5124;
        assert(!reinterpret_cast<Try>(bridges.try_cast)(passive_address));
        assert(registry.battle_snapshot(object_actor, snapshot) && snapshot.value == 0);
        // Removing a source passive invalidates the entire shared rule/state
        // lifetime. Re-registering it starts with a fresh actor state.
        reinterpret_cast<Destroy>(bridges.destroy)(passive_address, 1);
        assert(!registry.battle_snapshot(object_actor, snapshot));
        assert(!reinterpret_cast<Try>(bridges.try_cast)(address));
        assert(registry.add(object_actor, tension));
        assert(reinterpret_cast<Try>(bridges.try_cast)(address) && selected_motion == 533);
        assert(registry.battle_snapshot(object_actor, snapshot) && snapshot.value == 0);
        // Unlearning tension disables every gain and enhanced-form path,
        // even while the old active skill remains in the actor's registry.
        mock_level_value = 0;
        for (int i = 0; i < 3; ++i) reinterpret_cast<Hit>(bridges.hit)(address, 0x321, 0x123456, 7, 9);
        assert(registry.battle_snapshot(object_actor, snapshot) && snapshot.value == 0 && !snapshot.full);
        assert(reinterpret_cast<Try>(bridges.try_cast)(address) && selected_motion == 533);
        mock_level_value = 1;
        registry_callbacks = nullptr;
        battle_test_mode = false;
    }
    for (const int base_skill : {285, 286}) {
        // Repeat on the learned level-one provider as well as Tension: native
        // dispatch cannot consult Tension's overrides while its level is zero.
        // Exercise the exact private vtable queries consumed by 145CD3210,
        // 145CDAB80, 145CD3380 and 145CD3460, including shared ownership.
        std::array<std::byte, 30208> base_actor{};
        std::memcpy(base_actor.data(), &actor_table_pointer, sizeof(actor_table_pointer));
        const std::uintptr_t attacks[] = {reinterpret_cast<std::uintptr_t>(sources.data()),
            reinterpret_cast<std::uintptr_t>(sources.data() + sources.size())};
        std::memcpy(base_actor.data() + 3712, attacks, sizeof(attacks));
        std::array<SharedObject, custom_motion_prefix + custom_motion_count> motions{};
        // Common-prefix sentinels must never be selected by CHR ordinals.
        for (std::size_t i = 0; i < motions.size(); ++i)
            motions[i].object = i < 20 ? 1 : 0x10000 + i;
        indexed_motion_fixture = true;
        const std::uintptr_t animations[] = {reinterpret_cast<std::uintptr_t>(motions.data()),
            reinterpret_cast<std::uintptr_t>(motions.data() + motions.size())};
        std::memcpy(base_actor.data() + 21912, animations, sizeof(animations));
        object_actor = mock_actor = reinterpret_cast<std::uintptr_t>(base_actor.data());
        object_control[2] = 1;
        battle_test_mode = true;
        fi115::SkillRegistry registry(memory, bindings, original, &test_clock, &base_form, &registry_report);
        assert(registry.activate());
        const auto bridges = registry.callbacks();
        registry_callbacks = &bridges;
        constexpr fi115::Field fields[] = {{"base.slot.1200", "1"}, {"base.attack0", "0"},
            {"base.attack1", "1"}, {"base.attack2", "0"}, {"base.attack3", "1"},
            {"base.atk0", "0"}, {"base.atk1", "1"}, {"base.atk2", "0"}, {"base.atk3", "1"},
            {"base.cancel0", "3"}, {"base.cancel1", "3"}, {"base.cancel2", "3"}, {"base.cancel3", "5"},
            {"base.damage0", "0"}, {"base.damage1", "1"}, {"base.dashatk", "0"}, {"base.jumpatk", "1"},
            {"base.slot.1D40", "0"}, {"base.slot.1D60", "1"}, {"base.slot.1D68", "0"}};
        const fi115::Program program{base_skill, base_skill == 285 ? 167 : 141,
            base_skill == 285, fields, std::size(fields)};
        assert(registry.add(object_actor, program));
        const auto address = registered_address;
        const auto table = *reinterpret_cast<std::uintptr_t**>(address);
        using Motion = SharedObject* (__fastcall*)(std::uintptr_t, SharedObject*, unsigned);
        using Info = std::uintptr_t (__fastcall*)(std::uintptr_t, unsigned);
        using Count = int (__fastcall*)(std::uintptr_t);
        using Cancel = int (__fastcall*)(std::uintptr_t, unsigned);
        const auto query = reinterpret_cast<Motion>(table[1760 / 8]);
        Calls base_calls(memory, bindings, address);
        SharedObject output{};
        for (unsigned raw : {0u, 1u, 548u, 566u}) {
            assert(base_calls.set_motion(raw) && selected_motion == raw + 20);
            assert(base_calls.etc_motion(raw, output));
            assert(etc_motion_index == raw + 20 && output.object == motions[raw + 20].object);
            base_calls.release_motion(output);
        }
        const auto prior_motion = selected_motion;
        for (unsigned invalid : {567u, UINT32_MAX - 19u, UINT32_MAX}) {
            assert(!base_calls.set_motion(invalid) && selected_motion == prior_motion);
            assert(!base_calls.etc_motion(invalid, output) && !output.object && !output.control);
        }
        const std::uintptr_t truncated[] = {animations[0], animations[0] + 20 * sizeof(SharedObject)};
        std::memcpy(base_actor.data() + 21912, truncated, sizeof(truncated));
        assert(!base_calls.etc_motion(0, output) && !output.object);
        std::memcpy(base_actor.data() + 21912, animations, sizeof(animations));
        assert(query(address, &output, 99) == &output && output.object && etc_motion_index == 21);
        assert(motion_control[2] == 2);
        base_calls.release_motion(output);
        assert(!output.object && !output.control && motion_control[2] == 1);
        const auto attack_motion = reinterpret_cast<Motion>(table[976 / 8]);
        const auto damage_motion = reinterpret_cast<Motion>(table[1736 / 8]);
        for (auto slot : {1784, 1768, 1800}) {
            const auto extra = reinterpret_cast<Motion>(table[slot / 8]);
            assert(extra(address, &output, 99) == &output && output.object && etc_motion_index == 20 + (slot == 1768 ? 1u : 0u));
            base_calls.release_motion(output);
        }
        for (unsigned damage = 0; damage < 2; ++damage) {
            assert(damage_motion(address, &output, damage) == &output && output.object && etc_motion_index == 20 + damage);
            base_calls.release_motion(output);
        }
        assert(damage_motion(address, &output, 2) == &output && !output.object);
        for (unsigned combo = 0; combo < 4; ++combo) {
            assert(attack_motion(address, &output, combo) == &output && output.object && etc_motion_index == 20 + combo % 2);
            base_calls.release_motion(output);
            assert(reinterpret_cast<Info>(table[1808 / 8])(address, combo) == attacks[0] + (combo % 2) * 1040);
            assert(reinterpret_cast<Cancel>(table[1840 / 8])(address, combo) == (combo == 3 ? 5 : 3));
        }
        assert(reinterpret_cast<Count>(table[1832 / 8])(address) == 3);
        assert(reinterpret_cast<Info>(table[1808 / 8])(address, 4) == 0);
        assert(reinterpret_cast<Info>(table[1816 / 8])(address, 99) == attacks[0]);
        assert(reinterpret_cast<Info>(table[1824 / 8])(address, 99) == attacks[0] + 1040);
        assert(reinterpret_cast<Cancel>(table[1840 / 8])(address, 4) == -1);
        assert(attack_motion(address, &output, 4) == &output && !output.object && !output.control);
        assert(reinterpret_cast<Motion>(table[1776 / 8])(address, &output, 0) == &output && !output.object);
        missing_motion = true;
        assert(query(address, &output, 0) == &output && !output.object && motion_control[2] == 1);
        missing_motion = false;
        wrong_motion_return = true;
        assert(query(address, &output, 0) == &output && !output.object && motion_control[2] == 1);
        wrong_motion_return = false;
        // Synchronous removal during native animation loading must release
        // the acquired reference and leave a null native fallback result.
        motion_callback = [&]() {
            using Destroy = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uint8_t);
            reinterpret_cast<Destroy>(bridges.destroy)(address, 1);
        };
        assert(query(address, &output, 0) == &output && !output.object && registry.size() == 0 && motion_control[2] == 1);
        indexed_motion_fixture = false;
        registry_callbacks = nullptr;
        battle_test_mode = false;
    }
    {
        using R = PointerHook::Result;
        auto slots = static_cast<std::uintptr_t*>(VirtualAlloc(nullptr, 4096, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
        assert(slots);
        const auto original_pointer = reinterpret_cast<std::uintptr_t>(&test_registrar);
        slots[0] = original_pointer;
        DWORD protection = 0;
        assert(VirtualProtect(slots, 4096, PAGE_READONLY, &protection));
        fi115::RegistrarHook hook;
        const auto slot_address = reinterpret_cast<std::uintptr_t>(slots);
        assert(hook.install(memory, slot_address, original_pointer + 1, &after_registrar, &registrar_calls, &registrar_fault) == R::Mismatch);
        assert(slots[0] == original_pointer && !hook.installed());
        assert(hook.install(memory, slot_address, original_pointer, &after_registrar, &registrar_calls, &registrar_fault) == R::Ok);
        assert(slots[0] != original_pointer && hook.installed());
        MEMORY_BASIC_INFORMATION info{};
        assert(VirtualQuery(slots, &info, sizeof(info)) && info.Protect == PAGE_READONLY);
        using Registrar = std::uintptr_t (__fastcall*)(std::uintptr_t);
        assert(reinterpret_cast<Registrar>(slots[0])(0x123) == 0x123456789ABC);
        registrar_throws = true;
        assert(reinterpret_cast<Registrar>(slots[0])(0x123) == 0x123456789ABC);
        assert(registrar_calls == 2 && registrar_after == 2 && registrar_errors == 1);
        assert(hook.remove(memory) == R::Ok && slots[0] == original_pointer && !hook.installed());
        assert(VirtualQuery(slots, &info, sizeof(info)) && info.Protect == PAGE_READONLY);
        PointerHook pointer_hook;
        assert(pointer_hook.install(memory, slot_address + 1, original_pointer, original_pointer + 8) == R::Invalid);
        assert(pointer_hook.install(memory, 8, original_pointer, original_pointer + 8) == R::Unreadable);
        assert(pointer_hook.install(memory, slot_address, original_pointer, original_pointer + 8) == R::Ok);
        assert(VirtualProtect(slots, 4096, PAGE_READWRITE, &protection));
        slots[0] = original_pointer + 16; // A different mod now owns this slot.
        assert(pointer_hook.remove(memory) == R::Mismatch && slots[0] == original_pointer + 16);
        slots[0] = original_pointer + 8;
        assert(pointer_hook.remove(memory) == R::Ok && slots[0] == original_pointer);
        assert(VirtualFree(slots, 0, MEM_RELEASE));
    }
    return 0;
}
