#pragma once
#include <array>
#include <cstddef>
#include <cstdint>
#include <string_view>
#include <vector>
#include <memory>

namespace fi115::abi {
// US 2.38.2.34: verified against constructor 145379BB0 and event 145D02CE0.
// No 110 object layout or libc++ string representation crosses this boundary.
struct SkillPrefix {
    std::byte before_id[144];
    std::uint32_t id;
    std::uint32_t reserved;
    std::uintptr_t weak_object;
    std::uintptr_t weak_control;
    std::uintptr_t owner_alias;
};
static_assert(offsetof(SkillPrefix, id) == 144);
static_assert(offsetof(SkillPrefix, weak_control) == 160);
static_assert(offsetof(SkillPrefix, owner_alias) == 168);
static_assert(sizeof(SkillPrefix) == 176);
constexpr std::size_t skill_bytes = 920;
constexpr std::size_t primary_vtable_entries = 316;
// US adds 20 common animations before this FI customdata's 567 entries.
// PID40496: all 199 populated custom entries matched their native path at +20.
constexpr std::uint32_t custom_motion_prefix = 20;
constexpr std::uint32_t custom_motion_count = 567;
struct WideString {
    union { char16_t small[8]; std::uintptr_t heap; } storage;
    std::uint64_t length;
    std::uint64_t capacity;
};
static_assert(sizeof(WideString) == 32);
static_assert(offsetof(WideString, length) == 16);
static_assert(offsetof(WideString, capacity) == 24);
// 145EB5330 and native caller 14025C6E0. Empty name with index -1
// selects the complete base damage group. Keyed per-attack selection is not
// exposed until its mapping to the author animation events is verified.
struct DamageSelector {
    WideString name{{}, 0, 7};
    std::int32_t index = -1, level = -1;
    float factor = 1;
    std::int32_t option44 = 1, option48 = 1, damage_type = 2;
    std::uintptr_t names_begin = 0, names_end = 0, names_capacity = 0;
    std::uint8_t enabled = 1;
    std::byte padding81[7]{};
    std::uintptr_t context = 0;
    std::int32_t hits = 1;
    std::byte padding100[4]{};
};
// Observations of the existing native calculation, never a second damage rule.
struct DamageSample {
    int attack = -1, type = 2;
    float weight = 0, scaled = 0;
    bool calculated = false, applied = false;
};
static_assert(sizeof(DamageSelector) == 104);
static_assert(offsetof(DamageSelector, index) == 32);
static_assert(offsetof(DamageSelector, factor) == 40);
static_assert(offsetof(DamageSelector, damage_type) == 52);
static_assert(offsetof(DamageSelector, names_begin) == 56);
static_assert(offsetof(DamageSelector, enabled) == 80);
static_assert(offsetof(DamageSelector, context) == 88);
static_assert(offsetof(DamageSelector, hits) == 96);
struct IntVector { std::int32_t* begin; std::int32_t* end; std::int32_t* capacity; };
static_assert(sizeof(IntVector) == 24);
struct SharedObject { std::uintptr_t object = 0, control = 0; };
struct HiddenActor {
    std::uintptr_t actor = 0, control = 0;
    std::uint8_t object_hidden = 0, character_hidden = 0;
};
static_assert(sizeof(SharedObject) == 16);
// A native shared AttackInfo owns its strings, vectors and trees. Never copy
// its 1040 bytes into a long-lived POD or free it with the plugin allocator.
class AttackSnapshot {
public:
    ~AttackSnapshot();
    AttackSnapshot(const AttackSnapshot&) = delete;
    AttackSnapshot& operator=(const AttackSnapshot&) = delete;
private:
    friend class Calls;
    AttackSnapshot() = default;
    SharedObject shared_{};
    std::uintptr_t release_ = 0, skill_ = 0, actor_ = 0, owner_control_ = 0;
};
// 145BFA720 initializes 168 bytes; native ActiveStatus action140D67B20
// supplies these exact leading fields to target slot5392.
struct ActiveStatusInfo {
    std::uintptr_t vtable = 0;
    std::int32_t type = 19;
    float chance = 0;
    std::int32_t level = 0;
    std::byte padding20[4]{};
    std::uintptr_t source = 0;
    std::byte padding32[4]{};
    std::int32_t duration = 0;
    std::byte native40[128]{};
};
static_assert(sizeof(ActiveStatusInfo) == 168);
static_assert(offsetof(ActiveStatusInfo, source) == 24);
static_assert(offsetof(ActiveStatusInfo, duration) == 36);
struct WeakObject { std::uintptr_t object = 0, control = 0, alias = 0; };
static_assert(sizeof(WeakObject) == 24);
// Holds only the engine CRef weak control, never an actor strong reference.
// An expired actor remains expired while its control cannot be recycled.
class TargetReference {
public:
    ~TargetReference();
    TargetReference(const TargetReference&) = delete;
    TargetReference& operator=(const TargetReference&) = delete;
private:
    friend class Calls;
    TargetReference() = default;
    WeakObject weak_{};
    std::uintptr_t destroy_ = 0, actor_ = 0, scene_ = 0, owner_control_ = 0;
};
// Coordinates are per-dispatch observations. Refresh a retained reference
// through Calls::target before using its coordinates or native actor again.
struct Target {
    std::uintptr_t actor = 0;
    std::int64_t hp = 0;
    std::int32_t x = 0, y = 0, z = 0;
    std::shared_ptr<const TargetReference> reference;
};
struct VisualObject {
    std::shared_ptr<const TargetReference> reference;
    std::uintptr_t table = 0;
    std::uint32_t id = 0;
};
struct CastOptions {
    std::uint32_t skill;
    std::uint8_t enabled4 = 1, enabled5 = 1, enabled6 = 1, padding7 = 0;
    std::int32_t sentinel = -1;
    std::uint8_t flags12 = 0, flags13 = 0, enabled14 = 1, padding15 = 0;
};
static_assert(sizeof(CastOptions) == 16);
static_assert(offsetof(CastOptions, sentinel) == 8);
static_assert(offsetof(CastOptions, enabled14) == 14);

class Memory {
public:
    virtual ~Memory() = default;
    virtual bool read(std::uintptr_t address, void* target, std::size_t bytes) const = 0;
};
class ProcessMemory final : public Memory {
public:
    bool read(std::uintptr_t, void*, std::size_t) const override;
};
bool owner(const Memory&, std::uintptr_t skill, std::uintptr_t& result);
bool event_name(const Memory&, std::uintptr_t string_object, std::u16string_view& result);
bool virtual_entry(const Memory&, std::uintptr_t object, std::size_t byte_slot, std::uintptr_t& result);

// Function RVAs belong to the identified US EXE. They are bound only after
// exact instruction-prefix checks, accounting for ASLR at every call site.
enum class Entry : std::size_t {
    Allocate, Construct, Destroy, Eligible, Register, Consume, ChangeState,
    SetMotion, Definition, Context, RawColumn,
    ModifiedColumn, CanCastRule, Actor, SelectAttack, CurrentAttack, SetDamage,
    SetAttack, ResetHits, GetMotion, MotionEnded, ReleaseShared,
    PositionX, PositionY, PositionZ, Direction, CreateEffect, ReturnStand,
    MoveComponent, SetVelocity, CurrentState, Registrar, VPChoice, HasVPOptions,
    DamageValue, Level, LevelColumn, StatusConstruct, StatusAdd, StatusAttach,
    StatusManager, StatusRemove, StatusPresent, SkillDamage, StatusSkill,
    InputController, KeyState, GuardConstruct, GuardRates, GuardInvincible,
    GuardDamage, StatusDuration, CooldownRemaining, ShiftCooldown, MotionSpeed,
    ActorEtcMotion, IndexedAttack, SkillCommand, ControlledActor,
    Scene, IsEnemy, Health, ObjectX, ObjectY, ObjectZ,
    WeakCopy, WeakDestroy, WeakDispose, CanGrabBase, CanGrabPlayer, SetObjectAxis,
    GrabConstruct, GrabIdentity, GrabRates, GrabFlags, GrabEnabled, GrabKeep,
    Strike, AttractionConstruct, AttractionIdentity, AttractionConfigure,
    AttractionEndAtGoal, SiblingDefinition, DefinitionLevel, Face, BeginCooldown,
    HoldConstruct, HoldIdentity, HoldOrigin, HoldConfigure, HoldEligible, ActorNativeId,
    ActiveStatusInit, ActiveStatusApply, Invulnerable, AttackShared, AttackCopy,
    WeakCapture, VisualEnabled, VisualEnable,
    EquipmentItem, EquipmentOverride, EquipmentAppearance, EquipmentVisual, EquipmentDescribe,
    HideObject, HideCharacter, Count
};
struct Guard {
    Entry entry;
    std::uint32_t rva;
    std::array<std::uint8_t, 32> before;
    std::uint8_t count;
};
class Bindings {
public:
    bool bind(const Memory&, std::uintptr_t image_base, const Guard*, std::size_t);
    std::uintptr_t get(Entry e) const { return addresses_[static_cast<std::size_t>(e)]; }
    bool ready() const { return ready_; }
private:
    std::array<std::uintptr_t, static_cast<std::size_t>(Entry::Count)> addresses_{};
    bool ready_ = false;
};

// Full-table expectation includes RTTI[-1] and detects changes to methods
// outside the replacement slots. It is checked again for each allocation.
class Vtable {
public:
    bool bind(const Memory&, std::uintptr_t base, std::uintptr_t address,
              const std::uint32_t* expected_rvas, std::size_t count);
    bool snapshot(const Memory&, std::array<std::uintptr_t, primary_vtable_entries + 1>&) const;
    std::uintptr_t address() const { return address_; }
private:
    std::uintptr_t address_ = 0;
    std::array<std::uintptr_t, primary_vtable_entries + 1> expected_{};
};

// Small verified native calls. These do not own skill/actor allocations and
// deliberately leave gameplay interpretation to the caller/native PVF.
class StatusObject;
class Calls {
public:
    Calls(const Memory& memory, const Bindings& bindings, std::uintptr_t skill)
        : memory_(memory), bindings_(bindings), skill_(skill) {}
    bool can_cast(std::uint32_t id) const;
    bool consume(std::uint32_t id) const;
    bool change_state(std::uint32_t state, std::int32_t phase) const;
    bool set_motion(std::uint32_t motion) const;
    bool column(std::uint32_t index, bool modified, std::int32_t& value) const;
    // Consecutive existing PVF static keys, stopping at the first absent key.
    // Values are decoded by the native getter, never by copying packed ints.
    bool static_span(std::uint32_t first, std::size_t limit, std::vector<std::int32_t>&) const;
    bool level(std::int32_t&) const;
    bool learned(std::uint32_t id, std::int32_t&) const;
    bool face(std::int32_t direction) const;
    bool level_column(std::uint32_t index, float&) const;
    // Per-actor native definition, checked against the skill's weak owner.
    bool effect_definition(std::uintptr_t&) const;
    bool damage_auto_start(bool&) const;
    bool skill_damage(bool enabled) const;
    bool attack(std::int32_t index, float weight, std::int32_t damage_index, DamageSample* sample = nullptr) const;
    bool snapshot_attack(std::shared_ptr<const AttackSnapshot>&) const;
    bool strike_snapshot(const Target&, std::uint32_t id, const AttackSnapshot&, bool& dispatched) const;
    bool clear_attack() const;
    bool reset_hits() const;
    // False means that no valid native animation was available. The result
    // remains false on failure; a missing animation must not advance phases.
    bool animation_ended(bool& result) const;
    bool animation_speed(float& percent) const;
    bool motion_speed(bool fixed, float multiplier = 1.0f) const;
    // Transfers one native shared reference to the caller on success.
    bool etc_motion(std::uint32_t index, SharedObject&) const;
    void release_motion(SharedObject&) const;
    bool indexed_attack(std::uint32_t index, std::uintptr_t&) const;
    bool position(std::int32_t& x, std::int32_t& y, std::int32_t& z, std::int32_t& direction) const;
    bool visual_scene(std::uintptr_t& out) const;
    // Coordinates and draw layer are explicit. The program adapter applies
    // the author's offsets/layer policy before crossing this ABI boundary.
    bool effect(std::u16string_view path, std::int32_t x, std::int32_t y, std::int32_t z,
                std::int32_t direction, std::int32_t layer, std::shared_ptr<VisualObject>* retained = nullptr) const;
    bool move_visual(const VisualObject&, std::int32_t x, std::int32_t y, std::int32_t z) const;
    bool end_visual(const VisualObject&) const;
    bool return_stand(std::uint32_t flag) const;
    bool velocity(std::uint32_t axis, float value) const;
    bool state(std::int32_t& value) const;
    bool vp_option(unsigned& value) const;
    bool key_state(unsigned command, bool& held) const;
    bool skill_command(bool& pressed) const;
    bool controlled(bool& result) const;
    bool hide_actor(HiddenActor&) const;
    bool restore_actor(const HiddenActor&) const;
    bool weapon_appearance(std::int32_t& id) const;
    // Snapshot up to the author's 256-node limit from the US collision list.
    // Expired weak entries and noncombat objects are excluded. Returned actor
    // addresses must not be used to mutate an object later. The weak control
    // is retained before any native callback and released with the snapshot.
    bool enemies(std::vector<Target>&, bool include_dead = false) const;
    // Returns success with an empty result for death, expiration, a change
    // of owner/scene, or removal from the collision list. Never dereferences
    // the old actor address and never follows a newly recycled control.
    // HoldAndDelayedDie must remain removable after HP reaches zero. Only
    // appendage lifecycle checks use include_dead, never attack selection.
    bool target(const Target& retained, Target& current, bool include_dead = false) const;
    static bool same_target(const Target& a, const Target& b) {
        const auto& x = a.reference; const auto& y = b.reference;
        return x && y && x->weak_.control == y->weak_.control && x->weak_.alias == y->weak_.alias &&
            x->actor_ == y->actor_ && x->scene_ == y->scene_ && x->owner_control_ == y->owner_control_;
    }
    bool can_grab(const Target&, bool& allowed) const;
    bool place(const Target&, std::int32_t dx, std::int32_t dy, std::int32_t dz) const;
    bool strike(const Target&, std::uint32_t skill_id) const;
    std::unique_ptr<StatusObject> grab(const Target&, std::uint64_t key, std::int32_t duration_ms) const;
    // The caller owns the external expiry timer, as in the author's hold list.
    // Success with no object means expired, ineligible or already held.
    bool hold(const Target&, std::unique_ptr<StatusObject>& result) const;
    bool stun(const Target&, std::int32_t duration_ms) const;
    // Success with no object means an expired target or an existing same-key
    // appendage. The caller must never remove an appendage it did not create.
    bool attract(const Target&, std::uint64_t key, std::int32_t dx, std::int32_t dy,
                 float speed_x, float speed_y, std::int32_t interval,
                 std::unique_ptr<StatusObject>& result) const;
    bool adjust_cooldown(std::int32_t target_ms, std::int32_t tolerance_ms) const;
    // Resolve the native definition anew on every dispatch; no sibling object
    // or animation pointer survives a cast, respec or owner destruction.
    bool begin_linked_cooldown(std::uint32_t id, float multiplier, bool& started) const;
    bool shorten_cooldown(std::uint32_t id, std::int32_t target_ms) const;
    bool cooldown_ready(std::uint32_t id, bool& ready) const;
    std::unique_ptr<StatusObject> cast_guard(std::uint64_t key, std::int32_t left_percent,
                                           std::int32_t duration_ms, bool invincible) const;
private:
    bool visual_actor(const VisualObject&, std::uintptr_t&) const;
    bool sibling_definition(std::uint32_t id, std::uintptr_t& definition) const;
    bool identity(std::uint32_t id) const;
    bool attack_actor(std::uintptr_t& actor) const;
    const Memory& memory_;
    const Bindings& bindings_;
    std::uintptr_t skill_;
};
}
