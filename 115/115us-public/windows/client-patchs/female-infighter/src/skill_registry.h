#pragma once
#include "native_adapter.h"
#include "skill_object.h"
#include "battle_state.h"
#include "battle_visuals.h"
#include "plant_visuals.h"
#include "hud_renderer.h"
#include "passive_status.h"
#include <memory>
#include <mutex>
#include <unordered_map>

namespace fi115 {
// There is one registry per loaded plugin. Native callbacks carry only this,
// so a live record is published before Register can reenter the plugin.
class SkillRegistry {
public:
    enum class Fault { Start, Proc, Event, StateRead, Unexpected, Recovery, Hit, Battle, Buff };
    using Reporter = void (*)(std::uintptr_t object, int skill, Fault);
    using Tracer = void (*)(std::uintptr_t object, int skill, const char* action,
                           std::uint64_t generation, unsigned phase, int state, const char* detail);
    using FormResolver = bool (*)(std::uintptr_t actor, int skill, Form& result);
    // Called after native hit handling, only for the current live cast.
    // The observer may update actor-owned battle state, never apply damage.
    using HitObserver = void (*)(std::uintptr_t actor, const Program&, Form,
                                 std::uintptr_t target, std::uintptr_t info, void* context);
    SkillRegistry(const abi::Memory&, const abi::Bindings&, const abi::Vtable&,
                  NativeAdapter::Clock, FormResolver, Reporter = nullptr,
                  HitObserver = nullptr, void* observer_context = nullptr, bool native_battle = false,
                  bool native_effects = false, Tracer = nullptr);
    ~SkillRegistry();
    SkillRegistry(const SkillRegistry&) = delete;
    SkillRegistry& operator=(const SkillRegistry&) = delete;
    bool activate();
    bool add(std::uintptr_t actor, const Program&);
    std::size_t size() const;
    bool battle_snapshot(std::uintptr_t actor, BattleState::Snapshot&) const;
    bool draw_hud(HudRenderer&, std::uintptr_t manager);
    struct MaintenanceStats { std::uint64_t requests = 0, passes = 0; };
    MaintenanceStats maintenance_stats() const;
    abi::Callbacks callbacks(bool base_actions = false) const;
private:
    struct ActorState {
        std::shared_ptr<NativeAdapter::HoldPool> holds = std::make_shared<NativeAdapter::HoldPool>();
        std::uintptr_t actor = 0, control = 0;
        std::unique_ptr<BattleState> battle;
        BattleVisuals visuals;
        PlantVisuals plant;
        std::uint64_t battle_revision = 0;
        bool reported = false, battle_enabled = false;
        std::uint32_t effects_tick = 0;
        bool effects_updated = false, effects_updating = false;
        std::uint32_t battle_tick = 0;
        std::uint64_t refreshed_revision = 0;
        std::uintptr_t refreshed_scene = 0;
        bool battle_updated = false, battle_updating = false;
        bool visual_reported = false;
    };
    class ActorSource;
    MaintenanceStats maintenance_;
    struct Record {
        Record(const abi::Calls& calls, NativeAdapter::Clock clock, const Program& p,
               std::unique_ptr<abi::SkillObject> object, bool effects)
            : object(std::move(object)), calls(calls), native(calls, clock, effects), engine(native), program(p) {}
        // Engine dies before its adapter, private vtable before the record.
        std::unique_ptr<abi::SkillObject> object;
        abi::Calls calls;
        NativeAdapter native;
        Engine engine;
        const Program& program;
        Form form = Form::Base;
        std::shared_ptr<ActorState> actor_state;
        std::unique_ptr<PassiveStatus> passive;
        bool starting = false;
        bool tried = false, proc_reported = false;
        unsigned event_reports = 0;
    };
    using Handle = std::shared_ptr<Record>;
    Handle find(std::uintptr_t);
    bool current(const Handle&);
    Handle actor_skill(const ActorState&, int id);
    bool update_battle(const Handle&);
    bool update_battle_visuals(const Handle&, bool skill_use = false);
    bool battle_hit(const Handle&);
    bool update_effects(const Handle&);
    bool resolve_form(const Handle&, bool starting);
    void recover(const Handle&, Fault);
    void report(std::uintptr_t, int, Fault) noexcept;
    void trace(const Handle&, const char* action, const char* detail = "") noexcept;
    void unexpected(std::uintptr_t) noexcept;
    bool start(std::uintptr_t, std::uint32_t, std::uintptr_t);
    bool proc(std::uintptr_t);
    bool try_cast(std::uintptr_t);
    std::uintptr_t exit(std::uintptr_t, std::uint32_t previous, std::uint32_t next);
    void event(std::uintptr_t, std::uintptr_t, std::int32_t, std::int32_t, std::int32_t);
    void hit(std::uintptr_t, std::uintptr_t, std::uintptr_t, std::uint8_t, std::uint8_t);
    std::uintptr_t destroy(std::uintptr_t, std::uint8_t);
    abi::SharedObject* base_motion(std::uintptr_t, abi::SharedObject*, unsigned, unsigned);
    std::uintptr_t base_attack(std::uintptr_t, unsigned action, unsigned index);
    int base_count(std::uintptr_t);
    int base_cancel(std::uintptr_t, unsigned);
    template<unsigned Action> static abi::SharedObject* __fastcall base_motion_bridge(
        std::uintptr_t, abi::SharedObject*, unsigned = 0) noexcept;
    template<unsigned Action> static std::uintptr_t __fastcall base_attack_bridge(std::uintptr_t, unsigned = 0) noexcept;
    static int __fastcall base_count_bridge(std::uintptr_t) noexcept;
    static int __fastcall base_cancel_bridge(std::uintptr_t, unsigned) noexcept;
    static void __fastcall start_bridge(std::uintptr_t, std::uint32_t, std::uintptr_t, std::uint32_t, std::uint8_t) noexcept;
    static void __fastcall proc_bridge(std::uintptr_t) noexcept;
    static std::uint8_t __fastcall try_bridge(std::uintptr_t) noexcept;
    static std::uintptr_t __fastcall exit_bridge(std::uintptr_t, std::uint32_t, std::uint32_t) noexcept;
    static void __fastcall event_bridge(std::uintptr_t, std::uintptr_t, std::uintptr_t, std::uint32_t, int, int) noexcept;
    static std::uintptr_t __fastcall destroy_bridge(std::uintptr_t, std::uint8_t) noexcept;
    static void __fastcall hit_bridge(std::uintptr_t, std::uintptr_t, std::uintptr_t, std::uint8_t, std::uint8_t) noexcept;
    const abi::Memory& memory_;
    const abi::Bindings& bindings_;
    const abi::Vtable& vtable_;
    NativeAdapter::Clock clock_;
    FormResolver resolve_;
    Reporter reporter_;
    HitObserver hit_observer_;
    void* observer_context_;
    bool native_battle_;
    bool native_effects_;
    Tracer tracer_;
    mutable std::recursive_mutex mutex_;
    std::unordered_map<std::uintptr_t, Handle> records_;
    static SkillRegistry* active_;
};
}
