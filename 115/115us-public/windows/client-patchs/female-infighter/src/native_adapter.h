#pragma once
#include "behavior.h"
#include "native_abi.h"
#include "damage_buff.h"
#include "status_object.h"
#include <functional>

namespace fi115 {
// All gameplay numbers come from the selected PVF/author event program. This
// adapter only converts coordinates and dispatches verified native calls.
class NativeAdapter final : public Native {
public:
    using Clock = std::uint32_t (*)();
    struct HeldTarget {
        abi::Target target;
        std::shared_ptr<abi::StatusObject> status;
        const NativeAdapter* origin = nullptr;
        std::uint32_t start = 0, duration = 0;
    };
    struct HoldPool { std::vector<std::shared_ptr<HeldTarget>> targets; bool updating = false; };
    NativeAdapter(const abi::Calls& calls, Clock clock, bool effects = false)
        : calls_(calls), clock_(clock), damage_buff_(calls), effects_(effects) {}
    ~NativeAdapter() override { clear_holds(false); }
    void share_holds(const std::shared_ptr<HoldPool>& pool) { holds_ = pool; }
    bool can_cast(int) override;
    bool consume(int) override;
    bool enter_state(int, unsigned) override;
    bool motion(int) override;
    bool phase_motion(const Program&, Form, unsigned, const Phase&) override;
    void clear_attack() override;
    bool attack(int, float, int) override;
    bool effect(std::string_view, int, int) override;
    bool move(int speed, int acceleration) override;
    bool update() override;
    bool phase_request(bool& next) override {
        next = jump_request_ || cannon_contact_;
        jump_request_ = cannon_contact_ = false;
        return true;
    }
    bool phase_end(int& next) override;
    bool phase_deferred() const override { return myway_pending_; }
    bool restart_phase() override { const bool value = myway_ready_; myway_ready_ = false; return value; }
    bool animation_ended(bool& ended) override;
    bool finish() override;
    bool complete() override;
    bool clock(std::uint32_t& out) override { if (!clock_) return false; out = clock_(); return true; }
    bool reset_hits() override { return healthy_ && calls_.reset_hits(); }
    bool hit_interval(std::uint32_t base, std::uint32_t& scaled) override;
    bool refresh_effects();
    bool clear_effects();
    bool hit(std::uintptr_t target);
    bool supplementing() const { return supplement_revision_ == revision_; }
    void supplement_observer(std::function<bool()> observer) { supplement_observer_ = std::move(observer); }
    void damage_observer(std::function<void(const abi::DamageSample&)> observer) { damage_observer_ = std::move(observer); }
    bool event(std::string_view, std::int32_t x, std::int32_t y, std::int32_t z);
    void cleanup() override;
    // Called only after the preceding cast has been stopped. A failure in
    // one cast must not permanently disable this native skill object.
    void begin_cast() {
        ++revision_; healthy_ = true; program_ = nullptr; mash_count_ = 0; mash_multiplier_ = 1;
        // Author on_start seeds held flags so the key that began the cast
        // cannot immediately mash, skip a phase or queue a follow-up.
        attack_held_ = jump_held_ = skill_held_ = true;
        jump_request_ = continuation_ = waiting_ = cannon_contact_ = false;
        cannon_forward_ = true;
        cannon_linked_ = cannon_hit_ = cannon_completed_ = false;
        chase_target_ = {}; chasing_ = false;
        grabbed_target_ = {};
        stunned_targets_.clear();
        clear_winds();
        attraction_started_ = false;
        myway_used_ = myway_pending_ = myway_ready_ = false;
    }
    // Actor teardown cannot call back into an actor that is partly destroyed.
    void abandon() {
        clear_holds(true);
        ++revision_; moving_ = weaving_ = moving_y_ = weaving_second_ = false; speed_ = acceleration_ = 0;
        program_ = nullptr; jump_request_ = cannon_contact_ = false;
        cannon_linked_ = cannon_hit_ = cannon_completed_ = false;
        chase_target_ = {}; chasing_ = false;
        grabbed_target_ = {};
        stunned_targets_.clear();
        clear_winds(true);
        blackout_.reset();
        hidden_actor_ = {};
        if (guard_) { guard_->abandon(); guard_.reset(); }
        if (grab_) { grab_->abandon(); grab_.reset(); }
        if (grab_guard_) { grab_guard_->abandon(); grab_guard_.reset(); }
        attraction_started_ = false;
        auto previous_attraction = std::move(attraction_);
        for (const auto& status : previous_attraction) status->abandon();
        myway_pending_ = myway_ready_ = false;
    }
private:
    struct Wind {
        std::shared_ptr<const abi::AttackSnapshot> attack;
        std::array<std::shared_ptr<abi::VisualObject>, 3> visuals{};
        std::vector<abi::Target> direct, struck;
        std::uint32_t start = 0;
        int x = 0, y = 0, z = 0, direction = 1, scale = 100;
        bool launched = false, active = false, loop_started = false, ended = false;
    };
    void clear_winds(bool abandon = false);
    bool wind_event(std::string_view, int x, int z);
    bool wind_update();
    std::array<std::shared_ptr<Wind>, 3> winds_{};
    int selected_wind_ = -1;
    unsigned wind_repeats_ = 0;
    std::uint32_t wind_repeat_due_ = 0;
    bool wind_updating_ = false;
    std::uint64_t supplement_revision_ = UINT64_MAX;
    std::function<bool()> supplement_observer_;
    std::function<void(const abi::DamageSample&)> damage_observer_;
    bool hold_hit(std::uintptr_t);
    bool keep_held(const abi::Target&, std::uint32_t duration);
    bool refresh_holds();
    bool clear_holds(bool abandon);
    std::shared_ptr<HoldPool> holds_ = std::make_shared<HoldPool>();
    std::vector<abi::Target> stunned_targets_;
    void stop_movement();
    bool cast_guard(const Program&, Form, bool stationary = false);
    bool weaving_update();
    bool controls_update();
    bool mash_speed(bool full = false);
    bool cannon_update();
    bool chase_phase(const Program&, Form, unsigned);
    bool chase_update();
    bool select_target(double radius, bool strongest, abi::Target&);
    bool myway_update();
    bool grab_update();
    bool release_grab();
    bool start_attraction(std::int32_t dx, std::int32_t dy);
    bool release_attraction();
    bool attraction_update();
    abi::Calls calls_;
    std::shared_ptr<abi::VisualObject> blackout_;
    abi::HiddenActor hidden_actor_{};
    Clock clock_;
    DamageBuff damage_buff_;
    std::unique_ptr<abi::StatusObject> guard_;
    std::uint64_t revision_ = 0;
    std::uint32_t last_tick_ = 0;
    float speed_ = 0, acceleration_ = 0;
    bool moving_ = false, healthy_ = true, effects_ = false;
    bool weaving_ = false, weaving_alternate_ = false, moving_y_ = false;
    bool weaving_jump_ = false;
    float weaving_x_ = 0, weaving_y_ = 0;
    std::uint32_t weaving_start_ = 0;
    std::uint32_t weaving_last_cast_ = 0;
    unsigned weaving_cast_count_ = 0;
    bool weaving_second_ = false;
    int weaving_second_cooldown_ = 0, weaving_cooldown_tolerance_ = 0;
    int weaving_segment_ = -1;
    const Program* program_ = nullptr;
    Form form_ = Form::Base;
    unsigned phase_index_ = 0, mash_count_ = 0;
    float mash_multiplier_ = 1;
    bool attack_held_ = false, jump_held_ = false, jump_request_ = false;
    bool skill_held_ = false, continuation_ = false, waiting_ = false;
    std::uint32_t wait_start_ = 0;
    std::uint32_t cannon_start_ = 0;
    std::uint32_t cannon_cast_start_ = 0;
    bool cannon_linked_ = false, cannon_hit_ = false, cannon_completed_ = false;
    bool cannon_forward_ = true, cannon_contact_ = false;
    abi::Target chase_target_;
    bool chasing_ = false;
    int chase_direction_ = 1, chase_goal_ = 0;
    float chase_velocity_ = 0;
    float chase_velocity_y_ = 0;
    int chase_goal_y_ = 0;
    bool myway_used_ = false, myway_pending_ = false, myway_ready_ = false;
    std::uint32_t myway_start_ = 0;
    abi::Target grabbed_target_;
    std::shared_ptr<abi::StatusObject> grab_;
    std::unique_ptr<abi::StatusObject> grab_guard_;
    std::uint32_t grab_start_ = 0;
    int grab_x_ = 45, grab_y_ = 0, grab_z_ = 60;
    bool attraction_started_ = false;
    std::vector<std::shared_ptr<abi::StatusObject>> attraction_;
};
}
