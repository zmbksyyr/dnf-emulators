#include "skill_registry.h"
#include <string>
#include <charconv>
#include <cstdio>

namespace fi115 {
namespace {
bool base_provider(const Program& p) {
    // Native action queries only visit learned skills. OneTwo is supplied by
    // the class at level one; Tension becomes available at level 25.
    return p.id == 285 || p.id == 286;
}
}
SkillRegistry* SkillRegistry::active_ = nullptr;
class SkillRegistry::ActorSource final : public BattleSource {
public:
    ActorSource(SkillRegistry& registry, const ActorState& state) : registry_(registry), state_(state) {}
    bool static_span(int id, unsigned first, unsigned limit, std::vector<std::int32_t>& out) const override {
        const auto record = registry_.actor_skill(state_, id);
        return record && record->calls.static_span(first, limit, out);
    }
private:
    SkillRegistry& registry_;
    const ActorState& state_;
};
SkillRegistry::SkillRegistry(const abi::Memory& m, const abi::Bindings& b, const abi::Vtable& v,
    NativeAdapter::Clock c, FormResolver r, Reporter report, HitObserver observer, void* context, bool battle, bool effects, Tracer tracer)
    : memory_(m), bindings_(b), vtable_(v), clock_(c), resolve_(r), reporter_(report),
      hit_observer_(observer), observer_context_(context), native_battle_(battle), native_effects_(effects), tracer_(tracer) {}
SkillRegistry::~SkillRegistry() {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    // Each handle restores its original table before native deletion. No
    // callbacks may still be installed when the singleton pointer is reset.
    for (auto& item : records_) {
        item.second->engine.stop();
        item.second->native.clear_effects();
        if (item.second->program.id == 285) {
            item.second->actor_state->visuals.clear(item.second->calls);
            item.second->actor_state->plant.clear(item.second->calls);
        }
        if (item.second->passive) item.second->passive->clear();
        item.second->object->native_destroy(1);
    }
    records_.clear();
    if (active_ == this) active_ = nullptr;
}
bool SkillRegistry::activate() {
    if (!bindings_.ready() || !clock_ || !resolve_ || (active_ && active_ != this)) return false;
    active_ = this;
    return true;
}
abi::Callbacks SkillRegistry::callbacks(bool base_actions) const {
    static const abi::Callbacks::Override base[] = {
        {1760, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<0>)},
        {1776, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<1>)},
        {1752, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<2>)},
        {1704, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<3>)},
        {1744, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<4>)},
        {1848, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<5>)},
        {1728, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<6>)},
        {984, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<7>)},
        {1720, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<8>)},
        {976, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<9>)},
        {1736, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<10>)},
        {1784, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<11>)},
        {1768, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<12>)},
        {1800, reinterpret_cast<std::uintptr_t>(&base_motion_bridge<13>)},
        {1808, reinterpret_cast<std::uintptr_t>(&base_attack_bridge<0>)},
        {1816, reinterpret_cast<std::uintptr_t>(&base_attack_bridge<1>)},
        {1824, reinterpret_cast<std::uintptr_t>(&base_attack_bridge<2>)},
        {1832, reinterpret_cast<std::uintptr_t>(&base_count_bridge)},
        {1840, reinterpret_cast<std::uintptr_t>(&base_cancel_bridge)},
    };
    abi::Callbacks result{reinterpret_cast<std::uintptr_t>(&start_bridge), reinterpret_cast<std::uintptr_t>(&proc_bridge),
        reinterpret_cast<std::uintptr_t>(&try_bridge), reinterpret_cast<std::uintptr_t>(&event_bridge),
        reinterpret_cast<std::uintptr_t>(&destroy_bridge), reinterpret_cast<std::uintptr_t>(&exit_bridge),
        reinterpret_cast<std::uintptr_t>(&hit_bridge)};
    if (base_actions) { result.overrides = base; result.override_count = sizeof(base) / sizeof(base[0]); }
    return result;
}
SkillRegistry::Handle SkillRegistry::find(std::uintptr_t object) {
    const auto i = records_.find(object);
    return i == records_.end() ? Handle{} : i->second;
}
void SkillRegistry::report(std::uintptr_t object, int skill, Fault fault) noexcept {
    try { if (reporter_) reporter_(object, skill, fault); } catch (...) {}
}
void SkillRegistry::trace(const Handle& record, const char* action, const char* detail) noexcept {
    if (!tracer_) return;
    try {
        int state = -1;
        record->calls.state(state);
        tracer_(record->object->address(), record->program.id, action,
                record->engine.generation(), record->engine.current_phase(), state, detail);
    } catch (...) {}
}
void SkillRegistry::recover(const Handle& record, Fault fault) {
    report(record->object->address(), record->program.id, fault);
    record->engine.stop();
    std::int32_t state = -1;
    // Never interrupt a new native state that superseded the failed cast.
    if (record->calls.state(state) && state == record->program.state && !record->native.finish())
        report(record->object->address(), record->program.id, Fault::Recovery);
}
void SkillRegistry::unexpected(std::uintptr_t object) noexcept {
    try {
        std::lock_guard<std::recursive_mutex> lock(mutex_);
        const auto record = find(object);
        if (record) recover(record, Fault::Unexpected);
        else report(object, -1, Fault::Unexpected);
    } catch (...) { report(object, -1, Fault::Recovery); }
}
bool SkillRegistry::current(const Handle& record) {
    if (!record || !record->engine.active()) return false;
    std::int32_t state = -1;
    if (!record->calls.state(state)) {
        record->engine.stop();
        report(record->object->address(), record->program.id, Fault::StateRead);
        return false;
    }
    if (state == record->program.state) return true;
    // Native start runs before 145C5C2E0 commits the actor's new state.
    // A synchronous animation notification may still see the previous state.
    // Ignore that notification without destroying the cast being initialized.
    if (record->starting) return false;
    trace(record, "state-mismatch");
    record->engine.stop();
    return false;
}
SkillRegistry::Handle SkillRegistry::actor_skill(const ActorState& state, int id) {
    for (const auto& item : records_) {
        if (item.second->program.id != id || item.second->actor_state.get() != &state) continue;
        std::uintptr_t actor = 0;
        if (abi::owner(memory_, item.first, actor) && actor == state.actor) return item.second;
    }
    return {};
}
bool SkillRegistry::draw_hud(HudRenderer& hud, std::uintptr_t manager) {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    // Retain the record before any native widget or animation callback.
    Handle tension;
    for (const auto& item : records_) {
        if (item.second->program.id != 285) continue;
        bool controlled = false;
        if (!item.second->calls.controlled(controlled)) return false;
        if (controlled) { tension = item.second; break; }
    }
    if (!tension) { hud.reset_widget(); return hud.icons(manager, 0, {}); }
    const auto state = tension->actor_state;
    std::array<bool, 6> ready{};
    if (state->battle && state->battle_enabled && state->battle->snapshot().full) {
        static constexpr unsigned ids[]{297, 300, 305, 309, 311, 312};
        for (unsigned i = 0; i < ready.size(); ++i)
            if (!tension->calls.cooldown_ready(ids[i], ready[i])) return false;
    }
    if (!hud.icons(manager, tension->object->address(), ready)) return false;
    if (!state->battle || !state->battle_enabled) return true;
    return hud.draw(tension->object->address(), HudRenderer::frame(*state->battle, clock_()), state->battle->snapshot().full);
}
bool SkillRegistry::update_battle(const Handle& record) {
    const auto retained = record->actor_state;
    auto& state = *retained;
    if (state.battle_updating) return false;
    const auto now = clock_();
    std::uintptr_t scene = 0;
    if (native_effects_ && !record->calls.visual_scene(scene)) return false;
    if (state.battle_updated && now - state.battle_tick < 16 &&
        state.refreshed_revision == state.battle_revision && state.refreshed_scene == scene) return true;
    state.battle_updated = false;
    state.battle_updating = true;
    struct Guard { bool& flag; ~Guard() { flag = false; } } guard{state.battle_updating};
    state.battle_enabled = false;
    const auto reading_revision = state.battle_revision;
    const auto tension = actor_skill(state, 285), charge = actor_skill(state, 310);
    std::int32_t tension_level = 0, charge_level = 0;
    if (!tension || !charge || !tension->calls.level(tension_level) || !charge->calls.level(charge_level)) return false;
    if (state.battle_revision != reading_revision || find(record->object->address()) != record ||
        find(tension->object->address()) != tension || find(charge->object->address()) != charge) return false;
    if (!state.battle) {
        BattleRules rules;
        if (!BattleRules::read(ActorSource(*this, state), rules)) {
            if (!state.reported) { report(record->object->address(), record->program.id, Fault::Battle); state.reported = true; }
            return false;
        }
        if (state.battle_revision != reading_revision) return false;
        state.battle = std::make_unique<BattleState>(rules);
        state.reported = false;
    }
    const auto revision = ++state.battle_revision;
    const auto completed = [&](bool result) {
        // Native creation/cleanup can reenter, destroy a provider, or begin a
        // newer cast. Never publish that obsolete refresh as a cache hit.
        if (result && state.battle_revision == revision && find(record->object->address()) == record) {
            state.battle_tick = now;
            state.refreshed_revision = revision;
            state.refreshed_scene = scene;
            state.battle_updated = true;
        }
        return result;
    };
    if (!tension_level) {
        state.battle->clear();
        return completed(!native_effects_ || (state.visuals.clear(tension->calls) && state.plant.clear(tension->calls)));
    }
    state.battle_enabled = true;
    state.battle->tick(now, charge_level > 0);
    return completed(update_battle_visuals(record));
}
bool SkillRegistry::update_battle_visuals(const Handle& record, bool skill_use) {
    if (!native_effects_) return true;
    const auto state = record->actor_state;
    const auto tension = actor_skill(*state, 285);
    if (!tension || !state->battle) return false;
    const auto full = state->battle_enabled && state->battle->snapshot().full;
    const auto now = clock_();
    const bool result = state->visuals.refresh(tension->calls, full, now, skill_use) &&
                        state->plant.refresh_weapon(tension->calls, full, now);
    if (!state->visual_reported) {
        state->visual_reported = true;
        trace(tension, "plant-refresh", result ? "ok" : "failed");
    }
    return result;
}
bool SkillRegistry::update_effects(const Handle& record) {
    if (!native_effects_) return true;
    ++maintenance_.requests;
    auto& state = *record->actor_state;
    if (state.effects_updating) return false;
    const auto tick = clock_();
    // Native can traverse 36 extensions repeatedly while checking inputs.
    // Updating every distinct millisecond repeats the full passive scan many
    // times per rendered frame. Cast/hit actions still execute immediately;
    // only background passive/hold maintenance shares this 16ms window.
    if (state.effects_updated && tick - state.effects_tick < 16) return true;
    ++maintenance_.passes;
    state.effects_updating = true;
    state.effects_updated = false;
    const auto revision = state.battle_revision;
    struct Guard { bool& flag; ~Guard() { flag = false; } } guard{state.effects_updating};
    // Native dispatch stops its skill traversal after the first cast. Refresh
    // all actor effects before that point so later passives cannot starve.
    // Native status calls can remove records; never iterate the map across one.
    std::vector<Handle> snapshot;
    for (const auto& item : records_)
        if (item.second->actor_state == record->actor_state) snapshot.push_back(item.second);
    bool result = true;
    for (const auto& item : snapshot) {
        const auto address = item->object->address();
        if (!address || find(address) != item) continue;
        if (!item->native.refresh_effects() || (item->passive && !item->passive->refresh())) {
            report(address, item->program.id, Fault::Buff);
            result = false;
        }
    }
    state.effects_tick = tick;
    state.effects_updated = result && revision == state.battle_revision && find(record->object->address()) == record;
    return result;
}
SkillRegistry::MaintenanceStats SkillRegistry::maintenance_stats() const {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    return maintenance_;
}
bool SkillRegistry::resolve_form(const Handle& record, bool starting) {
    std::uintptr_t actor = 0;
    if (!abi::owner(memory_, record->object->address(), actor)) return false;
    if (!native_battle_) return resolve_(actor, record->program.id, record->form);
    if (!update_battle(record)) return false;
    unsigned vp = 0;
    if (!record->calls.vp_option(vp)) return false;
    if (!record->actor_state->battle_enabled) return select_form(vp, false, record->form);
    // Selecting a start form (including AccelDrive's fill) is speculative
    // until the requested animation phase has also been validated.
    if (!starting) return record->actor_state->battle->preview(record->program, vp, record->form);
    auto battle = *record->actor_state->battle;
    return battle.start(record->program, vp, clock_(), record->form);
}
std::size_t SkillRegistry::size() const {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    return records_.size();
}
bool SkillRegistry::battle_snapshot(std::uintptr_t actor, BattleState::Snapshot& out) const {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    out = {};
    for (const auto& item : records_) {
        const auto& state = item.second->actor_state;
        std::uintptr_t current_actor = 0;
        if (state->actor == actor && state->battle && abi::owner(memory_, item.first, current_actor) && current_actor == actor) {
            out = state->battle->snapshot();
            return true;
        }
    }
    return false;
}
bool SkillRegistry::add(std::uintptr_t actor, const Program& p) {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    if (active_ != this || p.id < 0 || p.state < 0) return false;
    // An existing live record for this actor/skill must never be duplicated.
    for (const auto& item : records_) {
        std::uintptr_t candidate = 0;
        if (item.second->program.id == p.id && abi::owner(memory_, item.first, candidate) && candidate == actor) return false;
    }
    auto object = abi::SkillObject::prepare(memory_, bindings_, vtable_, actor,
        static_cast<unsigned>(p.id), static_cast<unsigned>(p.state), callbacks(base_provider(p)));
    if (!object) return false;
    const auto address = object->address();
    auto record = std::make_shared<Record>(abi::Calls(memory_, bindings_, address), clock_, p, std::move(object), native_effects_);
    if (native_effects_ && p.passive) record->passive = std::make_unique<PassiveStatus>(memory_, bindings_, address, p);
    abi::SkillPrefix prefix{};
    if (!memory_.read(address, &prefix, sizeof(prefix))) return false;
    for (const auto& item : records_) {
        const auto& state = item.second->actor_state;
        if (state->actor == actor && state->control == prefix.weak_control) { record->actor_state = state; break; }
    }
    if (!record->actor_state) {
        record->actor_state = std::make_shared<ActorState>();
        record->actor_state->actor = actor;
        record->actor_state->control = prefix.weak_control;
    }
    record->native.share_holds(record->actor_state->holds);
    const std::weak_ptr<Record> weak_record = record;
    record->native.supplement_observer([this, weak_record]() {
        const auto live = weak_record.lock();
        return !current(live) || battle_hit(live);
    });
    record->native.damage_observer([this, weak_record, count = 0u](const abi::DamageSample& value) mutable {
        // A fixed per-skill bound and the process-wide trace bound prevent
        // multi-hit animations from producing per-frame persistent logs.
        const auto live = weak_record.lock();
        if (!live || count++ >= 12) return;
        char detail[160]{};
        std::snprintf(detail, sizeof(detail), "attack=%d weight=%.3f calculated=%d type=%d scaled=%.6g applied=%d",
            value.attack, value.weight, value.calculated, value.type, value.scaled, value.applied);
        trace(live, "damage", detail);
    });
    if (!records_.emplace(address, record).second) return false;
    record->actor_state->effects_updated = false;
    record->actor_state->battle_updated = false;
    ++record->actor_state->battle_revision;
    // Local ownership keeps both the handle and vtable alive even if native
    // registration synchronously destroys/removes the published record.
    if (!record->object->register_native(memory_, bindings_)) {
        records_.erase(address);
        return false;
    }
    return true;
}
bool SkillRegistry::start(std::uintptr_t object, std::uint32_t state, std::uintptr_t params) {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    const auto record = find(object);
    if (!record || record->program.passive || state != static_cast<unsigned>(record->program.state)) return false;
    const bool previous_starting = record->starting;
    record->proc_reported = false;
    record->event_reports = 0;
    trace(record, "start-enter");
    record->starting = true;
    struct StartingGuard { bool& flag; bool previous; ~StartingGuard() { flag = previous; } }
        starting_guard{record->starting, previous_starting};
    record->actor_state->battle_updated = false;
    record->engine.stop();
    record->native.begin_cast();
    const auto fail = [&]() { recover(record, Fault::Start); return false; };
    unsigned phase = 0;
    if (params) {
        struct Span { std::uintptr_t begin, end, capacity; } span{};
        std::int32_t value = 0;
        if (!memory_.read(params, &span, sizeof(span)) || span.end < span.begin || span.capacity < span.end ||
            (span.end - span.begin) % sizeof(value)) return fail();
        if (span.end != span.begin) {
            if (!memory_.read(span.begin, &value, sizeof(value)) || value < 0) return fail();
            phase = static_cast<unsigned>(value);
        }
    }
    // Validate arguments before committing a successful cast's battle state.
    if (!resolve_form(record, true)) return fail();
    Phase validated{};
    if (!fi115::phase(record->program, phase, record->form, validated)) return fail();
    auto& actor_state = *record->actor_state;
    auto* const battle = actor_state.battle.get();
    std::unique_ptr<BattleState> previous;
    std::uint64_t revision = 0;
    if (native_battle_ && actor_state.battle_enabled && battle) {
        previous = std::make_unique<BattleState>(*battle);
        const auto vp = static_cast<unsigned>(record->form) / 2;
        if (!battle->start(record->program, vp, clock_(), record->form)) return fail();
        revision = ++actor_state.battle_revision;
    }
    if (!record->engine.start(record->program, record->form, phase)) {
        // A native animation/attack call can reenter and mutate or destroy
        // this actor. Never roll back a newer callback's state.
        if (previous && actor_state.battle.get() == battle && actor_state.battle_revision == revision) {
            actor_state.battle = std::move(previous);
            ++actor_state.battle_revision;
        }
        return fail();
    }
    // Emit once after an enhanced cast starts successfully. Native start can
    // destroy this skill or replace the actor state; never revive stale effects.
    if (previous && current(record) && actor_state.battle.get() == battle &&
        actor_state.battle_revision == revision && static_cast<unsigned>(record->form) % 2 != 0 &&
        !update_battle_visuals(record, true)) return fail();
    trace(record, "start-ready");
    return true;
}
bool SkillRegistry::proc(std::uintptr_t object) {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    const auto record = find(object);
    if (!current(record)) return false;
    if (!record->proc_reported) { record->proc_reported = true; trace(record, "proc-first"); }
    const auto phase = record->engine.current_phase();
    if (!record->engine.proc()) { recover(record, Fault::Proc); return false; }
    if (!record->engine.active()) trace(record, "proc-finished");
    else if (phase != record->engine.current_phase()) trace(record, "proc-phase");
    return true;
}
bool SkillRegistry::try_cast(std::uintptr_t object) {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    const auto record = find(object);
    if (!record) return false;
    if (!record->tried) { record->tried = true; trace(record, "try-first"); }
    if (!update_effects(record) || find(object) != record) return false;
    if (native_battle_ && !update_battle(record)) return false;
    if (record->program.passive) return false;
    // The shared can-cast rule checks cost/cooldown but permits awakening
    // cancellation. Pugnus owns all four animation phases until its exit;
    // reject input before consume/change_state can interrupt that sequence.
    std::int32_t state = -1;
    if (!record->calls.state(state) || state == 166) return false;
    // Most native input traversals have no command for this skill. Avoid
    // VP lookup and copying the battle-rule maps on every idle traversal.
    bool pressed = false;
    if (!record->calls.skill_command(pressed) || !pressed) return false;
    if (!resolve_form(record, false)) return false;
    return record->engine.try_cast(record->program, record->form);
}
std::uintptr_t SkillRegistry::exit(std::uintptr_t object, std::uint32_t previous, std::uint32_t next) {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    const auto record = find(object);
    if (!record) return 0;
    record->actor_state->battle_updated = false;
    // This notification is broadcast to every registered extension. Leaving
    // another skill must not cancel this record's cast during a nested start.
    if (previous == static_cast<std::uint32_t>(record->program.state)) {
        if (record->engine.active()) trace(record, "state-exit");
        record->engine.stop();
    }
    return record->object->native_exit(previous, next);
}
void SkillRegistry::event(std::uintptr_t object, std::uintptr_t name, std::int32_t x, std::int32_t y, std::int32_t z) {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    const auto record = find(object);
    // Animation notifications are broadcast to all registered skills. Only
    // the active cast may consume a matching event from this broadcast.
    if (!current(record)) return;
    std::u16string_view wide;
    if (!abi::event_name(memory_, name, wide)) return;
    std::string ascii;
    for (const auto c : wide) {
        if (!c || c > 127) return;
        ascii.push_back(static_cast<char>(c));
    }
    const auto cast = record->engine.generation();
    if (record->event_reports++ < 40) trace(record, "ani-event", ascii.c_str());
    if (!record->engine.event(cast, ascii)) { recover(record, Fault::Event); return; }
    if (current(record) && record->engine.generation() == cast && !record->native.event(ascii, x, y, z))
        recover(record, Fault::Event);
}
std::uintptr_t SkillRegistry::destroy(std::uintptr_t object, std::uint8_t flags) {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    const auto record = find(object);
    if (!record) return 0;
    records_.erase(object);
    record->actor_state->effects_updated = false;
    record->actor_state->battle_updated = false;
    ++record->actor_state->battle_revision;
    if (record->program.id == 285) {
        record->actor_state->visuals.clear(record->calls, true);
        record->actor_state->plant.clear(record->calls, true);
    }
    if (record->passive && !record->passive->clear()) report(object, record->program.id, Fault::Buff);
    if (!record->native.clear_effects()) report(object, record->program.id, Fault::Buff);
    if (record->program.id == 285 || record->program.id == 310) {
        record->actor_state->battle.reset();
        record->actor_state->battle_enabled = false;
        ++record->actor_state->battle_revision;
    }
    record->engine.abandon();
    record->native.abandon();
    return record->object->native_destroy(flags);
}
void SkillRegistry::hit(std::uintptr_t object, std::uintptr_t target, std::uintptr_t info,
                        std::uint8_t flag, std::uint8_t extra) {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    const auto record = find(object);
    if (!record) return;
    // The native method remains first and receives all arguments unchanged.
    // It can reenter, change state, or destroy this skill. Keep the private
    // vtable alive with the local handle, then revalidate before observation.
    record->object->native_hit(target, info, flag, extra);
    // Manual wind strikes award battle gain explicitly once per dispatch.
    // Their synchronous callbacks must not restart animation repeat timers
    // or enter the direct-hit exclusion set.
    if (record->native.supplementing()) return;
    std::uintptr_t actor = 0;
    if (!record->object->address() || !target || !info || !current(record) ||
        !abi::owner(memory_, object, actor) || actor == target) return;
    const auto cast = record->engine.generation();
    if (!record->native.hit(target)) { recover(record, Fault::Hit); return; }
    if (!current(record) || record->engine.generation() != cast) return;
    if (!record->engine.hit(cast)) { recover(record, Fault::Hit); return; }
    if (!battle_hit(record)) return;
    if (hit_observer_) hit_observer_(actor, record->program, record->form, target, info, observer_context_);
}
bool SkillRegistry::battle_hit(const Handle& record) {
    if (!native_battle_) return true;
    record->actor_state->battle_updated = false;
    const auto cast = record->engine.generation();
    if (!update_battle(record)) return false;
    if (!current(record) || cast != record->engine.generation()) return true;
    auto& state = *record->actor_state;
    if (!state.battle_enabled) return true;
    const auto column = state.battle->rate_column(record->program.id);
    int rate = 100;
    if (column >= 0 && !record->calls.column(static_cast<unsigned>(column), true, rate)) return false;
    if (!current(record) || cast != record->engine.generation() || !state.battle_enabled) return true;
    state.battle->hit(record->program.id, rate, clock_());
    ++state.battle_revision;
    return update_battle_visuals(record);
}
namespace {
bool base_value(const Program& program, const std::string& key, unsigned& out) {
    const auto value = field(program, key);
    if (value.empty()) return false;
    const auto parsed = std::from_chars(value.data(), value.data() + value.size(), out);
    return parsed.ec == std::errc{} && parsed.ptr == value.data() + value.size();
}
}
abi::SharedObject* SkillRegistry::base_motion(std::uintptr_t object, abi::SharedObject* out, unsigned action, unsigned index) {
    if (!out) return nullptr;
    *out = {};
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    const auto record = find(object);
    if (!record || !base_provider(record->program)) return out;
    constexpr const char* keys[] = {"base.slot.1200", "base.slot.1208", "base.slot.1210", "base.slot.1218",
        "base.slot.1230", "base.slot.1238", "base.slot.1248", "base.slot.1258", "base.slot.11F0"};
    std::string key;
    if (action < 9) key = keys[action];
    else if (action == 9 && index < 4) key = "base.attack" + std::to_string(index);
    else if (action == 10 && index < 2) key = "base.damage" + std::to_string(index);
    else if (action == 11) key = "base.slot.1D40";
    else if (action == 12) key = "base.slot.1D60";
    else if (action == 13) key = "base.slot.1D68";
    else return out;
    unsigned motion = 0;
    if (!base_value(record->program, key, motion)) return out;
    if (record->calls.etc_motion(motion, *out) && find(object) != record) record->calls.release_motion(*out);
    return out;
}
std::uintptr_t SkillRegistry::base_attack(std::uintptr_t object, unsigned action, unsigned index) {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    const auto record = find(object);
    if (!record || !base_provider(record->program)) return 0;
    unsigned attack = 0;
    std::uintptr_t out = 0;
    std::string key;
    if (action == 0 && index < 4) key = "base.atk" + std::to_string(index);
    else if (action == 1) key = "base.dashatk";
    else if (action == 2) key = "base.jumpatk";
    else return 0;
    if (!base_value(record->program, key, attack) ||
        !record->calls.indexed_attack(attack, out) || find(object) != record) return 0;
    return out;
}
int SkillRegistry::base_count(std::uintptr_t object) {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    const auto record = find(object);
    std::uintptr_t actor = 0;
    if (!record || !base_provider(record->program) || !abi::owner(memory_, object, actor)) return -1;
    // The author uses a last-combo index (3), not a four-element count.
    unsigned value = 0;
    for (unsigned i = 0; i < 4; ++i)
        if (!base_value(record->program, "base.attack" + std::to_string(i), value)) return -1;
    return 3;
}
int SkillRegistry::base_cancel(std::uintptr_t object, unsigned index) {
    std::lock_guard<std::recursive_mutex> lock(mutex_);
    const auto record = find(object);
    std::uintptr_t actor = 0;
    unsigned value = 0;
    if (!record || !base_provider(record->program) || index >= 4 || !abi::owner(memory_, object, actor) ||
        !base_value(record->program, "base.cancel" + std::to_string(index), value) || value > INT32_MAX) return -1;
    return static_cast<int>(value);
}
template<unsigned Action> abi::SharedObject* __fastcall SkillRegistry::base_motion_bridge(
    std::uintptr_t p, abi::SharedObject* out, unsigned index) noexcept {
    if (out) *out = {};
    try { return active_ ? active_->base_motion(p, out, Action, index) : out; }
    catch (...) { if (active_) active_->report(p, 285, Fault::Unexpected); return out; }
}
template<unsigned Action> std::uintptr_t __fastcall SkillRegistry::base_attack_bridge(std::uintptr_t p, unsigned index) noexcept {
    try { return active_ ? active_->base_attack(p, Action, index) : 0; } catch (...) { return 0; }
}
int __fastcall SkillRegistry::base_count_bridge(std::uintptr_t p) noexcept {
    try { return active_ ? active_->base_count(p) : -1; } catch (...) { return -1; }
}
int __fastcall SkillRegistry::base_cancel_bridge(std::uintptr_t p, unsigned index) noexcept {
    try { return active_ ? active_->base_cancel(p, index) : -1; } catch (...) { return -1; }
}
void __fastcall SkillRegistry::start_bridge(std::uintptr_t p, std::uint32_t state, std::uintptr_t args, std::uint32_t, std::uint8_t) noexcept {
    try { if (active_) active_->start(p, state, args); } catch (...) { if (active_) active_->unexpected(p); }
}
void __fastcall SkillRegistry::proc_bridge(std::uintptr_t p) noexcept {
    try { if (active_) active_->proc(p); } catch (...) { if (active_) active_->unexpected(p); }
}
std::uint8_t __fastcall SkillRegistry::try_bridge(std::uintptr_t p) noexcept {
    try { return active_ && active_->try_cast(p) ? 1 : 0; } catch (...) { if (active_) active_->unexpected(p); return 0; }
}
std::uintptr_t __fastcall SkillRegistry::exit_bridge(std::uintptr_t p, std::uint32_t previous, std::uint32_t next) noexcept {
    try { return active_ ? active_->exit(p, previous, next) : 0; } catch (...) { if (active_) active_->unexpected(p); return 0; }
}
void __fastcall SkillRegistry::event_bridge(std::uintptr_t p, std::uintptr_t, std::uintptr_t name, std::uint32_t x, int y, int z) noexcept {
    try { if (active_) active_->event(p, name, static_cast<std::int32_t>(x), y, z); }
    catch (...) { if (active_) active_->unexpected(p); }
}
std::uintptr_t __fastcall SkillRegistry::destroy_bridge(std::uintptr_t p, std::uint8_t flags) noexcept {
    try { return active_ ? active_->destroy(p, flags) : 0; } catch (...) { if (active_) active_->report(p, -1, Fault::Unexpected); return 0; }
}
void __fastcall SkillRegistry::hit_bridge(std::uintptr_t p, std::uintptr_t target, std::uintptr_t info,
                                         std::uint8_t flag, std::uint8_t extra) noexcept {
    try { if (active_) active_->hit(p, target, info, flag, extra); }
    catch (...) { if (active_) active_->report(p, -1, Fault::Hit); }
}
}
