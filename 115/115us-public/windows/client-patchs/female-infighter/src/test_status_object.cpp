#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include "status_object.h"
#include "damage_buff.h"
#include "passive_status.h"
#include "native_adapter.h"
#include <array>
#include <cassert>
#include <cstring>
#include <limits>

using namespace fi115::abi;
namespace {
std::array<std::byte, 1560> status{};
std::array<std::uintptr_t, 171> status_table{};
std::uint32_t control[4]{}, status_control[4]{};
std::uintptr_t actor = 0x123400, skill_pointer = 0;
std::vector<StatusValue> received;
bool occupied = false, reject_attach = false, wrong_table = false;
int creates = 0, attaches = 0, removes = 0, releases = 0, level_reads = 0;
int skill_tags = 0, buff_enables = 0, buff_disables = 0;
std::array<int, 3> guard_rates{};
int guard_duration = 0;
bool guard_invincible = false;
int cooldown = 5000, cooldown_shifts = 0;
std::int32_t learned = 1;
float level_value = 12.5f;
std::array<std::byte, 7000> definition{};
std::array<std::byte, 7000> linked_definition{};
bool link_present = true, link_replaced = false, replace_link_on_read = false;
int linked_level = 3, linked_cooldown = 0, cooldown_starts = 0;
fi115::NativeAdapter* cancel_cooldown_start = nullptr;
fi115::DamageBuff* reentrant_buff = nullptr;
bool clear_during_enable = false, nested_enable = false;
int reject_definition_after = 0;
std::uint64_t expected_key = 0x123456789ABC;
std::array<std::uintptr_t, 1122> actor_table{};
std::uintptr_t actor_object = 0;
std::array<std::uintptr_t, 11> input_table{};
std::array<std::byte, 64> input{};
std::array<std::byte, 28> input_history{};
std::array<std::byte, 640> movement{};
bool keys[6]{};
std::uint32_t ticks = 0, motion = 0;
float velocities[3]{}, motion_factor = 0;
int speed_mode = -1;
struct StaticNode { std::uintptr_t left, parent, right; std::uint8_t color, nil; std::uint16_t pad; int key; };
std::array<StaticNode, 13> static_nodes{};
std::array<int, 12> runtime{1, 600, 800, 600, 0, 0, 0, 0, -1, 0, -1, 100};
std::uint32_t clock_now() { return ticks; }
std::uintptr_t __fastcall get_actor(std::uintptr_t p) { assert(p == skill_pointer); return actor; }
std::uintptr_t __fastcall get_input(std::uintptr_t p) { assert(p == actor); return reinterpret_cast<std::uintptr_t>(input.data()); }
std::uint8_t __fastcall query_key(std::uintptr_t, int command, std::uint8_t transition) {
    assert(command >= 0 && command < 6 && !transition); return keys[command];
}
std::uintptr_t __fastcall get_movement(std::uintptr_t p) { assert(p == actor); return reinterpret_cast<std::uintptr_t>(movement.data()); }
void __fastcall velocity(std::uintptr_t, unsigned axis, float value) { assert(axis < 3); velocities[axis] = value; }
std::int32_t __fastcall zero(std::uintptr_t) { return 0; }
std::int32_t __fastcall facing(std::uintptr_t) { return 1; }
void __fastcall set_motion(std::uintptr_t, unsigned index) { motion = index; }
void __fastcall set_speed(std::uintptr_t p, int mode, int second, int a, int b, float x, float y) {
    assert(p == skill_pointer && mode == second && a == 1000 && b == 1000 && x == y);
    speed_mode = mode; motion_factor = x;
}
std::int32_t __fastcall static_column(std::uintptr_t p, unsigned index) {
    assert(p == skill_pointer);
    if (index < 2) return index ? 300 : 250;
    assert(index >= 9000 && index < 9012); return runtime[index - 9000];
}
void __fastcall unused() {}
void __fastcall guard_damage() {}
void __fastcall set_guard_rates(std::uintptr_t p, int physical, int magical, int extra) {
    assert(p == reinterpret_cast<std::uintptr_t>(status.data()));
    guard_rates = {physical, magical, extra};
}
void __fastcall set_guard_invincible(std::uintptr_t p, std::uint8_t value) {
    assert(p == reinterpret_cast<std::uintptr_t>(status.data()) && value <= 1);
    guard_invincible = value != 0;
}
void __fastcall set_duration(std::uintptr_t p, int ms) {
    assert(p == reinterpret_cast<std::uintptr_t>(status.data()));
    guard_duration = ms;
}
std::int32_t __fastcall remaining(std::uintptr_t p, std::uint8_t mode) {
    assert(mode == 0);
    if (p == reinterpret_cast<std::uintptr_t>(linked_definition.data())) {
        if (replace_link_on_read) link_replaced = true;
        return linked_cooldown;
    }
    assert(p == reinterpret_cast<std::uintptr_t>(definition.data()));
    return cooldown;
}
void __fastcall shift(std::uintptr_t p, int delta) {
    if (p == reinterpret_cast<std::uintptr_t>(linked_definition.data())) linked_cooldown += delta;
    else {
        assert(p == reinterpret_cast<std::uintptr_t>(definition.data()));
        cooldown += delta;
    }
    ++cooldown_shifts;
}
std::uintptr_t __fastcall sibling(std::uintptr_t p, std::uint32_t id) {
    assert(p == skill_pointer && (id == 300 || id == 305));
    if (id == 305) return reinterpret_cast<std::uintptr_t>(definition.data());
    if (!link_present) return 0;
    return reinterpret_cast<std::uintptr_t>(link_replaced ? definition.data() : linked_definition.data());
}
std::int32_t __fastcall definition_level(std::uintptr_t p, std::uint32_t mode) {
    assert(p == reinterpret_cast<std::uintptr_t>(linked_definition.data()) && mode == 1);
    return linked_level;
}
void __fastcall begin_cooldown(std::uintptr_t p, std::uintptr_t a, std::int32_t level,
    float multiplier, std::uint32_t duration, std::uint8_t charge, std::uint8_t alternate) {
    assert(p == reinterpret_cast<std::uintptr_t>(linked_definition.data()) && a == actor && level == linked_level);
    assert(multiplier == 2.0f && duration == UINT32_MAX && !charge && !alternate);
    ++cooldown_starts;
    linked_cooldown = 20000;
    if (cancel_cooldown_start) cancel_cooldown_start->begin_cast();
}
std::uintptr_t __fastcall remote_actor() { return 0; }
void __fastcall status_skill(std::uintptr_t p, std::int32_t id) {
    assert(p == reinterpret_cast<std::uintptr_t>(status.data()) && id == 299);
    ++skill_tags;
}
void __fastcall skill_damage(std::uintptr_t p, std::uint8_t enabled, std::int32_t multiplier) {
    assert(p == reinterpret_cast<std::uintptr_t>(definition.data()) && enabled <= 1 && multiplier == 1);
    if (enabled) {
        ++buff_enables;
        if (nested_enable) assert(reentrant_buff && !reentrant_buff->complete());
        if (clear_during_enable) assert(reentrant_buff && reentrant_buff->clear());
    }
    else ++buff_disables;
}
float __fastcall level_column(std::uintptr_t p, std::uint32_t column, std::uint8_t modified) {
    assert(p == skill_pointer && column == 2 && modified == 1);
    ++level_reads;
    return level_value;
}
std::int32_t __fastcall level(std::uintptr_t p) { assert(p == skill_pointer); return learned; }
std::uintptr_t __fastcall get_definition(std::uintptr_t p) {
    assert(p == skill_pointer);
    if (reject_definition_after && !--reject_definition_after) return 0;
    return reinterpret_cast<std::uintptr_t>(definition.data());
}
void __fastcall add(std::uintptr_t p, std::int32_t type, std::uint8_t percent, float value) {
    assert(p == reinterpret_cast<std::uintptr_t>(status.data()));
    received.push_back({type, percent != 0, value});
}
SharedObject* __fastcall construct(SharedObject* out, const std::uint32_t* kind) {
    assert(*kind == 100 || *kind == 421);
    ++creates;
    status.fill(std::byte{});
    const auto table = reinterpret_cast<std::uintptr_t>(status_table.data());
    std::memcpy(status.data(), &table, sizeof(table));
    status_table[1360 / 8] = wrong_table ? reinterpret_cast<std::uintptr_t>(&unused) : reinterpret_cast<std::uintptr_t>(&add);
    status_table[120 / 8] = wrong_table ? reinterpret_cast<std::uintptr_t>(&add) : reinterpret_cast<std::uintptr_t>(&guard_damage);
    *out = {reinterpret_cast<std::uintptr_t>(status.data()), reinterpret_cast<std::uintptr_t>(status_control)};
    return out;
}
void __fastcall release(SharedObject* p) {
    assert(p->control == reinterpret_cast<std::uintptr_t>(status_control));
    ++releases;
    *p = {};
}
std::uint8_t __fastcall present(std::uintptr_t a, std::uint64_t key, std::uintptr_t source, std::int32_t mode) {
    assert(a == actor && key == expected_key && !source && mode == -1);
    return occupied || static_cast<unsigned>(status[292]) != 0;
}
void __fastcall attach(std::uintptr_t a, std::uintptr_t p, std::uintptr_t source, std::uint8_t flag,
    std::uintptr_t* ref, std::uint64_t key, std::int32_t max_stacks, std::uintptr_t extra, std::int32_t mode) {
    assert(a == actor && source == actor && p == reinterpret_cast<std::uintptr_t>(status.data()));
    assert(!flag && ref && !*ref && max_stacks == -1 && !extra && !mode);
    ++attaches;
    if (!reject_attach) status[292] = std::byte{1};
    std::memcpy(status.data() + 320, &key, sizeof(key));
}
std::uintptr_t __fastcall manager(std::uintptr_t a) { assert(a == actor); return 0xABCD; }
void __fastcall remove_status(std::uintptr_t m, std::uintptr_t p) {
    assert(m == 0xABCD && p == reinterpret_cast<std::uintptr_t>(status.data()));
    ++removes;
    status[292] = std::byte{};
}
}
int main() {
    ProcessMemory memory;
    SkillPrefix skill{};
    skill_pointer = reinterpret_cast<std::uintptr_t>(&skill);
    control[2] = 1;
    skill.weak_control = reinterpret_cast<std::uintptr_t>(control);
    skill.owner_alias = actor + 48;
    skill.id = 299;
    const auto module = reinterpret_cast<std::uintptr_t>(GetModuleHandleW(nullptr));
    constexpr auto count = static_cast<std::size_t>(Entry::Count);
    std::array<std::uintptr_t, count> functions{};
    functions.fill(reinterpret_cast<std::uintptr_t>(&unused));
    functions[static_cast<std::size_t>(Entry::Level)] = reinterpret_cast<std::uintptr_t>(&level);
    functions[static_cast<std::size_t>(Entry::LevelColumn)] = reinterpret_cast<std::uintptr_t>(&level_column);
    functions[static_cast<std::size_t>(Entry::Definition)] = reinterpret_cast<std::uintptr_t>(&get_definition);
    functions[static_cast<std::size_t>(Entry::StatusConstruct)] = reinterpret_cast<std::uintptr_t>(&construct);
    functions[static_cast<std::size_t>(Entry::GuardConstruct)] = reinterpret_cast<std::uintptr_t>(&construct);
    functions[static_cast<std::size_t>(Entry::GuardRates)] = reinterpret_cast<std::uintptr_t>(&set_guard_rates);
    functions[static_cast<std::size_t>(Entry::GuardInvincible)] = reinterpret_cast<std::uintptr_t>(&set_guard_invincible);
    functions[static_cast<std::size_t>(Entry::GuardDamage)] = reinterpret_cast<std::uintptr_t>(&guard_damage);
    functions[static_cast<std::size_t>(Entry::StatusDuration)] = reinterpret_cast<std::uintptr_t>(&set_duration);
    functions[static_cast<std::size_t>(Entry::CooldownRemaining)] = reinterpret_cast<std::uintptr_t>(&remaining);
    functions[static_cast<std::size_t>(Entry::ShiftCooldown)] = reinterpret_cast<std::uintptr_t>(&shift);
    functions[static_cast<std::size_t>(Entry::BeginCooldown)] = reinterpret_cast<std::uintptr_t>(&begin_cooldown);
    functions[static_cast<std::size_t>(Entry::SiblingDefinition)] = reinterpret_cast<std::uintptr_t>(&sibling);
    functions[static_cast<std::size_t>(Entry::DefinitionLevel)] = reinterpret_cast<std::uintptr_t>(&definition_level);
    functions[static_cast<std::size_t>(Entry::ControlledActor)] = reinterpret_cast<std::uintptr_t>(&remote_actor);
    functions[static_cast<std::size_t>(Entry::StatusAdd)] = reinterpret_cast<std::uintptr_t>(&add);
    functions[static_cast<std::size_t>(Entry::StatusAttach)] = reinterpret_cast<std::uintptr_t>(&attach);
    functions[static_cast<std::size_t>(Entry::StatusManager)] = reinterpret_cast<std::uintptr_t>(&manager);
    functions[static_cast<std::size_t>(Entry::StatusRemove)] = reinterpret_cast<std::uintptr_t>(&remove_status);
    functions[static_cast<std::size_t>(Entry::StatusPresent)] = reinterpret_cast<std::uintptr_t>(&present);
    functions[static_cast<std::size_t>(Entry::StatusSkill)] = reinterpret_cast<std::uintptr_t>(&status_skill);
    functions[static_cast<std::size_t>(Entry::SkillDamage)] = reinterpret_cast<std::uintptr_t>(&skill_damage);
    functions[static_cast<std::size_t>(Entry::ReleaseShared)] = reinterpret_cast<std::uintptr_t>(&release);
    functions[static_cast<std::size_t>(Entry::Actor)] = reinterpret_cast<std::uintptr_t>(&get_actor);
    functions[static_cast<std::size_t>(Entry::InputController)] = reinterpret_cast<std::uintptr_t>(&get_input);
    functions[static_cast<std::size_t>(Entry::KeyState)] = reinterpret_cast<std::uintptr_t>(&query_key);
    functions[static_cast<std::size_t>(Entry::MoveComponent)] = reinterpret_cast<std::uintptr_t>(&get_movement);
    functions[static_cast<std::size_t>(Entry::SetVelocity)] = reinterpret_cast<std::uintptr_t>(&velocity);
    functions[static_cast<std::size_t>(Entry::PositionX)] = functions[static_cast<std::size_t>(Entry::PositionY)] =
        functions[static_cast<std::size_t>(Entry::PositionZ)] = reinterpret_cast<std::uintptr_t>(&zero);
    functions[static_cast<std::size_t>(Entry::Direction)] = reinterpret_cast<std::uintptr_t>(&facing);
    functions[static_cast<std::size_t>(Entry::SetMotion)] = reinterpret_cast<std::uintptr_t>(&set_motion);
    functions[static_cast<std::size_t>(Entry::MotionSpeed)] = reinterpret_cast<std::uintptr_t>(&set_speed);
    functions[static_cast<std::size_t>(Entry::ModifiedColumn)] = functions[static_cast<std::size_t>(Entry::RawColumn)] =
        reinterpret_cast<std::uintptr_t>(&static_column);
    std::array<Guard, count> guards{};
    for (std::size_t i = 0; i < count; ++i) {
        guards[i].entry = static_cast<Entry>(i);
        guards[i].rva = static_cast<std::uint32_t>(functions[i] - module);
        guards[i].count = 16;
        assert(memory.read(functions[i], guards[i].before.data(), guards[i].count));
    }
    Bindings bindings;
    assert(bindings.bind(memory, module, guards.data(), count));
    const std::vector<StatusValue> stats{{11, true, 12.5f}, {11, false, -1.25f}};
    constexpr std::uint64_t key = 0x123456789ABC;
    occupied = true;
    assert(!StatusObject::create(memory, bindings, skill_pointer, key, stats) && creates == 0);
    occupied = false;
    wrong_table = true;
    assert(!StatusObject::create(memory, bindings, skill_pointer, key, stats) && releases == 1 && !attaches);
    wrong_table = false;
    reject_attach = true;
    assert(!StatusObject::create(memory, bindings, skill_pointer, key, stats) && releases == 2 && attaches == 1);
    reject_attach = false;
    received.clear();
    auto effect = StatusObject::create(memory, bindings, skill_pointer, key, stats);
    assert(effect && effect->attached() && received.size() == 2);
    assert(skill_tags == 2); // Failed attach also receives native provenance.
    assert(received[0].percent && received[0].value == 12.5f && !received[1].percent && received[1].value == -1.25f);
    assert(effect->remove() && !effect->attached() && removes == 1);
    effect.reset();
    assert(removes == 1 && releases == 3);
    effect = StatusObject::create(memory, bindings, skill_pointer, key, stats);
    assert(effect);
    control[2] = 0; // Native teardown has already invalidated this actor.
    effect.reset();
    assert(removes == 1 && releases == 4);
    control[2] = 1;
    status[292] = std::byte{};
    assert(!StatusObject::create(memory, bindings, skill_pointer, key, {{1, false, std::numeric_limits<float>::infinity()}}));
    // Level data has a different map/key/stride from static data. Zero and
    // negative values remain valid; missing columns, levels and NaN fail.
    struct Node {
        std::uintptr_t left = 0, parent = 0, right = 0;
        std::uint8_t color = 0, nil = 0;
        std::byte pad26[6]{};
        int key = 0;
        std::byte pad36[4]{};
        std::uintptr_t begin = 0, end = 0, capacity = 0;
    };
    static_assert(offsetof(Node, key) == 32 && offsetof(Node, begin) == 40);
    std::array<Node, 2> nodes{};
    const auto head = reinterpret_cast<std::uintptr_t>(nodes.data());
    for (auto& node : nodes) node.left = node.parent = node.right = head;
    nodes[0].nil = 1;
    nodes[0].parent = reinterpret_cast<std::uintptr_t>(&nodes[1]);
    nodes[1].key = 2;
    std::uint64_t packed[2]{};
    nodes[1].begin = reinterpret_cast<std::uintptr_t>(packed);
    nodes[1].end = nodes[1].capacity = nodes[1].begin + sizeof(packed);
    std::memcpy(definition.data() + 3920, &head, sizeof(head));
    Calls calls(memory, bindings, skill_pointer);
    std::memcpy(definition.data() + 224, &skill.weak_control, sizeof(skill.weak_control));
    std::memcpy(definition.data() + 232, &skill.owner_alias, sizeof(skill.owner_alias));
    bool automatic = true;
    assert(calls.damage_auto_start(automatic) && !automatic);
    {
        fi115::DamageBuff buff(calls);
        assert(buff.refresh() && !buff.active() && !buff_enables);
        assert(buff.complete() && buff.active() && buff_enables == 1);
        assert(buff.complete() && buff.refresh() && buff_enables == 1 && !buff_disables);
        learned = 2;
        assert(buff.refresh() && buff_enables == 2 && buff_disables == 1);
        learned = 0;
        assert(buff.refresh() && !buff.active() && buff_disables == 2);
        assert(!buff.complete() && buff_enables == 2);
        learned = 1;
        assert(buff.complete() && buff.active() && buff_enables == 3);
        control[2] = 0;
        assert(buff.refresh() && !buff.active() && buff_disables == 2);
        control[2] = 1;
        definition[4618] = std::byte{1};
        assert(buff.complete() && !buff.active() && buff_enables == 3);
        definition[4618] = std::byte{2};
        assert(!buff.complete() && !buff.active());
        definition[4618] = std::byte{};
        assert(buff.complete() && buff.active() && buff_enables == 4);
    }
    assert(buff_disables == 3); // Destruction removes a still-owned buff.
    {
        fi115::DamageBuff buff(calls);
        assert(buff.complete() && buff.active());
        std::uintptr_t other_control = 0x1234;
        std::memcpy(definition.data() + 224, &other_control, sizeof(other_control));
        assert(buff.refresh() && !buff.active() && buff_disables == 3);
        assert(!buff.complete());
        std::memcpy(definition.data() + 224, &skill.weak_control, sizeof(skill.weak_control));
    }
    {
        const auto enables = buff_enables, disables = buff_disables;
        fi115::DamageBuff buff(calls);
        reentrant_buff = &buff;
        nested_enable = clear_during_enable = true;
        assert(!buff.complete() && !buff.active());
        assert(buff_enables == enables + 1 && buff_disables == disables + 1);
        nested_enable = clear_during_enable = false;
        assert(buff.complete() && buff.active());
        definition[4618] = std::byte{1};
        assert(buff.refresh() && !buff.active() && buff_disables == disables + 2);
        definition[4618] = std::byte{};
        reentrant_buff = nullptr;
    }
    float value = 0;
    {
        const auto disables = buff_disables;
        fi115::DamageBuff buff(calls);
        assert(buff.complete() && buff.active());
        // The first identity check succeeds; the dispatch's independent
        // identity check fails. Ownership must survive for a later retry.
        reject_definition_after = 2;
        assert(!buff.clear() && buff.active() && buff_disables == disables);
        assert(buff.clear() && !buff.active() && buff_disables == disables + 1);
    }
    assert(calls.level_column(2, value) && value == 12.5f);
    level_value = -2.75f;
    learned = 2;
    assert(calls.level_column(2, value) && value == -2.75f);
    level_value = 0;
    assert(calls.level_column(2, value) && value == 0);
    const auto reads = level_reads;
    learned = 3;
    assert(!calls.level_column(2, value) && !value && level_reads == reads);
    learned = 0;
    assert(!calls.level_column(2, value));
    learned = 1;
    assert(!calls.level_column(3, value));
    nodes[1].right = reinterpret_cast<std::uintptr_t>(&nodes[1]);
    assert(!calls.level_column(3, value));
    level_value = std::numeric_limits<float>::quiet_NaN();
    assert(!calls.level_column(2, value) && !value);
    nodes[1].begin = 1;
    assert(!calls.level_column(2, value));
    nodes[1].begin = reinterpret_cast<std::uintptr_t>(packed);
    nodes[1].right = head;
    level_value = 10;
    expected_key = 0x4649311500000000ull | skill.id;
    const fi115::Field fields[] = {{"native.pstat", "51,2,-0.1,0"}, {"native.pstat", "45,2,0.1,0"}};
    const fi115::Program passive{299, 154, true, fields, 2};
    {
        fi115::PassiveStatus buff(memory, bindings, skill_pointer, passive);
        received.clear();
        const auto applied = attaches;
        assert(buff.refresh() && attaches == applied + 1 && received.size() == 2);
        assert(received[0].type == 51 && received[0].value == -1 && !received[0].percent);
        assert(received[1].type == 45 && received[1].value == 1 && !received[1].percent);
        assert(buff.refresh() && attaches == applied + 1); // No stacking.
        level_value = 25; // Equipment-adjusted PVF changes at the same learned level.
        assert(buff.refresh() && attaches == applied + 2);
        assert(received[2].value == -2.5f && received[3].value == 2.5f);
        learned = 0;
        assert(buff.refresh() && status[292] == std::byte{});
        learned = 1;
        assert(buff.refresh() && attaches == applied + 3);
        level_value = std::numeric_limits<float>::quiet_NaN();
        assert(!buff.refresh() && status[292] == std::byte{});
        level_value = 10;
        occupied = true;
        assert(!buff.refresh());
        occupied = false;
        assert(buff.refresh() && attaches == applied + 4);
        assert(buff.clear() && status[292] == std::byte{});
    }
    const fi115::Field bad[] = {{"native.pstat", "51,2,nan,0"}};
    const fi115::Program malformed{299, 154, true, bad, 1};
    fi115::PassiveStatus rejected(memory, bindings, skill_pointer, malformed);
    assert(!rejected.refresh());
    {
        expected_key = 0x4649471500000120ull;
        occupied = true;
        const auto before = creates;
        assert(!calls.cast_guard(expected_key, 0, 250, true) && creates == before);
        occupied = false;
        wrong_table = true;
        assert(!calls.cast_guard(expected_key, 0, 250, true));
        wrong_table = false;
        assert(!calls.cast_guard(expected_key, -1, 250, true));
        assert(!calls.cast_guard(expected_key, 101, 250, false));
        assert(!calls.cast_guard(expected_key, 0, 0, true));
        auto guard = calls.cast_guard(expected_key, 0, 250, true);
        assert(guard && guard->attached() && guard_duration == 250 && guard_invincible);
        assert(guard_rates == (std::array<int, 3>{0, 0, 0}));
        assert(guard->remove());
        guard.reset();
        guard = calls.cast_guard(expected_key, 35, 1500, false);
        assert(guard && guard_duration == 1500 && !guard_invincible);
        assert(guard_rates == (std::array<int, 3>{35, 35, 100}));
        // Native timeout detaches independently. Destruction releases our
        // reference without removing an unrelated replacement appendage.
        status[292] = std::byte{};
        const auto removed = removes;
        guard.reset();
        assert(removes == removed);
    }
    {
        assert(calls.adjust_cooldown(600, 100) && cooldown == 600 && cooldown_shifts == 1);
        cooldown = 500;
        assert(calls.adjust_cooldown(600, 100) && cooldown == 500 && cooldown_shifts == 1);
        cooldown = 700;
        assert(calls.adjust_cooldown(600, 100) && cooldown == 700 && cooldown_shifts == 1);
        cooldown = 499;
        assert(calls.adjust_cooldown(600, 100) && cooldown == 600 && cooldown_shifts == 2);
        cooldown = 701;
        assert(calls.adjust_cooldown(600, 100) && cooldown == 600 && cooldown_shifts == 3);
        cooldown = -1;
        assert(!calls.adjust_cooldown(600, 100) && cooldown_shifts == 3);
        cooldown = 5000;
        reject_definition_after = 2;
        assert(!calls.adjust_cooldown(600, 100) && cooldown == 5000 && cooldown_shifts == 3);
        assert(!calls.adjust_cooldown(-1, 100));
        assert(!calls.adjust_cooldown(600, -1));
        assert(!calls.adjust_cooldown(INT32_MAX, 1));
    }
    {
        // Exercise the production adapter with real native tree lookup,
        // compatibility PVF fields, protection ownership and cooldown calls.
        actor_table[8968 / 8] = reinterpret_cast<std::uintptr_t>(&get_input);
        actor_object = reinterpret_cast<std::uintptr_t>(actor_table.data());
        actor = reinterpret_cast<std::uintptr_t>(&actor_object);
        skill.owner_alias = actor + 48;
        skill.id = 288;
        std::memcpy(definition.data() + 232, &skill.owner_alias, sizeof(skill.owner_alias));
        input_table[80 / 8] = reinterpret_cast<std::uintptr_t>(&query_key);
        const auto input_vtable = reinterpret_cast<std::uintptr_t>(input_table.data());
        std::memcpy(input.data(), &input_vtable, sizeof(input_vtable));
        const std::uintptr_t span[]{reinterpret_cast<std::uintptr_t>(input_history.data()),
            reinterpret_cast<std::uintptr_t>(input_history.data() + input_history.size()),
            reinterpret_cast<std::uintptr_t>(input_history.data() + input_history.size())};
        std::memcpy(input.data() + 40, span, sizeof(span));
        const auto sentinel = reinterpret_cast<std::uintptr_t>(static_nodes.data());
        for (auto& n : static_nodes) n.left = n.parent = n.right = sentinel;
        static_nodes[0].nil = 1;
        static_nodes[0].parent = reinterpret_cast<std::uintptr_t>(&static_nodes[1]);
        for (std::size_t i = 1; i < static_nodes.size(); ++i) {
            static_nodes[i].key = static_cast<int>(8999 + i);
            if (i + 1 < static_nodes.size()) static_nodes[i].right = reinterpret_cast<std::uintptr_t>(&static_nodes[i + 1]);
        }
        std::memcpy(definition.data() + 3904, &sentinel, sizeof(sentinel));
        const fi115::Field f[] = {{"mode", "weaving"}, {"weaving.forward", "545"},
            {"weaving.back", "546"}, {"weaving.sway", "547"}};
        const fi115::Program p{288, 143, false, f, 4};
        const fi115::Phase phase{458, -1, 0, 0};
        expected_key = 0x4649471500000120ull;
        fi115::NativeAdapter native(calls, &clock_now, true);
        const auto initial_shifts = cooldown_shifts;
        const auto cast = [&] {
            native.cleanup(); native.begin_cast(); cooldown = 5000;
            assert(native.phase_motion(p, fi115::Form::Base, 0, phase));
            assert(speed_mode == 2 && motion_factor == 1);
            assert(native.update());
        };
        ticks = UINT32_MAX - 500;
        keys[3] = true;
        cast();
        assert(motion == 565 && guard_duration == 250 && guard_invincible && velocities[0] == 1343);
        assert(cooldown == 5000 && cooldown_shifts == initial_shifts);
        ticks += 799; // Across GetTickCount wrap, still the second cast.
        cast();
        assert(cooldown == 600 && cooldown_shifts == initial_shifts + 1);
        ticks += 1; cast(); // Third cast restarts the pair.
        assert(cooldown == 5000);
        ticks += 800; cast(); // Exact boundary is outside the window.
        assert(cooldown == 5000);
        ticks += 1; cast();
        assert(cooldown == 600 && cooldown_shifts == initial_shifts + 2);
        keys[4] = true;
        assert(native.update() && !velocities[0] && !velocities[1]);
        assert(status[292] == std::byte{1}); // Jump stops movement, retains TTL guard.
        keys[3] = keys[4] = false;
        ticks += 900; cast();
        assert(guard_duration == 300 && motion == 565 && cooldown == 5000);
        native.cleanup();
        assert(status[292] == std::byte{});
        assert(calls.motion_speed(true, 1.25f) && speed_mode == 0 && motion_factor == 1.25f);
        assert(!calls.motion_speed(false, 0) && !calls.motion_speed(false, std::numeric_limits<float>::quiet_NaN()));
    }
    {
        skill.id = 305;
        std::memcpy(linked_definition.data() + 224, &skill.weak_control, sizeof(skill.weak_control));
        std::memcpy(linked_definition.data() + 232, &skill.owner_alias, sizeof(skill.owner_alias));
        bool started = true;
        link_present = false;
        assert(calls.begin_linked_cooldown(300, 2, started) && !started);
        link_present = true;
        linked_level = 0;
        assert(calls.begin_linked_cooldown(300, 2, started) && !started);
        linked_level = 3; linked_cooldown = 50;
        assert(calls.begin_linked_cooldown(300, 2, started) && !started && !cooldown_starts);
        linked_cooldown = 0; replace_link_on_read = true;
        assert(!calls.begin_linked_cooldown(300, 2, started) && !started && !cooldown_starts);
        replace_link_on_read = link_replaced = false;
        const auto alias = skill.owner_alias;
        const std::uintptr_t foreign = alias + 8;
        std::memcpy(linked_definition.data() + 232, &foreign, sizeof(foreign));
        assert(!calls.begin_linked_cooldown(300, 2, started) && !cooldown_starts);
        std::memcpy(linked_definition.data() + 232, &alias, sizeof(alias));
        assert(!calls.begin_linked_cooldown(300, std::numeric_limits<float>::quiet_NaN(), started));
        assert(!calls.begin_linked_cooldown(UINT32_MAX, 2, started));
        assert(calls.begin_linked_cooldown(300, 2, started) && started && cooldown_starts == 1);
        assert(linked_cooldown == 20000);
        const auto shifts = cooldown_shifts;
        linked_cooldown = 50;
        assert(calls.shorten_cooldown(300, 100) && linked_cooldown == 50 && cooldown_shifts == shifts);
        linked_cooldown = 500; replace_link_on_read = true;
        assert(!calls.shorten_cooldown(300, 100) && linked_cooldown == 500 && cooldown_shifts == shifts);
        replace_link_on_read = link_replaced = false;
        assert(!calls.shorten_cooldown(300, -1));

        const fi115::Program cannon{305, 158, false, nullptr, 0};
        const fi115::Phase phase{458, -1, 0, 0};
        fi115::NativeAdapter native(calls, &clock_now);
        const auto cast = [&](fi115::Form form) {
            native.cleanup(); native.begin_cast();
            cooldown = 30000;
            assert(native.phase_motion(cannon, form, 0, phase));
        };
        ticks = UINT32_MAX - 500; linked_cooldown = 0;
        cast(fi115::Form::VP1);
        assert(linked_cooldown == 20000);
        ticks += 1200;
        assert(native.phase_motion(cannon, fi115::Form::VP1, 3, phase));
        ticks += 300;
        assert(native.complete() && cooldown == 3500 && linked_cooldown == 3500);
        const auto completed_shifts = cooldown_shifts;
        ticks += 100;
        assert(native.complete() && cooldown_shifts == completed_shifts);
        linked_cooldown = 0; cast(fi115::Form::VP2Enhanced);
        assert(native.hit(0x1234));
        assert(native.phase_motion(cannon, fi115::Form::VP2Enhanced, 2, phase));
        ticks += 1000;
        assert(native.complete() && cooldown == 30000 && linked_cooldown == 20000);
        // A sibling already cooling before this cast is never refunded.
        linked_cooldown = 17000; cast(fi115::Form::VP1Enhanced);
        ticks += 6000;
        assert(native.complete() && cooldown == 0 && linked_cooldown == 17000);
        // Cancellation and teardown do not run the natural-completion refund.
        linked_cooldown = 0; cast(fi115::Form::VP2);
        native.cleanup();
        assert(cooldown == 30000 && linked_cooldown == 20000);
        linked_cooldown = 0; cast(fi115::Form::Base);
        assert(native.complete() && cooldown == 30000 && linked_cooldown == 0);
        cancel_cooldown_start = &native;
        cast(fi115::Form::VP1);
        cancel_cooldown_start = nullptr;
        assert(native.complete() && cooldown == 30000 && linked_cooldown == 20000);
        // Native owner expiry rejects the operation before starting any CD.
        control[2] = 0;
        started = true;
        assert(!calls.begin_linked_cooldown(300, 2, started) && !started);
        control[2] = 1;
    }
}
