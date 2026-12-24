#include "native_adapter.h"
#include <cmath>
#include <limits>
#include <string>
#include <charconv>
#include <algorithm>

namespace fi115 {
namespace {
bool coordinate(std::int64_t value, int& out) {
    if (value < INT32_MIN || value > INT32_MAX) return false;
    out = static_cast<int>(value);
    return true;
}
bool integers(std::string_view value, int* out, std::size_t count) {
    for (std::size_t i = 0; i < count; ++i) {
        const auto split = value.find(',');
        const auto item = value.substr(0, split);
        const auto parsed = std::from_chars(item.data(), item.data() + item.size(), out[i]);
        if (item.empty() || parsed.ec != std::errc() || parsed.ptr != item.data() + item.size()) return false;
        if (i + 1 == count) return split == value.npos;
        if (split == value.npos) return false;
        value.remove_prefix(split + 1);
    }
    return false;
}
}
bool NativeAdapter::phase_motion(const Program& program, Form form, unsigned phase_index, const Phase& value) {
    if (field(program, "mode", form) != "weaving") {
        auto selected = value;
        const auto preparing = revision_;
        if (program.id == 294 && phase_index == 0 && !myway_used_) {
            int learned = 0;
            const auto read = calls_.learned(314, learned);
            if (revision_ != preparing) return true;
            if (!read) return false;
            if (learned > 0) {
                abi::Target target;
                const auto found = select_target(400, true, target);
                if (revision_ != preparing) return true;
                if (!found || !target.actor || !clock_) return false;
                int motion_index = -1;
                if (!integers(field(program, "myway_motion", form), &motion_index, 1) || motion_index < 0) return false;
                chase_target_ = std::move(target);
                selected.motion = motion_index;
                myway_used_ = myway_pending_ = true;
                myway_start_ = clock_();
                if (revision_ != preparing) return true;
            }
        }
        const auto before = revision_;
        const auto moved = motion(selected.motion);
        if (revision_ != before + 1) return true;
        if (!moved) return false;
        if (effects_) {
            const auto sped = calls_.motion_speed(field(program, "no_attack_speed", form) == "1");
            if (revision_ != before + 1) return true;
            if (!sped) return false;
        }
        if (phase_index == 0 && !cast_guard(program, form)) return false;
        if (revision_ != before + 1) return true;
        program_ = &program; form_ = form; phase_index_ = phase_index;
        continuation_ = waiting_ = false;
        cannon_contact_ = false;
        mash_multiplier_ = 1;
        if (program.id == 305) {
            if (!clock_) return false;
            if (phase_index == 0) {
                cannon_cast_start_ = clock_();
                if (revision_ != before + 1) return true;
                if (static_cast<unsigned>(form) / 2 != 0) {
                    bool linked = false;
                    // 1800C50E0 is 0x40000000, i.e. 2.0f, in v1.2.
                    const auto started = calls_.begin_linked_cooldown(300, 2.0f, linked);
                    if (revision_ != before + 1) return true;
                    if (!started) return false;
                    cannon_linked_ = linked;
                }
                bool local = false;
                const auto read = calls_.controlled(local);
                if (revision_ != before + 1) return true;
                if (!read) return false;
                cannon_forward_ = true;
                if (local) {
                    int x = 0, y = 0, z = 0, direction = 0;
                    const auto positioned = calls_.position(x, y, z, direction);
                    if (revision_ != before + 1) return true;
                    if (!positioned) return false;
                    const auto pressed = calls_.key_state(direction ? 3 : 2, cannon_forward_);
                    if (revision_ != before + 1) return true;
                    if (!pressed) return false;
                }
            }
            cannon_start_ = clock_();
            if (revision_ != before + 1) return true;
        }
        // The fourth phase field is a signed horizontal velocity. InputN is
        // a separate live direction rule; it must not be treated as a key ID.
        // Cannon captures forward input at cast start; a stationary cast can
        // still contact a nearby target. Remote actors use native movement.
        if (value.movement && (program.id != 305 || cannon_forward_) && !move(value.movement, 0)) return false;
        if (revision_ != before + 1) return true;
        if (!chase_phase(program, form, phase_index)) return false;
        if (revision_ != before + 1) return true;
        if (program.id == 302 && static_cast<unsigned>(form) / 2 == 1 && phase_index == 1)
            return mash_speed(true);
        return true;
    }
    if (phase_index != 0 || !clock_) return false;
    const auto after_cleanup = revision_ + 1;
    stop_movement();
    if (revision_ != after_cleanup) return true;
    const auto cast = revision_;
    bool keys[4]{};
    for (unsigned i = 0; i < 4; ++i) {
        const auto read = calls_.key_state(i, keys[i]);
        if (cast != revision_) return true;
        if (!read) return false;
    }
    int x = 0, y = 0, z = 0, direction = 0;
    const auto positioned = calls_.position(x, y, z, direction);
    if (cast != revision_) return true;
    if (!positioned) return false;
    const int horizontal = static_cast<int>(keys[3]) - static_cast<int>(keys[2]);
    const int vertical = static_cast<int>(keys[1]) - static_cast<int>(keys[0]);
    std::string_view motion_key;
    if (horizontal) motion_key = ((horizontal > 0) == (direction != 0)) ? "weaving.forward" : "weaving.back";
    else if (vertical) motion_key = "weaving.sway";
    else motion_key = weaving_alternate_ ? "weaving.back" : "weaving.forward";
    const auto parse = [&](std::string_view key, int& result) {
        const auto text = field(program, key, form);
        const auto parsed = std::from_chars(text.data(), text.data() + text.size(), result);
        return !text.empty() && parsed.ec == std::errc() && parsed.ptr == text.data() + text.size() && result >= 0;
    };
    int selected = 0, configured_speed = 0;
    std::vector<std::int32_t> metadata;
    if (!parse(motion_key, selected)) return false;
    if (effects_) {
        if (!calls_.static_span(9000, 12, metadata) || metadata.size() != 12 || metadata[0] != 1 || metadata[1] < 0 ||
            metadata[2] <= 0 || metadata[3] < 0 || metadata[11] < 0)
            return false;
        if (cast != revision_) return true;
        configured_speed = metadata[1];
    } else if (!parse("weaving.speed", configured_speed)) return false;
    const auto selected_ok = calls_.set_motion(static_cast<unsigned>(selected));
    if (cast != revision_) return true;
    if (!selected_ok) return false;
    if (effects_) {
        const auto sped = calls_.motion_speed(false);
        if (cast != revision_) return true;
        if (!sped) return false;
    }
    const auto tick = clock_();
    if (cast != revision_) return true;
    if (!horizontal && !vertical) weaving_alternate_ = !weaving_alternate_;
    if (effects_) {
        weaving_cast_count_ = weaving_cast_count_ == 1 && tick - weaving_last_cast_ < static_cast<unsigned>(metadata[2]) ? 2 : 1;
        weaving_second_ = weaving_cast_count_ == 2;
        weaving_last_cast_ = tick;
        weaving_second_cooldown_ = metadata[3];
        weaving_cooldown_tolerance_ = metadata[11];
    }
    const float scale = static_cast<float>(configured_speed) / 600.0f;
    weaving_x_ = static_cast<float>(horizontal) * scale;
    weaving_y_ = static_cast<float>(vertical) * 0.625f * scale * (horizontal ? 0.8f : 1.0f);
    weaving_start_ = tick;
    weaving_segment_ = -1;
    weaving_jump_ = false;
    weaving_ = moving_ = horizontal || vertical;
    moving_y_ = vertical != 0;
    if (!cast_guard(program, form, !horizontal && !vertical)) return false;
    if (cast != revision_) return true;
    return weaving_update();
}
bool NativeAdapter::cast_guard(const Program& program, Form form, bool stationary) {
    if (!effects_) return true;
    bool needed = field(program, "mode", form) == "weaving";
    for (std::size_t i = 0; i < program.count; ++i) {
        const std::string_view key = program.fields[i].key;
        needed = needed || key == "invincible_ms" || key == "vp_invincible_ms" || key == "vp2_invincible_ms" ||
            key == "vp_guard_ms" || key == "vp2_guard_ms";
    }
    if (!needed) return true;
    const auto cast = revision_;
    std::vector<std::int32_t> metadata;
    const auto loaded = calls_.static_span(9000, 12, metadata);
    if (cast != revision_) return true;
    if (!loaded || metadata.size() != 12 || metadata[0] != 1) return false;
    const auto vp = static_cast<unsigned>(form) / 2;
    if (vp > 2) return false;
    int duration = metadata[4], left = 0;
    bool invincible = true;
    if (vp && metadata[4 + vp] > 0) duration = metadata[4 + vp];
    if (vp && metadata[5 + 2 * vp] > 0) {
        duration = metadata[5 + 2 * vp];
        const auto column = metadata[6 + 2 * vp];
        int reduction = 0;
        const auto read = column >= 0 && calls_.column(static_cast<unsigned>(column), true, reduction);
        if (cast != revision_) return true;
        if (!read || reduction < 0 || reduction > 100) return false;
        // The author skips this reduction guard when its PVF value is zero.
        if (!reduction) return true;
        left = 100 - reduction;
        invincible = false;
    }
    if (field(program, "mode", form) == "weaving") {
        const auto read = calls_.column(stationary ? 1 : 0, true, duration);
        if (cast != revision_) return true;
        if (!read) return false;
    }
    if (!duration) return true;
    if (duration < 0) return false;
    const auto key = 0x4649471500000000ull | static_cast<unsigned>(program.id);
    auto candidate = calls_.cast_guard(key, left, duration, invincible);
    if (cast != revision_) return true;
    if (!candidate) return false;
    guard_ = std::move(candidate);
    return true;
}
bool NativeAdapter::weaving_update() {
    if (!weaving_) return true;
    const auto cast = revision_;
    const auto elapsed = clock_() - weaving_start_;
    if (cast != revision_) return true;
    // Author 180018850 + 1800C6950: four native velocity plateaus, then stop.
    const int segment = elapsed < 67 ? 0 : elapsed < 133 ? 1 : elapsed < 201 ? 2 : elapsed <= 250 ? 3 : 4;
    if (segment == weaving_segment_) return true;
    weaving_segment_ = segment;
    constexpr float curve[] = {1343, 1045, 662, 400, 0};
    if (weaving_x_ != 0) {
        const auto moved = calls_.velocity(0, weaving_x_ * curve[segment]);
        if (cast != revision_) return true;
        if (!moved) return false;
    }
    if (weaving_y_ != 0) {
        const auto moved = calls_.velocity(1, weaving_y_ * curve[segment]);
        if (cast != revision_) return true;
        if (!moved) return false;
    }
    if (segment == 4) weaving_ = moving_ = moving_y_ = false;
    return true;
}
bool NativeAdapter::can_cast(int id) {
    const auto cast = revision_;
    if (id < 0 || !calls_.can_cast(static_cast<unsigned>(id))) return false;
    if (revision_ != cast) return false;
    if (id != 294 && id != 307) return true;
    if (id == 294) {
        int learned = 0;
        if (!calls_.learned(314, learned) || revision_ != cast) return false;
        if (!learned) return true;
    }
    abi::Target target;
    return select_target(id == 294 ? 400 : 550, true, target) && revision_ == cast && target.actor;
}
bool NativeAdapter::consume(int id) { return id >= 0 && calls_.consume(static_cast<unsigned>(id)); }
bool NativeAdapter::enter_state(int state, unsigned phase) {
    return state >= 0 && phase <= INT32_MAX && calls_.change_state(static_cast<unsigned>(state), static_cast<int>(phase));
}
bool NativeAdapter::motion(int index) {
    // Each author start_phase first stops the previous phase's movement.
    const auto after_cleanup = revision_ + 1;
    stop_movement();
    if (revision_ != after_cleanup) return true;
    const auto cast = revision_;
    const auto result = index >= 0 && healthy_ && calls_.set_motion(static_cast<unsigned>(index));
    if (cast != revision_) return true;
    healthy_ = result;
    return healthy_;
}
void NativeAdapter::clear_attack() {
    const auto cast = revision_;
    const auto result = calls_.clear_attack();
    if (cast == revision_) healthy_ = result && healthy_;
}
bool NativeAdapter::attack(int index, float weight, int damage_index) {
    abi::DamageSample sample;
    const auto result = healthy_ && calls_.attack(index, weight, damage_index, &sample);
    if (damage_observer_) damage_observer_(sample);
    return result;
}
bool NativeAdapter::effect(std::string_view path, int horizontal, int vertical) {
    if (!healthy_ || path.empty() || path.size() > 1024) return false;
    std::u16string native;
    std::string lower;
    for (const unsigned char c : path) {
        // Resource identifiers in the author program are ASCII. Reject an
        // invalid identifier rather than passing a lossy UTF-16 conversion.
        if (!c || c > 127) return false;
        native.push_back(static_cast<char16_t>(c));
        lower.push_back(c >= 'A' && c <= 'Z' ? static_cast<char>(c + ('a' - 'A')) : static_cast<char>(c));
    }
    const auto slash = lower.find_last_of("/\\");
    const auto name = std::string_view(lower).substr(slash == std::string::npos ? 0 : slash + 1);
    const bool ground = name.find("ground") != name.npos || name.find("floor") != name.npos ||
        name.find("bottom") != name.npos || name.find("crack") != name.npos;
    // v1.2 play_effect (180017E30) explicitly puts blackscreen behind the
    // caster. Equal-depth insertion otherwise covers the cinematic ALS layers.
    const bool blackout = name.find("blackscreen") != name.npos;
    const bool back = name.find("back") != name.npos || blackout;
    int x = 0, y = 0, z = 0, direction = 0;
    const auto cast = revision_;
    const auto positioned = calls_.position(x, y, z, direction);
    if (cast != revision_) return true;
    if (!positioned ||
        !coordinate(static_cast<std::int64_t>(x) + (direction ? static_cast<std::int64_t>(horizontal) : -static_cast<std::int64_t>(horizontal)), x) ||
        !coordinate(static_cast<std::int64_t>(y) - (back ? 1 : 0), y) ||
        !coordinate(static_cast<std::int64_t>(z) + (ground ? 0 : static_cast<std::int64_t>(vertical)), z)) return false;
    if (!blackout) return calls_.effect(native, x, y, z, direction, ground ? 2 : 1);
    auto previous = std::move(blackout_);
    if (previous && !calls_.end_visual(*previous)) return false;
    if (cast != revision_) return true;
    std::shared_ptr<abi::VisualObject> visual;
    if (!calls_.effect(native, x, y, z, direction, 1, &visual)) return false;
    if (cast != revision_) return calls_.end_visual(*visual);
    blackout_ = std::move(visual);
    return true;
}
bool NativeAdapter::move(int speed, int acceleration) {
    const auto cast = revision_;
    int x = 0, y = 0, z = 0, direction = 0;
    if (!healthy_ || !clock_ || !calls_.position(x, y, z, direction)) return false;
    if (cast != revision_) return true;
    const auto value = static_cast<float>(speed);
    const auto result = calls_.velocity(0, direction ? value : -value);
    if (cast != revision_) return true;
    if (!result) return false;
    const auto tick = clock_();
    if (cast != revision_) return true;
    speed_ = value;
    acceleration_ = static_cast<float>(acceleration);
    last_tick_ = tick;
    moving_ = speed != 0;
    return true;
}
bool NativeAdapter::update() {
    if (!healthy_) return false;
    const auto controls_cast = revision_;
    if (!controls_update()) return false;
    if (revision_ != controls_cast) return true;
    if (!cannon_update()) return false;
    if (revision_ != controls_cast) return true;
    if (!chase_update()) return false;
    if (revision_ != controls_cast) return true;
    if (!myway_update()) return false;
    if (revision_ != controls_cast) return true;
    if (!grab_update()) return false;
    if (revision_ != controls_cast) return true;
    if (!attraction_update()) return false;
    if (revision_ != controls_cast) return true;
    if (!wind_update()) return false;
    if (revision_ != controls_cast) return true;
    if (weaving_second_) {
        weaving_second_ = false;
        const auto cast = revision_;
        const auto adjusted = calls_.adjust_cooldown(weaving_second_cooldown_, weaving_cooldown_tolerance_);
        if (cast != revision_) return true;
        if (!adjusted) return false;
    }
    if (weaving_) {
        const auto cast = revision_;
        bool jump = false;
        const auto read = calls_.key_state(4, jump);
        if (cast != revision_) return true;
        if (!read) return false;
        const bool pressed = jump && !weaving_jump_;
        weaving_jump_ = jump;
        if (pressed) { stop_movement(); return healthy_; }
        return weaving_update();
    }
    if (!moving_ || acceleration_ == 0) return true;
    const auto cast = revision_;
    int x = 0, y = 0, z = 0, direction = 0;
    if (!clock_ || !calls_.position(x, y, z, direction)) return false;
    if (cast != revision_) return true;
    const auto tick = clock_();
    if (cast != revision_) return true;
    const auto elapsed = tick - last_tick_; // GetTickCount wrap is intentional.
    const auto previous = speed_;
    speed_ += static_cast<float>(elapsed) * acceleration_ / 1000.0f;
    last_tick_ = tick;
    if (!std::isfinite(speed_)) return false;
    if ((previous > 0 && speed_ <= 0) || (previous < 0 && speed_ >= 0)) {
        speed_ = acceleration_ = 0;
        moving_ = false;
    }
    return calls_.velocity(0, direction ? speed_ : -speed_);
}
bool NativeAdapter::cannon_update() {
    if (!program_ || program_->id != 305 || phase_index_ != 1 || cannon_contact_) return true;
    const auto cast = revision_;
    const auto now = clock_();
    if (revision_ != cast) return true;
    // Author on_proc deliberately ignores contact during the first 30 ms.
    if (now - cannon_start_ < 30) return true;
    int x = 0, y = 0, z = 0, direction = 0;
    const auto positioned = calls_.position(x, y, z, direction);
    if (revision_ != cast) return true;
    if (!positioned) return false;
    const auto column = field(*program_, "author.scale_col", form_);
    int index = -1, scale = 100;
    if (!column.empty()) {
        if (!integers(column, &index, 1) || index < 0) return false;
        int value = 0;
        const auto loaded = calls_.column(static_cast<unsigned>(index), true, value);
        if (revision_ != cast) return true;
        if (!loaded) return false;
        if (value > 0) scale = value;
    }
    std::vector<abi::Target> targets;
    const auto loaded = calls_.enemies(targets);
    if (revision_ != cast) return true;
    if (!loaded) return false;
    const std::int64_t range = scale;
    const auto width = range * ((static_cast<unsigned>(form_) & 1) ? 60 : 50) / 100;
    for (const auto& target : targets) {
        const auto dx = (static_cast<std::int64_t>(target.x) - x) * (direction ? 1 : -1);
        const auto dy = static_cast<std::int64_t>(target.y) - y;
        if (dx >= -40 - 60 * range / 100 && dx <= 40 + 193 * range / 100 &&
            dy >= -20 - width && dy <= 20 + width && target.z <= 150 * range / 100) {
            cannon_contact_ = true;
            break;
        }
    }
    return true;
}
bool NativeAdapter::chase_phase(const Program& program, Form form, unsigned phase_index) {
    const bool combination = program.id == 311 && static_cast<unsigned>(form) / 2 == 2;
    const bool myway = program.id == 294 && myway_pending_;
    if (program.id != 303 && program.id != 307 && !combination && !myway) return true;
    if (static_cast<unsigned>(form) / 2 == 2 && field(program, "vp2_no_chase", Form::Base) == "1") {
        chase_target_ = {}; return true;
    }
    const auto cast = revision_;
    int x = 0, y = 0, z = 0, direction = 0;
    const auto positioned = calls_.position(x, y, z, direction);
    if (cast != revision_) return true;
    if (!positioned) return false;
    if (phase_index == 0 && !myway || combination) {
        chase_target_ = {};
        abi::Target selected;
        const auto loaded = select_target(program.id == 303 ? 1000 : 550, program.id != 303, selected);
        if (cast != revision_) return true;
        if (!loaded) return false;
        chase_target_ = std::move(selected);
        if (chase_target_.actor) chase_direction_ = chase_target_.x >= x ? 1 : -1;
    }
    if (myway) chase_direction_ = chase_target_.x >= x ? 1 : -1;
    const auto config = field(program, "chase" + std::to_string(phase_index), form);
    if ((!combination && !myway && config.empty()) || !chase_target_.reference) return true;
    int rule[2]{};
    if (combination || myway) { rule[0] = myway ? -80 : -60; rule[1] = 150; }
    else if (!integers(config, rule, 2) || rule[1] <= 0) return false;
    abi::Target current;
    const auto loaded = calls_.target(chase_target_, current);
    if (cast != revision_) return true;
    if (!loaded) return false;
    if (!current.actor) { chase_target_ = {}; return true; }
    if (combination || myway) {
        const auto faced = calls_.face(chase_direction_ > 0 ? 1 : 0);
        if (cast != revision_) return true;
        if (!faced) return false;
    }
    int goal = 0;
    if (!coordinate(static_cast<std::int64_t>(current.x) + static_cast<std::int64_t>(chase_direction_) * rule[0], goal)) return false;
    const auto velocity = static_cast<float>((static_cast<double>(goal) - x) * 1800.0 / rule[1]);
    if (!std::isfinite(velocity)) return false;
    const auto moved = calls_.velocity(0, velocity);
    if (cast != revision_) return true;
    if (!moved) return false;
    chase_target_ = std::move(current);
    chase_goal_ = goal; chase_velocity_ = velocity;
    chasing_ = moving_ = goal != x;
    speed_ = acceleration_ = 0;
    if (myway) {
        chase_goal_y_ = chase_target_.y;
        chase_velocity_y_ = static_cast<float>((static_cast<double>(chase_goal_y_) - y) * 1800.0 / rule[1]);
        const auto moved_y = calls_.velocity(1, chase_velocity_y_);
        if (cast != revision_) return true;
        if (!moved_y) return false;
        moving_y_ = y != chase_goal_y_;
    }
    return true;
}
bool NativeAdapter::select_target(double radius, bool strongest, abi::Target& out) {
    const auto cast = revision_;
    out = {};
    int x = 0, y = 0, z = 0, direction = 0;
    const auto positioned = calls_.position(x, y, z, direction);
    if (cast != revision_) return true;
    if (!positioned) return false;
    std::vector<abi::Target> targets;
    const auto loaded = calls_.enemies(targets);
    if (cast != revision_) return true;
    if (!loaded) return false;
    double nearest = radius * radius;
    for (const auto& target : targets) {
        const double dx = static_cast<double>(target.x) - x;
        const double dy = static_cast<double>(target.y) - y;
        const auto distance = dx * dx + dy * dy;
        if (distance > radius * radius) continue;
        if (!out.actor || (strongest ? target.hp > out.hp : distance < nearest)) {
            out = target; nearest = distance;
        }
    }
    return true;
}
bool NativeAdapter::chase_update() {
    if (!chasing_ || myway_pending_) return true;
    const auto cast = revision_;
    abi::Target current;
    const auto loaded = calls_.target(chase_target_, current);
    if (cast != revision_) return true;
    if (!loaded) return false;
    if (!current.actor) { chase_target_ = {}; stop_movement(); return healthy_; }
    int x = 0, y = 0, z = 0, direction = 0;
    const auto positioned = calls_.position(x, y, z, direction);
    if (cast != revision_) return true;
    if (!positioned) return false;
    // Author fixes the destination at phase start, then stops when X crosses
    // it. This is not a homing projectile and must not keep accelerating.
    if (chase_velocity_ > 0 ? x >= chase_goal_ : x <= chase_goal_) stop_movement();
    return healthy_;
}
bool NativeAdapter::myway_update() {
    if (!myway_pending_) return true;
    const auto cast = revision_;
    abi::Target current;
    const auto read = calls_.target(chase_target_, current);
    if (cast != revision_) return true;
    if (!read) return false;
    int x = 0, y = 0, z = 0, direction = 0;
    const auto positioned = calls_.position(x, y, z, direction);
    if (cast != revision_) return true;
    if (!positioned) return false;
    const bool at_x = chase_velocity_ > 0 ? x >= chase_goal_ : x <= chase_goal_;
    const bool at_y = chase_velocity_y_ > 0 ? y >= chase_goal_y_ : y <= chase_goal_y_;
    const auto tick = clock_();
    if (cast != revision_) return true;
    bool ended = false;
    const auto observed = calls_.animation_ended(ended);
    if (cast != revision_) return true;
    if (!observed) return false;
    if (!current.actor || (at_x && at_y) || tick - myway_start_ > 149 || ended) {
        myway_pending_ = false;
        myway_ready_ = true;
        stop_movement();
        return healthy_;
    }
    if (at_x && moving_) {
        const auto stopped = calls_.velocity(0, 0);
        if (cast != revision_) return true;
        if (!stopped) return false;
        moving_ = false;
    }
    if (at_y && moving_y_) {
        const auto stopped = calls_.velocity(1, 0);
        if (cast != revision_) return true;
        if (!stopped) return false;
        moving_y_ = false;
    }
    return true;
}
bool NativeAdapter::hit(std::uintptr_t target) {
    if (supplementing()) return true;
    if (program_ && program_->id == 302 && static_cast<unsigned>(form_) / 2 == 2 && selected_wind_ >= 0) {
        const auto cast = revision_;
        const auto wind = winds_[selected_wind_];
        std::vector<abi::Target> candidates;
        const auto read = calls_.enemies(candidates);
        if (cast != revision_) return true;
        if (!read) return false;
        for (const auto& candidate : candidates) if (candidate.actor == target && wind) {
            bool found = false;
            for (const auto& old : wind->direct) found = found || abi::Calls::same_target(old, candidate);
            if (!found) wind->direct.push_back(candidate);
            break;
        }
    }
    // Author on_hit sets both per-phase and per-cast hit bits. Contact alone
    // starts the impact phase; it does not cancel the miss cooldown refund.
    if (program_ && program_->id == 305) cannon_hit_ = true;
    const auto before_hold = revision_;
    if (!hold_hit(target)) return false;
    if (before_hold != revision_) return true;
    if (!program_ || field(*program_, "grab", form_) != "1" || phase_index_ != 0 || grab_) return true;
    if (!clock_) return false;
    const auto cast = revision_;
    std::vector<abi::Target> candidates;
    const auto loaded = calls_.enemies(candidates);
    if (cast != revision_) return true;
    if (!loaded) return false;
    for (const auto& candidate : candidates) {
        if (candidate.actor != target) continue;
        bool allowed = false;
        const auto checked = calls_.can_grab(candidate, allowed);
        if (cast != revision_) return true;
        if (!checked) return false;
        if (!allowed) return true;
        // Own each appendage separately. Cancellation must remove only this
        // cast's exact objects, never another skill's same-key appendage.
        auto grabbed = calls_.grab(candidate, 32517, 3000);
        if (cast != revision_) return true;
        if (!grabbed) return false;
        auto protected_owner = calls_.cast_guard(0x4649471501000123ull, 0, 3000, true);
        if (cast != revision_) return true;
        if (!protected_owner) return false;
        const auto tick = clock_();
        if (cast != revision_) return true;
        grab_ = std::move(grabbed); grab_guard_ = std::move(protected_owner);
        grabbed_target_ = candidate;
        grab_start_ = tick;
        grab_x_ = 45; grab_y_ = 0; grab_z_ = 60;
        return calls_.place(grabbed_target_, grab_x_, grab_y_, grab_z_);
    }
    return true;
}
bool NativeAdapter::refresh_effects() {
    const auto held = refresh_holds();
    const auto buff = !effects_ || damage_buff_.refresh();
    return held && buff;
}
bool NativeAdapter::clear_effects() {
    const auto held = clear_holds(false);
    const auto buff = !effects_ || damage_buff_.clear();
    return held && buff;
}
bool NativeAdapter::clear_holds(bool abandon) {
    const auto pool = holds_;
    std::vector<std::shared_ptr<HeldTarget>> previous;
    for (const auto& held : pool->targets) if (held->origin == this) previous.push_back(held);
    pool->targets.erase(std::remove_if(pool->targets.begin(), pool->targets.end(),
        [this](const auto& held) { return held->origin == this; }), pool->targets.end());
    bool ok = true;
    for (const auto& held : previous) {
        if (abandon) held->status->abandon();
        else if (!held->status->remove()) ok = false;
    }
    return ok;
}
bool NativeAdapter::refresh_holds() {
    const auto pool = holds_;
    if (pool->targets.empty() || pool->updating) return true;
    if (!clock_) return false;
    pool->updating = true;
    struct Guard { bool& flag; ~Guard() { flag = false; } } guard{pool->updating};
    const auto now = clock_();
    const auto snapshot = pool->targets;
    bool ok = true;
    for (const auto& held : snapshot) {
        const auto active = held->status->attached();
        const auto found = std::find(pool->targets.begin(), pool->targets.end(), held);
        if (found == pool->targets.end()) continue;
        if (active && now - held->start < held->duration) continue;
        pool->targets.erase(found); // Native removal may reenter or start another cast.
        if (!held->status->remove()) ok = false;
    }
    return ok;
}
bool NativeAdapter::keep_held(const abi::Target& target, std::uint32_t duration) {
    if (!duration || duration > INT32_MAX) return false;
    const auto cast = revision_;
    if (!refresh_holds()) return false;
    if (cast != revision_) return true;
    const auto now = clock_();
    if (cast != revision_) return true;
    const auto pool = holds_;
    const auto snapshot = pool->targets;
    for (const auto& held : snapshot) {
        if (!abi::Calls::same_target(target, held->target)) continue;
        const auto active = held->status->attached();
        if (cast != revision_) return true;
        if (!active || std::find(pool->targets.begin(), pool->targets.end(), held) == pool->targets.end()) continue;
        const auto elapsed = now - held->start;
        const auto remaining = elapsed < held->duration ? held->duration - elapsed : 0;
        held->start = now;
        held->duration = (std::max)(remaining, duration);
        return true;
    }
    std::unique_ptr<abi::StatusObject> status;
    const auto created = calls_.hold(target, status);
    if (cast != revision_) return true;
    if (!created) return false;
    if (!status) return true; // Existing foreign key, expired target or ineligible.
    auto held = std::make_shared<HeldTarget>();
    held->target = target; held->status = std::move(status); held->origin = this;
    held->start = now; held->duration = duration;
    pool->targets.push_back(std::move(held));
    return true;
}
bool NativeAdapter::hold_hit(std::uintptr_t target) {
    if (!program_) return true;
    const auto cast = revision_;
    const auto id = program_->id;
    const auto vp = static_cast<unsigned>(form_) / 2;
    int duration = 0, column = -1;
    // Author v1.2 on_hit dispatch; numerical durations for VP forms are read
    // from the selected native PVF definition, never copied from old pvalues.
    if (id == 297) {
        int level = 0;
        const auto read = calls_.learned(314, level);
        if (cast != revision_) return true;
        if (!read) return false;
        if (level > 0) duration = 1000;
    } else if (id == 300 && (static_cast<unsigned>(form_) & 1) == 0) duration = 1000;
    else if (id == 302 && vp == 2) column = 9;
    else if (id == 304 && vp == 1) column = 4;
    else if (id == 309 && vp == 2) column = 5;
    if (column >= 0) {
        const auto read = calls_.column(static_cast<unsigned>(column), true, duration);
        if (cast != revision_) return true;
        if (!read) return false;
    }
    int stun_duration = 0;
    if (id == 309 && vp == 2) {
        const auto read = calls_.column(4, true, stun_duration);
        if (cast != revision_) return true;
        if (!read) return false;
    }
    if (duration <= 0 && stun_duration <= 0) return true;
    if (!clock_) return false;
    std::vector<abi::Target> candidates;
    const auto loaded = calls_.enemies(candidates);
    if (cast != revision_) return true;
    if (!loaded) return false;
    for (const auto& candidate : candidates) {
        if (candidate.actor != target) continue;
        if (duration > 0 && !keep_held(candidate, static_cast<std::uint32_t>(duration))) return false;
        if (cast != revision_) return true;
        if (stun_duration <= 0) return true;
        for (const auto& previous : stunned_targets_)
            if (abi::Calls::same_target(previous, candidate)) return true;
        // Publish before the native callback so a synchronous repeat hit
        // cannot apply the status twice. The next cast resets this weak list.
        stunned_targets_.push_back(candidate);
        const auto applied = calls_.stun(candidate, stun_duration);
        return cast != revision_ || applied;
    }
    return true;
}
void NativeAdapter::clear_winds(bool abandon) {
    const auto previous = std::move(winds_);
    winds_ = {}; selected_wind_ = -1; wind_repeats_ = 0;
    const auto cast = revision_;
    if (!abandon) for (const auto& wind : previous) if (wind) for (const auto& visual : wind->visuals)
        if (visual && !calls_.end_visual(*visual) && cast == revision_) healthy_ = false;
}
bool NativeAdapter::wind_event(std::string_view name, int horizontal, int vertical) {
    const auto cast = revision_;
    if (name == "set vp attack a" || name == "set vp attack b" || name == "set vp attack c") {
        const auto index = static_cast<unsigned>(name.back() - 'a');
        if (winds_[index]) return true; // Duplicate animation notification.
        auto wind = std::make_shared<Wind>();
        const auto copied = calls_.snapshot_attack(wind->attack);
        if (cast != revision_) return true;
        if (!copied) return false;
        if (!clock_) return false;
        const auto now = clock_();
        if (cast != revision_) return true;
        winds_[index] = std::move(wind); selected_wind_ = static_cast<int>(index);
        wind_repeats_ = 2; wind_repeat_due_ = now + 30;
    } else if (name == "h") {
        if (selected_wind_ >= 0 && winds_[selected_wind_]) winds_[selected_wind_]->active = true;
        selected_wind_ = -1;
        wind_repeats_ = 0;
    } else if (name == "1stShot" || name == "2ndShot" || name == "3rdShot") {
        const auto index = static_cast<unsigned>(name.front() - '1');
        const auto wind = winds_[index];
        if (!wind || wind->launched || selected_wind_ != static_cast<int>(index)) return true;
        if (!clock_) return false;
        int x = 0, y = 0, z = 0, direction = 0, scale = 100, column = -1;
        if (!integers(field(*program_, "author.scale_col", form_), &column, 1) || column < 0) return false;
        const auto scaled = calls_.column(static_cast<unsigned>(column), true, scale);
        if (cast != revision_) return true;
        if (!scaled) return false;
        if (scale <= 0) scale = 100; // Same native-column fallback as v1.2.
        const auto positioned = calls_.position(x, y, z, direction);
        if (cast != revision_) return true;
        if (!positioned) return false;
        const auto sign = direction ? 1 : -1;
        if (!coordinate(static_cast<std::int64_t>(x) + static_cast<std::int64_t>(horizontal) * scale / 100 * sign, x) ||
            !coordinate(static_cast<std::int64_t>(z) + static_cast<std::int64_t>(vertical) * scale / 100, z)) return false;
        const auto tick = clock_();
        if (cast != revision_) return true;
        wind->x = x; wind->y = y; wind->z = z; wind->direction = sign; wind->scale = scale;
        wind->start = tick; wind->launched = true;
        if (effects_) {
            std::shared_ptr<abi::VisualObject> visual;
            const auto created = calls_.effect(u"PassiveObject/Character/Priest/Animation/ATHurricaneRoll/ATHurricaneRollVPWindEffect_00.ani",
                x, y, z, direction, 1, &visual);
            // A cancelled cast owns the just-created visual locally until it
            // can be ended; never publish it into a replacement cast.
            if (cast != revision_) { if (visual) calls_.end_visual(*visual); return true; }
            if (!created) return false;
            wind->visuals[0] = std::move(visual);
        }
    }
    return true;
}
bool NativeAdapter::wind_update() {
    if (!program_ || program_->id != 302 || static_cast<unsigned>(form_) / 2 != 2 || wind_updating_) return true;
    if (!clock_) return false;
    wind_updating_ = true;
    struct Updating { bool& value; ~Updating() { value = false; } } updating{wind_updating_};
    const auto cast = revision_;
    const auto now = clock_();
    if (cast != revision_) return true;
    if (wind_repeats_ && static_cast<std::int32_t>(now - wind_repeat_due_) >= 0) {
        --wind_repeats_; wind_repeat_due_ += 30;
        const auto reset = calls_.reset_hits();
        if (cast != revision_) return true;
        if (!reset) return false;
    }
    const auto snapshot = winds_;
    for (const auto& wind : snapshot) {
        if (!wind || !wind->launched) continue;
        const auto age = now - wind->start;
        if (age > 700) {
            for (auto& slot : winds_) if (slot == wind) slot.reset();
            if (effects_) for (const auto& visual : wind->visuals) if (visual) {
                const auto ended = calls_.end_visual(*visual);
                if (cast != revision_) return true;
                if (!ended) return false;
            }
            continue;
        }
        const auto distance = 3LL * wind->scale * (std::min)(age, 200u) / 200;
        if (effects_) {
            int x = 0;
            if (!coordinate(static_cast<std::int64_t>(wind->x) + distance * wind->direction, x)) return false;
            if ((age >= 65 && age < 200 && !wind->loop_started) || (age >= 200 && !wind->ended)) {
                const auto loop = age < 200;
                if (loop) wind->loop_started = true; else wind->ended = true;
                std::shared_ptr<abi::VisualObject> visual;
                const auto created = calls_.effect(loop ?
                    u"PassiveObject/Character/Priest/Animation/ATHurricaneRoll/ATHurricaneRollVPWindLoop_00.ani" :
                    u"PassiveObject/Character/Priest/Animation/ATHurricaneRoll/ATHurricaneRollVPWindEnd_00.ani",
                    x, wind->y, wind->z, wind->direction > 0 ? 1 : 0, 1, &visual);
                if (cast != revision_) { if (visual) calls_.end_visual(*visual); return true; }
                if (!created) return false;
                wind->visuals[loop ? 1 : 2] = std::move(visual);
            }
            if (age <= 230) for (unsigned i = 0; i < 2; ++i) if (wind->visuals[i]) {
                const auto moved = calls_.move_visual(*wind->visuals[i], x, wind->y, wind->z);
                if (cast != revision_) return true;
                if (!moved) return false;
            }
        }
        if (!wind->active) continue;
        std::vector<abi::Target> targets;
        const auto read = calls_.enemies(targets);
        if (cast != revision_) return true;
        if (!read) return false;
        for (const auto& target : targets) {
            bool seen = false;
            for (const auto& old : wind->direct) seen = seen || abi::Calls::same_target(old, target);
            for (const auto& old : wind->struck) seen = seen || abi::Calls::same_target(old, target);
            if (seen) continue;
            const auto dx = (static_cast<std::int64_t>(target.x) - wind->x) * wind->direction;
            const auto dy = std::abs(static_cast<std::int64_t>(target.y) - wind->y);
            const auto dz = static_cast<std::int64_t>(target.z) - wind->z;
            if (dx < -static_cast<std::int64_t>(wind->scale) / 4 || dx > distance + 45LL * wind->scale / 100 ||
                dy > 48LL * wind->scale / 100 || dz < -static_cast<std::int64_t>(wind->scale) ||
                dz > 110LL * wind->scale / 100) continue;
            // Publish the weak identity before native damage can synchronously
            // reenter. Retain this shot and its deep native attack copy locally.
            wind->struck.push_back(target);
            for (unsigned hit = 0; hit < 3; ++hit) {
                bool dispatched = false;
                supplement_revision_ = cast;
                struct Supplemental {
                    std::uint64_t& value; std::uint64_t cast;
                    ~Supplemental() { if (value == cast) value = UINT64_MAX; }
                } supplemental{supplement_revision_, cast};
                const auto struck = calls_.strike_snapshot(target, 302, *wind->attack, dispatched);
                if (cast != revision_) return true;
                if (!struck) return false;
                if (!dispatched) break;
                if (supplement_observer_ && !supplement_observer_()) return false;
                if (cast != revision_) return true;
            }
            if (!hold_hit(target.actor)) return false;
            if (cast != revision_) return true;
        }
    }
    return true;
}
bool NativeAdapter::release_grab() {
    const auto cast = revision_;
    grabbed_target_ = {};
    auto previous = std::move(grab_);
    auto previous_guard = std::move(grab_guard_);
    if (previous && !previous->remove() && revision_ == cast) healthy_ = false;
    if (revision_ != cast) return true;
    if (previous_guard && !previous_guard->remove() && revision_ == cast) healthy_ = false;
    return revision_ != cast || healthy_;
}
bool NativeAdapter::grab_update() {
    if (!grab_) return true;
    const auto cast = revision_;
    const auto tick = clock_();
    if (cast != revision_) return true;
    const auto observed = grab_;
    const auto attached = observed->attached();
    if (cast != revision_) return true;
    if (!attached || tick - grab_start_ >= 3000) return release_grab();
    return calls_.place(grabbed_target_, grab_x_, grab_y_, grab_z_);
}
bool NativeAdapter::event(std::string_view name, std::int32_t x, std::int32_t y, std::int32_t z) {
    if (effects_ && program_ && program_->id == 316) {
        if (name == "hideObject")
            return hidden_actor_.actor || calls_.hide_actor(hidden_actor_);
        if (name == "releaseObject") {
            const auto previous = hidden_actor_; hidden_actor_ = {};
            return calls_.restore_actor(previous);
        }
    }
    if (program_ && program_->id == 302 && static_cast<unsigned>(form_) / 2 == 2)
        return wind_event(name, x, z);
    if (program_ && !field(*program_, "attract", form_).empty()) {
        if (name == "start attraction" || name == "createAttraction") return start_attraction(x, y);
        if (name == "end attraction") return release_attraction();
    }
    if (!program_ || field(*program_, "grab", form_) != "1" || !grab_) return true;
    if (name == "grab pos") {
        grab_x_ = x; grab_y_ = y; grab_z_ = z;
        return calls_.place(grabbed_target_, x, y, z);
    }
    if (name == "firstHit" || name == "secondHit") {
        const auto cast = revision_;
        const auto result = calls_.strike(grabbed_target_, static_cast<unsigned>(program_->id));
        if (cast != revision_) return true;
        if (!result) return false;
        if (name == "secondHit") return release_grab();
    }
    return true;
}
bool NativeAdapter::start_attraction(std::int32_t dx, std::int32_t dy) {
    if (!program_ || attraction_started_) return true;
    const auto cast = revision_;
    int rule[5]{};
    if (!integers(field(*program_, "attract", form_), rule, 5) || rule[0] <= 0 || rule[1] <= 0 ||
        rule[2] <= 0 || rule[3] <= 0 || rule[4] <= 0) return false;
    const auto enabled_column = field(*program_, "attract_col", form_);
    if (!enabled_column.empty()) {
        int column = -1, enabled = 0;
        if (!integers(enabled_column, &column, 1) || column < 0) return false;
        const auto read = calls_.column(static_cast<unsigned>(column), true, enabled);
        if (cast != revision_) return true;
        if (!read) return false;
        if (enabled <= 0) return true;
    }
    int scale = 100;
    const auto scale_column = field(*program_, "author.scale_col", form_);
    if (!scale_column.empty()) {
        int column = -1, value = 0;
        if (!integers(scale_column, &column, 1) || column < 0) return false;
        const auto read = calls_.column(static_cast<unsigned>(column), true, value);
        if (cast != revision_) return true;
        if (!read) return false;
        if (value > 0) scale = value;
    }
    int x = 0, y = 0, z = 0, direction = 0;
    const auto positioned = calls_.position(x, y, z, direction);
    if (cast != revision_) return true;
    if (!positioned) return false;
    std::vector<abi::Target> targets;
    const auto loaded = calls_.enemies(targets);
    if (cast != revision_) return true;
    if (!loaded) return false;
    attraction_started_ = true;
    for (const auto& target : targets) {
        if (std::abs(static_cast<std::int64_t>(target.x) - x) > static_cast<std::int64_t>(scale) * rule[0] / 100 ||
            std::abs(static_cast<std::int64_t>(target.y) - y) > static_cast<std::int64_t>(scale) * rule[1] / 100) continue;
        std::unique_ptr<abi::StatusObject> status;
        const auto added = calls_.attract(target, 32576, dx, dy, static_cast<float>(rule[2]),
            static_cast<float>(rule[3]), rule[4], status);
        if (cast != revision_) return true;
        if (!added) return false;
        if (status) attraction_.push_back(std::move(status));
    }
    return true;
}
bool NativeAdapter::release_attraction() {
    const auto cast = revision_;
    attraction_started_ = false;
    auto previous = std::move(attraction_);
    for (const auto& status : previous)
        if (!status->remove() && cast == revision_) healthy_ = false;
    return cast != revision_ || healthy_;
}
bool NativeAdapter::attraction_update() {
    const auto cast = revision_;
    // Hold a snapshot across native target refresh: cancellation can move the
    // ownership vector out from under this callback and start another cast.
    const auto observed = attraction_;
    for (const auto& status : observed) {
        const auto attached = status->attached();
        if (cast != revision_) return true;
        if (!attached) {
            if (!status->remove()) return false;
            if (cast != revision_) return true;
            for (auto it = attraction_.begin(); it != attraction_.end(); ++it)
                if (*it == status) { attraction_.erase(it); break; }
        }
    }
    return true;
}
bool NativeAdapter::hit_interval(std::uint32_t base, std::uint32_t& scaled) {
    scaled = base;
    // Author on_proc divides repeat intervals by its mash multiplier only.
    // Actor attack speed changes animation playback, not this timer divisor.
    const auto value = static_cast<double>(base) / mash_multiplier_;
    if (value > INT32_MAX) return false;
    scaled = static_cast<std::uint32_t>(value < 1.0 ? 1.0 : value);
    return true;
}
bool NativeAdapter::mash_speed(bool full) {
    if (!program_) return true;
    const auto config = field(*program_, "mash", form_);
    if (config.empty() || (program_->id == 302 && static_cast<unsigned>(form_) / 2 == 2)) return true;
    int rule[3]{};
    if (!integers(config, rule, 3) || rule[0] < 0 || rule[1] < 0 || rule[2] < -1) return false;
    if (rule[2] >= 0 && static_cast<unsigned>(rule[2]) != phase_index_) return true;
    const auto cast = revision_;
    int maximum = 0, step = 0;
    const auto max_read = calls_.column(static_cast<unsigned>(rule[0]), true, maximum);
    if (cast != revision_) return true;
    if (!max_read) return false;
    const auto step_read = calls_.column(static_cast<unsigned>(rule[1]), true, step);
    if (cast != revision_) return true;
    if (!step_read) return false;
    if (maximum <= 0 || step <= 0 || (!full && mash_count_ >= static_cast<unsigned>(maximum))) return true;
    const auto count = full ? static_cast<unsigned>(maximum) : mash_count_ + 1;
    const float multiplier = 1.0f + static_cast<float>(step) * static_cast<float>(count) / 100.0f;
    const bool fixed = field(*program_, "no_attack_speed", form_) == "1";
    const auto applied = calls_.motion_speed(fixed, multiplier);
    if (cast != revision_) return true;
    if (!applied) return false;
    mash_count_ = count;
    mash_multiplier_ = multiplier;
    return true;
}
bool NativeAdapter::controls_update() {
    if (!program_) return true;
    const auto cast = revision_;
    const bool continuation = program_->id == 311 && static_cast<unsigned>(form_) / 2 == 2 && phase_index_ < 2;
    if (continuation || !field(*program_, "mash", form_).empty()) {
        bool attack = false;
        const auto read = calls_.key_state(5, attack);
        if (cast != revision_) return true;
        if (!read) return false;
        const bool pressed = attack && !attack_held_;
        attack_held_ = attack;
        if (continuation) continuation_ = continuation_ || pressed;
        if (pressed && !mash_speed()) return false;
        if (cast != revision_) return true;
    }
    if (continuation) {
        bool skill = false;
        const auto read = calls_.skill_command(skill);
        if (cast != revision_) return true;
        if (!read) return false;
        continuation_ = continuation_ || (skill && !skill_held_);
        skill_held_ = skill;
    }
    const auto jump_config = field(*program_, "jump_phase", form_);
    if (!jump_config.empty()) {
        int jump_phase = -1;
        if (!integers(jump_config, &jump_phase, 1) || jump_phase < 0) return false;
        bool jump = false;
        const auto read = calls_.key_state(4, jump);
        if (cast != revision_) return true;
        if (!read) return false;
        jump_request_ = jump && !jump_held_ && static_cast<unsigned>(jump_phase) == phase_index_;
        jump_held_ = jump;
    }
    const auto input = field(*program_, "input" + std::to_string(phase_index_), form_);
    if (!input.empty() && !(program_->id == 302 && static_cast<unsigned>(form_) / 2 == 2)) {
        int speed[2]{};
        if (!integers(input, speed, 2) || speed[0] < 0 || speed[1] < 0) return false;
        bool keys[4]{};
        for (unsigned i = 0; i < 4; ++i) {
            const auto read = calls_.key_state(i, keys[i]);
            if (cast != revision_) return true;
            if (!read) return false;
        }
        const float x = static_cast<float>(static_cast<int>(keys[3]) - static_cast<int>(keys[2])) * speed[0];
        const float y = static_cast<float>(static_cast<int>(keys[1]) - static_cast<int>(keys[0])) * speed[1];
        const auto moved_x = calls_.velocity(0, x);
        if (cast != revision_) return true;
        if (!moved_x) return false;
        const auto moved_y = calls_.velocity(1, y);
        if (cast != revision_) return true;
        if (!moved_y) return false;
        moving_ = moving_y_ = true;
        speed_ = acceleration_ = 0;
    }
    return true;
}
bool NativeAdapter::animation_ended(bool& ended) {
    ended = false;
    if (myway_pending_) return true;
    const auto cast = revision_;
    const auto result = healthy_ && calls_.animation_ended(ended);
    if (cast != revision_) return true;
    healthy_ = result;
    return healthy_;
}
bool NativeAdapter::phase_end(int& next) {
    if (!program_) return true;
    if (field(*program_, "grab", form_) == "1") {
        const auto cast = revision_;
        const auto observed = grab_;
        const auto attached = observed && observed->attached();
        if (revision_ != cast) return true;
        if (!attached) next = -1;
    }
    // Author on_proc: a contact moves Cannon from phase 1 to 2 immediately;
    // ending phase 1 without contact is a miss and selects recovery phase 3.
    // The successful phase 2 completes without playing the miss recovery.
    if (program_->id == 305) {
        if (phase_index_ == 1) next = 3;
        else if (phase_index_ == 2) next = -1;
    }
    if (program_->id == 311 && static_cast<unsigned>(form_) / 2 == 2 && phase_index_ < 2) {
        const auto cast = revision_;
        bool local = false;
        const auto read = calls_.controlled(local);
        if (cast != revision_) return true;
        if (!read || !clock_) return false;
        // Author only waits for the controlled actor. Remote actors advance
        // through the synchronized native state without local input polling.
        if (!local) return true;
        const auto now = clock_();
        if (cast != revision_) return true;
        if (!waiting_) { waiting_ = true; wait_start_ = now; }
        if (!continuation_) next = now - wait_start_ < 1500 ? -2 : -1;
    }
    return true;
}
bool NativeAdapter::complete() {
    const auto cast = revision_;
    if (program_ && program_->id == 305 && static_cast<unsigned>(form_) / 2 != 0 &&
        !cannon_hit_ && !cannon_completed_) {
        if (!clock_) return false;
        const auto elapsed = clock_() - cannon_cast_start_;
        if (revision_ != cast) return true;
        // Author on_proc 18000BF4B..18000C094. Count from cast start,
        // including windup/recovery; never lengthen a shorter cooldown.
        const auto target = elapsed < 5000 ? static_cast<std::int32_t>(5000 - elapsed) : 0;
        cannon_completed_ = true;
        const auto shortened = calls_.shorten_cooldown(305, target);
        if (revision_ != cast) return true;
        if (!shortened) return false;
        if (cannon_linked_) {
            const auto linked = calls_.shorten_cooldown(300, target);
            if (revision_ != cast) return true;
            if (!linked) return false;
        }
    }
    return !effects_ || damage_buff_.complete();
}
// Recovery must remain callable even if animation/movement setup failed.
bool NativeAdapter::finish() { return calls_.return_stand(0); }
void NativeAdapter::stop_movement() {
    const auto stop_movement = moving_;
    const auto stop_y = moving_y_;
    moving_y_ = false;
    ++revision_;
    moving_ = weaving_ = moving_y_ = weaving_second_ = chasing_ = false;
    speed_ = acceleration_ = 0;
    const auto cast = revision_;
    if (stop_movement) {
        const auto result = calls_.velocity(0, 0);
        if (cast != revision_) return;
        healthy_ = result && healthy_;
    }
    if (stop_y) {
        const auto result = calls_.velocity(1, 0);
        if (cast == revision_) healthy_ = result && healthy_;
    }
}
void NativeAdapter::cleanup() {
    const auto hidden = hidden_actor_; hidden_actor_ = {};
    calls_.restore_actor(hidden);
    program_ = nullptr; jump_request_ = cannon_contact_ = false;
    cannon_linked_ = cannon_hit_ = cannon_completed_ = false;
    chase_target_ = {}; grabbed_target_ = {};
    myway_pending_ = myway_ready_ = false;
    const auto cast = revision_;
    // Empty every ownership slot before calling native removal or movement.
    // Either callback can start a new cast. Locals keep old objects alive;
    // cleanup must never take a new cast's guard after that callback returns.
    auto previous = std::move(guard_);
    auto previous_grab = std::move(grab_);
    auto previous_grab_guard = std::move(grab_guard_);
    attraction_started_ = false;
    auto previous_attraction = std::move(attraction_);
    auto previous_blackout = std::move(blackout_);
    clear_winds();
    if (previous_blackout && !calls_.end_visual(*previous_blackout) && revision_ == cast) healthy_ = false;
    if (previous && !previous->remove() && revision_ == cast) healthy_ = false;
    if (previous_grab && !previous_grab->remove() && revision_ == cast) healthy_ = false;
    if (previous_grab_guard && !previous_grab_guard->remove() && revision_ == cast) healthy_ = false;
    for (const auto& status : previous_attraction)
        if (!status->remove() && revision_ == cast) healthy_ = false;
    if (revision_ == cast) stop_movement();
}
}
