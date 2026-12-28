#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include "native_abi.h"
#include <cstring>
#include <cmath>
#include <limits>
#include <string>

namespace fi115::abi {
bool Calls::weapon_appearance(std::int32_t& id) const {
    id = -1;
    std::uintptr_t actor = 0, control = 0;
    if (!attack_actor(actor) || !memory_.read(skill_ + 160, &control, 8) || !control) return false;
    const auto still_owned = [&] {
        std::uintptr_t current_actor = 0, current_control = 0;
        return attack_actor(current_actor) && current_actor == actor &&
            memory_.read(skill_ + 160, &current_control, 8) && current_control == control;
    };
    using Equipment = std::uintptr_t (__fastcall*)(std::uintptr_t, unsigned);
    // Same priority as the native weapon appearance update: explicit override,
    // native appearance catalog, then the equipped weapon in slot 12.
    auto item = reinterpret_cast<Equipment>(bindings_.get(Entry::EquipmentOverride))(actor, 12);
    if (!still_owned()) return false;
    if (!item) item = reinterpret_cast<Equipment>(bindings_.get(Entry::EquipmentAppearance))(actor, 12);
    if (!still_owned()) return false;
    if (!item) item = reinterpret_cast<Equipment>(bindings_.get(Entry::EquipmentItem))(actor, 12);
    if (!still_owned()) return false;
    if (!item) return true;
    using Visual = std::uintptr_t (__fastcall*)(std::uintptr_t);
    const auto descriptor = reinterpret_cast<Visual>(bindings_.get(Entry::EquipmentVisual))(item);
    if (!memory_.read(descriptor, &id, sizeof(id))) return false;
    if (id < 0) {
        // Native SItemPart descriptor handles the lazy-decrypted definition ID;
        // never interpret the encrypted +24 field as a plain item number.
        std::int32_t description[7]{};
        using Describe = std::uintptr_t (__fastcall*)(std::int32_t*, unsigned, std::uintptr_t, int);
        const auto result = reinterpret_cast<Describe>(bindings_.get(Entry::EquipmentDescribe))(description, 12, item, 0);
        if (result != reinterpret_cast<std::uintptr_t>(description)) return false;
        id = description[0];
    }
    return still_owned();
}
bool ProcessMemory::read(std::uintptr_t address, void* target, std::size_t bytes) const {
    if (!address || !target || !bytes || address > std::numeric_limits<std::uintptr_t>::max() - bytes) return false;
    auto cursor = address;
    const auto end = address + bytes;
    while (cursor < end) {
        MEMORY_BASIC_INFORMATION info{};
        if (VirtualQuery(reinterpret_cast<void*>(cursor), &info, sizeof(info)) != sizeof(info) ||
            info.State != MEM_COMMIT || (info.Protect & (PAGE_GUARD | PAGE_NOACCESS)) ||
            !(info.Protect & (PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY |
                             PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY))) return false;
        const auto region = reinterpret_cast<std::uintptr_t>(info.BaseAddress);
        if (region > std::numeric_limits<std::uintptr_t>::max() - info.RegionSize) return false;
        const auto next = region + info.RegionSize;
        if (next <= cursor) return false;
        cursor = next < end ? next : end;
    }
    __try { std::memcpy(target, reinterpret_cast<const void*>(address), bytes); }
    __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
    return true;
}
bool owner(const Memory& memory, std::uintptr_t skill, std::uintptr_t& result) {
    result = 0;
    SkillPrefix prefix{};
    std::uint32_t strong = 0;
    if (!memory.read(skill, &prefix, sizeof(prefix)) || !prefix.weak_control || prefix.owner_alias < 48 ||
        prefix.weak_control > std::numeric_limits<std::uintptr_t>::max() - 8 ||
        !memory.read(prefix.weak_control + 8, &strong, sizeof(strong)) || !strong) return false;
    result = prefix.owner_alias - 48;
    return true;
}
bool event_name(const Memory& memory, std::uintptr_t address, std::u16string_view& result) {
    result = {};
    WideString value{};
    if (!memory.read(address, &value, sizeof(value)) || value.length > value.capacity || value.length > 512 ||
        (value.capacity < 8 && value.length > 7)) return false;
    const auto characters = value.capacity >= 8 ? value.storage.heap : address;
    if (!characters || characters % alignof(char16_t)) return false;
    // Copy the event into thread-local owned storage. A borrowed view into a
    // native string could outlive its dispatch or point at a freed heap block.
    thread_local std::array<char16_t, 513> copy{};
    const auto bytes = static_cast<std::size_t>(value.length + 1) * sizeof(char16_t);
    if (!memory.read(characters, copy.data(), bytes) || copy[value.length] != u'\0') return false;
    result = std::u16string_view(copy.data(), static_cast<std::size_t>(value.length));
    return true;
}
bool virtual_entry(const Memory& memory, std::uintptr_t object, std::size_t slot, std::uintptr_t& result) {
    result = 0;
    std::uintptr_t table = 0;
    if (slot % sizeof(std::uintptr_t) || !memory.read(object, &table, sizeof(table)) || !table ||
        table > std::numeric_limits<std::uintptr_t>::max() - slot) return false;
    return memory.read(table + slot, &result, sizeof(result)) && result;
}
bool Bindings::bind(const Memory& memory, std::uintptr_t base, const Guard* guards, std::size_t count) {
    ready_ = false;
    addresses_.fill(0);
    decltype(addresses_) candidate{};
    if (!base || !guards || count != candidate.size()) return false;
    for (std::size_t i = 0; i < count; ++i) {
        const auto& guard = guards[i];
        const auto entry = static_cast<std::size_t>(guard.entry);
        if (entry >= candidate.size() || candidate[entry] || guard.count < 8 || guard.count > guard.before.size() ||
            base > std::numeric_limits<std::uintptr_t>::max() - guard.rva) return false;
        std::array<std::uint8_t, 32> actual{};
        const auto address = base + guard.rva;
        if (!memory.read(address, actual.data(), guard.count) ||
            std::memcmp(actual.data(), guard.before.data(), guard.count)) return false;
        candidate[entry] = address;
    }
    addresses_ = candidate;
    ready_ = true;
    return true;
}
bool Vtable::bind(const Memory& memory, std::uintptr_t base, std::uintptr_t address,
                  const std::uint32_t* rvas, std::size_t count) {
    address_ = 0;
    expected_.fill(0);
    if (!base || address < sizeof(std::uintptr_t) || address % alignof(std::uintptr_t) ||
        !rvas || count != expected_.size()) return false;
    decltype(expected_) candidate{}, actual{};
    for (std::size_t i = 0; i < count; ++i) {
        if (!rvas[i] || base > UINTPTR_MAX - rvas[i]) return false;
        candidate[i] = base + rvas[i];
    }
    if (!memory.read(address - sizeof(std::uintptr_t), actual.data(), sizeof(actual)) || actual != candidate) return false;
    expected_ = candidate;
    address_ = address;
    return true;
}
bool Vtable::snapshot(const Memory& memory, std::array<std::uintptr_t, primary_vtable_entries + 1>& out) const {
    out.fill(0);
    if (!address_ || !memory.read(address_ - sizeof(std::uintptr_t), out.data(), sizeof(out)) || out != expected_) {
        out.fill(0);
        return false;
    }
    return true;
}
bool Calls::identity(std::uint32_t id) const {
    SkillPrefix prefix{};
    return memory_.read(skill_, &prefix, sizeof(prefix)) && prefix.id == id;
}
bool Calls::can_cast(std::uint32_t id) const {
    if (!bindings_.ready() || !identity(id)) return false;
    bool pressed = false;
    if (!skill_command(pressed) || !pressed) return false;
    using GetContext = std::uintptr_t (__fastcall*)(std::uintptr_t);
    const auto context = reinterpret_cast<GetContext>(bindings_.get(Entry::Context))(skill_);
    if (!context) return false;
    using Check = std::int32_t (__fastcall*)(std::uintptr_t, std::uint32_t, void*, std::uint8_t, std::uint8_t);
    return reinterpret_cast<Check>(bindings_.get(Entry::CanCastRule))(context, id, nullptr, 0, 1) != -1;
}
bool Calls::skill_command(bool& pressed) const {
    pressed = false;
    SkillPrefix prefix{};
    std::uintptr_t actor = 0, query = 0;
    if (!bindings_.ready() || !memory_.read(skill_, &prefix, sizeof(prefix)) ||
        !owner(memory_, skill_, actor) || !virtual_entry(memory_, actor, 9200, query) ||
        query != bindings_.get(Entry::SkillCommand)) return false;
    using Query = std::uint8_t (__fastcall*)(std::uintptr_t, std::uint32_t);
    pressed = reinterpret_cast<Query>(query)(actor, prefix.id) != 0;
    return true;
}
bool Calls::controlled(bool& result) const {
    result = false;
    std::uintptr_t actor = 0;
    if (!bindings_.ready() || !owner(memory_, skill_, actor)) return false;
    using Get = std::uintptr_t (__fastcall*)();
    result = reinterpret_cast<Get>(bindings_.get(Entry::ControlledActor))() == actor;
    return true;
}
bool Calls::hide_actor(HiddenActor& previous) const {
    previous = {};
    std::uintptr_t actor = 0, control = 0;
    std::uint32_t kind = 0;
    if (!attack_actor(actor) || !memory_.read(skill_ + 160, &control, 8) || !control ||
        !memory_.read(actor + 348, &kind, 4) || (kind & 0x11) != 0x11 ||
        !memory_.read(actor + 861, &previous.object_hidden, 1) ||
        !memory_.read(actor + 25261, &previous.character_hidden, 1)) return false;
    previous.actor = actor; previous.control = control;
    // Native map-object hide also forwards to the character's hide flag.
    using Hide = void (__fastcall*)(std::uintptr_t, std::uint8_t);
    reinterpret_cast<Hide>(bindings_.get(Entry::HideObject))(actor, 1);
    return true;
}
bool Calls::restore_actor(const HiddenActor& previous) const {
    if (!previous.actor) return true;
    std::uintptr_t actor = 0, control = 0;
    if (!attack_actor(actor) || actor != previous.actor ||
        !memory_.read(skill_ + 160, &control, 8) || control != previous.control) return true;
    using Hide = void (__fastcall*)(std::uintptr_t, std::uint8_t);
    reinterpret_cast<Hide>(bindings_.get(Entry::HideObject))(actor, previous.object_hidden);
    reinterpret_cast<Hide>(bindings_.get(Entry::HideCharacter))(actor, previous.character_hidden);
    return true;
}
TargetReference::~TargetReference() {
    if (!weak_.control) return;
    // Native weak destruction (146EA4750 and its callers), not shared_ptr
    // destruction: touching the strong count here would destroy a live CRef.
    auto* count = reinterpret_cast<volatile LONG*>(weak_.control + 12);
    if (InterlockedDecrement(count) == 0) {
        using Destroy = void (__fastcall*)(std::uintptr_t);
        reinterpret_cast<Destroy>(destroy_)(weak_.control);
    }
}
bool Calls::enemies(std::vector<Target>& out, bool include_dead) const {
    out.clear();
    std::uintptr_t actor = 0, enemy = 0;
    if (!attack_actor(actor) || !virtual_entry(memory_, actor, 2680, enemy) ||
        enemy != bindings_.get(Entry::IsEnemy)) return false;
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t);
    SkillPrefix source_owner{};
    if (!memory_.read(skill_, &source_owner, sizeof(source_owner))) return false;
    const auto scene = reinterpret_cast<Get>(bindings_.get(Entry::Scene))(actor);
    if (!scene) return true;
    // 145DF0540/145DF07D0: US scene+424 is the 0x11 collision list;
    // scene+488 is the separate 0x21 list. The 110 offset 480 is invalid here.
    std::uintptr_t head = 0, cursor = 0;
    if (scene > UINTPTR_MAX - 424 || !memory_.read(scene + 424, &head, sizeof(head)) ||
        !head || !memory_.read(head, &cursor, sizeof(cursor))) return false;
    struct Node { std::uintptr_t next, previous, reserved, weak_object, control, alias; };
    static_assert(sizeof(Node) == 48);
    std::array<std::uintptr_t, 256> seen{};
    std::vector<Target> candidate;
    for (std::size_t n = 0; cursor != head && n < seen.size(); ++n) {
        for (std::size_t i = 0; i < n; ++i) if (seen[i] == cursor) return false;
        seen[n] = cursor;
        Node node{};
        if (!cursor || !memory_.read(cursor, &node, sizeof(node))) return false;
        cursor = node.next;
        if (!node.control || node.control > UINTPTR_MAX - 8 || node.alias < 48) continue;
        const auto target = node.alias - 48;
        std::uintptr_t destroy = 0, dispose = 0;
        std::uint32_t strong = 0;
        if (!memory_.read(node.control + 8, &strong, sizeof(strong)) || !strong) continue;
        // These are the actual CRef control methods, independently verified
        // against 14B1BE770; an arbitrary shared_ptr control is not compatible.
        if (!virtual_entry(memory_, node.control, 8, destroy) || destroy != bindings_.get(Entry::WeakDestroy) ||
            !virtual_entry(memory_, node.control, 16, dispose) || dispose != bindings_.get(Entry::WeakDispose)) return false;
        auto reference = std::shared_ptr<TargetReference>(new TargetReference);
        reference->destroy_ = destroy;
        reference->actor_ = actor; reference->scene_ = scene;
        reference->owner_control_ = source_owner.weak_control;
        WeakObject weak{node.weak_object, node.control, node.alias};
        using Copy = WeakObject* (__fastcall*)(WeakObject*, const WeakObject*);
        if (reinterpret_cast<Copy>(bindings_.get(Entry::WeakCopy))(&reference->weak_, &weak) != &reference->weak_ ||
            reference->weak_.control != weak.control || reference->weak_.alias != weak.alias) continue;
        const auto live = [&]() {
            std::uint32_t current_strong = 0;
            std::uintptr_t table = 0, owner_now = 0;
            SkillPrefix current_owner{};
            return owner(memory_, skill_, owner_now) && owner_now == source_owner.owner_alias - 48 &&
                memory_.read(skill_, &current_owner, sizeof(current_owner)) &&
                current_owner.weak_control == source_owner.weak_control &&
                memory_.read(node.control + 8, &current_strong, sizeof(current_strong)) && current_strong &&
                memory_.read(target, &table, sizeof(table)) && table;
        };
        if (target == actor || !live() || target > UINTPTR_MAX - 348) continue;
        std::uint32_t type = 0;
        if (!memory_.read(target + 348, &type, sizeof(type))) return false;
        // 0x111 identifies players, not every combat actor. The current US
        // training target is 0x211 and uses the same health/position contract;
        // native IsEnemy also handles monster descendants such as 0x1211.
        // Keep the collision and combat-family checks before virtual queries.
        if ((type & 0x11) != 0x11 || !(type & 0x300)) continue;
        using Enemy = std::uint8_t (__fastcall*)(std::uintptr_t, std::uintptr_t);
        if (!reinterpret_cast<Enemy>(enemy)(actor, target) || !live()) continue;
        Target value; value.actor = target; value.reference = reference;
        using Health = std::int64_t (__fastcall*)(std::uintptr_t);
        value.hp = reinterpret_cast<Health>(bindings_.get(Entry::Health))(target);
        if (!live() || (!include_dead && value.hp <= 0)) continue;
        using Position = std::int32_t (__fastcall*)(std::uintptr_t);
        value.x = reinterpret_cast<Position>(bindings_.get(Entry::ObjectX))(target);
        if (!live()) continue;
        value.y = reinterpret_cast<Position>(bindings_.get(Entry::ObjectY))(target);
        if (!live()) continue;
        value.z = reinterpret_cast<Position>(bindings_.get(Entry::ObjectZ))(target);
        if (live()) candidate.push_back(value);
    }
    std::uintptr_t actor_now = 0;
    if (!attack_actor(actor_now) || actor_now != actor ||
        reinterpret_cast<Get>(bindings_.get(Entry::Scene))(actor) != scene) return false;
    out = std::move(candidate);
    return true;
}
bool Calls::target(const Target& retained, Target& current, bool include_dead) const {
    // The caller may refresh a Target in place.
    const auto reference = retained.reference;
    current = {};
    if (!reference) return true;
    std::uint32_t strong = 0;
    if (!memory_.read(reference->weak_.control + 8, &strong, sizeof(strong))) return false;
    if (!strong) return true;
    std::uintptr_t actor = 0;
    SkillPrefix prefix{};
    if (!attack_actor(actor) || !memory_.read(skill_, &prefix, sizeof(prefix))) return false;
    if (actor != reference->actor_ || prefix.weak_control != reference->owner_control_) return true;
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t);
    if (reinterpret_cast<Get>(bindings_.get(Entry::Scene))(actor) != reference->scene_) return true;
    std::vector<Target> candidates;
    if (!enemies(candidates, include_dead)) return false;
    for (auto& value : candidates) {
        if (value.reference->weak_.control == reference->weak_.control &&
            value.reference->weak_.alias == reference->weak_.alias) {
            current = std::move(value);
            break;
        }
    }
    return true;
}
bool Calls::can_grab(const Target& retained, bool& allowed) const {
    allowed = false;
    Target current;
    std::uintptr_t actor = 0, query = 0;
    if (!target(retained, current) || !attack_actor(actor)) return false;
    if (!current.actor) return true;
    // IsGrabable trigger and native grappling skills pass the attacking actor
    // and the ordinary grab flag to target slot3800. It is not a state ID.
    if (!virtual_entry(memory_, current.actor, 3800, query) ||
        (query != bindings_.get(Entry::CanGrabBase) && query != bindings_.get(Entry::CanGrabPlayer))) return false;
    using Query = std::uint8_t (__fastcall*)(std::uintptr_t, std::uintptr_t, std::uint8_t);
    const auto result = reinterpret_cast<Query>(query)(current.actor, actor, 1) != 0;
    Target after;
    if (!target(current, after)) return false;
    allowed = result && after.actor;
    return true;
}
bool Calls::stun(const Target& retained, std::int32_t duration) const {
    if (!bindings_.ready() || duration <= 0) return false;
    std::uintptr_t actor = 0;
    SkillPrefix prefix{};
    Target current;
    if (!owner(memory_, skill_, actor) || !memory_.read(skill_, &prefix, sizeof(prefix)) ||
        !target(retained, current)) return false;
    if (!current.actor || current.actor == actor) return true;
    std::uintptr_t query = 0;
    if (!virtual_entry(memory_, current.actor, 2640, query) || query != bindings_.get(Entry::Invulnerable)) return false;
    using Invulnerable = std::uint8_t (__fastcall*)(std::uintptr_t);
    if (reinterpret_cast<Invulnerable>(query)(current.actor)) return true;
    ActiveStatusInfo info{};
    using Init = ActiveStatusInfo* (__fastcall*)(ActiveStatusInfo*);
    if (reinterpret_cast<Init>(bindings_.get(Entry::ActiveStatusInit))(&info) != &info) return false;
    info.type = 3; info.chance = 100.0f; info.level = 1; info.source = actor; info.duration = duration;
    // The US receiver runs native immunity, probability and status permission
    // checks. Do not reuse the author's unrelated old slot3520 on this build.
    Target after;
    SkillPrefix now{};
    std::uintptr_t actor_now = 0, apply = 0;
    if (!target(current, after) || !owner(memory_, skill_, actor_now) ||
        !memory_.read(skill_, &now, sizeof(now))) return false;
    if (!after.actor || actor_now != actor || now.weak_control != prefix.weak_control || now.id != prefix.id) return true;
    if (!virtual_entry(memory_, after.actor, 5392, apply) || apply != bindings_.get(Entry::ActiveStatusApply)) return false;
    using Apply = void (__fastcall*)(std::uintptr_t, ActiveStatusInfo*);
    reinterpret_cast<Apply>(apply)(after.actor, &info);
    return true;
}
bool Calls::place(const Target& retained, std::int32_t dx, std::int32_t dy, std::int32_t dz) const {
    int x = 0, y = 0, z = 0, direction = 0;
    if (!position(x, y, z, direction)) return false;
    const std::int64_t coordinates[]{static_cast<std::int64_t>(x) + (direction ? static_cast<std::int64_t>(dx) : -static_cast<std::int64_t>(dx)),
        static_cast<std::int64_t>(y) + dy, static_cast<std::int64_t>(z) + dz};
    for (const auto value : coordinates) if (value < INT32_MIN || value > INT32_MAX) return false;
    for (unsigned axis = 0; axis < 3; ++axis) {
        Target current;
        if (!target(retained, current)) return false;
        if (!current.actor) return true;
        std::uintptr_t setter = 0;
        // US slot424 is the (axis,value) setter. Slot432 sets XYZ together;
        // reusing the 110 slot448 would call an unrelated US method.
        if (!virtual_entry(memory_, current.actor, 424, setter) || setter != bindings_.get(Entry::SetObjectAxis)) return false;
        using Set = void (__fastcall*)(std::uintptr_t, std::uint32_t, std::int32_t);
        reinterpret_cast<Set>(setter)(current.actor, axis, static_cast<std::int32_t>(coordinates[axis]));
    }
    return true;
}
AttackSnapshot::~AttackSnapshot() {
    if (shared_.control && release_) {
        using Release = void (__fastcall*)(SharedObject*);
        reinterpret_cast<Release>(release_)(&shared_);
    }
}
bool Calls::snapshot_attack(std::shared_ptr<const AttackSnapshot>& out) const {
    out.reset();
    std::uintptr_t actor = 0, control = 0;
    if (!attack_actor(actor) || !memory_.read(skill_ + 160, &control, sizeof(control)) || !control) return false;
    auto snapshot = std::shared_ptr<AttackSnapshot>(new AttackSnapshot);
    snapshot->release_ = bindings_.get(Entry::ReleaseShared);
    using Create = SharedObject* (__fastcall*)(SharedObject*);
    reinterpret_cast<Create>(bindings_.get(Entry::AttackShared))(&snapshot->shared_);
    if (!snapshot->shared_.control || !snapshot->shared_.object) return false;
    std::uintptr_t current_actor = 0, current_control = 0;
    if (!attack_actor(current_actor) || current_actor != actor ||
        !memory_.read(skill_ + 160, &current_control, sizeof(current_control)) || current_control != control) return false;
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t);
    const auto attack = reinterpret_cast<Get>(bindings_.get(Entry::CurrentAttack))(skill_);
    std::array<std::byte, 1040> checked{};
    if (!attack || !memory_.read(attack, checked.data(), checked.size()) ||
        !memory_.read(snapshot->shared_.object, checked.data(), checked.size())) return false;
    // 1459BF9F0 constructs a real shared AttackInfo; 1474B0D00 performs
    // native deep assignment, including every nested container/string.
    using Copy = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uintptr_t);
    reinterpret_cast<Copy>(bindings_.get(Entry::AttackCopy))(snapshot->shared_.object, attack);
    snapshot->skill_ = skill_; snapshot->actor_ = actor; snapshot->owner_control_ = control;
    out = std::move(snapshot);
    return true;
}
bool Calls::strike_snapshot(const Target& retained, std::uint32_t id, const AttackSnapshot& snapshot,
                            bool& dispatched) const {
    dispatched = false;
    std::uintptr_t actor = 0, control = 0;
    if (id > INT32_MAX || !identity(id) || !attack_actor(actor) || snapshot.skill_ != skill_ ||
        snapshot.actor_ != actor || !memory_.read(skill_ + 160, &control, sizeof(control)) ||
        snapshot.owner_control_ != control || !snapshot.shared_.control || !snapshot.shared_.object) return false;
    Target current;
    if (!target(retained, current)) return false;
    if (!current.actor) return true;
    // Each dispatch rechecks HP/scene/weak identity. The native wrapper copies
    // the snapshot and supplies the modern origin-skill fields itself.
    using Strike = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uintptr_t, std::uintptr_t,
        std::int32_t, std::int32_t, std::uint8_t, std::uint8_t, std::int32_t, std::uint8_t);
    reinterpret_cast<Strike>(bindings_.get(Entry::Strike))(actor, current.actor, snapshot.shared_.object,
        static_cast<int>(id), -1, 1, 0, 30582, 0);
    dispatched = true;
    return true;
}
bool Calls::strike(const Target& retained, std::uint32_t id) const {
    std::uintptr_t actor = 0;
    if (id > INT32_MAX || !identity(id) || !attack_actor(actor)) return false;
    Target current;
    if (!target(retained, current)) return false;
    if (!current.actor) return true;
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t);
    const auto attack = reinterpret_cast<Get>(bindings_.get(Entry::CurrentAttack))(skill_);
    std::array<std::byte, 1040> checked{};
    if (!attack || !memory_.read(attack, checked.data(), checked.size())) return false;
    // Native manual-hit callers (1405A4580/143EA2B90) use this wrapper, which
    // copies the complete modern attack info and supplies origin skill data.
    using Strike = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uintptr_t, std::uintptr_t,
        std::int32_t, std::int32_t, std::uint8_t, std::uint8_t, std::int32_t, std::uint8_t);
    reinterpret_cast<Strike>(bindings_.get(Entry::Strike))(actor, current.actor, attack, static_cast<int>(id), -1, 1, 0, 30582, 0);
    return true;
}
bool Calls::consume(std::uint32_t id) const {
    if (!bindings_.ready() || !identity(id)) return false;
    std::uintptr_t actor = 0;
    if (!owner(memory_, skill_, actor)) return false;
    CastOptions options{id};
    using Fn = std::uint8_t (__fastcall*)(std::uintptr_t, const CastOptions*);
    return reinterpret_cast<Fn>(bindings_.get(Entry::Consume))(skill_, &options) != 0;
}
bool Calls::change_state(std::uint32_t state, std::int32_t phase) const {
    if (!bindings_.ready()) return false;
    std::uintptr_t actor = 0;
    if (!owner(memory_, skill_, actor)) return false;
    // The native state routine reads this span synchronously; it does not own
    // or resize it. No std::vector from our CRT crosses the native allocator.
    IntVector parameters{&phase, &phase + 1, &phase + 1};
    using Fn = void (__fastcall*)(std::uintptr_t, std::uint32_t, IntVector*, std::uint32_t, std::uint8_t, std::uintptr_t);
    reinterpret_cast<Fn>(bindings_.get(Entry::ChangeState))(skill_, state, &parameters, 1, 0, 0);
    return true;
}
bool Calls::set_motion(std::uint32_t motion) const {
    if (!bindings_.ready() || motion >= custom_motion_count) return false;
    std::uintptr_t actor = 0;
    if (!owner(memory_, skill_, actor)) return false;
    using Fn = void (__fastcall*)(std::uintptr_t, std::uint32_t);
    // Programs/generated data retain CHR ordinals. Translate only at the two
    // native motion boundaries; attack-info indices use a separate vector.
    reinterpret_cast<Fn>(bindings_.get(Entry::SetMotion))(skill_, motion + custom_motion_prefix);
    return true;
}
bool Calls::column(std::uint32_t index, bool modified, std::int32_t& value) const {
    value = 0;
    if (!bindings_.ready()) return false;
    std::uintptr_t actor = 0;
    if (!owner(memory_, skill_, actor)) return false;
    using Fn = std::int32_t (__fastcall*)(std::uintptr_t, std::uint32_t);
    value = reinterpret_cast<Fn>(bindings_.get(modified ? Entry::ModifiedColumn : Entry::RawColumn))(skill_, index);
    return true;
}
bool Calls::level(std::int32_t& value) const {
    value = 0;
    std::uintptr_t actor = 0;
    if (!bindings_.ready() || !owner(memory_, skill_, actor)) return false;
    using Fn = std::int32_t (__fastcall*)(std::uintptr_t);
    value = reinterpret_cast<Fn>(bindings_.get(Entry::Level))(skill_);
    return value >= 0;
}
bool Calls::sibling_definition(std::uint32_t id, std::uintptr_t& definition) const {
    definition = 0;
    std::uintptr_t actor = 0;
    SkillPrefix prefix{};
    if (id > INT32_MAX || !bindings_.ready() || !owner(memory_, skill_, actor) ||
        !memory_.read(skill_, &prefix, sizeof(prefix))) return false;
    using Find = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uint32_t);
    const auto def = reinterpret_cast<Find>(bindings_.get(Entry::SiblingDefinition))(skill_, id);
    if (!def) return true;
    struct WeakOwner { std::uintptr_t control, alias; } weak{};
    if (def > UINTPTR_MAX - 240 || !memory_.read(def + 224, &weak, sizeof(weak)) ||
        weak.control != prefix.weak_control || weak.alias != actor + 48) return false;
    std::uintptr_t checked_actor = 0;
    if (!owner(memory_, skill_, checked_actor) || checked_actor != actor) return false;
    definition = def;
    return true;
}
bool Calls::learned(std::uint32_t id, std::int32_t& value) const {
    value = 0;
    std::uintptr_t def = 0;
    if (!sibling_definition(id, def)) return false;
    if (!def) return true;
    using Get = std::int32_t (__fastcall*)(std::uintptr_t, std::uint32_t);
    value = reinterpret_cast<Get>(bindings_.get(Entry::DefinitionLevel))(def, 1);
    return value >= 0;
}
bool Calls::face(std::int32_t direction) const {
    std::uintptr_t actor = 0, setter = 0;
    if ((direction != 0 && direction != 1) || !bindings_.ready() || !owner(memory_, skill_, actor) ||
        !virtual_entry(memory_, actor, 720, setter) || setter != bindings_.get(Entry::Face)) return false;
    // 145B96630 preserves the native movement component's authority and
    // synchronization gates. Never write packed direction fields ourselves.
    using Set = void (__fastcall*)(std::uintptr_t, std::uint32_t);
    reinterpret_cast<Set>(setter)(actor, static_cast<std::uint32_t>(direction));
    return true;
}
bool Calls::level_column(std::uint32_t index, float& out) const {
    out = 0;
    std::int32_t learned = 0;
    if (index > INT32_MAX || !level(learned) || learned <= 0) return false;
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t);
    const auto def = reinterpret_cast<Get>(bindings_.get(Entry::Definition))(skill_);
    std::uintptr_t head = 0;
    if (!def || def > UINTPTR_MAX - 3920 || !memory_.read(def + 3920, &head, sizeof(head)) || !head) return false;
    // 145ED2690: level map key +32, vector +40, eight bytes per
    // native packed value. The float is evaluated by 145387220, not decoded
    // here. Its apparent double/int decompiler return is disproved by SSE.
    struct Node {
        std::uintptr_t left, parent, right;
        std::uint8_t color, nil;
        std::byte padding26[6];
        std::int32_t key;
        std::byte padding36[4];
        std::uintptr_t begin, end, capacity;
    };
    static_assert(offsetof(Node, key) == 32 && offsetof(Node, begin) == 40);
    Node sentinel{};
    if (!memory_.read(head, &sentinel, sizeof(sentinel)) || sentinel.nil != 1 || !sentinel.parent) return false;
    auto cursor = sentinel.parent;
    for (unsigned depth = 0; depth < 128; ++depth) {
        Node node{};
        if (!cursor || !memory_.read(cursor, &node, sizeof(node)) || node.nil > 1) return false;
        if (node.nil) return false;
        if (node.key == static_cast<std::int32_t>(index)) {
            if (!node.begin || node.end < node.begin || node.capacity < node.end ||
                (node.end - node.begin) % 8 || static_cast<unsigned>(learned) > (node.end - node.begin) / 8) return false;
            std::uint64_t value = 0;
            if (!memory_.read(node.begin + static_cast<std::size_t>(learned - 1) * 8, &value, sizeof(value))) return false;
            using Fn = float (__fastcall*)(std::uintptr_t, std::uint32_t, std::uint8_t);
            const auto result = reinterpret_cast<Fn>(bindings_.get(Entry::LevelColumn))(skill_, index, 1);
            if (!std::isfinite(result)) return false;
            out = result;
            return true;
        }
        cursor = static_cast<std::int32_t>(index) < node.key ? node.left : node.right;
    }
    return false;
}
bool Calls::effect_definition(std::uintptr_t& out) const {
    out = 0;
    std::uintptr_t actor = 0;
    SkillPrefix prefix{};
    if (!bindings_.ready() || !owner(memory_, skill_, actor) ||
        !memory_.read(skill_, &prefix, sizeof(prefix))) return false;
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t);
    const auto def = reinterpret_cast<Get>(bindings_.get(Entry::Definition))(skill_);
    struct WeakOwner { std::uintptr_t control, alias; } weak{};
    if (!def || def > UINTPTR_MAX - 240 || !memory_.read(def + 224, &weak, sizeof(weak)) ||
        weak.control != prefix.weak_control || weak.alias < 48 || weak.alias - 48 != actor) return false;
    out = def;
    return true;
}
bool Calls::damage_auto_start(bool& out) const {
    out = false;
    std::uintptr_t def = 0;
    std::uint8_t enabled = 0;
    // 1476B60E0's [increase skill damage auto start off] -> source+2114;
    // 145EE2180 -> per-actor definition+4618; getter 145EE02D0.
    if (!effect_definition(def) || def > UINTPTR_MAX - 4618 ||
        !memory_.read(def + 4618, &enabled, sizeof(enabled)) || enabled > 1) return false;
    out = enabled != 0;
    return true;
}
bool Calls::skill_damage(bool enabled) const {
    std::uintptr_t def = 0;
    std::int32_t learned = 0;
    if (!effect_definition(def) || (enabled && (!level(learned) || learned <= 0))) return false;
    // Native enable/disable pair 14079CFC0 / 14079CF90 passes multiplier 1.
    // The native routine evaluates current PVF columns, exclusions and all
    // four damage categories. No damage multiplier is duplicated here.
    using Apply = void (__fastcall*)(std::uintptr_t, std::uint8_t, std::int32_t);
    reinterpret_cast<Apply>(bindings_.get(Entry::SkillDamage))(def, enabled ? 1 : 0, 1);
    return true;
}
bool Calls::static_span(std::uint32_t first, std::size_t limit, std::vector<std::int32_t>& out) const {
    out.clear();
    if (!bindings_.ready() || !limit || limit > 1024 || first > INT32_MAX || limit - 1 > INT32_MAX - first) return false;
    std::uintptr_t actor = 0;
    if (!owner(memory_, skill_, actor)) return false;
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t);
    const auto def = reinterpret_cast<Get>(bindings_.get(Entry::Definition))(skill_);
    std::uintptr_t head = 0;
    if (!def || def > UINTPTR_MAX - 3904 || !memory_.read(def + 3904, &head, sizeof(head)) || !head) return false;
    // 145ED14E0: MSVC map<int, native packed-int>, nil byte +25,
    // key +28. Static/path loader 1476C26F0 inserts at base+ordinal.
    struct Node {
        std::uintptr_t left, parent, right;
        std::uint8_t color, nil;
        std::uint16_t padding;
        std::int32_t key;
    };
    static_assert(sizeof(Node) == 32 && offsetof(Node, key) == 28);
    Node sentinel{};
    if (!memory_.read(head, &sentinel, sizeof(sentinel)) || sentinel.nil != 1 || !sentinel.parent) return false;
    std::vector<std::int32_t> candidate;
    candidate.reserve(limit);
    for (std::size_t index = 0; index < limit; ++index) {
        const auto key = static_cast<std::int32_t>(first + index);
        auto cursor = sentinel.parent;
        bool found = false, ended = false;
        // Native RB trees need fewer than 128 hops even at their size limit.
        // A cycle/corrupt tree rejects the whole span rather than truncating.
        for (unsigned depth = 0; depth < 128; ++depth) {
            Node node{};
            if (!cursor || !memory_.read(cursor, &node, sizeof(node)) || node.nil > 1) return false;
            if (node.nil) { if (cursor != head) return false; ended = true; break; }
            if (node.key == key) { found = ended = true; break; }
            cursor = key < node.key ? node.left : node.right;
        }
        if (!ended) return false;
        if (!found) break;
        std::int32_t value = 0;
        if (!column(static_cast<std::uint32_t>(key), false, value)) return false;
        candidate.push_back(value);
    }
    out = std::move(candidate);
    return true;
}
bool Calls::adjust_cooldown(std::int32_t target, std::int32_t tolerance) const {
    std::uintptr_t definition = 0;
    if (target < 0 || tolerance < 0 || target > INT32_MAX - tolerance || !effect_definition(definition)) return false;
    // 145ECB6B0 subtracts native elapsed time from the current cooldown end;
    // 145EDD7A0 shifts that end and preserves the engine's mode/timer state.
    using Remaining = std::int32_t (__fastcall*)(std::uintptr_t, std::uint8_t);
    const auto current = reinterpret_cast<Remaining>(bindings_.get(Entry::CooldownRemaining))(definition, 0);
    if (current < 0) return false;
    if (current >= target - tolerance && current <= target + tolerance) return true;
    std::uintptr_t checked = 0;
    if (!effect_definition(checked) || checked != definition) return false;
    using Shift = void (__fastcall*)(std::uintptr_t, std::int32_t);
    reinterpret_cast<Shift>(bindings_.get(Entry::ShiftCooldown))(definition, target - current);
    return true;
}
bool Calls::begin_linked_cooldown(std::uint32_t id, float multiplier, bool& started) const {
    started = false;
    std::uintptr_t definition = 0, actor = 0;
    if (!std::isfinite(multiplier) || multiplier <= 0 ||
        !sibling_definition(id, definition)) return false;
    if (!definition) return true;
    using Level = std::int32_t (__fastcall*)(std::uintptr_t, std::uint32_t);
    const auto level = reinterpret_cast<Level>(bindings_.get(Entry::DefinitionLevel))(definition, 1);
    if (level <= 0) return level == 0;
    using Remaining = std::int32_t (__fastcall*)(std::uintptr_t, std::uint8_t);
    const auto left = reinterpret_cast<Remaining>(bindings_.get(Entry::CooldownRemaining))(definition, 0);
    if (left > 0) return true;
    std::uintptr_t checked = 0;
    if (!sibling_definition(id, checked) || checked != definition || !owner(memory_, skill_, actor)) return false;
    // Author v1.2 180008F72..180008FA1; US 145EEC300 initializes
    // native timers, charges and linked definitions. Shift is not a start.
    using Begin = void (__fastcall*)(std::uintptr_t, std::uintptr_t, std::int32_t,
                                    float, std::uint32_t, std::uint8_t, std::uint8_t);
    reinterpret_cast<Begin>(bindings_.get(Entry::BeginCooldown))(
        definition, actor, level, multiplier, UINT32_MAX, 0, 0);
    started = true;
    return true;
}
bool Calls::cooldown_ready(std::uint32_t id, bool& ready) const {
    ready = false;
    std::uintptr_t definition = 0;
    if (!sibling_definition(id, definition)) return false;
    if (!definition) return true;
    using Remaining = std::int32_t (__fastcall*)(std::uintptr_t, std::uint8_t);
    const auto left = reinterpret_cast<Remaining>(bindings_.get(Entry::CooldownRemaining))(definition, 0);
    std::uintptr_t checked = 0;
    if (!sibling_definition(id, checked) || checked != definition) return false;
    ready = left <= 0;
    return true;
}
bool Calls::shorten_cooldown(std::uint32_t id, std::int32_t target) const {
    std::uintptr_t definition = 0;
    if (target < 0 || !sibling_definition(id, definition)) return false;
    if (!definition) return true;
    using Remaining = std::int32_t (__fastcall*)(std::uintptr_t, std::uint8_t);
    const auto left = reinterpret_cast<Remaining>(bindings_.get(Entry::CooldownRemaining))(definition, 0);
    if (left <= target) return true;
    std::uintptr_t checked = 0;
    if (!sibling_definition(id, checked) || checked != definition) return false;
    using Shift = void (__fastcall*)(std::uintptr_t, std::int32_t);
    reinterpret_cast<Shift>(bindings_.get(Entry::ShiftCooldown))(definition, target - left);
    return true;
}
bool Calls::key_state(unsigned command, bool& held) const {
    held = false;
    std::uintptr_t actor = 0, getter = 0, query = 0;
    if (command > 5 || !bindings_.ready() || !owner(memory_, skill_, actor) ||
        !virtual_entry(memory_, actor, 8968, getter) || getter != bindings_.get(Entry::InputController)) return false;
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t);
    const auto controller = reinterpret_cast<Get>(getter)(actor);
    if (!virtual_entry(memory_, controller, 80, query) || query != bindings_.get(Entry::KeyState)) return false;
    struct Span { std::uintptr_t begin, end, capacity; } span{};
    if (controller > UINTPTR_MAX - 64 || !memory_.read(controller + 40, &span, sizeof(span)) ||
        span.end < span.begin || span.capacity < span.end || (span.end - span.begin) % 28 ||
        span.end - span.begin > 28 * 65536) return false;
    if (span.begin == span.end) return true;
    // The native method walks the history backwards in 28-byte records.
    // Readability is checked in bounded chunks without duplicating its query.
    std::array<std::byte, 4096> buffer{};
    for (auto cursor = span.begin; cursor < span.end;) {
        const auto size = static_cast<std::size_t>((span.end - cursor) < buffer.size() ? span.end - cursor : buffer.size());
        if (!memory_.read(cursor, buffer.data(), size)) return false;
        cursor += size;
    }
    using Query = std::uint8_t (__fastcall*)(std::uintptr_t, int, std::uint8_t);
    held = reinterpret_cast<Query>(query)(controller, static_cast<int>(command), 0) != 0;
    return true;
}
bool Calls::attack_actor(std::uintptr_t& actor) const {
    actor = 0;
    if (!bindings_.ready()) return false;
    std::uintptr_t original = 0;
    if (!owner(memory_, skill_, original)) return false;
    // Generic skill slot 0x580 prefers the alternate owner at +176 and falls
    // back to +152. Use that same getter as 14538D630/145385270; validating the
    // original owner alone can validate one actor and mutate another.
    using Fn = std::uintptr_t (__fastcall*)(std::uintptr_t);
    actor = reinterpret_cast<Fn>(bindings_.get(Entry::Actor))(skill_);
    std::uintptr_t table = 0;
    return actor && memory_.read(actor, &table, sizeof(table)) && table;
}
bool Calls::attack(std::int32_t index, float weight, std::int32_t damage_index, DamageSample* sample) const {
    if (sample) { *sample = {}; sample->attack = index; sample->weight = weight; }
    if (index < 0 || damage_index != -1 || !std::isfinite(weight) || weight <= 0 || weight > 10000) return false;
    std::uintptr_t actor = 0;
    if (!attack_actor(actor)) return false;
    // 145D6D900 checks only the upper bound of a signed index. Reject negative
    // indices ourselves and validate the complete native source span before
    // selecting. An attack-info is 1040 bytes in this build, not the 110 size.
    struct Span { std::uintptr_t begin, end; } span{};
    constexpr std::size_t stride = 1040;
    if (actor > UINTPTR_MAX - 3712 ||
        !memory_.read(actor + 3712, &span, sizeof(span)) || !span.begin || span.end < span.begin ||
        (span.end - span.begin) % stride ||
        static_cast<std::uint32_t>(index) >= (span.end - span.begin) / stride) return false;
    std::array<std::byte, stride> source{};
    if (!memory_.read(span.begin + static_cast<std::size_t>(index) * stride, source.data(), source.size())) return false;
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t);
    const auto definition = reinterpret_cast<Get>(bindings_.get(Entry::Definition))(skill_);
    if (!definition) return false;
    // Modern damage has a separate model. Static-data getters are gameplay
    // parameters, never a fallback for missing [damage info]. Validate the
    // 160-byte damage-group vector consumed by 145EC8670 before calling it.
    std::uintptr_t damage_model = 0;
    Span definitions{};
    if (definition > UINTPTR_MAX - 5536 ||
        !memory_.read(definition + 5496, &damage_model, sizeof(damage_model)) || !damage_model ||
        !memory_.read(definition + 5520, &definitions, sizeof(definitions)) ||
        !definitions.begin || definitions.end <= definitions.begin ||
        (definitions.end - definitions.begin) % 160) return false;
    DamageSelector selector{};
    selector.index = damage_index;
    // Apply the fraction inside the native routine, before its percent
    // damage offset (-100), native passive multipliers and type conversion.
    selector.factor = weight / 100.0f;
    // Assembly returns scalar float in XMM0; IDA's inferred double is wrong.
    using Value = float (__fastcall*)(std::uintptr_t, DamageSelector*);
    const auto scaled = reinterpret_cast<Value>(bindings_.get(Entry::DamageValue))(definition, &selector);
    if (sample) { sample->calculated = true; sample->scaled = scaled; sample->type = selector.damage_type; }
    if ((selector.damage_type != 0 && selector.damage_type != 1) ||
        !std::isfinite(scaled) || scaled < -100 || scaled >= 2147483648.0f) return false;
    using Select = void (__fastcall*)(std::uintptr_t, std::uint32_t);
    reinterpret_cast<Select>(bindings_.get(Entry::SelectAttack))(skill_, static_cast<std::uint32_t>(index));
    const auto current = reinterpret_cast<Get>(bindings_.get(Entry::CurrentAttack))(skill_);
    if (!current) {
        clear_attack();
        return false;
    }
    // 145EE8BE0 takes its third argument in XMM2 (omitted in an untyped IDA
    // decompilation). It selects the native damage type, writes packed values
    // through 1474B3870 and maintains their checksums. No raw stat writes and
    // no additional inherited 110 damage-unit conversion belongs here.
    using Set = void (__fastcall*)(std::uintptr_t, std::uintptr_t, float);
    reinterpret_cast<Set>(bindings_.get(Entry::SetDamage))(definition, current, scaled);
    if (sample) sample->applied = true;
    return true;
}
bool Calls::clear_attack() const {
    std::uintptr_t actor = 0;
    if (!attack_actor(actor)) return false;
    // 145D834F0(actor, nullptr) resets the actor's current attack via the
    // native destructor/reset path. 1453901A0 is an unrelated operation.
    using Fn = void (__fastcall*)(std::uintptr_t, std::uintptr_t);
    reinterpret_cast<Fn>(bindings_.get(Entry::SetAttack))(actor, 0);
    return true;
}
bool Calls::reset_hits() const {
    std::uintptr_t actor = 0;
    if (!attack_actor(actor)) return false;
    using Fn = void (__fastcall*)(std::uintptr_t);
    reinterpret_cast<Fn>(bindings_.get(Entry::ResetHits))(skill_);
    return true;
}
bool Calls::motion_speed(bool fixed, float multiplier) const {
    std::uintptr_t actor = 0;
    if (!std::isfinite(multiplier) || multiplier <= 0 || !attack_actor(actor)) return false;
    // 14538FA60 forwards all seven arguments to actor slot6000. Hex-Rays
    // drops the forwarded registers/stack arguments; assembly and the native
    // 14538D780 call establish their types. Mode0 is fixed, mode2 attack speed.
    using Set = void (__fastcall*)(std::uintptr_t, int, int, int, int, float, float);
    const int mode = fixed ? 0 : 2;
    reinterpret_cast<Set>(bindings_.get(Entry::MotionSpeed))(skill_, mode, mode, 1000, 1000, multiplier, multiplier);
    return true;
}
bool Calls::etc_motion(std::uint32_t index, SharedObject& out) const {
    out = {};
    if (index >= custom_motion_count) return false;
    index += custom_motion_prefix;
    std::uintptr_t actor = 0;
    if (!attack_actor(actor)) return false;
    struct Span { std::uintptr_t begin, end; } span{};
    // 145CD92B0: actor's 16-byte shared animation vector, with lazy fallback.
    // The native query increments its control; do not manufacture a shared ptr.
    if (actor > UINTPTR_MAX - 21928 || !memory_.read(actor + 21912, &span, sizeof(span)) ||
        !span.begin || span.end < span.begin || (span.end - span.begin) % sizeof(SharedObject) ||
        index >= (span.end - span.begin) / sizeof(SharedObject)) return false;
    SharedObject source{};
    if (!memory_.read(span.begin + static_cast<std::size_t>(index) * sizeof(source), &source, sizeof(source))) return false;
    using Get = SharedObject* (__fastcall*)(std::uintptr_t, SharedObject*, std::uint32_t);
    const auto returned = reinterpret_cast<Get>(bindings_.get(Entry::ActorEtcMotion))(actor, &out, index);
    std::uint32_t strong = 0;
    if (returned == &out && out.object && out.control && out.control <= UINTPTR_MAX - 8 &&
        memory_.read(out.control + 8, &strong, sizeof(strong)) && strong) return true;
    release_motion(out);
    return false;
}
void Calls::release_motion(SharedObject& out) const {
    using Release = void (__fastcall*)(SharedObject*);
    if (bindings_.ready()) reinterpret_cast<Release>(bindings_.get(Entry::ReleaseShared))(&out);
    out = {};
}
bool Calls::indexed_attack(std::uint32_t index, std::uintptr_t& out) const {
    out = 0;
    std::uintptr_t actor = 0;
    if (!attack_actor(actor) || index > INT32_MAX) return false;
    struct Span { std::uintptr_t begin, end; } span{};
    constexpr std::size_t stride = 1040;
    if (actor > UINTPTR_MAX - 3728 || !memory_.read(actor + 3712, &span, sizeof(span)) ||
        !span.begin || span.end < span.begin || (span.end - span.begin) % stride ||
        index >= (span.end - span.begin) / stride) return false;
    std::array<std::byte, stride> bytes{};
    const auto expected = span.begin + static_cast<std::size_t>(index) * stride;
    if (!memory_.read(expected, bytes.data(), bytes.size())) return false;
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t, std::int32_t);
    out = reinterpret_cast<Get>(bindings_.get(Entry::IndexedAttack))(actor, static_cast<std::int32_t>(index));
    if (out != expected) { out = 0; return false; }
    return true;
}
bool Calls::animation_speed(float& percent) const {
    percent = 0;
    std::uintptr_t actor = 0;
    if (!attack_actor(actor)) return false;
    struct Snapshot {
        SharedObject value{};
        std::uintptr_t release;
        ~Snapshot() {
            using Fn = void (__fastcall*)(SharedObject*);
            reinterpret_cast<Fn>(release)(&value);
        }
    } snapshot{{}, bindings_.get(Entry::ReleaseShared)};
    using Get = SharedObject* (__fastcall*)(std::uintptr_t, SharedObject*);
    const auto returned = reinterpret_cast<Get>(bindings_.get(Entry::GetMotion))(skill_, &snapshot.value);
    std::uint32_t strong = 0;
    // 146B51CB0 and 146B65030: animation+876 is the actual native speed
    // percentage, including actor modifiers and phase mash acceleration.
    if (returned != &snapshot.value || !snapshot.value.object || !snapshot.value.control ||
        snapshot.value.object > UINTPTR_MAX - 880 || snapshot.value.control > UINTPTR_MAX - 8 ||
        !memory_.read(snapshot.value.control + 8, &strong, sizeof(strong)) || !strong ||
        !memory_.read(snapshot.value.object + 876, &percent, sizeof(percent)) || !std::isfinite(percent) || percent <= 0) {
        percent = 0;
        return false;
    }
    return true;
}
bool Calls::animation_ended(bool& result) const {
    result = false;
    std::uintptr_t actor = 0;
    if (!attack_actor(actor)) return false;
    // 1453851D0 increments the native shared control's strong count and
    // returns an output pair. Even a failed query must release that count.
    struct Snapshot {
        SharedObject value{};
        std::uintptr_t release;
        ~Snapshot() {
            using Fn = void (__fastcall*)(SharedObject*);
            reinterpret_cast<Fn>(release)(&value);
        }
    } snapshot{{}, bindings_.get(Entry::ReleaseShared)};
    using Get = SharedObject* (__fastcall*)(std::uintptr_t, SharedObject*);
    const auto returned = reinterpret_cast<Get>(bindings_.get(Entry::GetMotion))(skill_, &snapshot.value);
    if (returned != &snapshot.value || !snapshot.value.object || !snapshot.value.control) return false;
    std::uint32_t flags = 0, strong = 0;
    if (snapshot.value.object > UINTPTR_MAX - 1112 || snapshot.value.control > UINTPTR_MAX - 8 ||
        !memory_.read(snapshot.value.control + 8, &strong, sizeof(strong)) || !strong ||
        !memory_.read(snapshot.value.object + 1112, &flags, sizeof(flags))) return false;
    using Ended = std::uint8_t (__fastcall*)(std::uintptr_t);
    result = reinterpret_cast<Ended>(bindings_.get(Entry::MotionEnded))(snapshot.value.object) != 0;
    return true;
}
bool Calls::position(std::int32_t& x, std::int32_t& y, std::int32_t& z, std::int32_t& direction) const {
    x = y = z = direction = 0;
    std::uintptr_t actor = 0;
    if (!attack_actor(actor)) return false;
    using Get = std::int32_t (__fastcall*)(std::uintptr_t);
    const auto facing = reinterpret_cast<Get>(bindings_.get(Entry::Direction))(skill_);
    if (facing != 0 && facing != 1) return false;
    x = reinterpret_cast<Get>(bindings_.get(Entry::PositionX))(skill_);
    y = reinterpret_cast<Get>(bindings_.get(Entry::PositionY))(skill_);
    z = reinterpret_cast<Get>(bindings_.get(Entry::PositionZ))(skill_);
    direction = facing;
    return true;
}
bool Calls::visual_scene(std::uintptr_t& out) const {
    out = 0;
    std::uintptr_t actor = 0;
    if (!attack_actor(actor)) return false;
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t);
    out = reinterpret_cast<Get>(bindings_.get(Entry::Scene))(actor);
    return true;
}
bool Calls::effect(std::u16string_view path, std::int32_t x, std::int32_t y, std::int32_t z,
                   std::int32_t direction, std::int32_t layer, std::shared_ptr<VisualObject>* retained) const {
    if (retained) retained->reset();
    if (path.empty() || path.size() > 1024 || path.find(u'\0') != std::u16string_view::npos ||
        (direction != 0 && direction != 1) || (layer != 1 && layer != 2)) return false;
    std::uintptr_t actor = 0;
    if (!attack_actor(actor)) return false;
    // The target receives a NUL-terminated UTF-16 path, not an MSVC or libc++
    // string object. 14537FEC0 delegates allocation/attachment to the engine.
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t);
    std::uintptr_t initial_control = 0;
    if (!memory_.read(skill_ + 160, &initial_control, sizeof(initial_control))) return false;
    const auto initial_scene = reinterpret_cast<Get>(bindings_.get(Entry::Scene))(actor);
    if (retained && !initial_scene) return false;
    const std::u16string stable(path);
    using Create = std::uintptr_t (__fastcall*)(std::uintptr_t, const char16_t*, std::uintptr_t,
        std::int32_t, std::int32_t, std::int32_t, std::int32_t, std::int32_t, std::uintptr_t, std::uint8_t);
    const auto object = reinterpret_cast<Create>(bindings_.get(Entry::CreateEffect))(
        skill_, stable.c_str(), actor, x, y, z, direction, layer, 0, 0);
    if (!object) return false;
    std::uintptr_t current_actor = 0, current_control = 0;
    if (!attack_actor(current_actor) || current_actor != actor ||
        !memory_.read(skill_ + 160, &current_control, sizeof(current_control)) ||
        current_control != initial_control ||
        reinterpret_cast<Get>(bindings_.get(Entry::Scene))(actor) != initial_scene) return false;
    if (!retained) return true;
    std::array<std::byte, 728> checked{};
    if (object > UINTPTR_MAX - checked.size() || !memory_.read(object, checked.data(), checked.size())) return false;
    auto visual = std::make_shared<VisualObject>();
    auto reference = std::shared_ptr<TargetReference>(new TargetReference);
    reference->actor_ = actor;
    reference->scene_ = initial_scene;
    reference->owner_control_ = initial_control;
    using Capture = WeakObject* (__fastcall*)(WeakObject*, std::uintptr_t);
    reinterpret_cast<Capture>(bindings_.get(Entry::WeakCapture))(&reference->weak_, object + 48);
    reference->destroy_ = bindings_.get(Entry::WeakDestroy);
    std::uintptr_t destroy = 0, dispose = 0;
    if (!reference->weak_.control || reference->weak_.alias != object + 48 ||
        !virtual_entry(memory_, reference->weak_.control, 8, destroy) || destroy != reference->destroy_ ||
        !virtual_entry(memory_, reference->weak_.control, 16, dispose) || dispose != bindings_.get(Entry::WeakDispose) ||
        !memory_.read(object, &visual->table, sizeof(visual->table))) return false;
    visual->id = static_cast<std::uint32_t>(reinterpret_cast<Get>(bindings_.get(Entry::ActorNativeId))(object));
    visual->reference = std::move(reference);
    *retained = std::move(visual);
    return true;
}
bool Calls::visual_actor(const VisualObject& visual, std::uintptr_t& out) const {
    out = 0;
    const auto reference = visual.reference;
    if (!reference || !reference->weak_.control || reference->weak_.alias < 48) return true;
    std::uint32_t strong = 0;
    if (!memory_.read(reference->weak_.control + 8, &strong, sizeof(strong))) return false;
    if (!strong) return true;
    std::uintptr_t actor = 0, control = 0;
    if (!attack_actor(actor) || !memory_.read(skill_ + 160, &control, sizeof(control))) return false;
    if (actor != reference->actor_ || control != reference->owner_control_) return true;
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t);
    if (reinterpret_cast<Get>(bindings_.get(Entry::Scene))(actor) != reference->scene_) return true;
    const auto object = reference->weak_.alias - 48;
    std::uintptr_t table = 0, enabled = 0;
    if (!memory_.read(object, &table, sizeof(table))) return false;
    if (table != visual.table ||
        static_cast<std::uint32_t>(reinterpret_cast<Get>(bindings_.get(Entry::ActorNativeId))(object)) != visual.id) return true;
    if (!virtual_entry(memory_, object, 328, enabled) || enabled != bindings_.get(Entry::VisualEnabled)) return false;
    using Enabled = std::uint8_t (__fastcall*)(std::uintptr_t);
    if (reinterpret_cast<Enabled>(enabled)(object)) out = object;
    return true;
}
bool Calls::move_visual(const VisualObject& visual, std::int32_t x, std::int32_t y, std::int32_t z) const {
    const std::int32_t coordinates[]{x, y, z};
    for (unsigned axis = 0; axis < 3; ++axis) {
        std::uintptr_t object = 0, setter = 0;
        if (!visual_actor(visual, object)) return false;
        if (!object) return true;
        if (!virtual_entry(memory_, object, 424, setter) || setter != bindings_.get(Entry::SetObjectAxis)) return false;
        using Set = void (__fastcall*)(std::uintptr_t, unsigned, std::int32_t);
        reinterpret_cast<Set>(setter)(object, axis, coordinates[axis]);
    }
    return true;
}
bool Calls::end_visual(const VisualObject& visual) const {
    std::uintptr_t object = 0, setter = 0;
    if (!visual_actor(visual, object)) return false;
    if (!object) return true;
    if (!virtual_entry(memory_, object, 320, setter) || setter != bindings_.get(Entry::VisualEnable)) return false;
    using Set = void (__fastcall*)(std::uintptr_t, std::uint8_t);
    reinterpret_cast<Set>(setter)(object, 0);
    return true;
}
bool Calls::return_stand(std::uint32_t flag) const {
    std::uintptr_t actor = 0;
    if (!attack_actor(actor)) return false;
    using Fn = void (__fastcall*)(std::uintptr_t, std::uint32_t);
    // Preserve native local-authority gate (actor slot1392). No direct write
    // to the packed state and no bypass for a remotely controlled actor.
    reinterpret_cast<Fn>(bindings_.get(Entry::ReturnStand))(skill_, flag);
    return true;
}
bool Calls::velocity(std::uint32_t axis, float value) const {
    if (axis > 2 || !std::isfinite(value)) return false;
    std::uintptr_t actor = 0;
    if (!attack_actor(actor)) return false;
    using Get = std::uintptr_t (__fastcall*)(std::uintptr_t);
    const auto component = reinterpret_cast<Get>(bindings_.get(Entry::MoveComponent))(actor);
    // Actor +368 is the movement component, not a shared pointer. Check the
    // complete prefix the setter reads before entering the native routine.
    std::array<std::byte, 640> prefix{};
    if (!component || !memory_.read(component, prefix.data(), prefix.size())) return false;
    using Set = void (__fastcall*)(std::uintptr_t, std::uint32_t, float);
    // XMM2 is required. The original untyped decompiler omitted this third
    // argument; preserve the engine's authority gate and packed-stat update.
    reinterpret_cast<Set>(bindings_.get(Entry::SetVelocity))(component, axis, value);
    return true;
}
bool Calls::state(std::int32_t& value) const {
    value = -1;
    std::uintptr_t actor = 0;
    if (!attack_actor(actor)) return false;
    using Get = std::int32_t (__fastcall*)(std::uintptr_t);
    value = reinterpret_cast<Get>(bindings_.get(Entry::CurrentState))(skill_);
    return value >= 0;
}
bool Calls::vp_option(unsigned& value) const {
    value = 0;
    std::uintptr_t actor = 0;
    if (!attack_actor(actor)) return false;
    using Definition = std::uintptr_t (__fastcall*)(std::uintptr_t);
    const auto definition = reinterpret_cast<Definition>(bindings_.get(Entry::Definition))(skill_);
    if (!definition) return false;
    using Has = std::uint8_t (__fastcall*)(std::uintptr_t);
    if (!reinterpret_cast<Has>(bindings_.get(Entry::HasVPOptions))(definition)) return true;
    using Choice = std::int32_t (__fastcall*)(std::uintptr_t);
    const auto choice = reinterpret_cast<Choice>(bindings_.get(Entry::VPChoice))(definition);
    if (choice < 0 || choice > 2) return false;
    value = static_cast<unsigned>(choice);
    return true;
}
}
