#pragma once
#include "native_abi.h"
#include <string>
#include <algorithm>
#include <iterator>
#include "weapons.generated.h"

namespace fi115 {
// v1.2 on_try/spawn_at: ground anchor, 1180ms loop, >400/>200
// frame displacement or >4000ms gap replants. Ordinary walking stays anchored.
class PlantVisuals {
public:
    bool refresh_weapon(const abi::Calls& calls, bool full, std::uint32_t now) {
        std::int32_t id = -1;
        if (!calls.weapon_appearance(id)) return false;
        std::u16string_view fall = u"FIPlantedWeaponFall", idle = u"FIPlantedWeapon";
        const auto begin = std::begin(generated::weapons), end = std::end(generated::weapons);
        const auto found = std::lower_bound(begin, end, id, [](const auto& item, int value) { return item.id < value; });
        if (found != end && found->id == id) { fall = found->fall; idle = found->idle; }
        if (id != weapon_id_) {
            const auto revision = revision_ + 1;
            if (!clear(calls)) return false;
            if (revision_ != revision) return true;
            weapon_id_ = id;
        }
        return refresh(calls, full, now, fall, idle);
    }
    bool clear(const abi::Calls& calls, bool abandon = false) {
        ++revision_; planted_ = false;
        auto previous = std::move(effects_); effects_.clear();
        bool ok = true;
        if (!abandon) for (const auto& item : previous)
            if (!calls.end_visual(*item.object)) ok = false;
        return ok;
    }
    bool refresh(const abi::Calls& calls, bool full, std::uint32_t now,
                 std::u16string_view fall = u"FIPlantedWeaponFall",
                 std::u16string_view idle = u"FIPlantedWeapon") {
        if (busy_) return true;
        busy_ = true;
        struct Guard { bool& flag; ~Guard() { flag = false; } } guard{busy_};
        const auto entry_revision = revision_;
        std::uintptr_t scene = 0;
        if (!calls.visual_scene(scene)) return false;
        if (revision_ != entry_revision) return true;
        if (scene != scene_) { clear(calls, true); scene_ = scene; }
        if (!scene) return true;
        const auto position_revision = revision_;
        int x = 0, y = 0, z = 0, direction = 0;
        if (!calls.position(x, y, z, direction)) return false;
        if (revision_ != position_revision) return true;
        const auto dx = static_cast<std::int64_t>(x) - previous_x_;
        const auto dy = static_cast<std::int64_t>(y) - previous_y_;
        const bool replant = !planted_ || dx > 400 || dx < -400 || dy > 200 || dy < -200 || now - previous_tick_ > 4000;
        const bool switched = !replant && full != full_;
        previous_x_ = x; previous_y_ = y; previous_tick_ = now;
        if (replant) {
            const auto expected_revision = revision_ + 1;
            if (!clear(calls)) return false;
            if (revision_ != expected_revision) return true;
            const auto px = static_cast<std::int64_t>(x) + (direction ? 120 : -120);
            if (px < INT32_MIN || px > INT32_MAX) return false;
            x_ = static_cast<int>(px); y_ = y; direction_ = direction;
            planted_ = true; full_ = full; loop_tick_ = now;
        } else if (switched) {
            const auto expected_revision = revision_ + 1;
            if (!clear(calls)) return false;
            if (revision_ != expected_revision) return true;
            planted_ = true; full_ = full;
        }
        const auto revision = revision_;
        for (std::size_t i = 0; i < effects_.size();) {
            auto item = effects_[i];
            if (now - item.start >= 1180) {
                effects_.erase(effects_.begin() + i);
                if (!calls.end_visual(*item.object)) return false;
                if (revision != revision_) return true;
            } else ++i;
        }
        const auto spawn = [&](std::u16string_view name, int layer) {
            if (revision != revision_) return true;
            if (name.empty() || name.find_first_of(u"/\\\0", 0, 3) != name.npos || effects_.size() >= 12) return false;
            std::u16string path(u"Character/Priest/Effect/Animation/ATWillOfFist/WeaponObject/");
            path.append(name); path.append(u".ani");
            std::shared_ptr<abi::VisualObject> effect;
            if (!calls.effect(path, x_, y_, 0, direction_, layer, &effect)) { clear(calls); return false; }
            if (revision != revision_) return calls.end_visual(*effect);
            effects_.push_back({std::move(effect), now});
            return true;
        };
        const auto change = [&] {
            return spawn(full ? u"ATWillOfFistWeaponEffectChangeBBottom_00" : u"ATWillOfFistWeaponEffectChangeABottom_00", 2) &&
                   spawn(full ? u"ATWillOfFistWeaponEffectChangeBFront_00" : u"ATWillOfFistWeaponEffectChangeAFront_00", 1);
        };
        if (replant) return spawn(fall, 1) && change();
        // A charge-state switch clears effects, then immediately seeds both
        // the change and loop animations at the original ground position.
        if (switched) {
            if (!change()) return false;
            loop_tick_ = now - 1180;
        }
        if (now - loop_tick_ >= 1180) {
            loop_tick_ = now;
            return spawn(idle, 1) &&
                   spawn(full ? u"ATWillOfFistWeaponLoopBBottom_00" : u"ATWillOfFistWeaponLoopABottom_00", 2) &&
                   spawn(full ? u"ATWillOfFistWeaponLoopBFront_00" : u"ATWillOfFistWeaponLoopAFront_00", 1);
        }
        return true;
    }
private:
    std::int32_t weapon_id_ = -1;
    struct Effect { std::shared_ptr<abi::VisualObject> object; std::uint32_t start; };
    std::vector<Effect> effects_;
    std::uintptr_t scene_ = 0;
    std::uint64_t revision_ = 0;
    std::uint32_t previous_tick_ = 0, loop_tick_ = 0;
    int previous_x_ = 0, previous_y_ = 0, x_ = 0, y_ = 0, direction_ = 0;
    bool planted_ = false, full_ = false, busy_ = false;
};
}
